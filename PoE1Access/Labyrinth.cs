using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using static PoE1Access.Loc;

namespace PoE1Access;

// Trials of Ascendancy and the Lord's Labyrinth: traps, the trial's plaque, levers, keys,
// Darkshrines and the like, for the scanner and the object sounds.
//
// What the traps do and how the chambers are named is from the Path of Exile Wiki ("The Lord's
// Labyrinth", last edited 19 Nov 2026).
//
// NOT YET SEEN IN THE GAME (written 25 Nov 2026, before reaching a trial). The game's own names
// for these objects were not known, so they are matched by words in their paths ("Labyrinth"
// with "Spike", "Saw", "Blade", "Dart", "Flame", "Plaque", "Lever"...). Every object in a trial or
// the Labyrinth is written to the log once ("Labyrinth object: <path> ..."), so the first test
// there shows the real names, and this can be made exact.
//
// Traps get a scanner kind of their own (Traps) and a quick metallic ticking from the nearest
// ones, faster as you get closer; "Name things you walk up to" names each as you come near.
internal sealed partial class Navigator
{
    public enum LabKind { None, Trap, Plaque, Lever, Key, Darkshrine, Font, Door, Other }

    private static readonly string[] TrapWords = { "trap", "spike", "saw", "blade", "spinner", "spinning", "roomba", "dart", "arrow", "flame", "fire", "furnace", "sentinel", "sentry", "pendulum", "cleaver", "pressureplate", "pressure_plate" };
    private static readonly Dictionary<string, LabKind> LabKindCache = new Dictionary<string, LabKind>();

    /// <summary>What a Labyrinth or trial object is, from its path (cached per path).</summary>
    public static LabKind LabObject(Entity e)
    {
        string path = Try(() => e.Path, "") ?? "";
        if (path.Length == 0) return LabKind.None;
        lock (LabKindCache)
        {
            if (LabKindCache.TryGetValue(path, out LabKind k)) return k;
            k = LabKindOf(path);
            if (LabKindCache.Count < 4000) LabKindCache[path] = k;
            return k;
        }
    }

    private static LabKind LabKindOf(string path)
    {
        string p = path.ToLowerInvariant();
        bool lab = p.Contains("labyrinth") || p.Contains("/trial") || p.Contains("izaro");
        if (!lab) return LabKind.None;
        if (p.Contains("/monsters/") && !p.Contains("trap")) return LabKind.None;   // Izaro and the lab's monsters stay enemies
        // The trial's plaque; in the Lower Prison it is a "Bronze Monograph", LabyrinthTrialGlyphPrison
        // (seen 29 Nov 2026), so a trial's glyph is a plaque too.
        if (p.Contains("plaque") || p.Contains("trialglyph")) return LabKind.Plaque;
        if (p.Contains("darkshrine")) return LabKind.Darkshrine;
        if (p.Contains("lever") || p.Contains("switch")) return LabKind.Lever;
        if (p.Contains("key")) return LabKind.Key;
        // The Divine Font; the Altar of Ascendancy, "LabyrinthAscendancyDevice" in the game's files.
        if (p.Contains("font") || p.Contains("altar") || p.Contains("ascendancydevice")) return LabKind.Font;
        if (p.Contains("door") || p.Contains("gate")) return LabKind.Door;
        if (TrapWords.Any(w => p.Contains(w))) return LabKind.Trap;
        return LabKind.Other;
    }

    // The Labyrinth's traps this game version has (its object list, read from the game's memory on
    // 18 Dec 2026): Metadata/Terrain/Labyrinth/Traps/ LabyrinthArrowTrap (also _Single and
    // _Triggered), LabyrinthBeamTrap, LabyrinthCascadeSpikeTrap, LabyrinthLavaAura (also _1x3 and
    // _3x3), LabyrinthSpikeTrap (also _Pressure).

    /// <summary>A trap's kind in words, from its path: "Spike trap", "Sawblade", "Blade sentry"...</summary>
    public static string TrapName(string path)
    {
        string p = (path ?? "").ToLowerInvariant();
        if (p.Contains("pressureplate") || p.Contains("pressure_plate")) return T("Pressure plate, sets off a trap", "Placa de presión, activa una trampa");
        if (p.Contains("spiketrap_pressure")) return T("Pressure spike trap", "Trampa de pinchos de presión");
        if (p.Contains("lavaaura") || p.Contains("lava")) return T("Lava trap", "Trampa de lava");
        if (p.Contains("beamtrap")) return T("Beam trap", "Trampa de rayo");
        if (p.Contains("cleaver")) return T("Cleaver trap", "Trampa de cuchilla");
        if (p.Contains("spike")) return T("Spike trap", "Trampa de pinchos");
        if (p.Contains("sawblade") || p.Contains("saw")) return T("Sawblade", "Sierra");
        // Sentinel traps (the map trials and the Eternal Labyrinth) are switched off for a while by damaging them.
        if (p.Contains("sentinel")) return T("Sentinel trap, damage it to switch it off", "Trampa centinela, dáñala para apagarla");
        if (p.Contains("sentry")) return T("Blade sentry", "Centinela de cuchillas");
        if (p.Contains("spinner") || p.Contains("spinning") || p.Contains("roomba")) return T("Spinning blades", "Cuchillas giratorias");
        if (p.Contains("pendulum")) return T("Swinging blade", "Cuchilla oscilante");
        if (p.Contains("blade")) return T("Blade trap", "Trampa de cuchillas");
        if (p.Contains("dart") || p.Contains("arrow")) return T("Dart trap", "Trampa de dardos");
        if (p.Contains("furnace")) return T("Furnace trap", "Trampa de horno");
        if (p.Contains("flame") || p.Contains("fire")) return T("Fire trap", "Trampa de fuego");
        return T("Trap", "Trampa");
    }

    /// <summary>A secret door (HiddenDoor_...) still shut looks like the wall around it: not listed or
    /// named until it opens, unless the game marks it on the minimap. Its switches can be seen.</summary>
    internal static bool SecretDoorShut(Entity e)
    {
        string path = Try(() => e.Path, "") ?? "";
        if (path.IndexOf("/HiddenDoor_", StringComparison.OrdinalIgnoreCase) < 0 || LabObject(e) != LabKind.Door || IsOpenDoor(e)) return false;
        return !Try(() => { var mi = e.GetComponent<MinimapIcon>(); return mi != null && mi.Address != 0 && mi.IsVisible && !mi.IsHide; }, false);
    }

    /// <summary>Whether an area is a trial's or the Labyrinth's, from its id, name and the game's table.</summary>
    internal static bool IsTrialPlace(string id, string name, List<Trials.Trial> table) =>
        Trials.Of(table ?? new List<Trials.Trial>(), id) != null || (id ?? "").IndexOf("Labyrinth", StringComparison.OrdinalIgnoreCase) >= 0 || IsLabChamber(name);

    private static bool IsOpenDoor(Entity e)
    {
        var block = Try(() => e.GetComponent<TriggerableBlockage>(), null);
        return block != null && block.Address != 0 && !Try(() => block.IsClosed, true);
    }

    private static string LabName(Entity e, LabKind kind)
    {
        string r = Try(() => e.RenderName, "") ?? "";
        string path = Try(() => e.Path, "") ?? "";
        switch (kind)
        {
            // A Sentinel trap by its own name when it has one ("Unending Frost").
            case LabKind.Trap:
                return path.IndexOf("sentinel", StringComparison.OrdinalIgnoreCase) >= 0 && r.Length > 0
                    ? T($"{r}, sentinel trap, damage it to switch it off", $"{r}, trampa centinela, dáñala para apagarla")
                    : TrapName(path);
            case LabKind.Plaque: return r.Length > 0 ? T($"{r}, the trial's plaque", $"{r}, la placa de la prueba") : T("Trial plaque", "Placa de la prueba");
            case LabKind.Lever: return r.Length > 0 ? r : T("Lever", "Palanca");
            case LabKind.Key: return r.Length > 0 ? r : T("Key", "Llave");
            case LabKind.Darkshrine: return r.Length > 0 ? r : T("Darkshrine", "Santuario oscuro");
            case LabKind.Font: return r.Length > 0 ? r : T("Font", "Fuente");
            // The game goes on calling it "Locked Door" after its lever has opened it.
            case LabKind.Door when r.IndexOf("Locked", StringComparison.OrdinalIgnoreCase) >= 0 && IsOpenDoor(e): return T("Unlocked Door", "Puerta desbloqueada");
            case LabKind.Door: return r.Length > 0 ? r : T("Door", "Puerta");
            default: return r;
        }
    }

    // ---- The Labyrinth's chambers ----
    //
    // A chamber's name says its look (Estate, Domain, Basilica, Sepulchre, Sanitorium, Mansion)
    // and how many ways it has: Annex 1 (a dead end), Passage 2, Halls 3, Atrium 4. Estate and
    // Domain chambers have names of their own (Estate Enclosure, Path, Walkways, Crossing), whose
    // counts are not known. The fights with Izaro are in the Aspirant's Trials.

    private static readonly string[] ChamberLooks = { "Estate", "Domain", "Basilica", "Sepulchre", "Sanitorium", "Mansion" };

    public static bool IsLabChamber(string name)
    {
        string n = (name ?? "").Trim();
        if (n.StartsWith("Aspirant's Trial", StringComparison.OrdinalIgnoreCase)) return true;
        return ChamberLooks.Any(l => n.StartsWith(l + " ", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What a chamber's name means ("a dead end", "three ways"), or "".</summary>
    public static string ChamberMeaning(string name)
    {
        string n = (name ?? "").Trim();
        if (!IsLabChamber(n)) return "";
        if (n.StartsWith("Aspirant's Trial", StringComparison.OrdinalIgnoreCase)) return T("a fight with Izaro", "un combate contra Izaro");
        if (n.EndsWith(" Annex", StringComparison.OrdinalIgnoreCase)) return T("a dead end", "un callejón sin salida");
        if (n.EndsWith(" Passage", StringComparison.OrdinalIgnoreCase)) return T("two ways", "dos caminos");
        if (n.EndsWith(" Halls", StringComparison.OrdinalIgnoreCase)) return T("three ways", "tres caminos");
        if (n.EndsWith(" Atrium", StringComparison.OrdinalIgnoreCase)) return T("four ways", "cuatro caminos");
        return "";
    }

    // ---- Recording what a trial holds, for the first test there ----

    private readonly HashSet<string> _labLogged = new HashSet<string>();
    private long _labLogArea, _nextLabLogMs;

    /// <summary>Whether an object of a kind is within `cells` of you.</summary>
    public bool NearKind(ExileCore.Shared.Enums.EntityType type, float cells)
    {
        var p = PlayerGrid();
        foreach (Entity e in Entities())
            if (Try(() => e.Type, ExileCore.Shared.Enums.EntityType.Error) == type && Try(() => (e.GridPosNum - p).Length(), 1e9f) <= cells) return true;
        return false;
    }

    /// <summary>True once a trap or a trial's plaque has been seen in this area.</summary>
    public bool TrialHere { get; private set; }

    private int _trialPlaceTries;
    private readonly HashSet<long> _secretShut = new HashSet<long>();
    private readonly Dictionary<long, string> _stateLogged = new Dictionary<long, string>();

    private void TickLabyrinth(long now)
    {
        if (now < _nextLabLogMs) return;
        _nextLabLogMs = now + 1000;
        long area = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
        if (area != _labLogArea) { _labLogArea = area; _labLogged.Clear(); _stateLogged.Clear(); TrialHere = false; TrialArea = false; _trialPlaceTries = 0; _secretShut.Clear(); }
        // The table may not be read yet just after arriving: asked again for a few seconds.
        if (_trialPlaceTries < 8)
        {
            if (_trialPlaceTries++ == 0) TrialPlace = false;
            if (!TrialPlace)
                TrialPlace = Try(() => IsTrialPlace(_gc.IngameState.Data.CurrentArea?.Id, _gc.IngameState.Data.CurrentArea?.Name,
                    Trials.All(_gc.Files, _gc.IngameState.ServerData)), false);
        }
        foreach (Entity e in Entities())
        {
            // Doors and levers: each change of their state is logged, to check what is read.
            string st = LabObject(e) == LabKind.Trap ? "" : ObjectState(e);   // traps: TrapStrikes.cs (they filled half the log)
            if (st.Length > 0)
            {
                long sid = Try(() => (long)e.Id, 0L);
                string flags = "";
                try { var tr = e.GetComponent<Transitionable>(); if (tr != null && tr.Address != 0) flags = " flags=" + tr.Flag1 + "/" + tr.Flag2; } catch { }
                string now2 = st + flags + " targetable=" + Try(() => e.IsTargetable, false);
                if (!_stateLogged.TryGetValue(sid, out string was) || was != now2)
                {
                    _stateLogged[sid] = now2;
                    // A secret door that opens while you are near: a switch did it, and nothing said so.
                    if ((Try(() => e.Path, "") ?? "").IndexOf("/HiddenDoor_", StringComparison.OrdinalIgnoreCase) >= 0 && LabObject(e) == LabKind.Door)
                    {
                        bool open = IsOpenDoor(e);
                        if (!open) _secretShut.Add(sid);
                        else if (_secretShut.Remove(sid))
                        {
                            var me = PlayerGrid();
                            var at = Try(() => e.GridPosNum, me);
                            if ((at - me).Length() < 100f)
                                Tell(PoE1Access.News.Arrivals, T($"A hidden door opened, {DirName(ScreenDir(me, at))}", $"Se ha abierto una puerta oculta, {DirName(ScreenDir(me, at))}"), false, false);
                        }
                    }
                    PluginLog.Write("Object state: " + Try(() => e.RenderName, "") + " (" + Try(() => e.Path, "") + ")" + now2);
                }
            }
            LabKind kind = LabObject(e);
            if (kind == LabKind.None) continue;
            if (kind == LabKind.Plaque) TrialPlace = true;
            if (kind == LabKind.Trap || kind == LabKind.Plaque || kind == LabKind.Door && TrialPlace) TrialArea = true;   // its traps are watched
            if (TrialArea && TrialPlace) TrialHere = true;
            string path = Try(() => e.Path, "") ?? "";
            if (_labLogged.Count > 300 || !_labLogged.Add(path)) continue;
            string states = "";
            try
            {
                var sm = e.GetComponent<StateMachine>();
                if (sm != null && sm.Address != 0) states = string.Join(",", sm.States.Select(s => s.Name + "=" + s.Value));
            }
            catch { }
            PluginLog.Write("Labyrinth object: " + path + " kind=" + kind + " type=" + Try(() => e.Type.ToString(), "?") +
                            " name=" + Try(() => e.RenderName, "") + " targetable=" + Try(() => e.IsTargetable, false) +
                            (states.Length > 0 ? " states=" + states : ""));
        }
    }
}
