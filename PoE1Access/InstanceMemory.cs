using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;

namespace PoE1Access;

// What you have seen in an area instance, kept (asked for 1 Dec 2026: "anything in the scanner
// remembered, whether you exit the game or not"):
//   - every exit, waypoint, character, piece of lore, door, chest, object, stash, quest thing and
//     trial spot you have seen, where it stands, so the scanner keeps listing it after you walk
//     out of the game's range (the game stops sending it then);
//   - the ground you have seen, for the scanner's Explored and Unexplored.
// Kept per instance (the game's hash of it), because each new instance of an area is laid out
// anew: going back into the same instance (the game keeps one for a while after you leave), even
// after restarting the game and the mod, brings it all back; a new instance starts fresh, with
// only what KnownPlaces keeps for every instance and character (that the area has an exit to X).
// Enemies, items on the ground and players are not kept: they move, or are gone.
// Files in app\instances\<hash>.txt, removed after two days.
internal sealed partial class Navigator
{
    private sealed class InstanceRecord
    {
        public uint Hash;
        public string AreaId = "";
        public int W, H;
        public byte[] Seen;                 // the seen-ground bits, when saved
        public readonly Dictionary<long, (Cat Cat, string Label, Vector2 Pos)> Places = new Dictionary<long, (Cat, string, Vector2)>();
        public readonly HashSet<long> ExitsTold = new HashSet<long>();
        public bool Dirty;
    }

    private static readonly Cat[] KeptCats = { Cat.Exits, Cat.Quest, Cat.Waypoints, Cat.Characters, Cat.Lore, Cat.Doors, Cat.Chests, Cat.Objects, Cat.Trial };
    private InstanceRecord _instance;
    private bool _instanceSeenRestored;
    private long _nextInstanceSaveMs;
    private static string InstanceFolder => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "instances"));

    /// <summary>The area changed: keep the one left, open the one entered.</summary>
    private void SwitchInstance(uint hash)
    {
        SaveInstance(force: true);
        _instance = hash == 0 ? null : LoadInstance(hash) ?? new InstanceRecord { Hash = hash };
        _instanceSeenRestored = false;
        if (_instance != null && _instance.Places.Count > 0)
            PluginLog.Write("Instance remembered: " + hash.ToString("X") + ", " + _instance.Places.Count + " places" + (_instance.Seen != null ? ", seen ground" : ""));
    }

    /// <summary>Once the grid is known: the seen ground of this instance, if it was kept.</summary>
    private void RestoreSeenGround()
    {
        if (_instanceSeenRestored || _instance == null || _seen == null) return;
        _instanceSeenRestored = true;
        if (_instance.Seen == null || _instance.W != _gridW || _instance.H != _gridH) return;
        for (int i = 0; i < _seen.Length && (i >> 3) < _instance.Seen.Length; i++)
            if ((_instance.Seen[i >> 3] >> (i & 7) & 1) != 0) _seen[i] = true;
        PluginLog.Write("Instance remembered: seen ground restored");
    }

    /// <summary>Every half second: what is in view now is noted, with where it stands.</summary>
    private void RememberInstancePlaces(long now)
    {
        if (_instance == null) return;
        if (_instance.AreaId.Length == 0) _instance.AreaId = AreaKey();
        foreach (Entity e in Entities())
        {
            long id = Try(() => (long)e.Id, 0L);
            if (id == 0) continue;
            EntityType t = Try(() => e.Type, EntityType.Error);
            if (t is EntityType.Monster or EntityType.Player or EntityType.WorldItem or EntityType.Portal or EntityType.TownPortal) continue;
            Cat cat = Category(e);
            if (Array.IndexOf(KeptCats, cat) < 0)
            {
                // No longer something the scanner lists (a chest opened, a door gone): forgotten.
                if (_instance.Places.Remove(id)) _instance.Dirty = true;
                continue;
            }
            Vector2 g = Try(() => e.GridPosNum, Vector2.Zero);
            // Exits and quest things are listed once you have seen them; all else as soon as the game
            // sends it, and then it stays. A trial and a door listed from afar were gone after
            // walking on or a restart, and with the door every route through it (29 Dec 2026).
            // An exit known by name from before is listed at once, so it is kept at once: The Upper
            // Prison was in the list, then gone after a restart (29 Dec 2026).
            if (g == Vector2.Zero || (cat is Cat.Exits or Cat.Quest && !ExitSeen(g) &&
                !(cat == Cat.Exits && _knownPlaces.Contains(AreaKey(), "exit", NameOf(e, _ => null))))) continue;
            // Known already, in the same place: its name is not worked out again (while it is in
            // range the scanner reads it live anyway).
            // Except what changes: a door opened, a Fate chosen, a lever pulled.
            bool known = _instance.Places.TryGetValue(id, out var was) && was.Cat == cat && (was.Pos - g).LengthSquared() < 1f;
            if (known && cat is not (Cat.Doors or Cat.Objects or Cat.Trial)) continue;
            string label = cat == Cat.Exits ? NameOf(e, _ => null) : Try(() => Describe(e, null), "") ?? "";
            if (label.Length == 0 || known && label == was.Label) continue;
            // The same trial door or plaque kept under another number: this one is the one there now.
            if (cat == Cat.Trial && !known)
                foreach (long old in _instance.Places.Where(k => k.Key != id && k.Value.Cat == cat && k.Value.Label == label && (k.Value.Pos - g).Length() < 23f).Select(k => k.Key).ToList())
                    _instance.Places.Remove(old);
            _instance.Places[id] = (cat, label, g);
            _instance.Dirty = true;
        }
        if (now >= _nextInstanceSaveMs) { _nextInstanceSaveMs = now + 15000; SaveInstance(force: false); }
    }

    /// <summary>The scanner's list: what you saw in this instance that the game is not sending now.</summary>
    private IEnumerable<ScanItem> RememberedPlaces(Cat cat, HashSet<long> listed)
    {
        if (_instance == null) yield break;
        foreach (var kv in _instance.Places)
        {
            // Kept as a trial's by an older version, in an area without one: a door or its switch.
            Cat kept = kv.Value.Cat == Cat.Trial && !TrialPlace ? Cat.Doors : kv.Value.Cat;
            if (kept != cat || listed.Contains(kv.Key)) continue;
            yield return new ScanItem { Pos = kv.Value.Pos, Label = kv.Value.Label, Cat = cat };
        }
    }

    private void SaveInstance(bool force)
    {
        var r = _instance;
        if (r == null || r.Hash == 0) return;
        // The seen ground changes as you walk: kept on every save.
        if (_seen != null && _gridW > 0 && _gridH > 0 && _seen.Length == _gridW * _gridH)
        {
            var bits = new byte[(_seen.Length + 7) / 8];
            for (int i = 0; i < _seen.Length; i++) if (_seen[i]) bits[i >> 3] |= (byte)(1 << (i & 7));
            r.Seen = bits; r.W = _gridW; r.H = _gridH; r.Dirty = true;
        }
        if (!r.Dirty && !force) return;
        if (r.Places.Count == 0 && r.Seen == null) return;
        try
        {
            Directory.CreateDirectory(InstanceFolder);
            var lines = new List<string> { "area\t" + r.AreaId, "size\t" + r.W + "\t" + r.H };
            if (r.Seen != null) lines.Add("seen\t" + Convert.ToBase64String(r.Seen));
            foreach (long id in r.ExitsTold) lines.Add("told\t" + id);
            foreach (var kv in r.Places)
                lines.Add("place\t" + kv.Key + "\t" + (int)kv.Value.Cat + "\t" + kv.Value.Pos.X.ToString(CultureInfo.InvariantCulture) + "\t" +
                          kv.Value.Pos.Y.ToString(CultureInfo.InvariantCulture) + "\t" + kv.Value.Label.Replace('\t', ' ').Replace('\n', ' '));
            File.WriteAllLines(Path.Combine(InstanceFolder, r.Hash.ToString("X8") + ".txt"), lines);
            r.Dirty = false;
            // Instances do not last: files older than two days go.
            foreach (string f in Directory.GetFiles(InstanceFolder, "*.txt"))
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(2)) File.Delete(f);
        }
        catch (Exception ex) { PluginLog.Write("Instance memory not saved: " + ex.Message); }
    }

    private static InstanceRecord LoadInstance(uint hash)
    {
        try
        {
            string file = Path.Combine(InstanceFolder, hash.ToString("X8") + ".txt");
            if (!File.Exists(file)) return null;
            var r = new InstanceRecord { Hash = hash };
            foreach (string line in File.ReadAllLines(file))
            {
                var f = line.Split('\t');
                switch (f[0])
                {
                    case "area" when f.Length > 1: r.AreaId = f[1]; break;
                    case "size" when f.Length > 2: int.TryParse(f[1], out r.W); int.TryParse(f[2], out r.H); break;
                    case "told" when f.Length > 1: if (long.TryParse(f[1], out long told)) r.ExitsTold.Add(told); break;
                    case "seen" when f.Length > 1: r.Seen = Convert.FromBase64String(f[1]); break;
                    case "place" when f.Length > 5:
                        if (long.TryParse(f[1], out long id) && int.TryParse(f[2], out int c) &&
                            float.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                            float.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float y))
                            r.Places[id] = ((Cat)c, string.Join("\t", f.Skip(5)), new Vector2(x, y));
                        break;
                }
            }
            return r;
        }
        catch (Exception ex) { PluginLog.Write("Instance memory not read: " + ex.Message); return null; }
    }

    /// <summary>On leaving the game: what this instance holds is kept.</summary>
    public void SaveInstanceNow() => SaveInstance(force: true);
}
