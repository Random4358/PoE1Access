using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;
using static PoE1Access.Loc;

namespace PoE1Access;

// Viscera: the part a boss empowered by Fates may leave, for the Wickerman. It was one more item on
// the ground, named only once you walked up to it (told 29 Dec 2026: "I don't think the mod tells
// you these drop"). It is now said as it drops, in a fight too, with the way to it; and when a boss
// you invoked Fates on leaves none, that is said, so that nobody searches for it.
internal sealed partial class Navigator
{
    private const float VisceraCells = 100f;
    private const int VisceraWaitMs = 5000;   // the boss's drops come as it falls, or a moment after
    private readonly HashSet<long> _visceraSaid = new HashSet<long>();
    private long _visceraArea = -1, _nextVisceraMs, _visceraDueMs;

    internal static bool IsVisceraPath(string path) => path != null && path.StartsWith("Metadata/Items/Viscera/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether Fates were invoked on this monster: the game gives it a modifier for each
    /// ("MonsterModAuguryCrowBombsLow").</summary>
    internal static bool IsEmpowered(Entity e) =>
        (Try(() => e.GetComponent<ObjectMagicProperties>()?.Mods, null) ?? new List<string>()).Any(IsFateMod);

    internal static bool IsFateMod(string id) => id != null && (id.StartsWith("MonsterModAugury", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("MonsterModTriggeredBloodGeysers", StringComparison.OrdinalIgnoreCase));   // the Butcher's

    /// <summary>A boss with Fates invoked on it has fallen: its Viscera is looked for.</summary>
    public void EmpoweredBossFell(long now) => _visceraDueMs = now + VisceraWaitMs;

    private void TickViscera(long now, Vector2 p, Func<Entity, string> itemName)
    {
        if (now < _nextVisceraMs) return;
        _nextVisceraMs = now + 250;
        long area = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
        if (area != _visceraArea) { _visceraArea = area; _visceraSaid.Clear(); _visceraDueMs = 0; }

        foreach (Entity e in Entities())
        {
            if (Try(() => e.Type, EntityType.Error) != EntityType.WorldItem) continue;
            if (!IsVisceraPath(Try(() => e.GetComponent<WorldItem>()?.ItemEntity?.Path, null))) continue;
            _visceraDueMs = 0;   // there is one, shown or not
            long id;
            Vector2 g;
            try { id = e.Address ^ ((long)e.Id << 48); g = e.GridPosNum; } catch { continue; }
            float dist = (g - p).Length();
            if (dist > VisceraCells || !LootShown(e) || !_visceraSaid.Add(id)) continue;
            string name = Describe(e, itemName);
            if (name == "WorldItem") { _visceraSaid.Remove(id); continue; }   // not read yet: next look
            string dir = dist < 2.5f ? T("here", "aquí") : DirName(ScreenDir(p, g)) + ", " + (int)Math.Round(dist);
            PluginLog.Write("Viscera on the ground: " + name);
            Tell(PoE1Access.News.BossLife, T($"Dropped: {name}, {dir}", $"Ha caído: {name}, {dir}"), true, false);
            if (!_nearby.TryGetValue(id, out var st)) _nearby[id] = st = new NearbyState();
            st.Said = true;
            st.SaidAtMs = now;
        }

        if (_visceraDueMs > 0 && now >= _visceraDueMs)
        {
            _visceraDueMs = 0;
            PluginLog.Write("No Viscera from a boss with Fates");
            Tell(PoE1Access.News.BossLife, T("No Viscera dropped", "No ha caído ninguna víscera"), false, false);
        }
    }
}
