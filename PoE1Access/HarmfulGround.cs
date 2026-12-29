using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;
using static PoE1Access.Loc;

namespace PoE1Access;

// Harmful ground (30 Dec 2026: "the way it seemed to behave when I actually was was kind of awkward").
//
// That you stand in it is known by the debuff the game gives you there. Its name was said once in an
// area and never the way out, and the cue went on for as long as the debuff did, also when you had left.
// Now, each time you step in: the ground's name and the shortest way out ("Burning Ground, out up left,
// 3"), the cue while you are in it, and the way again every few seconds. The way out is worked out from
// the patches the game shows on the ground (its GroundEffect objects: place and size) and the walkable
// map; without them, back to where you last stood free of it.
//
// Some attacks hurt a spot without any debuff (Merveil's geysers). Life that falls again and again while
// you stay on one spot, with no enemy next to you and no poison, bleeding or fire on you, is told as
// "Taking damage, move". It says no more than your falling life does.
internal sealed partial class Navigator
{
    // Ground that does a player no harm, whoever made it.
    private static readonly HashSet<string> HarmlessGround = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Consecration", "Haste", "Oasis", "Smoke" };

    /// <summary>The patches of harmful ground within `cells` of you: centre and reach, in map cells.</summary>
    private List<(Vector2 At, float Reach)> GroundPatches(Vector2 p, float cells)
    {
        var found = new List<(Vector2, float)>();
        foreach (Entity e in Entities())
        {
            if ((Try(() => e.Path, null) ?? "").IndexOf("ground_effects", StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (!Try(() => e.IsHostile, true)) continue;                    // your own or an ally's
            Vector2 g = Try(() => e.GridPosNum, new Vector2(-1e6f, 0));
            if ((g - p).Length() > cells) continue;
            var ground = Try(() => e.GetComponent<GroundEffect>(), null);
            if (ground == null || ground.Address == 0) continue;
            string type = Try(() => ground.EffectDescription.Type.Id, "") ?? "";
            if (HarmlessGround.Contains(type)) continue;
            found.Add((g, PatchReach(Try(() => ground.EffectDescription.BaseSize, 0f), Try(() => ground.Scale, 100))));
        }
        return found;
    }

    /// <summary>A patch's reach in cells: its base size in world units at its scale in percent.</summary>
    internal static float PatchReach(float baseSize, int scale)
    {
        if (!(baseSize > 0f) || baseSize > 2000f) baseSize = 150f;
        if (scale < 10 || scale > 1000) scale = 100;
        return Math.Clamp(baseSize * scale / 100f / GridToWorld, 3f, 60f);
    }

    private Vector2 _freeSpot = new Vector2(-1, -1);      // where you last stood free of it

    /// <summary>Notes where you stand free of harmful ground, the way back if nothing better is known.</summary>
    public void FreeOfGround() { Vector2 p = PlayerGrid(); if (p.X >= 0) _freeSpot = p; }

    public void ForgetFreeSpot() => _freeSpot = new Vector2(-1, -1);

    /// <summary>The shortest walkable way out of the patches: on a straight line, clear of all of them; null when there is none.</summary>
    private Vector2? WayOut(Vector2 p, List<(Vector2 At, float Reach)> patches)
    {
        Vector2? best = null;
        float least = float.MaxValue;
        for (int i = 0; i < 16; i++)
        {
            double a = i * Math.PI / 8;
            var way = new Vector2((float)Math.Cos(a), (float)Math.Sin(a));
            for (float d = 1f; d < 60f && d < least; d += 1f)
            {
                Vector2 q = p + way * d;
                if (!Passable((int)q.X, (int)q.Y)) break;
                if (patches.Any(x => (q - x.At).Length() < x.Reach + 2f)) continue;
                least = d;
                best = q;
            }
        }
        return best;
    }

    private bool _wasInPatch;     // in a patch the game shows, since stepping in

    /// <summary>"out up left, 3", or "" when no way is known. `clear` is true when you were in a patch and
    /// now stand outside every one, so what is left on you is only the debuff running out. (Not from
    /// patches elsewhere alone: a monster's aura has none of its own.)</summary>
    public string GroundWay(bool entered, out bool clear)
    {
        if (entered) _wasInPatch = false;
        clear = false;
        Vector2 p = PlayerGrid();
        if (_grid == null || p.X < 0) return "";
        var patches = GroundPatches(p, 90f);
        bool within = patches.Any(x => (p - x.At).Length() < x.Reach + 2f);
        clear = _wasInPatch && patches.All(x => (p - x.At).Length() > x.Reach + 5f);
        _wasInPatch |= within;
        if (clear) return "";
        Vector2? to = within ? WayOut(p, patches) : null;
        if (to == null && _freeSpot.X >= 0 && (_freeSpot - p).Length() is > 2f and < 60f) to = _freeSpot;
        if (to == null) return "";
        string dir = DirName(ScreenDir(p, to.Value));
        int steps = Math.Max(1, Steps((to.Value - p).Length()));
        return T($"out {dir}, {steps}", $"sal {dir}, {steps}");
    }

    /// <summary>What is known of the ground about you, for the log.</summary>
    public string GroundNote()
    {
        Vector2 p = PlayerGrid();
        return string.Join("; ", GroundPatches(p, 60f).OrderBy(x => (x.At - p).Length()).Take(4).Select(x => $"{(x.At - p).Length():0.0} cells off, reach {x.Reach:0.0}"));
    }

    // ---- Hurt on the spot ----

    private readonly List<(long At, int Lost, Vector2 P)> _losses = new List<(long, int, Vector2)>();
    private int _spotPool = -1;

    /// <summary>
    /// True when your life and shield fell at least four times within a second and a half, by an eighth
    /// of all you have or more, while you stayed within two or three steps.
    /// </summary>
    private bool HurtOnSpot(long now, int pool, int most, Vector2 p)
    {
        int lost = _spotPool >= 0 ? _spotPool - pool : 0;
        _spotPool = pool;
        if (lost > 0) _losses.Add((now, lost, p));
        _losses.RemoveAll(x => now - x.At > 1500 || (x.P - p).Length() > 8f);
        return lost > 0 && most > 0 && _losses.Count >= 4 && _losses.Sum(x => x.Lost) * 8 >= most;
    }

    /// <summary>Whether something you cannot see is hurting the spot you stand on: hurt again and again, and no enemy next to you.</summary>
    public bool SpotHurts(long now, int pool, int most)
    {
        Vector2 p = PlayerGrid();
        if (p.X < 0 || !HurtOnSpot(now, pool, most, p)) return false;
        return !_inSight.Any(x => (x.G - p).Length() < 14f);
    }
}

public partial class PoE1AccessCore
{
    // Debuffs that look like harmful ground by their names and are not: ground that helps, what only
    // allies or monsters get, and marks of a rule ("consecrated ground while stationary").
    private static readonly string[] GroundNotHarmful =
        { "consecrat", "ground_haste", "ground_tar_gold", "while_stationary", "_allies", "_ally", "ground_buff", "cannot_create", "invulnerab", "immun", "_owner" };

    internal static bool IsHarmfulGround(string id)
    {
        bool Has(string part) => id.Contains(part, StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(id) || GroundNotHarmful.Any(Has)) return false;
        return id.StartsWith("ground_", StringComparison.OrdinalIgnoreCase) || Has("_ground_") || id.EndsWith("_ground", StringComparison.OrdinalIgnoreCase) ||
               id.StartsWith("caustic_cloud", StringComparison.OrdinalIgnoreCase) || Has("degenzone") || Has("cold_snap_degen") ||
               id.StartsWith("monster_aura_", StringComparison.OrdinalIgnoreCase) && (Has("degen") || Has("burning"));
    }

    private bool _inGround;
    private long _groundInMs, _groundSaidMs = -100000, _groundWayMs, _nextGroundCueMs, _spotSaidMs = -100000;
    private string _groundName = "";
    private const int GroundNameAgainMs = 8000, GroundWayAgainMs = 2500, SpotAgainMs = 4000;

    private void PollHarmfulGround(long now, List<(string Id, Buff Buff)> names, float vol)
    {
        if (!Settings.HarmfulGroundSound.Value || _nav == null) { _inGround = false; return; }
        var ground = names.Where(n => IsHarmfulGround(n.Id)).ToList();
        if (ground.Count == 0)
        {
            if (_inGround) PluginLog.Write($"Harmful ground left after {(now - _groundInMs) / 1000.0:0.0} s");
            _inGround = false;
            _nav.FreeOfGround();
            var life = GetComp<Life>(GameController.Player);
            if (life == null) return;
            int pool = Try(() => life.CurHP + life.CurES, -1), most = Try(() => life.MaxHP + life.MaxES, 0);
            // Poison, bleeding and fire on you go with you: moving does not help.
            bool onYou = _states.Any(s => s is "Poisoned" or "Bleeding" or "Ignited" or "Corrupted blood");
            if (pool <= 0 || !_nav.SpotHurts(now, pool, most) || onYou || now - _spotSaidMs < SpotAgainMs) return;
            _spotSaidMs = now;
            PluginLog.Write("Hurt on the spot. Ground about: " + _nav.GroundNote());
            _audio?.Play("harmful-ground", Synth.HarmfulGround, vol);
            SayNews(News.StatusBegins, T("Taking damage, move", "Recibes daño, muévete"), true);
            return;
        }

        bool entered = !_inGround;
        string way = _nav.GroundWay(entered, out bool clear);
        if (clear) return;      // out of it: only the debuff is left
        if (now >= _nextGroundCueMs)
        {
            _nextGroundCueMs = now + 700;
            _audio?.Play("harmful-ground", Synth.HarmfulGround, vol);
        }

        string name = ground.Select(g => CleanText(Try(() => g.Buff.DisplayName, "") ?? "")).FirstOrDefault(n => n.Length > 0) ?? T("Harmful ground", "Suelo dañino");
        if (entered)
        {
            _inGround = true;
            _groundInMs = now;
            PluginLog.Write($"Harmful ground: {string.Join(", ", ground.Select(g => g.Id))}. Patches: {_nav.GroundNote()}");
        }
        string line = GroundLine(now, entered, name, way);
        if (line != null) SayNews(News.StatusBegins, line, true);
    }

    /// <summary>What to say now: the name and the way out on stepping in, the way alone while you stay or when the name was just said.</summary>
    private string GroundLine(long now, bool entered, string name, string way)
    {
        bool named = name == _groundName && now - _groundSaidMs < GroundNameAgainMs;
        if (entered && !named || name != _groundName)
        {
            _groundName = name;
            _groundSaidMs = _groundWayMs = now;
            return way.Length > 0 ? name + ", " + way : name;
        }
        if (now - _groundWayMs < GroundWayAgainMs) return null;
        _groundWayMs = now;
        return way.Length > 0 ? char.ToUpper(way[0]) + way.Substring(1) : null;
    }
}
