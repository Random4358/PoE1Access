using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;
using static PoE1Access.Loc;

namespace PoE1Access;

/// <summary>
/// Navigation for blind players, modelled on the Poe2Access design (radar, scanner, guide),
/// rebuilt for PoE1 on ExileApi. Read-only: it reads positions, the walkable grid and the
/// camera, and only plays sounds and speaks.
///
///  * Radar: four rays along the screen directions over the walkable grid. A cue plays only
///    when what lies ahead changes: tock = wall, breath = open way, tin = exit in that quarter.
///  * Scanner: categories of things around you, nearest (by walkable route) first.
///  * Guide: a chime panned toward where the route goes next, faster as it gets shorter.
/// </summary>
internal sealed partial class Navigator
{
    // World units per grid cell (PoE: 250 / 23).
    private const float GridToWorld = 250f / 23f;
    private const float WallCells = 200f / GridToWorld;     // ~18 cells: a wall closes the way
    private const float OpenCells = 250f / GridToWorld;     // ~23 cells: the way is open
    private const float ExitCells = 750f / GridToWorld;     // ~69 cells: exit reach
    private const float CellsPerStep = 3f;                   // a spoken "step"

    private readonly GameController _gc;
    private readonly AudioEngine _audio;
    private readonly Action<string> _say;        // interrupts
    private readonly Action<string> _sayQueued;  // waits for current speech
    private readonly Func<float> _radarVolume;
    private readonly Func<float> _guideVolume;

    public Navigator(GameController gc, AudioEngine audio, Action<string> say, Action<string> sayQueued,
                     Func<float> radarVolume, Func<float> guideVolume)
    {
        _gc = gc;
        _audio = audio;
        _say = say;
        _sayQueued = sayQueued;
        _radarVolume = radarVolume;
        _guideVolume = guideVolume;
    }

    /// <summary>News at its speech priority (SpeechPriority.cs): kind, text, urgent.</summary>
    public Action<News, string, bool> News;
    private void Tell(News kind, string text, bool urgent, bool interruptIfNoPriority)
    {
        if (News != null) News(kind, text, urgent);
        else if (interruptIfNoPriority) _say(text); else _sayQueued(text);
    }

    public bool AnnounceNearby = true;
    public bool RoutePrompts = true;

    // ===================================================================
    // Grid and geometry
    // ===================================================================

    private int[][] _grid;
    private int _gridW, _gridH;
    private long _gridLoadedMs = -100000;
    private uint _areaHash;
    private long _areaSinceMs;

    /// <summary>Whether what is noted now is of this area. ExileApi goes on giving the objects of the
    /// area left for a moment (the town's people were kept for The Lower Prison, 29 Dec 2026).</summary>
    private static bool AreaSettled(long now, long since, uint hash, uint apiHash) => hash != 0 && hash == apiHash && now - since >= 3000;
    private long _nextInstancePlacesMs;

    private void RefreshGrid(long now)
    {
        uint hash = 0;
        try { hash = _gc.IngameState.Data.CurrentAreaHash; } catch { }
        if (hash != _areaHash)
        {
            // What was seen in the instance left is kept, the one entered recalled (InstanceMemory.cs).
            Try(() => { SwitchInstance(hash); return true; }, false);
            _areaHash = hash;
            _areaSinceMs = now;
            _grid = null;
            ResetAreaState();
        }
        // Doors and barriers change the grid while you are in the area (LiveMap.cs).
        if (_grid != null && now - _gridLoadedMs < MapCheckMs) return;
        if (_grid != null) { _gridLoadedMs = now; Try(() => { UpdateMap(); return true; }, false); return; }
        LoadMap();
        _gridLoadedMs = now;
    }

    private void LoadMap()
    {
        try
        {
            int[][] g = _gc.IngameState.Data.RawFramePathfindingData;   // the grid is the mod's own: the other is shared and never read again
            if (g != null && g.Length > 0 && g[0] != null)
            {
                _grid = g;
                if (_gridH != g.Length || _gridW != g[0].Length) _seen = null;   // counted over the other size
                _gridH = g.Length;
                _gridW = g[0].Length;
                _pathCells = null;
                _walkBytes = _sightBytes = null;
                ForgetRegions();
            }
            // What attacks can pass: walls are closed, water and low ground are open.
            int[][] t = _gc.IngameState.Data.RawFrameTerrainTargetingData;
            _sightGrid = t != null && t.Length == _gridH && t[0] != null ? t : null;
        }
        catch { }
    }

    private bool Walkable(int x, int y)
    {
        if (_grid == null || x < 0 || y < 0 || y >= _gridH) return false;
        int[] row = _grid[y];
        return row != null && x < row.Length && row[x] > 0;
    }

    // The pathfinding grid holds 0 for no ground and 1 to 5 for how far a square is from a wall
    // or water (5 = open ground). 1 is the very edge, where a character's body does not fit
    // (seen 19 Nov 2026 on the Twilight Strand's shore, where a route along the 1s could not be
    // walked), so routes and places to go use only squares of 2 or more.
    private const int MinPassable = 2;

    private int Clearance(int x, int y)
    {
        if (_grid == null || x < 0 || y < 0 || y >= _gridH) return 0;
        int[] row = _grid[y];
        return row != null && x < row.Length ? row[x] : 0;
    }

    private bool Passable(int x, int y) => Clearance(x, y) >= MinPassable;

    // Extra cost of stepping on a square near an edge, so routes keep to open ground.
    private static int EdgeCost(int clearance) => clearance >= 5 ? 0 : clearance == 4 ? 3 : clearance == 3 ? 10 : 30;

    private Entity Player => _gc.Player;

    private Vector2 PlayerGrid()
    {
        try { return Player.GridPosNum; } catch { return new Vector2(-1, -1); }
    }

    // Screen position of a grid point (at the player's height).
    private Vector2 GridToScreen(Vector2 grid, float z)
    {
        var world = new Vector3(grid.X * GridToWorld, grid.Y * GridToWorld, z);
        return _gc.IngameState.Camera.WorldToScreen(world);
    }

    // Unit grid vectors that move up / right on screen, from the camera at the player.
    private Vector2 _gridUp = new Vector2(-0.7f, -0.7f), _gridRight = new Vector2(0.7f, -0.7f);

    private void UpdateScreenAxes(Vector2 p)
    {
        try
        {
            float z = Player.PosNum.Z;
            Vector2 s0 = GridToScreen(p, z);
            Vector2 sx = GridToScreen(p + new Vector2(10, 0), z) - s0;   // screen delta per +10 grid x
            Vector2 sy = GridToScreen(p + new Vector2(0, 10), z) - s0;   // screen delta per +10 grid y
            // Solve [sx sy] * g = target for screen up (0,-1) and right (1,0).
            float det = sx.X * sy.Y - sy.X * sx.Y;
            if (Math.Abs(det) < 1e-3f) return;
            Vector2 Solve(Vector2 t) => new Vector2((t.X * sy.Y - sy.X * t.Y) / det, (sx.X * t.Y - t.X * sx.Y) / det);
            Vector2 up = Solve(new Vector2(0, -1)), right = Solve(new Vector2(1, 0));
            if (up.Length() > 1e-6f) _gridUp = Vector2.Normalize(up);
            if (right.Length() > 1e-6f) _gridRight = Vector2.Normalize(right);
        }
        catch { }
    }

    // Screen-space direction (x right, y up, unit) from the player to a grid point.
    private Vector2 ScreenDir(Vector2 from, Vector2 to)
    {
        Vector2 d = to - from;
        // Express d in the screen basis: d = a*up + b*right  ->  solve 2x2.
        float det = _gridRight.X * _gridUp.Y - _gridUp.X * _gridRight.Y;
        if (Math.Abs(det) < 1e-6f || d.Length() < 1e-6f) return Vector2.Zero;
        float b = (d.X * _gridUp.Y - _gridUp.X * d.Y) / det;
        float a = (_gridRight.X * d.Y - d.X * _gridRight.Y) / det;
        var v = new Vector2(b, a);
        return v.Length() > 1e-6f ? Vector2.Normalize(v) : Vector2.Zero;
    }

    private static string DirNameAt(int sector) => sector switch
    {
        0 => T("right", "derecha"),
        1 => T("up right", "arriba a la derecha"),
        2 => T("up", "arriba"),
        3 => T("up left", "arriba a la izquierda"),
        4 => T("left", "izquierda"),
        5 => T("down left", "abajo a la izquierda"),
        6 => T("down", "abajo"),
        _ => T("down right", "abajo a la derecha"),
    };

    public static string DirName(Vector2 screenDir)
    {
        if (screenDir == Vector2.Zero) return T("here", "aquí");
        double ang = Math.Atan2(screenDir.Y, screenDir.X);
        int sector = (int)Math.Round(ang / (Math.PI / 4));
        sector = ((sector % 8) + 8) % 8;
        return DirNameAt(sector);
    }

    // ===================================================================
    // Seen ground (for the unexplored mark and the explored percentage)
    // ===================================================================

    // Poe2Access: a look reveals a disc of 60 cells around the player.
    private const int RevealCells = 60;
    private bool[] _seen;
    private int _seenW, _seenH;
    private Vector2 _lastRevealPos = new Vector2(-1000, -1000);
    public bool UnexploredMark = true;

    private void EnsureSeenMap()
    {
        if (_seen != null && _seenW == _gridW && _seenH == _gridH) return;
        _seen = new bool[_gridW * _gridH];
        _seenW = _gridW;
        _seenH = _gridH;
        _lastRevealPos = new Vector2(-1000, -1000);
    }

    private void Reveal(Vector2 p)
    {
        EnsureSeenMap();
        if ((p - _lastRevealPos).Length() < 3f) return;
        _lastRevealPos = p;

        int cx = (int)p.X, cy = (int)p.Y, r2 = RevealCells * RevealCells;
        for (int dy = -RevealCells; dy <= RevealCells; dy++)
        {
            int y = cy + dy;
            if (y < 0 || y >= _gridH) continue;
            int span = (int)Math.Sqrt(r2 - dy * dy);
            int x0 = Math.Max(0, cx - span), x1 = Math.Min(_gridW - 1, cx + span);
            int row = y * _gridW;
            for (int x = x0; x <= x1; x++) _seen[row + x] = true;
        }
    }

    private bool Seen(int x, int y) => _seen != null && InGrid(x, y) && _seen[y * _gridW + x];

    /// <summary>Percent of the walkable ground seen so far in this area.</summary>
    public int ExploredPercent()
    {
        if (_grid == null || _seen == null) return 0;
        long walk = 0, seen = 0;
        for (int y = 0; y < _gridH; y++)
        {
            int[] row = _grid[y];
            if (row == null) continue;
            int w = Math.Min(row.Length, _gridW);
            for (int x = 0; x < w; x++)
            {
                if (row[x] <= 0) continue;
                walk++;
                if (_seen[y * _gridW + x]) seen++;
            }
        }
        return walk > 0 ? (int)Math.Round(100.0 * seen / walk) : 0;
    }

    /// <summary>
    /// Unexplored mark for a ray (Poe2Access rules, simplified): follow the ray's own line up to
    /// its first wall (more than 7 blocked cells in a row; smaller obstacles are stepped over)
    /// and at most 120 cells. If it reaches unseen walkable ground: 2 = unexplored ground that
    /// goes on, 1 = a small unexplored pocket (a dead end). 0 = nothing unseen that way.
    /// </summary>
    private int UnexploredPips(Vector2 p, Vector2 d)
    {
        if (_seen == null) return 0;
        const int maxLen = RevealCells * 2;
        int blockedRun = 0;
        Vector2 firstUnseen = new Vector2(-1, -1);
        for (int t = 2; t <= maxLen; t++)
        {
            Vector2 c = p + d * t;
            int x = (int)c.X, y = (int)c.Y;
            if (!Walkable(x, y))
            {
                if (++blockedRun > 7) break;
                continue;
            }
            blockedRun = 0;
            if (!Seen(x, y)) { firstUnseen = c; break; }
        }
        if (firstUnseen.X < 0) return 0;

        // How much unseen ground lies beyond, reachable without crossing seen ground?
        // A search that runs out early means a small pocket, a dead end.
        const int deadEndCells = 1500, cap = 6000;
        var queue = new Queue<int>();
        var visited = new HashSet<int>();
        int sx = (int)firstUnseen.X, sy = (int)firstUnseen.Y;
        queue.Enqueue(sy * _gridW + sx);
        visited.Add(sy * _gridW + sx);
        int unseen = 0;
        while (queue.Count > 0 && visited.Count < cap)
        {
            int cur = queue.Dequeue();
            int cx = cur % _gridW, cy = cur / _gridW;
            unseen++;
            foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1) })
            {
                if (!Walkable(nx, ny) || Seen(nx, ny)) continue;
                int ni = ny * _gridW + nx;
                if (visited.Add(ni)) queue.Enqueue(ni);
            }
        }
        bool exhausted = queue.Count == 0;
        return exhausted && unseen < deadEndCells ? 1 : 2;
    }

    // ===================================================================
    // Radar
    // ===================================================================

    private enum Reading { None, Open, Wall, Exit }

    private sealed class Ray
    {
        public string Name;
        public Reading Heard = Reading.None;     // last reading played (or silently set)
        public Reading Pending = Reading.None;
        public int PendingCount;
        public float Pan, WallPitch;
        public int BreathContour;
    }

    private readonly Ray[] _rays =
    {
        new Ray { Name = "up", Pan = 0f, WallPitch = 1f, BreathContour = 1 },
        new Ray { Name = "right", Pan = 0.9f, WallPitch = 1f, BreathContour = 0 },
        new Ray { Name = "down", Pan = 0f, WallPitch = 0.86f, BreathContour = -1 },
        new Ray { Name = "left", Pan = -0.9f, WallPitch = 1f, BreathContour = 0 },
    };

    private readonly Queue<Action> _cueQueue = new Queue<Action>();
    private long _nextCueMs;
    private long _nextRadarMs;
    private bool _radarPrimed;

    private void ResetAreaState()
    {
        foreach (var r in _rays) { r.Heard = Reading.None; r.Pending = Reading.None; r.PendingCount = 0; }
        _radarPrimed = false;
        _cueQueue.Clear();
        _guideTarget = null;
        _guideName = "";
        _scanIndex = -1;
        _nearby.Clear();
        _seen = null;
        ResetTraps();
        ResetSpikes();
    }

    // Walking speed in cells per second, smoothed (for turn prompts "half a second before").
    private Vector2 _speedLastPos;
    private long _speedLastMs;
    private float _speed = 25f;

    private void TrackSpeed(long now, Vector2 p)
    {
        long dt = now - _speedLastMs;
        if (dt < 100) return;
        float moved = (p - _speedLastPos).Length();
        if (dt < 1000 && moved > 0.5f)
        {
            float v = moved * 1000f / dt;
            _speed = _speed * 0.8f + Math.Min(120f, v) * 0.2f;
            _velocity = _velocity * 0.4f + (p - _speedLastPos) * (1000f / dt) * 0.6f;
        }
        else _velocity = Vector2.Zero;   // standing, or moved by the game
        _speedLastPos = p;
        _speedLastMs = now;
    }

    /// <summary>Called every frame while in game. uiBusy: a panel or menu has focus.</summary>
    public void Tick(long now, bool uiBusy, bool radarOn, Func<Entity, string> itemName)
    {
        RefreshGrid(now);
        if (_grid == null) return;
        Vector2 p = PlayerGrid();
        if (p.X < 0) return;
        TrackSpeed(now, p);
        if (KeepTimes) Try(() => { TickTime(now, p, uiBusy); return true; }, false);   // TimeRecord.cs
        Reveal(p);
        RestoreSeenGround();
        TrackDeath(p);
        bool settled = AreaSettled(now, _areaSinceMs, _areaHash, Try(() => (uint)_gc.Area.CurrentArea.Hash, 0u));
        if (settled) RememberExits(now);
        if (settled && now >= _nextInstancePlacesMs) { _nextInstancePlacesMs = now + 500; Try(() => { RememberInstancePlaces(now); return true; }, false); }
        if (!uiBusy) TickAreaDescription(now, p);
        Try(() => { TickAreaCensus(now, p); return true; }, false);   // research, also with a window open (AreaCensus.cs)

        if (uiBusy)
        {
            _lastNavTickMs = now;
            StopLootLoops();
            // Silent in menus and dialogue (the guide keeps its target); start again quietly
            // afterwards, without announcing a turn that went stale meanwhile.
            _radarPrimed = false;
            _cueQueue.Clear();
            ResetPrompts();
            InDanger = false;
            return;
        }

        // Just after a loading screen the game's list still holds the area you left ("Spike trap,
        // left. WorldItem, down right" on arriving in town, 20 Dec 2026): wait a moment.
        if (now - _lastNavTickMs > 1000) { _settleUntilMs = now + 1000; InDanger = false; }
        _lastNavTickMs = now;
        if (now < _settleUntilMs) return;

        if (radarOn && now >= _nextRadarMs)
        {
            _nextRadarMs = now + 100;
            UpdateScreenAxes(p);
            PollRadar(p);
        }

        if (_cueQueue.Count > 0 && now >= _nextCueMs)
        {
            _cueQueue.Dequeue()();
            _nextCueMs = now + 90;
        }

        TickGuide(now, p);
        TickBump(now, p);
        if (AnnounceNearby) TickNearby(now, p, itemName);
        TickLabyrinth(now);
        TickSpikes(now, p);        // when to run through spikes, where to step out (Spikes.cs)
        TickTrapStrikes(now, p);   // a trial's trap about to strike (TrapStrikes.cs)
        TickAreaLog(now);
        PollLootLabels(now);
        TickViscera(now, p, itemName);   // Viscera.cs, before the things near you are named
        if (LootKind != null) TickLoot(now, p);
        TickEnemies(now, p);
        TickNpcs(now, p);
        TickObjects(now, p);
        if (now >= _nextIconLogMs) { _nextIconLogMs = now + 3000; LogMinimapIcons(); }
    }

    private long _nextIconLogMs, _lastNavTickMs, _settleUntilMs;

    // ===================================================================
    // Enemies (Poe2Access): a growl for each enemy on screen, faster as it gets closer, with a
    // buzz for magic and rare and a ring for unique; packs named as they come into view with the
    // direction of their middle; two blips when the game's target lands on a living enemy.
    // ===================================================================

    public bool EnemySounds = true, AnnounceEnemies = true, EnemyDirections = true, CrosshairBeep = true, AnnounceTarget = true;
    public Func<float> EnemyVolume;

    private const float EnemyCells = 75f;          // about a screen
    private const int EnemyVoices = 4;
    private readonly Dictionary<long, long> _enemyNextMs = new Dictionary<long, long>();
    private readonly HashSet<long> _enemySeen = new HashSet<long>();
    private long _enemyArea = -1, _nextEnemyTickMs, _nextIntoViewMs, _targetId = -1;
    private string _lastTargetName = "";
    private readonly Dictionary<string, long> _intoViewSaidMs = new Dictionary<string, long>();   // name -> when it came into view
    private long _lastTargetNameMs;

    private void TickEnemies(long now, Vector2 p)
    {
        if (now < _nextEnemyTickMs) return;
        _nextEnemyTickMs = now + 60;

        long area = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
        if (area != _enemyArea) { _enemyArea = area; _enemySeen.Clear(); _enemyNextMs.Clear(); _dormant.Clear(); _intoViewSaidMs.Clear(); _targetId = -1; }

        var near = new List<(Entity E, long Id, Vector2 G, float Dist, MonsterRarity Rarity)>();
        Entity targeted = null;
        foreach (Entity e in Entities())
        {
            if (Category(e) != Cat.Enemies) continue;
            long id;
            Vector2 g;
            try { id = e.Id; g = e.GridPosNum; } catch { continue; }
            float dist = (g - p).Length();
            if (dist > EnemyCells) continue;
            // Not in play yet (Dormant.cs): no sound and no word; as a target only if a hit counts.
            var (dormant, unhurt) = DormantNow(e, id, now);
            if (!dormant) near.Add((e, id, g, dist, Try(() => e.Rarity, MonsterRarity.White)));
            if (targeted == null && !(dormant && unhurt) && Try(() => e.GetComponent<Targetable>()?.isTargeted ?? false, false) && InSight(p, g)) targeted = e;
        }

        TickDanger(near.Where(x => InSight(p, x.G)).Select(x => (x.G, x.Dist, x.Rarity)).ToList(), now);   // Fight.cs

        // Target: blips and the name when it lands on a new living enemy. With the target tone, the
        // blips only when it lands on something that matters (see TickTargetTone).
        long tid = targeted != null ? Try(() => (long)targeted.Id, -1L) : -1;
        bool matters = TickTargetTone(targeted, tid, p, now);
        if (BossHeld(tid, targeted != null && Try(() => targeted.Rarity, MonsterRarity.White) == MonsterRarity.Unique, now) && CrosshairBeep && BossTargetBlip && !TargetTone)
            _audio.Play("crosshair held", Synth.HeldBlip, EnemyVolume?.Invoke() ?? 0.7f);
        if (tid != _targetId)
        {
            _targetId = tid;
            if (targeted != null)
            {
                if (CrosshairBeep && (!TargetTone || matters)) _audio.Play("crosshair", Synth.Blips, EnemyVolume?.Invoke() ?? 0.7f);
                if (AnnounceTarget)
                {
                    // The same name again within 2 seconds (the target moving between monsters of
                    // one kind) is left to the blips.
                    string named = Describe(targeted, null);
                    // An enemy just coming into view is named, with its side, by the lines
                    // below; saying it here too gave each new monster twice ("Sand Spitter",
                    // then "Sand Spitter, up left" 2 ms later, in the logs of 28 Nov 2026).
                    bool comingIntoView = AnnounceEnemies && (!_enemySeen.Contains(tid) ||
                        _intoViewSaidMs.TryGetValue(NameOf(targeted, null), out long sawMs) && now - sawMs < 2000);
                    if (!comingIntoView && (named != _lastTargetName || now - _lastTargetNameMs > 2000) && !NamedLately(targeted, now))
                    {
                        int life = (int)Math.Round(Try(() => targeted.GetComponent<Life>().HPPercentage, 1f) * 100);
                        Tell(PoE1Access.News.EnemyNames, named + (life < 100 ? T($", {life} percent", $", {life} por ciento") : ""), true, true);
                    }
                    _lastTargetName = named;
                    _lastTargetNameMs = now;
                }
            }
        }

        // Coming into view: each enemy once per area, a pack in one line.
        if (AnnounceEnemies && now >= _nextIntoViewMs)
        {
            var fresh = near.Where(x => !_enemySeen.Contains(x.Id)).ToList();
            if (fresh.Count > 0)
            {
                _nextIntoViewMs = now + 700;
                foreach (var x in fresh) _enemySeen.Add(x.Id);
                var parts = new List<string>();
                foreach (var grp in fresh.GroupBy(x => (Name: NameOf(x.E, null), x.Rarity)).OrderBy(gp => gp.Min(x => x.Dist)))
                {
                    string rar = grp.Key.Rarity switch
                    {
                        MonsterRarity.Magic => T(", magic", ", mágico"),
                        MonsterRarity.Rare => T(", rare", ", raro"),
                        // Unique monsters are the game's bosses (story and map bosses): said as such.
                        MonsterRarity.Unique => T(", boss", ", jefe"),
                        _ => "",
                    };
                    var mid = new Vector2(grp.Average(x => x.G.X), grp.Average(x => x.G.Y));
                    string dir = EnemyDirections ? ", " + ((mid - p).Length() < 2.5f ? T("here", "aquí") : DirName(ScreenDir(p, mid))) : "";
                    int n = grp.Count();
                    // What makes a magic, rare or boss enemy different, as under its life bar.
                    string mods = grp.Key.Rarity != MonsterRarity.White ? MonsterMods(grp.First().E) : "";
                    string rev = ReviverAlerts && IsReviver(grp.First().E) ? T(", reviver", ", resucitador") : "";
                    parts.Add(grp.Key.Name + (n > 1 ? ", " + n : "") + rar + rev + dir + (mods.Length > 0 ? ": " + mods : ""));
                    _intoViewSaidMs[grp.Key.Name] = now;
                    if (parts.Count >= 4) break;
                }
                bool strong = fresh.Any(x => x.Rarity == MonsterRarity.Rare || x.Rarity == MonsterRarity.Unique || ReviverAlerts && IsReviver(x.E));
                Tell(PoE1Access.News.EnemyNames, string.Join(". ", parts), strong, false);
            }
        }

        TickReach(near.Select(x => (x.E, x.G)).ToList(), p);
        TickDodge(near.Select(x => (x.E, x.Id, x.G, x.Dist, x.Rarity)).ToList(), p, now);
        TickEnemyStates(near.Select(x => (x.E, x.Id, x.G, x.Dist, x.Rarity)).ToList(), p, now);
        TickRevivers(near.Select(x => (x.E, x.Id, x.G, x.Dist, x.Rarity)).ToList(), p, now);


        if (!EnemySounds) return;

        // Poe2Access rules: at most four streams (the nearest unique, then the nearest magic or
        // rare, then the nearest others); one hidden behind a wall (on the game's targeting map)
        // is silent, uniques too, since it cannot be hit from here; a stream
        // pulses every 600 ms at the screen's edge down to 150 ms beside you; starts are at least
        // 100 ms apart and the most overdue goes first; loudness stays the same (nearness is the
        // tempo); pan follows the side of the screen at up to 0.9; only enemies below you are
        // lowered in pitch, to 0.8 at the bottom edge.
        // A reviver (Revivers.cs) is heard right after a boss, and behind walls too.
        int Rank(MonsterRarity r) => r == MonsterRarity.Unique ? 0 : r == MonsterRarity.Rare || r == MonsterRarity.Magic ? 2 : 3;
        bool Rev(Entity e) => ReviverAlerts && IsReviver(e);
        var streams = near
            .Where(x => InSight(p, x.G) || Rev(x.E))   // behind a wall: silent, uniques too
            .Where(x => !(TargetTone && _audio.LoopPlaying && x.Id == _toneId))   // the target has its tone
            .OrderBy(x => x.Rarity == MonsterRarity.Unique ? 0 : Rev(x.E) ? 1 : Rank(x.Rarity)).ThenBy(x => x.Dist)
            .Take(EnemyVoices).ToList();
        if (streams.Count == 0 || now - _lastEnemyCueMs < 100) return;

        var dueNow = streams
            .Select(x => (It: x, Due: _enemyNextMs.TryGetValue(x.Id, out long d) ? d : long.MinValue / 2))
            .Where(x => x.Due <= now)
            .OrderBy(x => x.Due)
            .FirstOrDefault();
        if (dueNow.It.E == null) return;

        var it = dueNow.It;
        float pan = 0f, pitch = 1f;
        if (it.Dist >= 2.5f)
        {
            Vector2 sd = ScreenDir(p, it.G);
            pan = (float)Math.Round(Math.Max(-0.9f, Math.Min(0.9f, sd.X * 0.9f)), 1);
            float below = sd.Y < 0 ? Math.Min(1f, -sd.Y * it.Dist / ScreenHalfHeightCells) : 0f;
            pitch = (float)Math.Round(1f - 0.2f * below, 2);
            pitch = (float)(Math.Round(pitch * 20) / 20);   // steps of 0.05, so the cues cache well
        }
        var rarity = it.Rarity;
        if (Rev(it.E)) _audio.Play("reviver:" + pan + ":" + pitch, () => Synth.ReviverCall(pan, pitch), EnemyVolume?.Invoke() ?? 0.7f);
        else _audio.Play("enemy:" + rarity + ":" + pan + ":" + pitch, () => Synth.Growl(rarity, pan, pitch), EnemyVolume?.Invoke() ?? 0.7f);
        float nearness = Math.Min(1f, it.Dist / EnemyCells);
        _enemyNextMs[it.Id] = now + 150 + (long)(450 * nearness);
        _lastEnemyCueMs = now;
    }

    // ===================================================================
    // NPCs and other players (Poe2Access): a light wooden tap for each of the two nearest NPCs on
    // screen and in sight, a quicker, higher double tap for the nearest other player; same pan,
    // pitch and tempo rules as the enemies (600 ms at the screen's edge, 150 ms beside you).
    // ===================================================================

    public bool NpcSounds = true, PlayerSounds = true;
    private readonly Dictionary<long, long> _npcNextMs = new Dictionary<long, long>();
    private long _lastNpcCueMs, _nextNpcTickMs;

    private void TickNpcs(long now, Vector2 p)
    {
        if (!NpcSounds && !PlayerSounds || now < _nextNpcTickMs) return;
        _nextNpcTickMs = now + 60;
        if (now - _lastNpcCueMs < 100) return;

        long me = Try(() => _gc.Player.Address, 0L);
        var npcs = new List<(long Id, Vector2 G, float Dist, bool Player, bool Quest)>();
        foreach (Entity e in Entities())
        {
            EntityType t = Try(() => e.Type, EntityType.Error);
            bool player = t == EntityType.Player;
            if (t != EntityType.Npc && !player) continue;
            if (!player && IsLore(e)) continue;   // lore has its own sound (WorldCues)
            if (player ? !PlayerSounds : !NpcSounds) continue;
            if (player && Try(() => e.Address, 0L) == me) continue;
            // An NPC who has gone (the Dying Exile once dead) stays in the game's list but can no
            // longer be targeted (seen 28 Nov 2026: still heard and listed).
            if (!player && !NpcPresent(e)) continue;
            long id; Vector2 g;
            try { id = e.Id; g = e.GridPosNum; } catch { continue; }
            float dist = (g - p).Length();
            if (dist > EnemyCells || !InSight(p, g)) continue;
            // The quest mark over an NPC's head: it has something for you.
            bool quest = !player && Try(() => e.GetComponent<NPC>()?.HasIconOverhead ?? false, false);
            npcs.Add((id, g, dist, player, quest));
        }
        // NPCs with a quest come first, so they are heard even when others stand nearer.
        var streams = npcs.Where(x => !x.Player).OrderByDescending(x => x.Quest).ThenBy(x => x.Dist).Take(2)
            .Concat(npcs.Where(x => x.Player).OrderBy(x => x.Dist).Take(1)).ToList();
        var due = streams
            .Select(x => (It: x, Due: _npcNextMs.TryGetValue(x.Id, out long d) ? d : long.MinValue / 2))
            .Where(x => x.Due <= now).OrderBy(x => x.Due).FirstOrDefault();
        if (due.It.Id == 0 && due.Due == 0) return;
        if (!streams.Any(s => s.Id == due.It.Id && s.G == due.It.G)) return;

        var it = due.It;
        float pan = 0f, pitch = 1f;
        if (it.Dist >= 2.5f)
        {
            Vector2 sd = ScreenDir(p, it.G);
            pan = (float)Math.Round(Math.Max(-0.9f, Math.Min(0.9f, sd.X * 0.9f)), 1);
            float below = sd.Y < 0 ? Math.Min(1f, -sd.Y * it.Dist / ScreenHalfHeightCells) : 0f;
            pitch = (float)(Math.Round((1f - 0.2f * below) * 20) / 20);
        }
        bool pl = it.Player;
        if (it.Quest) _audio.Play("npcquest:" + pan + ":" + pitch, () => Synth.QuestRing(pan, pitch), EnemyVolume?.Invoke() ?? 0.7f);
        else _audio.Play("npc:" + pl + ":" + pan + ":" + pitch, () => Synth.Tap(pan, pitch, pl), EnemyVolume?.Invoke() ?? 0.7f);
        float nearness = Math.Min(1f, it.Dist / EnemyCells);
        _npcNextMs[it.Id] = now + (pl ? 120 : 150) + (long)((pl ? 380 : 450) * nearness);
        _lastNpcCueMs = now;
    }

    // ===================================================================
    // Reach ping (Poe2Access): two quick rising notes from the side of the nearest enemy in
    // sight when the gap between its body and yours falls to ReachDistance (world units, 40);
    // it sounds again only after every enemy has stepped back past that distance plus 25.
    // A body's size is half the width of its bounding box (Render component).
    // ===================================================================

    public bool ReachPing = true;
    public int ReachDistance = 40;
    private bool _reachArmed = true;

    private void TickReach(List<(Entity E, Vector2 G)> enemies, Vector2 p)
    {
        if (!ReachPing) return;
        Entity me = Try(() => _gc.Player, null);
        if (me == null) return;
        Vector3 mePos = Try(() => me.PosNum, Vector3.Zero);
        float meR = Radius(me);

        float best = float.MaxValue;
        Vector2 bestG = Vector2.Zero;
        foreach (var (e, g) in enemies)
        {
            if (!InSight(p, g)) continue;
            Vector3 pos = Try(() => e.PosNum, Vector3.Zero);
            if (pos == Vector3.Zero) continue;
            float gap = new Vector2(pos.X - mePos.X, pos.Y - mePos.Y).Length() - meR - Radius(e);
            if (gap < best) { best = gap; bestG = g; }
        }

        if (_reachArmed && best <= ReachDistance)
        {
            _reachArmed = false;
            Vector2 sd = (bestG - p).Length() < 2.5f ? Vector2.Zero : ScreenDir(p, bestG);
            float pan = (float)Math.Round(Math.Max(-0.9f, Math.Min(0.9f, sd.X * 0.9f)), 1);
            _audio.Play("reach:" + pan, () => Synth.ReachPing(pan), EnemyVolume?.Invoke() ?? 0.7f);
        }
        else if (!_reachArmed && best > ReachDistance + 25)
            _reachArmed = true;
    }

    private static float Radius(Entity e)
    {
        var r = Try(() => e.GetComponent<Render>(), null);
        if (r == null) return 0f;
        Vector3 b = Try(() => r.BoundsNum, Vector3.Zero);
        return Math.Max(0f, Math.Min(b.X, b.Y) * 0.5f);
    }

    private const float ScreenHalfHeightCells = 45f;   // about half the screen's height in map cells
    private long _lastEnemyCueMs;

    private int[][] _sightGrid;

    // In sight: a straight line the game's targeting map leaves open (so a wall of any thickness
    // hides what is behind it, while water does not); a single closed cell is let through, as
    // the map has specks on open ground. Without that map, the walkable grid with runs of more
    // than 8 blocked cells, as before.
    private bool InSight(Vector2 from, Vector2 to)
    {
        int[][] sight = _sightGrid;
        if (sight != null)
        {
            float l = (to - from).Length();
            int n = (int)Math.Ceiling(l);
            int run = 0;
            for (int s = 1; s < n; s++)
            {
                Vector2 q = from + (to - from) * (s / (float)n);
                int x = (int)q.X, y = (int)q.Y;
                bool open = y >= 0 && y < sight.Length && sight[y] != null && x >= 0 && x < sight[y].Length && sight[y][x] > 0;
                if (open) run = 0;
                else if (++run > 1) return false;
            }
            return true;
        }
        if (_grid == null) return true;
        float len = (to - from).Length();
        int steps = (int)Math.Ceiling(len);
        int blockedRun = 0;
        for (int s = 1; s < steps; s++)
        {
            Vector2 q = from + (to - from) * (s / (float)steps);
            if (Walkable((int)q.X, (int)q.Y)) blockedRun = 0;
            else if (++blockedRun > 8) return false;
        }
        return true;
    }

    // ===================================================================
    // Loot sounds: items on the ground keep sounding while in range (Poe2Access item sounds)
    // ===================================================================

    /// <summary>The cue for an item on the ground, or null for an item that should stay quiet.</summary>
    public Func<Entity, Synth.Loot?> LootKind;
    public Func<Entity, bool?> ItemChosen;        // of the player's minimum quality; null: not read yet

    /// <summary>The player's choice of items: a change counts for the items already seen too.</summary>
    public int ItemChoice
    {
        get => _itemChoice;
        set { if (value != _itemChoice) { _itemChoice = value; _lootKinds.Clear(); _itemChosen.Clear(); } }
    }
    private int _itemChoice;
    public Func<float> LootVolume;
    // The game's own sounds (GameSounds) and the drop sound of an item on the ground.
    public GameSounds GameAudio;
    public Func<Entity, string> LootEvent;
    private readonly Dictionary<long, string> _lootEvents = new Dictionary<long, string>();
    // Your own sound files (SoundPack), played through FMOD (PackAudio): loops from the nearest
    // items, kept moving with them, and short sounds repeating.
    public SoundPack Pack;
    public GameSounds PackAudio;
    // The game's sounds for the guide (always, unlike GameAudio, which follows the loot setting),
    // and which one the settings chose.
    public GameSounds GameSfx;
    public int GuideSound;
    private readonly Dictionary<long, (IntPtr Channel, string File)> _lootLoops = new Dictionary<long, (IntPtr, string)>();
    private long _lootLoopsTouchedMs;

    private bool PackOn => Pack != null && Pack.Available && PackAudio != null && PackAudio.Available;

    /// <summary>Stops the item loops (menus, loot sounds off, nothing updating them).</summary>
    public void StopLootLoops()
    {
        foreach (var l in _lootLoops.Values) PackAudio?.Stop(l.Channel);
        _lootLoops.Clear();
    }

    /// <summary>Called every frame: loops not kept up by the loot tick stop.</summary>
    public void LoopWatchdog(long now)
    {
        // The target tone stops when nothing keeps it up (a menu, the enemy tick not running).
        if (_audio.LoopPlaying && now - _toneTouchedMs > 300) { _audio.StopLoop(); _toneId = -1; }
        if (_lootLoops.Count > 0 && now - _lootLoopsTouchedMs > 600) StopLootLoops();
    }

    // Where an item sounds from: pan left to right, pitch higher up the screen, lower down it.
    private (float Pan, float Pitch) LootSide(Vector2 p, Vector2 g, float dist)
    {
        if (dist < 2.5f) return (0f, 1f);
        Vector2 sd = ScreenDir(p, g);
        return ((float)Math.Round(Math.Max(-1f, Math.Min(1f, sd.X)), 1), sd.Y > 0.4f ? 1.12f : sd.Y < -0.4f ? 0.89f : 1f);
    }

    private const float LootCells = 90f;          // about a screen
    private const int LootVoices = 4;             // the nearest four sound at once
    private readonly Dictionary<long, long> _lootNextMs = new Dictionary<long, long>();
    private readonly Dictionary<long, Synth.Loot?> _lootKinds = new Dictionary<long, Synth.Loot?>();
    private long _nextLootTickMs, _lootCleanMs;

    private void TickLoot(long now, Vector2 p)
    {
        if (now < _nextLootTickMs) return;
        _nextLootTickMs = now + 120;

        var near = new List<(Entity E, long Id, Vector2 G, float Dist, Synth.Loot Kind)>();
        foreach (Entity e in Entities())
        {
            if (Try(() => e.Type, EntityType.Error) != EntityType.WorldItem) continue;
            long id;
            Vector2 g;
            // An item is known by its place in memory and its entity number together: the game
            // reuses a place once an item is gone, and a gold pile there played the ring sound
            // remembered for an earlier ring (28 Nov 2026).
            try { id = e.Address ^ ((long)e.Id << 48); g = e.GridPosNum; } catch { continue; }
            float dist = (g - p).Length();
            if (dist > LootCells) continue;
            if (!LootShown(e)) continue;   // hidden by the game's loot filter or the minimum quality
            if (!_lootKinds.TryGetValue(id, out var kind))
            {
                kind = Try(() => LootKind(e), (Synth.Loot?)null);
                _lootKinds[id] = kind;
            }
            if (kind == null) continue;
            near.Add((e, id, g, dist, kind.Value));
        }

        if (now - _lootCleanMs > 10000)
        {
            _lootCleanMs = now;
            var live = new HashSet<long>(Entities().Select(x => Try(() => x.Address ^ ((long)x.Id << 48), 0L)));
            foreach (long k in _lootKinds.Keys.Where(k => !live.Contains(k)).ToList()) { _lootKinds.Remove(k); _lootNextMs.Remove(k); _lootEvents.Remove(k); }
        }

        // The sound pack's loops: one from each of the nearest few items that have one, louder as
        // you get closer; the others stop.
        var nearest = near.OrderBy(x => x.Dist).Take(LootVoices).ToList();
        string PackFile(Synth.Loot k) => PackOn ? Pack.File(SoundPack.LootSound(k)) : null;
        if (PackOn)
        {
            _lootLoopsTouchedMs = now;
            var keep = new HashSet<long>();
            foreach (var it in nearest)
            {
                string name = SoundPack.LootSound(it.Kind);
                string file = PackFile(it.Kind);
                if (file == null || !SoundPack.IsLoop(name)) continue;
                keep.Add(it.Id);
                var (pan, pitch) = LootSide(p, it.G, it.Dist);
                float closeness = 1f - it.Dist / LootCells;
                float vol = LootVolume() * 1.4f * AudioEngine.Master * AudioEngine.Duck * (0.25f + 0.75f * closeness * closeness);
                if (_lootLoops.TryGetValue(it.Id, out var l) && l.File == file && PackAudio.IsPlaying(l.Channel))
                    PackAudio.SetChannel(l.Channel, pan, pitch, vol);
                else if (PackAudio.PlayFile(file, true, pan, pitch, vol, out IntPtr ch))
                    _lootLoops[it.Id] = (ch, file);
            }
            foreach (long id in _lootLoops.Keys.Where(k => !keep.Contains(k)).ToList()) { PackAudio.Stop(_lootLoops[id].Channel); _lootLoops.Remove(id); }
        }
        else if (_lootLoops.Count > 0) StopLootLoops();

        // One cue per tick: the nearest due item among the nearest few.
        foreach (var it in nearest)
        {
            if (_lootLoops.ContainsKey(it.Id)) continue;   // sounding already
            if (_lootNextMs.TryGetValue(it.Id, out long due) && now < due) continue;
            float closeness = 1f - it.Dist / LootCells;
            float pan = 0f, pitch = 1f;
            if (it.Dist >= 2.5f)
            {
                Vector2 sd = ScreenDir(p, it.G);
                pan = (float)Math.Round(Math.Max(-1f, Math.Min(1f, sd.X)), 1);
                pitch = sd.Y > 0.4f ? 1.12f : sd.Y < -0.4f ? 0.89f : 1f;   // up the screen higher, down lower
            }
            var kind = it.Kind;
            float vol = LootVolume() * 1.4f * (0.6f + 0.4f * closeness);
            // The game's own drop sound for the item (from your installed game), with the game's
            // unique drop over a unique and the mod's short rarity tone over a magic or rare one;
            // the mod's own cue when the game's sounds cannot be played.
            string drop = null;
            if (GameAudio != null && GameAudio.Available && LootEvent != null && !_lootEvents.TryGetValue(it.Id, out drop))
                _lootEvents[it.Id] = drop = Try(() => LootEvent(it.E), null);
            float gameVol = vol * AudioEngine.Master * AudioEngine.Duck;
            string packFile = PackFile(kind);
            if (packFile != null && PackAudio.PlayFile(packFile, false, pan, pitch, gameVol, out _)) { }
            else if (drop != null && GameAudio.Play(drop, pan, pitch, gameVol))
            {
                if (kind == Synth.Loot.Unique) GameAudio.Play(GameSounds.UniqueLayer, pan, pitch, gameVol);
                else if (kind == Synth.Loot.Rare || kind == Synth.Loot.Magic)
                    _audio.Play("rarity:" + kind + ":" + pan + ":" + pitch, () => Synth.LootCue(kind, pan, pitch), vol * 0.55f);
            }
            else
                _audio.Play("loot:" + kind + ":" + pan + ":" + pitch, () => Synth.LootCue(kind, pan, pitch), vol);
            _lootNextMs[it.Id] = now + 400 + (long)(1000 * (1 - closeness));   // more often as you get closer
            break;
        }
    }

    private static T Try<T>(Func<T> read, T fallback)
    {
        try { return read(); } catch { return fallback; }
    }

    // ===================================================================
    // Nearby: what you walk up to is named once (Poe2Access proximity rules)
    // ===================================================================

    private const float NearCells = 200f / GridToWorld;     // named within 200 units
    private const float RearmCells = 300f / GridToWorld;    // again only after going 300 units away...
    private const long RearmMs = 60000;                      // ...and a minute passing (items: no wait)

    private sealed class NearbyState
    {
        public bool Said;
        public bool WentAway;
        public long SaidAtMs;
    }

    private readonly Dictionary<long, NearbyState> _nearby = new Dictionary<long, NearbyState>();
    private long _nextNearbyMs;
    private long _nextNearbySpeechMs;

    private void TickNearby(long now, Vector2 p, Func<Entity, string> itemName)
    {
        if (now < _nextNearbyMs) return;
        _nextNearbyMs = now + 250;

        var toSay = new List<(float Dist, string Text, long Id)>();
        foreach (Entity e in Entities())
        {
            Cat cat = Category(e);
            if (cat == Cat.None || cat == Cat.Enemies || cat == Cat.Players) continue;   // players: in the scanner only

            long id;
            Vector2 g;
            // By place in memory and entity number together, as the loot sounds: a place is reused.
            try { id = e.Address ^ ((long)e.Id << 48); g = e.GridPosNum; } catch { continue; }
            float dist = (g - p).Length();

            if (!_nearby.TryGetValue(id, out var st)) { st = new NearbyState(); _nearby[id] = st; }
            if (dist > RearmCells) { st.WentAway = true; continue; }
            if (dist > NearCells) continue;

            bool due = !st.Said ||
                       (st.WentAway && (cat == Cat.Items || now - st.SaidAtMs >= RearmMs));
            if (!due) continue;
            if (cat == Cat.Items && !LootShown(e)) continue;   // still due, should the choice change

            string dir = dist < 2.5f ? T("here", "aquí") : DirName(ScreenDir(p, g));
            string what = Describe(e, itemName);
            if (cat == Cat.Items && what == "WorldItem") continue;   // its item is not read yet: next look
            if (cat == Cat.Traps && _spikes.Count > 0)
            {
                if (InDanger || now < _nextNearbySpeechMs) continue;     // still due
                what = SpikeRowName(Try(() => (long)e.Id, 0L), what, now);
                if (what == null) { st.Said = true; st.WentAway = false; st.SaidAtMs = now; continue; }
            }
            toSay.Add((dist, what + ", " + dir, id));
        }

        // In a fight things wait to be named until it is over (Fight.cs): they stay due.
        if (toSay.Count == 0 || now < _nextNearbySpeechMs || InDanger) return;

        var batch = toSay.OrderBy(x => x.Dist).Take(4).ToList();
        foreach (var x in batch)
        {
            var st = _nearby[x.Id];
            st.Said = true;
            st.WentAway = false;
            st.SaidAtMs = now;
        }
        Tell(PoE1Access.News.Places, string.Join(". ", batch.Select(x => x.Text)), false, false);
        _nextNearbySpeechMs = now + 900;
    }

    private void PollRadar(Vector2 p)
    {
        var exits = Entities().Where(e => Category(e) == Cat.Exits).Select(e => e.GridPosNum).ToList();

        Vector2[] dirs = { _gridUp, _gridRight, -_gridUp, -_gridRight };
        for (int i = 0; i < 4; i++)
        {
            Ray ray = _rays[i];
            Vector2 d = dirs[i];
            Vector2 perp = new Vector2(-d.Y, d.X);

            float open = MarchOpen(p, d, perp, OpenCells + 2);
            bool exit = exits.Any(x =>
            {
                Vector2 v = x - p;
                float dist = v.Length();
                if (dist < 1 || dist > ExitCells) return false;
                return Vector2.Dot(Vector2.Normalize(v), d) > 0.7071f;   // within 45 degrees
            });

            Reading r;
            if (exit) r = Reading.Exit;
            else if (open < WallCells) r = Reading.Wall;
            else if (open >= OpenCells) r = Reading.Open;
            else r = ray.Heard == Reading.None ? Reading.Wall : ray.Heard;   // hysteresis band

            if (r == ray.Heard) { ray.PendingCount = 0; continue; }
            if (r != ray.Pending) { ray.Pending = r; ray.PendingCount = 1; continue; }
            if (++ray.PendingCount < 2) continue;

            ray.Heard = r;
            ray.PendingCount = 0;
            if (_radarPrimed)
            {
                int pips = UnexploredMark && (r == Reading.Open || r == Reading.Exit) ? UnexploredPips(p, d) : 0;
                QueueRayCue(ray, r, pips);
            }
        }
        _radarPrimed = true;
    }

    // Distance (cells) the way stays open along d. A lane three cells wide counts as blocked only
    // when at least two of its cells are, so a lone post does not read as a wall.
    private float MarchOpen(Vector2 p, Vector2 d, Vector2 perp, float max)
    {
        for (float t = 1; t <= max; t += 1)
        {
            Vector2 c = p + d * t;
            int blocked = 0;
            for (int k = -1; k <= 1; k++)
            {
                Vector2 q = c + perp * k;
                if (!Walkable((int)q.X, (int)q.Y)) blocked++;
            }
            if (blocked >= 2) return t;
        }
        return max;
    }

    private void QueueRayCue(Ray ray, Reading r, int pips)
    {
        float vol = _radarVolume();
        string side = ray.Name;
        // Pips are slightly lower on the down ray, like the other cues.
        float pipPitch = ray.WallPitch < 1f ? 0.9f : 1f;
        switch (r)
        {
            case Reading.Wall:
                _cueQueue.Enqueue(() => _audio.Play("tock:" + side, () => Synth.Tock(ray.Pan, ray.WallPitch), vol));
                break;
            case Reading.Open:
                _cueQueue.Enqueue(() => _audio.Play("breath:" + side + ":" + pips,
                    () => Synth.WithPips(Synth.Breath(ray.Pan, ray.BreathContour), ray.Pan, pipPitch, pips, 1f / 0.8f), vol * 0.8f));
                break;
            case Reading.Exit:
                _cueQueue.Enqueue(() => _audio.Play("tin:" + side + ":" + pips,
                    () => Synth.WithPips(Synth.Tin(ray.Pan, ray.WallPitch), ray.Pan, pipPitch, pips, 1f), vol));
                break;
        }
    }

    // ===================================================================
    // Wall bump: pushing into a wall without moving
    // ===================================================================

    private Vector2 _bumpLastPos;
    private long _bumpSinceMs;
    private bool _bumpArmed = true;
    public Vector2 LeftStick;   // set by the controller reader (x right, y up), -1..1

    private void TickBump(long now, Vector2 p)
    {
        if (LeftStick.Length() < 0.5f)
        {
            _bumpArmed = true;
            _bumpLastPos = p;
            _bumpSinceMs = now;
            return;
        }
        if ((p - _bumpLastPos).Length() > 1.4f)
        {
            _bumpLastPos = p;
            _bumpSinceMs = now;
            _bumpArmed = true;
            return;
        }
        if (!_bumpArmed || now - _bumpSinceMs < 200) return;

        // Is the grid blocked just ahead in the push direction?
        Vector2 push = Vector2.Normalize(_gridRight * LeftStick.X + _gridUp * LeftStick.Y);
        bool blocked = false;
        for (float t = 1; t <= 45f / GridToWorld + 1; t += 1)
        {
            Vector2 q = p + push * t;
            if (!Walkable((int)q.X, (int)q.Y)) { blocked = true; break; }
        }
        if (!blocked) return;

        _bumpArmed = false;
        float pan = Math.Max(-0.9f, Math.Min(0.9f, LeftStick.X));
        _audio.Play("thud:" + Math.Round(pan, 1), () => Synth.Thud(pan), _radarVolume());
    }

    // ===================================================================
    // Pathfinding (A* over the walkable grid, 8 directions, no corner cutting)
    // ===================================================================

    private int[] _pathCells;        // generation-stamped scratch arrays, one cell each
    private int[] _gScore;
    private int[] _came;
    private int _stamp;

    /// <summary>Route from a to b as a list of cells, or null. Capped so it never stalls.</summary>
    // Routes keep to squares of 3 or more (well clear of walls and water) when such a route
    // exists, and use squares of 2 only where there is no other way (narrow passages); a route
    // along a shore's 2s could not be walked (Twilight Strand, 19 Nov 2026).
    private int _pathMin = MinPassable;
    private bool PathOk(int x, int y) => Clearance(x, y) >= _pathMin || _doorway != null && InGrid(x, y) && _doorway.Contains(y * _gridW + x);

    // Reach.cs has made sure the two are joined.
    private List<(int X, int Y)> SearchPath(int start, int goal, int minClearance)
    {
        _pathMin = minClearance;
        int sx = start % _gridW, sy = start / _gridW, tx = goal % _gridW, ty = goal / _gridW;
        int n = _gridW * _gridH;
        if (_pathCells == null || _pathCells.Length != n)
        {
            _pathCells = new int[n];
            _gScore = new int[n];
            _came = new int[n];
            _stamp = 0;
        }
        _stamp++;

        var open = new PriorityQueue<int, int>();
        _pathCells[start] = _stamp;
        _gScore[start] = 0;
        _came[start] = -1;
        open.Enqueue(start, H(sx, sy, tx, ty));

        int[] dx = { 1, -1, 0, 0, 1, 1, -1, -1 };
        int[] dy = { 0, 0, 1, -1, 1, -1, 1, -1 };
        while (open.TryDequeue(out int cur, out int f))
        {
            if (cur == goal) break;
            int cx = cur % _gridW, cy = cur / _gridW;
            if (f > _gScore[cur] + H(cx, cy, tx, ty)) continue;   // a shorter way to it was found since
            int g0 = _gScore[cur];
            for (int k = 0; k < 8; k++)
            {
                int nx = cx + dx[k], ny = cy + dy[k];
                if (!PathOk(nx, ny)) continue;
                if (k >= 4 && (!PathOk(cx + dx[k], cy) || !PathOk(cx, cy + dy[k]))) continue;
                int ni = ny * _gridW + nx;
                int ng = g0 + (k < 4 ? 10 : 14) + EdgeCost(Clearance(nx, ny));
                if (_pathCells[ni] == _stamp && _gScore[ni] <= ng) continue;
                _pathCells[ni] = _stamp;
                _gScore[ni] = ng;
                _came[ni] = cur;
                open.Enqueue(ni, ng + H(nx, ny, tx, ty));
            }
        }
        if (_pathCells[goal] != _stamp) return null;

        var path = new List<(int, int)>();
        for (int c = goal; c != -1; c = _came[c]) path.Add((c % _gridW, c / _gridW));
        path.Reverse();
        return path;
    }

    private static int H(int x, int y, int tx, int ty)
    {
        int ax = Math.Abs(x - tx), ay = Math.Abs(y - ty);
        return 10 * Math.Max(ax, ay) + 4 * Math.Min(ax, ay);
    }

    private bool InGrid(int x, int y) => x >= 0 && y >= 0 && x < _gridW && y < _gridH;


    private (int, int)? NearestPassable(int x, int y, int r)
    {
        for (int d = 1; d <= r; d++)
            for (int b = y - d; b <= y + d; b++)
                for (int a = x - d; a <= x + d; a++)
                    if (Passable(a, b)) return (a, b);
        return null;
    }

    private (int, int)? NearestWalkable(int x, int y, int r)
    {
        for (int d = 1; d <= r; d++)
            for (int i = -d; i <= d; i++)
                foreach (var (a, b) in new[] { (x + i, y - d), (x + i, y + d), (x - d, y + i), (x + d, y + i) })
                    if (Walkable(a, b)) return (a, b);
        return null;
    }

    private bool LineWalkable(Vector2 a, Vector2 b)
    {
        Vector2 d = b - a;
        float len = d.Length();
        if (len < 1) return true;
        Vector2 step = d / len;
        for (float t = 0; t <= len; t += 0.5f)
        {
            Vector2 q = a + step * t;
            if (!PathOk((int)q.X, (int)q.Y)) return false;   // shortcuts keep the route's clearance
        }
        return true;
    }

    // Where to push now along a route: the farthest route point in a straight walkable line.
    private (Vector2 Point, int Index) NextLeg(Vector2 from, List<(int X, int Y)> path, int startIndex = 0)
    {
        int best = Math.Min(startIndex + 1, path.Count - 1);
        for (int i = best; i < path.Count && i < startIndex + 120; i++)
        {
            var c = new Vector2(path[i].X + 0.5f, path[i].Y + 0.5f);
            if (LineWalkable(from, c)) best = i; else break;
        }
        return (new Vector2(path[best].X + 0.5f, path[best].Y + 0.5f), best);
    }

    private static float PathLength(List<(int X, int Y)> path, int from = 0)
    {
        float len = 0;
        for (int i = from + 1; i < path.Count; i++)
        {
            int dx = Math.Abs(path[i].X - path[i - 1].X), dy = Math.Abs(path[i].Y - path[i - 1].Y);
            len += dx + dy == 2 ? 1.414f : 1f;
        }
        return len;
    }

    private static int Steps(float cells) => Math.Max(1, (int)Math.Round(cells / CellsPerStep));

    /// <summary>"14 steps, right 3, then up" for a target; straight line if no route.</summary>
    private string RouteText(Vector2 p, Vector2 target)
    {
        float straight = (target - p).Length();
        if (straight < 2.5f) return T("here", "aquí");

        var path = FindPath(p, target);
        if (path == null || path.Count < 2)
            {
            string toward = DirName(ScreenDir(p, target));
            return T($"{Steps(straight)} steps, {toward}, no way there yet", $"{Steps(straight)} pasos, {toward}, aún sin camino");
        }

        float total = PathLength(path);
        var legs = BuildLegs(path);
        string door = _pathThroughDoor ? T(", through a closed door", ", por una puerta cerrada") : "";
        // Nearer than this the game lets you use it from where you stand.
        if (_pathGap > ArriveCells) door += T($", ends {Steps(_pathGap)} steps short", $", termina {Steps(_pathGap)} pasos antes");
        if (legs.Count == 0)
        {
            string toward = DirName(ScreenDir(p, target));
            return T($"{Steps(total)} steps, {toward}", $"{Steps(total)} pasos, {toward}") + door;
        }
        if (legs.Count > 1)
            return T($"{Steps(total)} steps, {legs[0].Dir} {Steps(legs[0].Len)}, then {legs[1].Dir}", $"{Steps(total)} pasos, {legs[0].Dir} {Steps(legs[0].Len)}, luego {legs[1].Dir}") + door;
        return T($"{Steps(total)} steps, {legs[0].Dir}", $"{Steps(total)} pasos, {legs[0].Dir}") + door;
    }

    // ===================================================================
    // Scanner
    // ===================================================================

    // Trial: a Trial of Ascendancy's door, lever, Locked Door and plaque; Doors: every other door
    // and door switch (asked for 30 Nov 2026, each apart from Objects).
    // Explored: the ground you have seen, in stretches (Explored.cs).
    public enum Cat { Quest, Death, Exits, Unexplored, Explored, Trial, Doors, Waypoints, Characters, Lore, Players, Enemies, Traps, Items, Chests, Objects, None }

    private static readonly Cat[] Order = { Cat.Quest, Cat.Death, Cat.Exits, Cat.Unexplored, Cat.Explored, Cat.Trial, Cat.Doors, Cat.Waypoints, Cat.Characters, Cat.Lore, Cat.Players, Cat.Enemies, Cat.Traps, Cat.Items, Cat.Chests, Cat.Objects };

    /// <summary>Whether this area has a trial (set by TickLabyrinth; read by Category, which is static).</summary>
    public static bool TrialArea;

    /// <summary>Whether this area is a trial's or the Labyrinth's by the game's own table (or its
    /// plaque is here). The Labyrinth's doors and switches are used elsewhere too: The Upper Prison
    /// has a secret door with switches and no trial (29 Dec 2026). There they are under Doors.</summary>
    public static bool TrialPlace;

    private static string CatName(Cat c) => c switch
    {
        Cat.Quest => T("Quest", "Misión"),
        Cat.Death => T("Where you died", "Donde moriste"),
        Cat.Exits => T("Exits", "Salidas"),
        Cat.Unexplored => T("Unexplored", "Sin explorar"),
        Cat.Explored => T("Explored", "Explorado"),
        Cat.Waypoints => T("Waypoints", "Transportadores"),
        Cat.Characters => T("Characters", "Personajes"),
        Cat.Lore => T("Lore", "Historia"),
        Cat.Players => T("Other players", "Otros jugadores"),
        Cat.Enemies => T("Enemies", "Enemigos"),
        Cat.Traps => T("Traps", "Trampas"),
        Cat.Trial => T("Trial of Ascendancy", "Prueba de Ascendencia"),
        Cat.Doors => T("Doors", "Puertas"),
        Cat.Items => T("Items", "Objetos"),
        Cat.Chests => T("Chests", "Cofres"),
        Cat.Objects => T("Objects", "Objetos del entorno"),
        _ => "",
    };

    /// <summary>A scanner entry: a game object, or a place on the map (unexplored ground).</summary>
    private sealed class ScanItem
    {
        public Entity E;          // null for a place
        public Vector2 Pos;       // a place's grid position
        public string Label = ""; // a place's name
        public Cat Cat;
        public float Walk;        // unexplored ground: cells to walk to it over ground you have seen
        public float ToExit = -1f;  // on through unseen ground to an exit not found yet; -1 without one
        public int Rank;          // and its size: 0 large ... 3 a nook (Explore.cs)
        public long ReviverId;    // an enemy that raises the dead: followed out of view (Revivers.cs)
    }

    private static ScanItem Of(Entity e)
    {
        var s = new ScanItem { E = e, Cat = Category(e) };
        if (s.Cat == Cat.Exits) { s.Pos = Try(() => e.GridPosNum, Vector2.Zero); s.Label = NameOf(e, _ => null); }
        return s;
    }

    // Exits found in each area, kept for as long as you are in it: the game drops an exit from its
    // list once you are far from it, but it is still there.
    private readonly Dictionary<long, Dictionary<long, (Vector2 Pos, string Name)>> _knownExits = new Dictionary<long, Dictionary<long, (Vector2, string)>>();
    private long _nextExitMemoryMs;

    private Dictionary<long, (Vector2 Pos, string Name)> AreaExits()
    {
        long area = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
        if (!_knownExits.TryGetValue(area, out var d)) { if (_knownExits.Count > 30) _knownExits.Clear(); _knownExits[area] = d = new Dictionary<long, (Vector2, string)>(); }
        return d;
    }

    /// <summary>You have seen the ground an exit stands on (the game sends exits before that;
    /// until then only unexplored ground hints at it, "leads to a new exit").</summary>
    private bool InTown => Try(() => _gc.Area.CurrentArea.IsTown, false);

    private bool ExitSeen(Vector2 pos)
    {
        if (_seen == null || _grid == null) return false;
        var c = NearestPassable((int)pos.X, (int)pos.Y, 8);
        if (c == null) return false;
        int i = c.Value.Item2 * _gridW + c.Value.Item1;
        return i >= 0 && i < _seen.Length && _seen[i];
    }

    // ---- Your quest's way: an exit you have found whose area your current objectives name ----
    // ("Travel to the Submerged Passage" -> "The Submerged Passage, your quest leads there"),
    // the link a sighted player makes from the quest tracker and the exit's name.
    public Func<List<string>> QuestObjectives;
    private List<string> _objectives = new List<string>();
    private long _nextObjectivesMs;

    private bool QuestLeadsTo(string exitName)
    {
        if (QuestObjectives == null || string.IsNullOrWhiteSpace(exitName)) return false;
        long now = Environment.TickCount64;
        if (now >= _nextObjectivesMs)
        {
            _nextObjectivesMs = now + 3000;
            _objectives = Try(() => QuestObjectives(), null) ?? new List<string>();
        }
        string core = exitName.Trim();
        if (core.StartsWith("The ", StringComparison.OrdinalIgnoreCase)) core = core.Substring(4);
        if (core.Length < 4) return false;
        return _objectives.Any(o => o.IndexOf(core, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private string QuestNote(ScanItem s)
    {
        if (s.Cat != Cat.Exits) return "";
        string name = NameOf(s, _ => null);
        if (QuestLeadsTo(name)) return T(", your quest leads there", ", tu misión lleva allí");
        // Quest route (QuestRoute.cs): the next area on the way to your quest.
        if (!string.IsNullOrEmpty(QuestRouteNext) && SameArea(name, QuestRouteNext)) return T(", on your quest's route", ", en la ruta de tu misión");
        return "";
    }

    /// <summary>The next area on the way to your quest, once the campaign is done (QuestRoute.cs).</summary>
    public string QuestRouteNext;

    private static bool SameArea(string a, string b)
    {
        static string Core(string n) => (n ?? "").Trim().StartsWith("The ", StringComparison.OrdinalIgnoreCase) ? n.Trim().Substring(4) : (n ?? "").Trim();
        string x = Core(a), y = Core(b);
        return x.Length >= 4 && (x.Equals(y, StringComparison.OrdinalIgnoreCase) || x.StartsWith(y + ",", StringComparison.OrdinalIgnoreCase));
    }

    // Exits and quest things seen once, on any character (KnownPlaces): listed from then on.
    private readonly KnownPlaces _knownPlaces = new KnownPlaces();

    // The area as the game names it in its data ("1_1_2"), the same on every visit and character.
    private string AreaKey() =>
        Try(() => _gc.Area.CurrentArea.Area.Id, null) ?? Try(() => _gc.Area.CurrentArea.DisplayName, "") ?? "";

    // Area transitions are left out until seen (on this visit, or once on any character);
    // portals (yours and others') are always there.
    // A town's exits are all listed from the start: its map is not one to uncover (The Old Fields was
    // missing in The Forest Encampment, 30 Dec 2026).
    private bool HiddenExit(Entity e) => !InTown &&
        Try(() => e.Type, EntityType.Error) == EntityType.AreaTransition && !ExitSeen(Try(() => e.GridPosNum, Vector2.Zero)) &&
        !_knownPlaces.Contains(AreaKey(), "exit", NameOf(e, _ => null));

    // A quest thing likewise: listed once you have seen where it is, or have seen it in this area before.
    private bool HiddenQuest(Entity e) =>
        !ExitSeen(Try(() => e.GridPosNum, Vector2.Zero)) && !_knownPlaces.Contains(AreaKey(), "quest", NameOf(e, _ => null));

    // A trial's door, plaque and lever, kept for this visit once the game has sent them, so they
    // stay listed (with their last state) after you walk out of the game's range; they were easy
    // to lose (30 Nov 2026).
    private readonly Dictionary<long, (Vector2 Pos, string Label)> _trialSpots = new Dictionary<long, (Vector2, string)>();
    private long _trialSpotsArea;

    private void RememberExits(long now)
    {
        if (now < _nextExitMemoryMs) return;
        _nextExitMemoryMs = now + 500;
        var d = AreaExits();
        string area = AreaKey();
        long areaHash = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
        if (areaHash != _trialSpotsArea) { _trialSpotsArea = areaHash; _trialSpots.Clear(); }
        foreach (Entity e in Entities())
        {
            EntityType t = Try(() => e.Type, EntityType.Error);
            var lk = LabObject(e);
            // The Locked Door in the way is not one of the labyrinth's own objects, but belongs with them.
            bool lockedDoor = (Try(() => e.RenderName, "") ?? "").IndexOf("Locked Door", StringComparison.OrdinalIgnoreCase) >= 0;
            if (TrialPlace && !SecretDoorShut(e) && (lk == LabKind.Door || lk == LabKind.Plaque || lk == LabKind.Lever || lockedDoor))
            {
                long tid = Try(() => (long)e.Id, 0L);
                Vector2 tg = Try(() => e.GridPosNum, Vector2.Zero);
                if (tid != 0 && tg != Vector2.Zero) _trialSpots[tid] = (tg, Describe(e, null));
            }
            if (t != EntityType.AreaTransition)
            {
                // A quest thing seen: known in this area from now on, on every character.
                if (t != EntityType.Monster && Category(e) == Cat.Quest && ExitSeen(Try(() => e.GridPosNum, Vector2.Zero)))
                    _knownPlaces.Add(area, "quest", NameOf(e, _ => null));
                continue;
            }
            long id = Try(() => (long)e.Id, 0L);
            if (id == 0) continue;
            Vector2 g = Try(() => e.GridPosNum, Vector2.Zero);
            if (g == Vector2.Zero) continue;
            string name = NameOf(e, _ => null);
            d[id] = (g, name);
            // Told as it comes into the scanner's list: one known from before does so as soon as the
            // game sends it (75 cells off and in the list, but not told, 29 Dec 2026).
            if (ExitSeen(g)) _knownPlaces.Add(area, "exit", name);
            else if (!_knownPlaces.Contains(area, "exit", name)) continue;
            TellExit(now, id, name, g, PlayerGrid());
        }
    }

    /// <summary>An exit comes into view: "New exit: The Upper Prison, up right", once in each copy
    /// of an area. Not the one you have just come in by.</summary>
    private void TellExit(long now, long id, string name, Vector2 g, Vector2 p)
    {
        if (_instance == null || p.X < 0 || !_instance.ExitsTold.Add(id)) return;
        _instance.Dirty = true;
        if (now - _areaSinceMs < 6000 && (g - p).Length() < 40f) return;
        _towardExit = g;
        _exitNews = true;
        string way = DirName(ScreenDir(p, g));
        // As arriving is said, not to be cut off: "No longer cursed" cut it off after a tenth of a
        // second (29 Dec 2026).
        Tell(PoE1Access.News.Arrivals, T($"New exit: {name}, {way}", $"Salida nueva: {name}, {way}"), false, false);
    }

    private static Vector2 PosOf(ScanItem s)
    {
        if (s.E == null) return s.Pos;
        try { return s.E.GridPosNum; } catch { return s.Pos; }
    }

    private static bool StillThere(ScanItem s)
    {
        if (s.E == null) return true;
        bool valid;
        try { valid = s.E.IsValid; } catch { valid = false; }
        // An exit out of the game's range is still there: keep going by where it was.
        if (!valid && s.Cat == Cat.Exits && s.Pos != Vector2.Zero) { s.E = null; return true; }
        // An NPC who has gone, though still in the game's list (NpcPresent).
        if (valid && s.Cat == Cat.Characters && !NpcPresent(s.E)) return false;
        return valid;
    }

    private static string NameOf(ScanItem s, Func<Entity, string> itemName) => s.E == null ? s.Label : NameOf(s.E, itemName);
    private static string Describe(ScanItem s, Func<Entity, string> itemName) => s.E == null ? s.Label : Describe(s.E, itemName);

    private int _catIndex;
    private int _scanIndex = -1;
    private long _lastScanMs;
    private ScanItem _scanChoice;

    private bool IsMe(Entity e) => Try(() => e.Address == _gc.Player.Address, false);

    private IEnumerable<Entity> Entities()
    {
        ICollection<Entity> list = null;
        try { list = _gc.EntityListWrapper.OnlyValidEntities; } catch { }
        return list ?? (IEnumerable<Entity>)Array.Empty<Entity>();
    }

    // ---- Where you died: the spot of your last death in each area (the scanner's "Where you
    // died" category, there while you are back in that same area) ----

    private readonly Dictionary<long, (Vector2 At, DateTime When)> _deaths = new Dictionary<long, (Vector2, DateTime)>();
    private bool _wasDead;
    private Vector2 _lastAlivePos = new Vector2(-1, -1);

    private void TrackDeath(Vector2 p)
    {
        bool dead;
        try
        {
            var life = _gc.Player.GetComponent<Life>();
            dead = life != null && life.MaxHP > 0 && life.CurHP <= 0;
        }
        catch { return; }
        if (!dead) _lastAlivePos = p;
        if (dead && !_wasDead)
        {
            long area = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
            Vector2 at = _lastAlivePos.X >= 0 ? _lastAlivePos : p;
            _deaths[area] = (at, DateTime.Now);
            PluginLog.Write("Death noted at " + at + " in " + Try(() => _gc.Area.CurrentArea.DisplayName, "?"));
        }
        _wasDead = dead;
    }

    private List<ScanItem> DeathList()
    {
        long area = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
        if (!_deaths.TryGetValue(area, out var d)) return new List<ScanItem>();
        int mins = (int)(DateTime.Now - d.When).TotalMinutes;
        string label = mins < 1 ? T("Where you died, just now", "Donde moriste, hace un momento")
            : mins == 1 ? T("Where you died, 1 minute ago", "Donde moriste, hace 1 minuto")
            : T($"Where you died, {mins} minutes ago", $"Donde moriste, hace {mins} minutos");
        return new List<ScanItem> { new ScanItem { Pos = d.At, Label = label, Cat = Cat.Death } };
    }

    /// <summary>A quest thing that has been used: a nest or chest opened, or something the game no
    /// longer lets you use (a glyph wall once the glyphs are in).</summary>
    private static bool Used(Entity e)
    {
        if (Try(() => e.Type == EntityType.Chest && e.IsOpened, false)) return true;
        var t = Try(() => e.GetComponent<Targetable>(), null);
        return t != null && t.Address != 0 && !Try(() => t.isTargetable, true);
    }

    /// <summary>The game shows a quest icon for it on the minimap (shown, not hidden).</summary>
    /// <summary>An NPC still there to talk to: targetable, or shown on the minimap.</summary>
    private static bool NpcPresent(Entity e)
    {
        if (Try(() => e.IsTargetable, true)) return true;
        var icon = Try(() => e.GetComponent<MinimapIcon>(), null);
        return icon != null && icon.Address != 0 && Try(() => icon.IsVisible, false) && !Try(() => icon.IsHide, true);
    }

    private static bool QuestMarked(Entity e)
    {
        var icon = Try(() => e.GetComponent<MinimapIcon>(), null);
        if (icon == null || icon.Address == 0) return false;
        if (!Try(() => icon.IsVisible, false) || Try(() => icon.IsHide, true)) return false;
        string name = Try(() => icon.Name, "") ?? "";
        return name.IndexOf("Quest", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // Logs once per area every minimap icon the game shows, to check what is marked.
    private long _iconsLoggedArea = -1;

    private void LogMinimapIcons()
    {
        long area = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
        if (area == _iconsLoggedArea) return;
        var seen = new SortedDictionary<string, int>();
        foreach (Entity e in Entities())
        {
            var icon = Try(() => e.GetComponent<MinimapIcon>(), null);
            if (icon == null || icon.Address == 0) continue;
            if (!Try(() => icon.IsVisible, false) || Try(() => icon.IsHide, true)) continue;
            string key = (Try(() => icon.Name, "") ?? "") + " (" + Try(() => e.Type.ToString(), "?") + ")";
            seen[key] = seen.TryGetValue(key, out int n) ? n + 1 : 1;
        }
        if (seen.Count == 0) return;   // the entity list may not be filled yet
        _iconsLoggedArea = area;
        PluginLog.Write("Minimap icons shown in " + Try(() => _gc.Area.CurrentArea.DisplayName, "?") + ": " +
                        string.Join(", ", seen.Select(kv => kv.Key + (kv.Value > 1 ? " x" + kv.Value : ""))));
    }

    private static Cat Category(Entity e)
    {
        EntityType t;
        try { t = e.Type; } catch { return Cat.None; }
        // Only what the game itself marks for a quest on the minimap (a visible quest icon): no
        // marker of the mod's own, which a sighted player would not have. Monsters keep their
        // enemy sounds.
        if (t != EntityType.Monster && QuestMarked(e)) return Used(e) ? Cat.None : Cat.Quest;
        if (IsMapDevice(e)) return Cat.Objects;   // in a hideout (Mapping.cs)
        // In a hideout: everything you can use is an object; decorations (not targetable) are not.
        if (InHideout && t != EntityType.Monster && t != EntityType.Player && t != EntityType.WorldItem && t != EntityType.Npc &&
            t != EntityType.AreaTransition && t != EntityType.Portal && t != EntityType.TownPortal && t != EntityType.Waypoint && t != EntityType.Stash &&
            Try(() => e.IsTargetable, false) && !string.IsNullOrWhiteSpace(Try(() => e.RenderName, "")))
            return Cat.Objects;
        // Trials of Ascendancy and the Labyrinth (see Labyrinth.cs).
        switch (LabObject(e))
        {
            case LabKind.Trap: return Cat.Traps;
            // The trial's way: its door ("Trial of Ascendancy"), levers, keys and plaque.
            case LabKind.Plaque:
                return Cat.Trial;
            case LabKind.Lever:
            case LabKind.Key:
            case LabKind.Door:
                if (SecretDoorShut(e)) return Cat.None;
                return TrialPlace ? Cat.Trial : Cat.Doors;
            case LabKind.Darkshrine:
            case LabKind.Font:
                return Cat.Objects;
        }
        switch (t)
        {
            case EntityType.AreaTransition:
            case EntityType.Portal:
            case EntityType.TownPortal:
                return Cat.Exits;
            case EntityType.Waypoint:
                return Cat.Waypoints;
            case EntityType.Npc:
                // A diary, letter or other piece of lore is not a character (asked for 1 Dec 2026),
                // and stays listed after it is read.
                if (IsLore(e)) return Cat.Lore;
                return NpcPresent(e) ? Cat.Characters : Cat.None;
            case EntityType.Player:
                return Cat.Players;   // yourself is left out where the lists are made (IsMe)
            case EntityType.Monster:
                try { return e.IsHostile && e.IsAlive && e.IsTargetable ? Cat.Enemies : Cat.None; } catch { return Cat.None; }
            case EntityType.WorldItem:
                return Cat.Items;
            case EntityType.Chest:
                try { return e.IsOpened ? Cat.None : Cat.Chests; } catch { return Cat.Chests; }
            // Marks of the scenery with nothing to see or press ("DoodadNoDarkness", 19 in a town).
            case EntityType.QuestObject when (e.Path ?? "").EndsWith("/DoodadNoDarkness", StringComparison.Ordinal):
            case EntityType.Shrine:
            case EntityType.QuestObject when Used(e):
                return Cat.None;
            case EntityType.Stash:   // in towns and hideouts
                return Cat.Objects;
            case EntityType.Door:
                // A trial's Locked Door belongs with the trial; other doors are doors.
                return TrialPlace && (Try(() => e.RenderName, "") ?? "").IndexOf("Locked", StringComparison.OrdinalIgnoreCase) >= 0 ? Cat.Trial : Cat.Doors;
            case EntityType.DoorSwitch:
                return Cat.Doors;
            case EntityType.QuestObject:
            case EntityType.CraftUnlock:
                return Cat.Objects;
            case EntityType.MiscellaneousObjects:
                // A town's Noticeboard and Event Noticeboard (found by the area census, 18 Dec
                // 2026): objects you can click, with a name the game shows. Decorations and
                // markers are not targetable or are named "Empty".
                try
                {
                    string n = e.RenderName ?? "";
                    return e.IsTargetable && n.Trim().Length > 0 && !n.Equals("Empty", StringComparison.OrdinalIgnoreCase) ? Cat.Objects : Cat.None;
                }
                catch { return Cat.None; }
            case EntityType.IngameIcon:
                // League objects the game marks on the minimap: the Covens league's cauldrons and
                // the Wickerman (internally "Augury"), and other leagues' encounters.
                return CovenObject(e) != CovenKind.None || Try(() => { var mi = e.GetComponent<MinimapIcon>(); return mi != null && mi.Address != 0 && mi.IsVisible && !mi.IsHide; }, false)
                    ? Cat.Objects : Cat.None;
            default:
                return Cat.None;
        }
    }

    private bool OnScreen(Entity e)
    {
        try
        {
            var s = _gc.IngameState.Camera.WorldToScreen(e.PosNum);
            var w = _gc.Window.GetWindowRectangleTimeCache;
            return s.X >= 0 && s.Y >= 0 && s.X <= w.Width && s.Y <= w.Height;
        }
        catch { return false; }
    }

    private List<ScanItem> List(Cat cat, Vector2 p)
    {
        var items = ListedNearest(cat, p);
        // What you can walk to first. Enemies are fought from where you stand.
        if (cat is Cat.Unexplored or Cat.Explored or Cat.Enemies) return items;
        return Try(() => ReachableFirst(items, p, (_shutDoors ??= ShutDoors)(p)), items);
    }

    private List<ScanItem> ListedNearest(Cat cat, Vector2 p)
    {
        if (cat == Cat.Unexplored) return UnexploredList(p);
        if (cat == Cat.Explored) return NothingUnexplored(p) ? ExploredList(p) : new List<ScanItem>();
        if (cat == Cat.Death) return DeathList();
        var list = Entities().Where(e => Category(e) == cat && !IsMe(e));
        if (cat == Cat.Enemies) list = list.Where(OnScreen);   // only what a sighted player sees
        if (cat == Cat.Items) list = list.Where(LootShown);      // what the game's loot filter and the minimum quality let through
        if (cat == Cat.Exits) list = list.Where(e => !HiddenExit(e));
        if (cat == Cat.Quest) list = list.Where(e => !HiddenQuest(e));
        var items = list.Select(Of).ToList();
        if (cat == Cat.Trial)
        {
            // A trial's door, plaque, lever and Locked Door seen this visit and now out of the game's range.
            var liveObjects = new HashSet<long>(items.Where(s => s.E != null).Select(s => Try(() => (long)s.E.Id, 0L)));
            foreach (var kv in _trialSpots)
                if (!liveObjects.Contains(kv.Key)) items.Add(new ScanItem { Pos = kv.Value.Pos, Label = kv.Value.Label, Cat = Cat.Trial });
        }
        if (cat == Cat.Enemies && ReviverAlerts)
        {
            // Revivers first (they bring the pack back), and those that ran out of view where you last saw them.
            var listed = new HashSet<long>(items.Where(s => s.E != null).Select(s => Try(() => (long)s.E.Id, 0L)));
            items.AddRange(ReviversOutOfView(listed).ToList());
            return items.OrderBy(s => s.E != null && DormantState(s.E).Dormant ? 2 : s.E == null || IsReviver(s.E) ? 0 : 1).ThenBy(s => (PosOf(s) - p).LengthSquared()).Take(40).ToList();
        }
        var listedIds = new HashSet<long>(items.Where(s => s.E != null).Select(s => Try(() => (long)s.E.Id, 0L)));
        if (cat == Cat.Exits)
        {
            // Exits seen earlier in this area and now out of the game's range.
            foreach (var kv in AreaExits())
                if (!listedIds.Contains(kv.Key) && (InTown || ExitSeen(kv.Value.Pos) || _knownPlaces.Contains(AreaKey(), "exit", kv.Value.Name))) { items.Add(new ScanItem { Pos = kv.Value.Pos, Label = kv.Value.Name, Cat = Cat.Exits }); listedIds.Add(kv.Key); }
        }
        if (cat == Cat.Trial) foreach (long k in _trialSpots.Keys) listedIds.Add(k);
        // Anything else seen in this instance, even before a restart, now out of range (InstanceMemory.cs).
        if (Array.IndexOf(KeptCats, cat) >= 0) items.AddRange(RememberedPlaces(cat, listedIds).ToList());
        return items.OrderBy(s => (PosOf(s) - p).LengthSquared()).Take(40).ToList();
    }

    // ===================================================================
    // Unexplored ground (Poe2Access rules, simplified)
    // ===================================================================
    //  Where seen walkable ground touches unseen walkable ground, one entry per stretch, named by
    //  how much unseen ground lies behind it, reachable without crossing seen ground:
    //    "Large unexplored ground"  10 reveal discs or more (a good part of the area)
    //    "Unexplored ground"        a way that goes on
    //    "Small unexplored ground"  under 2 discs: a room or a short branch that soon ends
    //    "Unexplored nook"          all of it within one look (60 cells) of its edge: a dead end
    //  Large first, then ground, small, nooks; nearest first within each.
    //  An entry whose unseen ground holds an exit you have not seen yet (one the game has sent,
    //  standing on ground you have not seen) adds "leads to a new exit", without saying where;
    //  one that holds something the game marks for your quest, not seen yet, adds "leads to
    //  something for your quest", without saying what.

    private const float RevealDisc = (float)(Math.PI * RevealCells * RevealCells);   // ~11,300 cells
    private int[] _uxStamp, _uxWalk;
    private int _uxGen;
    private List<ScanItem> _uxCache;
    private long _uxCacheMs = -100000;
    private Vector2 _uxCachePos = new Vector2(-1000, -1000);

    private int[] _uxToExit;

    private List<ScanItem> UnexploredList(Vector2 p)
    {
        if (_grid == null || _seen == null) return new List<ScanItem>();
        long now = Environment.TickCount64;
        if (_uxCache != null && now - _uxCacheMs < 1500 && (p - _uxCachePos).Length() < 10) return _uxCache;

        int n = _gridW * _gridH;
        if (_uxStamp == null || _uxStamp.Length != n) { _uxStamp = new int[n]; _uxGen = 0; }

        // 1. The seen ground reachable from the player, and its edges with unseen ground.
        int seenGen = ++_uxGen;
        var edges = new List<(int Seen, int Unseen)>();
        var queue = new Queue<int>();
        int sx = (int)p.X, sy = (int)p.Y;
        if (!Passable(sx, sy)) { var w = NearestPassable(sx, sy, 4); if (w == null) return new List<ScanItem>(); (sx, sy) = w.Value; }
        int start = sy * _gridW + sx;
        _uxStamp[start] = seenGen;
        if (_uxWalk == null || _uxWalk.Length != n) _uxWalk = new int[n];
        _uxWalk[start] = 0;
        queue.Enqueue(start);
        int visited = 0;
        while (queue.Count > 0 && visited++ < 3_000_000)
        {
            int cur = queue.Dequeue();
            int cx = cur % _gridW, cy = cur / _gridW;
            foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1) })
            {
                if (!Passable(nx, ny)) continue;
                int ni = ny * _gridW + nx;
                if (!_seen[ni]) { edges.Add((cur, ni)); continue; }
                if (_uxStamp[ni] == seenGen) continue;
                _uxStamp[ni] = seenGen;
                _uxWalk[ni] = _uxWalk[cur] + 1;
                queue.Enqueue(ni);
            }
        }

        // Exits standing on ground you have not seen yet.
        // One you know from before is named; the message was for new ones only and so was never
        // heard on a second visit (asked for 29 Dec 2026).
        var newExits = new List<(int Cell, string Known)>();
        string areaKey = AreaKey();
        var exitPlaces = AreaExits().Values.ToList();
        if (_instance != null) exitPlaces.AddRange(_instance.Places.Values.Where(v => v.Cat == Cat.Exits).Select(v => (v.Pos, v.Label)));
        foreach (var (pos, exitName) in exitPlaces)
        {
            string known = _knownPlaces.Contains(areaKey, "exit", exitName) ? exitName : null;
            var c = NearestPassable((int)pos.X, (int)pos.Y, 8);
            if (c == null) continue;
            int ci = c.Value.Item2 * _gridW + c.Value.Item1;
            if (ci >= 0 && ci < n && !_seen[ci]) newExits.Add((ci, known));
        }

        // Quest things standing on ground you have not seen yet (not known from before either).
        var newQuest = new List<int>();
        foreach (Entity e in Entities())
        {
            if (Try(() => e.Type, EntityType.Error) == EntityType.Monster || Category(e) != Cat.Quest) continue;
            if (_knownPlaces.Contains(areaKey, "quest", NameOf(e, _ => null))) continue;   // listed already
            Vector2 qp = Try(() => e.GridPosNum, Vector2.Zero);
            if (qp == Vector2.Zero) continue;
            var c = NearestPassable((int)qp.X, (int)qp.Y, 8);
            if (c == null) continue;
            int ci = c.Value.Item2 * _gridW + c.Value.Item1;
            if (ci >= 0 && ci < n && !_seen[ci]) newQuest.Add(ci);
        }

        // A trial's door or plaque standing on ground you have not seen: "leads to the Trial of
        // Ascendancy", as for exits and your quest (asked for 29 Nov 2026).
        var newTrial = new List<int>();
        var trialPlaces = Entities().Where(e => TrialPlace && !SecretDoorShut(e) && (LabObject(e) is LabKind.Door or LabKind.Plaque)).Select(e => Try(() => e.GridPosNum, Vector2.Zero))
            .Concat(_trialSpots.Values.Select(v => v.Pos)).ToList();
        foreach (Vector2 tp in trialPlaces)
        {
            if (tp == Vector2.Zero) continue;
            var c = NearestPassable((int)tp.X, (int)tp.Y, 8);
            if (c == null) continue;
            int ci = c.Value.Item2 * _gridW + c.Value.Item1;
            if (ci >= 0 && ci < n && !_seen[ci]) newTrial.Add(ci);
        }

        // 2. Each unseen region behind those edges: its size, and how far it reaches from its edge.
        var regionOf = new Dictionary<int, int>();          // unseen cell -> region id
        var regions = new List<(int Size, float Reach, bool Capped)>();
        var regionExits = new List<List<string>>();           // their names, null for a new one
        var regionHasQuest = new List<bool>();
        var regionHasTrial = new List<bool>();
        foreach (var (_, unseen) in edges)
        {
            if (regionOf.ContainsKey(unseen) || _uxStamp[unseen] > seenGen) continue;
            int id = regions.Count;
            int gen = ++_uxGen;
            int ex = unseen % _gridW, ey = unseen / _gridW;
            int size = 0;
            float reach = 0;
            queue.Clear();
            _uxStamp[unseen] = gen;
            queue.Enqueue(unseen);
            // No cap: each unseen region is measured once, so the total is at most the map.
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                size++;
                int cx = cur % _gridW, cy = cur / _gridW;
                float d = (float)Math.Sqrt((cx - ex) * (cx - ex) + (cy - ey) * (cy - ey));
                if (d > reach) reach = d;
                foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1) })
                {
                    if (!Passable(nx, ny)) continue;
                    int ni = ny * _gridW + nx;
                    if (_seen[ni] || _uxStamp[ni] == gen) continue;
                    _uxStamp[ni] = gen;
                    queue.Enqueue(ni);
                }
            }
            regions.Add((size, reach, false));
            regionExits.Add(newExits.Where(c => _uxStamp[c.Cell] == gen).Select(c => c.Known).Distinct().ToList());
            regionHasQuest.Add(newQuest.Any(c => _uxStamp[c] == gen));
            regionHasTrial.Add(newTrial.Any(c => _uxStamp[c] == gen));
            // Every edge cell of this region belongs to it.
            foreach (var (_, u) in edges)
                if (_uxStamp[u] == gen) regionOf[u] = id;
        }

        // How far each unseen cell is from a new exit, through unseen ground: ground that hangs together
        // with an exit may have its nearest edge on the side away from it ("leads to a new exit, up
        // right", then "up left" a second later, 30 Dec 2026).
        int exitGen = ++_uxGen;
        if (newExits.Any(x => x.Known == null))
        {
            if (_uxToExit == null || _uxToExit.Length != n) _uxToExit = new int[n];
            queue.Clear();
            foreach (var (cell, _) in newExits.Where(x => x.Known == null))
                if (_uxStamp[cell] != exitGen) { _uxStamp[cell] = exitGen; _uxToExit[cell] = 0; queue.Enqueue(cell); }
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                int cx = cur % _gridW, cy = cur / _gridW;
                foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1) })
                {
                    if (!Passable(nx, ny)) continue;
                    int ni = ny * _gridW + nx;
                    if (_seen[ni] || _uxStamp[ni] == exitGen) continue;
                    _uxStamp[ni] = exitGen;
                    _uxToExit[ni] = _uxToExit[cur] + 1;
                    queue.Enqueue(ni);
                }
            }
        }

        // 3. One entry per stretch: edge cells of a region at least 30 cells apart, nearest first.
        var entries = new List<(int Rank, float Dist, ScanItem Item)>();
        var reps = new List<(int Region, Vector2 At)>();
        foreach (var (seenCell, unseen) in edges.OrderBy(e => DistSq(e.Seen, p)))
        {
            if (!regionOf.TryGetValue(unseen, out int id)) continue;
            var at = new Vector2(unseen % _gridW + 0.5f, unseen / _gridW + 0.5f);
            if (reps.Any(r => r.Region == id && (r.At - at).Length() < 30)) continue;
            reps.Add((id, at));

            var (size, reach, capped) = regions[id];
            int rank;
            string label;
            if (!capped && reach <= RevealCells && size < RevealDisc) { rank = 3; label = T("Unexplored nook", "Rincón sin explorar"); }
            else if (!capped && size < 2 * RevealDisc) { rank = 2; label = T("Small unexplored ground", "Terreno pequeño sin explorar"); }
            else if (capped || size >= 10 * RevealDisc) { rank = 0; label = T("Large unexplored ground", "Terreno grande sin explorar"); }
            else { rank = 1; label = T("Unexplored ground", "Terreno sin explorar"); }
            bool newExit = regionExits[id].Contains(null);
            var knownExits = regionExits[id].Where(x => x != null).ToList();
            if (knownExits.Count > 0) { string to = JoinAnd(knownExits); label += T($", leads to {to}", $", lleva a {to}"); }
            if (newExit && regionHasQuest[id]) label += T(", leads to a new exit and something for your quest", ", lleva a una salida nueva y a algo de tu misión");
            else if (newExit) label += T(", leads to a new exit", ", lleva a una salida nueva");
            else if (regionHasQuest[id]) label += T(", leads to something for your quest", ", lleva a algo de tu misión");
            if (regionHasTrial[id]) label += T(", leads to the Trial of Ascendancy", ", lleva a la Prueba de Ascendencia");

            // Counted in steps to the side and straight, a slanting way is up to 1.4 times as long.
            float walk = Math.Max((at - p).Length(), _uxWalk[seenCell] * 0.8f);
            entries.Add((rank, (at - p).Length(), new ScanItem { Pos = at, Label = label, Cat = Cat.Unexplored, Walk = walk, Rank = rank, ToExit = newExit && _uxStamp[unseen] == exitGen ? _uxToExit[unseen] * 0.8f : -1f }));
            if (entries.Count >= 120) break;
        }
        var byExit = entries.Where(e => e.Item.ToExit >= 0f).OrderBy(e => e.Item.Walk + e.Item.ToExit).FirstOrDefault().Item;
        entries = entries.Take(30).ToList();

        _uxCache = entries.OrderBy(e => e.Rank).ThenBy(e => e.Dist).Take(20).Select(e => e.Item).ToList();
        if (byExit != null && !_uxCache.Contains(byExit)) _uxCache.Add(byExit);
        _uxCacheMs = now;
        _uxCachePos = p;
        return _uxCache;
    }

    private float DistSq(int cell, Vector2 p)
    {
        float dx = cell % _gridW - p.X, dy = cell / _gridW - p.Y;
        return dx * dx + dy * dy;
    }

    // ---- Covens of Umbra (3.30; "Augury" in the game's files, checked 21 Nov 2026) ----
    //   Coven's Cauldron  Metadata/Terrain/Leagues/Augury/Objects/AuguryCardObject: guarded by
    //                     the coven (not targetable) until it is beaten; then a Fate card is
    //                     chosen at it (state card_chosen).
    //   Boss cauldron     .../AuguryBossObject: invokes the Fates on the area's boss.
    //   Wickerman         .../EffigyObject, in town: holds the Viscera.
    public enum CovenKind { None, Cauldron, BossCauldron, Wickerman }

    /// <summary>True when a Coven's Cauldron or the boss cauldron is within the given cells.</summary>
    public bool NearCovenCauldron(float cells)
    {
        Vector2 p = PlayerGrid();
        if (p.X < 0) return false;
        foreach (Entity e in Entities())
        {
            if (Try(() => e.Type, EntityType.Error) != EntityType.IngameIcon) continue;
            var k = CovenObject(e);
            if (k != CovenKind.Cauldron && k != CovenKind.BossCauldron) continue;
            if ((Try(() => e.GridPosNum, new Vector2(-9999, -9999)) - p).Length() <= cells) return true;
        }
        return false;
    }

    public static CovenKind CovenObject(Entity e)
    {
        string path = Try(() => e.Path, "") ?? "";
        if (path.IndexOf("/Leagues/Augury/Objects/", StringComparison.OrdinalIgnoreCase) < 0) return CovenKind.None;
        if (path.EndsWith("AuguryCardObject", StringComparison.OrdinalIgnoreCase)) return CovenKind.Cauldron;
        if (path.EndsWith("AuguryBossObject", StringComparison.OrdinalIgnoreCase)) return CovenKind.BossCauldron;
        if (path.EndsWith("EffigyObject", StringComparison.OrdinalIgnoreCase)) return CovenKind.Wickerman;
        return CovenKind.None;
    }

    private static int StateValue(Entity e, string name) =>
        Try(() => (int)(e.GetComponent<StateMachine>()?.States?.FirstOrDefault(s => s.Name == name)?.Value ?? -1), -1);

    // "Coven's Cauldron, guarded by the coven", "Coven's Cauldron, Fate chosen".
    /// <summary>A boss cauldron within `cells` can still be used, and its boss is still held.</summary>
    public bool BossCauldronWaits(float cells)
    {
        Vector2 p = PlayerGrid();
        bool cauldron = false, held = false;
        foreach (Entity e in Entities())
        {
            if (Try(() => (e.GridPosNum - p).Length(), 1e9f) > cells + 60f) continue;
            if (CovenObject(e) == CovenKind.BossCauldron && Try(() => e.IsTargetable, false)) cauldron = true;
            else if (Try(() => e.Type, EntityType.Error) == EntityType.Monster && Try(() => e.GetComponent<Buffs>()?.BuffsList?.Any(b => b.Name == "augury_boss_frozen") ?? false, false)) held = true;
        }
        return cauldron && held;
    }

    private static string CovenState(Entity e, CovenKind kind)
    {
        if (kind != CovenKind.Cauldron) return "";
        if (StateValue(e, "card_chosen") > 0) return T(", Fate chosen", ", Destino elegido");
        if (!Try(() => e.GetComponent<Targetable>()?.isTargetable ?? true, true)) return T(", guarded by the coven", ", custodiado por el aquelarre");
        return T(", choose a Fate", ", elige un Destino");
    }

    public static string NameOf(Entity e, Func<Entity, string> itemName)
    {
        try
        {
            if (IsMapDevice(e)) return T("Map device", "Dispositivo de mapas");
            LabKind lab = LabObject(e);
            if (lab != LabKind.None && lab != LabKind.Other)
            {
                string ln = LabName(e, lab);
                if (ln.Length > 0) return ln;
            }
            switch (CovenObject(e))
            {
                case CovenKind.Cauldron:
                    string cn = e.RenderName;
                    return string.IsNullOrWhiteSpace(cn) ? T("Coven's Cauldron", "Caldero del aquelarre") : cn;
                case CovenKind.BossCauldron: return T("Boss cauldron, invokes the Fates", "Caldero del jefe, invoca los Destinos");
                case CovenKind.Wickerman: return T("Wickerman", "Hombre de mimbre");
            }
            if (e.Type == EntityType.WorldItem)
            {
                string n = itemName(e);
                if (!string.IsNullOrEmpty(n)) return n;
            }
            string r = e.RenderName;
            // An exit to a Labyrinth chamber says what its name means ("Basilica Annex, a dead end").
            if (!string.IsNullOrWhiteSpace(r) && e.Type == EntityType.AreaTransition && ChamberMeaning(r) is string cm && cm.Length > 0) return r + ", " + cm;
            if (!string.IsNullOrWhiteSpace(r)) return r;
            // An exit the game gives no name ("AreaTransition", "WaterCaveAreaTransition").
            if (e.Type == EntityType.AreaTransition) return T("Passage", "Paso");
            if (e.Type == EntityType.IngameIcon)
            {
                // "AuguryEncounter" -> "Augury Encounter"
                string icon = Try(() => e.GetComponent<MinimapIcon>()?.Name, "") ?? "";
                if (icon.Length > 0) return System.Text.RegularExpressions.Regex.Replace(icon, "(?<=[a-z])(?=[A-Z])", " ");
            }
            string path = e.Path ?? "";
            int i = path.LastIndexOf('/');
            return i >= 0 ? path.Substring(i + 1) : path;
        }
        catch { return T("Unknown", "Desconocido"); }
    }

    /// <summary>The game's names for its modifiers ("Hasted", "Extra Fire Damage"), by id, set once
    /// from its Mods table (PoE1AccessCore); empty names are the hidden ones.</summary>
    public static Dictionary<string, string> MonsterModNames;
    private static readonly HashSet<string> _modsLogged = new HashSet<string>();

    /// <summary>A magic, rare or boss enemy's modifiers as the game shows them under its life bar
    /// ("Hasted, Extra Fire Damage"), or "".</summary>
    private static string MonsterMods(Entity e)
    {
        if (MonsterModNames == null || e == null) return "";
        var ids = Try(() => e.GetComponent<ObjectMagicProperties>()?.Mods, null);
        if (ids == null || ids.Count == 0) return "";
        var names = new List<string>();
        foreach (string id in ids)
            if (id != null && MonsterModNames.TryGetValue(id, out string n) && n.Length > 0 && !names.Contains(n)) names.Add(n);
        // The first monster with each set of modifiers is logged, ids and names, to check them.
        string key = string.Join(",", ids);
        if (_modsLogged.Count < 60 && _modsLogged.Add(key))
            PluginLog.Write("Monster mods: " + Try(() => e.RenderName, "?") + " | " + key + " -> " + string.Join(", ", names));
        return string.Join(", ", names);
    }

    /// <summary>A door's or lever's state: ", locked, a lever opens it", ", open", ", not pulled",
    /// ", pulled"; "" for anything else. A trial's way on depends on them (the Lower Prison's
    /// Locked Door opens with a lever further in; 30 Nov 2026 nothing said which was which).</summary>
    private static string ObjectState(Entity e)
    {
        if (e == null || Try(() => e.Type, EntityType.Error) == EntityType.Monster) return "";
        // A spike trap: "open" and "closed" said nothing of the danger. Its Transitionable is 2
        // while the spikes are out.
        if (LabObject(e) == LabKind.Trap)
        {
            if ((Try(() => e.Path, "") ?? "").IndexOf("Spike", StringComparison.OrdinalIgnoreCase) < 0) return "";
            var tr = Try(() => e.GetComponent<Transitionable>(), null);
            if (tr == null || tr.Address == 0) return "";
            return Try(() => tr.Flag1, 1) >= 2 ? T(", spikes out", ", pinchos fuera") : T(", spikes in", ", pinchos dentro");
        }
        var block = Try(() => e.GetComponent<TriggerableBlockage>(), null);
        if (block != null && block.Address != 0)
        {
            if (!Try(() => block.IsClosed, false)) return T(", open", ", abierta");
            string name = Try(() => e.RenderName, "") ?? "";
            return name.IndexOf("Locked", StringComparison.OrdinalIgnoreCase) >= 0 ? T(", locked, a lever opens it", ", cerrada con llave, la abre una palanca") : T(", closed", ", cerrada");
        }
        if (LabObject(e) == LabKind.Lever)
            return Try(() => e.IsTargetable, true) ? T(", not pulled", ", sin accionar") : T(", pulled", ", accionada");
        return "";
    }

    private static string Describe(Entity e, Func<Entity, string> itemName)
    {
        string name = NameOf(e, itemName);
        try
        {
            var coven = CovenObject(e);
            if (coven != CovenKind.None) return name + CovenState(e, coven);
            if (e.Type == EntityType.Player)
            {
                var pc = e.GetComponent<Player>();
                int level = pc?.Level ?? 0;
                string who = pc?.PlayerName;
                if (string.IsNullOrWhiteSpace(who)) who = name;
                return who + (level > 0 ? T($", level {level}", $", nivel {level}") : "");
            }
            if (e.Type == EntityType.Monster)
            {
                string rar = e.Rarity switch
                {
                    MonsterRarity.Magic => T($"magic {name}", $"{name} mágico"),
                    MonsterRarity.Rare => T($"rare {name}", $"{name} raro"),
                    MonsterRarity.Unique => T($"boss {name}", $"jefe {name}"),
                    _ => name,
                };
                if (DormantState(e).Dormant) rar += T(", inactive", ", inactivo");
                if (ReviversNamed && IsReviver(e)) rar += T(", reviver", ", resucitador");
                string mm = e.Rarity != MonsterRarity.White ? MonsterMods(e) : "";
                return mm.Length > 0 ? rar + ": " + mm : rar;
            }
            if (e.Type == EntityType.Npc && (e.GetComponent<NPC>()?.HasIconOverhead ?? false))
                return T($"{name}, has a quest", $"{name}, con misión");
        }
        catch { }
        return name + ObjectState(e);
    }

    /// <summary>Scanner step. dCat: -1/+1 change category; dItem: -1/+1 move in it.</summary>
    public void Scan(int dCat, int dItem, long now, Func<Entity, string> itemName)
    {
        Vector2 p = PlayerGrid();
        if (_grid == null || p.X < 0) { _say(T("No map yet", "Aún no hay mapa")); return; }

        // After ten quiet seconds the next flick starts again from the nearest entry.
        if (now - _lastScanMs > 10000) _scanIndex = -1;
        _lastScanMs = now;

        bool catChanged = false;
        if (dCat != 0)
        {
            for (int tries = 0; tries < Order.Length; tries++)
            {
                _catIndex = ((_catIndex + dCat) % Order.Length + Order.Length) % Order.Length;
                if (List(Order[_catIndex], p).Count > 0) break;
            }
            _scanIndex = -1;
            catChanged = true;
        }

        var list = List(Order[_catIndex], p);
        if (list.Count == 0) { _say(T($"{CatName(Order[_catIndex])}, none", $"{CatName(Order[_catIndex])}, ninguno")); _scanChoice = null; return; }

        if (dItem != 0 || _scanIndex < 0)
            _scanIndex = _scanIndex < 0 ? 0 : ((_scanIndex + dItem) % list.Count + list.Count) % list.Count;
        if (_scanIndex >= list.Count) _scanIndex = 0;

        _scanChoice = list[_scanIndex];
        string named = Describe(_scanChoice, itemName);
        string text = named + DoorHint(_scanChoice, named, p, now) + QuestNote(_scanChoice) + ", " + RouteText(p, PosOf(_scanChoice));
        // "1 of 3": so it is known there are more (an exit found earlier is often not the nearest).
        if (list.Count > 1) text += ", " + T($"{_scanIndex + 1} of {list.Count}", $"{_scanIndex + 1} de {list.Count}");
        if (catChanged) text = T($"{CatName(Order[_catIndex])}. {text}", $"{CatName(Order[_catIndex])}. {text}");
        SayName(text);
        // Guide without confirming (as in Poe2Access, asked for 1 Dec 2026): the beacon starts on
        // whatever the scanner names, with nothing more said; the next flick moves it.
        if (GuideWithoutConfirming) StartGuide(itemName, true);
    }

    public bool GuideWithoutConfirming;

    /// <summary>Where the scanner's choice is now.</summary>
    public bool SayChoice(Func<Entity, string> itemName)
    {
        if (_scanChoice == null) return false;
        Vector2 p = PlayerGrid();
        if (!StillThere(_scanChoice)) { _say(T($"{NameOf(_scanChoice, itemName)} is gone", $"{NameOf(_scanChoice, itemName)} ya no está")); _scanChoice = null; return true; }
        SayName(Describe(_scanChoice, itemName) + QuestNote(_scanChoice) + ", " + RouteText(p, PosOf(_scanChoice)));
        return true;
    }

    // ===================================================================
    // Guide beacon
    // ===================================================================

    private ScanItem _guideTarget;
    private Vector2 _guideLastPos;
    private string _guideName = "";
    private List<(int X, int Y)> _guidePath;
    private long _guidePathMs;
    private long _nextChimeMs;
    private Func<Entity, string> _guideItemName;
    private Cat _guideCat = Cat.None;

    public bool Guiding => _guideTarget != null;

    // ---- Turn prompts while guiding (Poe2Access route-following rules) ----
    //  * "Now up, 5" about half a second before each turn, at your walking pace, never before
    //    half of the current leg has been walked;
    //  * if the way changes without a prompt (re-plan, a short-cut), the new leg is said;
    //  * "Off the route" when the way left has grown by five steps.
    private Vector2 _legEnd = new Vector2(-1, -1);
    private float _legStartLen;
    private bool _legPrompted;
    private Vector2 _saidAheadEnd = new Vector2(-9999, -9999);   // a leg already said with the short one before it
    private const float ShortLegCells = 12f;   // four steps, about half a second's walk (legs under 5 cells are folded away)
    private string _lastPromptDir = "";
    private Vector2 _lastPromptWay;
    private long _lastPromptMs;

    // ---- Getting on (30 Dec 2026) ----
    // Until now you were told of a wrong way once the way left had grown by five steps, two seconds
    // after the last word at the soonest: ten to fifteen steps of running, and never when a wall
    // held you. A player who does only what is said walked up to six times the way for it, and in the
    // logs it came 1.3 s after a new way was told, or every 7 s while the player stood still. Now,
    // every half second: has the way left become shorter by a quarter of what you walked? Not
    // counted while what was just said is still being heard and done, nor in a fight.
    private long _gainMs, _gainPathMs;
    private float _gainLeft;
    private Vector2 _gainPos, _gainPathPos;
    private const int GainMs = 500, HeldMs = 800;

    /// <summary>A way worked out anew. A short one is said with the one after it: heard alone, "down
    /// right, 2" was run on for fifteen steps before the next word could turn you.</summary>
    private void SayWay(long now, Leg way)
    {
        Leg after = null;
        if (way.Len < Math.Max(ShortLegCells, _speed * _heedMs / 1000f) && (_guideLastPos - way.End).Length() > ArriveCells) after = WayFrom(way.End);
        if (after != null && after.Dir != way.Dir)
        {
            SayTurn(T($"Now {way.Dir}, {Steps(way.Len)}, then {after.Dir}, {Steps(after.Len)}",
                   $"Ahora {way.Dir}, {Steps(way.Len)}, luego {after.Dir}, {Steps(after.Len)}"));
            Told(now, way.Dir, way.Way);
            _saidAheadEnd = after.End;
            _lastPromptDir = after.Dir;
            _lastPromptWay = after.Way;
            return;
        }
        float len = way.Len + (after?.Len ?? 0f);
        SayTurn(T($"Now {way.Dir}, {Steps(len)}", $"Ahora {way.Dir}, {Steps(len)}"));
        Told(now, way.Dir, way.Way);
    }

    private Leg NotGettingOn(long now, Vector2 p, float left, bool naming, int nearest)
    {
        bool hearing = naming || now - _lastPromptMs < _heedMs + 250 || now >= _nameFromMs && now - _nameFromMs < _nameHoldMs + _heedMs;
        // Worked out another way round: the way left is another, not longer by your doing.
        bool other = _gainPathMs != _guidePathMs && left > _gainLeft + 6f + 1.5f * (p - _gainPathPos).Length();
        if (_gainPathMs != _guidePathMs) { _gainPathMs = _guidePathMs; _gainPathPos = p; }
        if (hearing || other || InDanger || _gainMs == 0 || _guideCat is Cat.Enemies or Cat.Players)
        {
            (_gainMs, _gainLeft, _gainPos) = (now, left, p);
            return null;
        }
        long took = now - _gainMs;
        if (took < GainMs) return null;
        float walked = (p - _gainPos).Length(), gained = _gainLeft - left;
        bool held = walked < 4f && LeftStick.Length() > 0.5f;
        if (held && took < HeldMs) return null;
        (_gainMs, _gainLeft, _gainPos) = (now, left, p);
        if (held)
        {
            // Around the corner first, however short that is: it is left out of the turns.
            var (aim, _) = NextLeg(p, _guidePath, nearest);
            if ((aim - p).Length() < 1f) return null;
            Vector2 way = ScreenDir(p, aim);
            return new Leg { Dir = DirName(way), Way = way, Start = p, End = aim, Len = Math.Max(3f, (aim - p).Length()) };
        }
        return walked >= 6f && gained < walked * 0.25f ? WayFrom(HeardAt(p)) : null;
    }

    private void ResetPrompts()
    {
        _legEnd = new Vector2(-1, -1);
        _legPrompted = false;
        _saidAheadEnd = new Vector2(-9999, -9999);
        _lastPromptDir = "";
        _heedFromMs = 0;
        _lastPromptWay = Vector2.Zero;
        _gainMs = 0;
    }

    // The route as legs: stretches that go one way. The route is first drawn with as few straight
    // lines as stay within a step of it, so the small steps of a slanting way or a bend around
    // a corner are not turns; a stretch turning less than 30 degrees, or shorter than three
    // steps, belongs to the one before. A leg's end is a fixed place on the ground, so a turn is
    // announced once. (Until 29 Dec 2026 the route was cut every 4 cells and each piece named:
    // a way between "up" and "up left" gave "Now up left, 1", "Now up, 7", "Now up left, 3"; of
    // 3,295 turns said in the logs, 1,206 came less than a second after the one before.)
    private sealed class Leg
    {
        public string Dir;
        public Vector2 Way;      // the same, as a unit vector on the screen
        public Vector2 Start, End;
        public int EndIdx;
        public float Len;
    }

    private const float LegSlack = 3f;        // cells a straight line may lie from the route
    private const float LegMin = 9f;          // three steps
    private const float SameWay = 0.866f;     // within 30 degrees

    private List<Leg> BuildLegs(List<(int X, int Y)> path)
    {
        var legs = new List<Leg>();
        if (path == null || path.Count < 2) return legs;
        var keep = new List<int> { 0 };
        Straighten(path, 0, path.Count - 1, keep);

        Leg Make(Vector2 from, Vector2 to, int endIdx, float len)
        {
            Vector2 way = ScreenDir(from, to);
            return new Leg { Dir = DirName(way), Way = way, Start = from, End = to, EndIdx = endIdx, Len = len };
        }
        for (int i = 1; i < keep.Count; i++)
        {
            var a = new Vector2(path[keep[i - 1]].X, path[keep[i - 1]].Y);
            var b = new Vector2(path[keep[i]].X, path[keep[i]].Y);
            legs.Add(Make(a, b, keep[i], (b - a).Length()));
        }
        // The smallest stretch goes into a neighbour first, until every turn left is a real one.
        while (legs.Count > 1)
        {
            int join = -1;
            float least = float.MaxValue;
            for (int i = 0; i < legs.Count; i++)
                if (legs[i].Len < LegMin && legs[i].Len < least) { least = legs[i].Len; join = i; }
            if (join > 0 && (join == legs.Count - 1 || Vector2.Dot(legs[join - 1].Way, legs[join].Way) >= Vector2.Dot(legs[join].Way, legs[join + 1].Way))) join--;
            if (join < 0)
                for (int i = 0; i + 1 < legs.Count && join < 0; i++)
                    if (legs[i].Dir == legs[i + 1].Dir || Vector2.Dot(legs[i].Way, legs[i + 1].Way) > SameWay) join = i;
            if (join < 0) break;
            legs[join] = Make(legs[join].Start, legs[join + 1].End, legs[join + 1].EndIdx, legs[join].Len + legs[join + 1].Len);
            legs.RemoveAt(join + 1);
        }
        return legs;
    }

    // The points of the route its straight lines need (Douglas and Peucker), without the first.
    private static void Straighten(List<(int X, int Y)> path, int from, int to, List<int> keep)
    {
        var stack = new Stack<(int, int)>();
        stack.Push((from, to));
        while (stack.Count > 0)
        {
            var (s, e) = stack.Pop();
            var a = new Vector2(path[s].X, path[s].Y);
            Vector2 d = new Vector2(path[e].X, path[e].Y) - a;
            float len = d.Length(), worst = 0;
            int at = -1;
            for (int i = s + 1; i < e; i++)
            {
                Vector2 v = new Vector2(path[i].X, path[i].Y) - a;
                float off = len < 0.5f ? v.Length() : Math.Abs(v.X * d.Y - v.Y * d.X) / len;
                if (off > worst) { worst = off; at = i; }
            }
            if (at < 0 || worst <= LegSlack) { keep.Add(e); continue; }
            stack.Push((at, e));
            stack.Push((s, at));
        }
    }

    private List<Leg> _guideLegs;
    private float _guideGap;
    private const float ArriveCells = 13f;

    // ---- Heard in time (29 Dec 2026: "it sometimes tells you to go back because you went too fast") ----
    // A direction is said, heard and answered in about a second, in which you walk ten steps. Turns
    // were told half a second ahead, and one passed was told from where you had been: each came too
    // late, and the next called you back. So a turn is told that second ahead, and what is told late
    // is worked out from where you will be when you have heard it.
    private float _heedMs = 900f;              // from a direction said to your stick turning, as you play
    private long _heedFromMs;
    private Vector2 _heedWay, _velocity;

    private void Told(long now, string dir, Vector2 way)
    {
        _timeTurns++;
        // Measured only where the direction asks for another way than you are pushing.
        bool turn = LeftStick.Length() > 0.5f && Vector2.Dot(Vector2.Normalize(LeftStick), way) < 0.5f;
        _heedFromMs = turn ? now : 0;
        _heedWay = way;
        _lastPromptDir = dir;
        _lastPromptWay = way;
        _lastPromptMs = now;
    }

    private void MeasureHeed(long now)
    {
        if (_heedFromMs == 0) return;
        long took = now - _heedFromMs;
        if (took > 2500) { _heedFromMs = 0; return; }
        if (LeftStick.Length() < 0.5f || Vector2.Dot(Vector2.Normalize(LeftStick), _heedWay) < 0.85f) return;
        _heedFromMs = 0;
        if (took > 250) _heedMs = Math.Clamp(_heedMs * 0.8f + took * 0.2f, 600f, 1400f);
    }

    /// <summary>Where you will be when you have heard what is said now, going on as you do.</summary>
    private Vector2 HeardAt(Vector2 p)
    {
        float far = Math.Min(60f, _velocity.Length() * _heedMs / 1000f);
        if (far < 3f) return p;
        Vector2 step = Vector2.Normalize(_velocity), at = p;
        for (float d = 1f; d <= far; d += 1f)
        {
            Vector2 q = p + step * d;
            if (!Passable((int)q.X, (int)q.Y)) break;
            at = q;
        }
        return at;
    }

    /// <summary>The way on from there: its first stretch, or null when none is found.</summary>
    private Leg WayFrom(Vector2 at)
    {
        var path = FindPath(at, _guideLastPos);
        var legs = path == null ? null : BuildLegs(path);
        return legs != null && legs.Count > 0 ? legs[0] : null;
    }

    // ---- The name first ----
    // A place's name and its way are heard out before the turns to it: with the guide starting as you
    // move through the scanner, "Now up, 9" came 4 ms after "Boulder, 22 steps..." and cut it off
    // (29 Dec 2026). A turn due meanwhile is not kept: it is worked out from where you are then.
    private string _nameSaid;                  // said since the last look, its time not begun yet
    private long _nameFromMs, _nameHoldMs;

    private void SayName(string text) { _nameSaid = text; _say(text); }

    /// <summary>About how long a line takes to say, for a brisk voice; a slower one is not cut off either (SayTurn).</summary>
    internal static long NameMs(string text) => Math.Clamp((text ?? "").Length * 40L, 800L, 3000L);

    private bool NameBeingSaid(long now)
    {
        if (_nameSaid != null) { _nameFromMs = now; _nameHoldMs = NameMs(_nameSaid); _nameSaid = null; }
        return now >= _nameFromMs && now - _nameFromMs < _nameHoldMs;
    }

    // A slow voice may still be at the name: the first turn after it waits its turn.
    private bool NameMayGoOn(long now) => now >= _nameFromMs && now - _nameFromMs < _nameHoldMs * 5 / 2;

    private void RoutePrompt(long now, Vector2 p, int nearest)
    {
        bool naming = NameBeingSaid(now) && _run == null;     // among spikes the way out comes first
        _turnWaits = _run == null && NameMayGoOn(now);
        // Among spikes the times are the spikes' own (Spikes.cs), as they were tried out there.
        bool open = _run == null && !BySpikes(p, 70f);
        if (open) MeasureHeed(now);
        if (_guideLegs == null || _guideLegs.Count == 0) return;

        // The leg you are on: the first whose end lies ahead of your place on the route.
        int k = _guideLegs.FindIndex(l => l.EndIdx > nearest);
        if (k < 0) return;
        Leg leg = _guideLegs[k];

        float toTurn = PathLength(_guidePath.GetRange(nearest, leg.EndIdx - nearest + 1));

        // Not getting on: said at once, with the way to go from where you will hear it.
        float left = PathLength(_guidePath, nearest);
        if (open && NotGettingOn(now, p, left, naming, nearest) is Leg way)
        {
            _legEnd = leg.End;
            _legStartLen = toTurn;
            _legPrompted = false;
            SayWay(now, way);
            return;
        }

        // A different leg than before (passed a turn, or the route was re-planned).
        if ((leg.End - _legEnd).Length() > 6f)
        {
            bool first = _legEnd.X < 0;
            _legEnd = leg.End;
            _legStartLen = toTurn;
            _legPrompted = false;

            if (first)
            {
                _lastPromptDir = leg.Dir;
                _lastPromptWay = leg.Way;
            }
        }
        if (naming) return;
        // The way is now another than the one last told (the turn was passed unannounced, or the
        // route worked out anew): said once it is clearly another and worth three steps.
        if (!_legPrompted && _lastPromptWay != Vector2.Zero && leg.Dir != _lastPromptDir && Vector2.Dot(leg.Way, _lastPromptWay) < SameWay &&
            now - _lastPromptMs > (InDanger ? 3000 : open ? Math.Max(1500, _heedMs + 700) : 1500) && toTurn >= LegMin)   // you move about in a fight
        {
            {
                // Not announced before the turn: say it now.
                // From where you will hear it; the way you are going may be right again by then.
                Leg then = leg;
                float thenLen = toTurn;
                if (open)
                {
                    Vector2 at = HeardAt(p);
                    if ((at - p).Length() >= 3f && WayFrom(at) is Leg w) { then = w; thenLen = w.Len; }
                }
                Vector2 going = _velocity.Length() > 5f ? ScreenDir(p, p + _velocity) : Vector2.Zero;
                if (open && going != Vector2.Zero && Vector2.Dot(going, then.Way) > SameWay)
                {
                    _lastPromptDir = then.Dir;
                    _lastPromptWay = then.Way;
                    return;
                }
                if (open && then != leg) { SayWay(now, then); return; }
                SayTurn(T($"Now {then.Dir}, {Steps(thenLen)}", $"Ahora {then.Dir}, {Steps(thenLen)}"));
                Told(now, then.Dir, then.Way);
                return;
            }
        }

        // About half a second before the turn (never before half the leg is walked): the next leg.
        if (_legPrompted || k + 1 >= _guideLegs.Count) return;
        float lead = Math.Max(3f, _speed * (open ? _heedMs / 1000f : 0.5f));
        // Among spikes a turn half a second early is another trap: timed by how fast you answer.
        bool bySpikes = _run != null || BySpikes(p);
        if (_run != null && now - _wayMs < WayGapMs) return;      // "Go up" is heard out first
        if (bySpikes) lead = Math.Max(3f, _runSpeed * (_goLagMs + HearWayMs) / 1000f);
        if (_run != null && !_goSeen && now - _ranAtMs < toTurn / _runSpeed * 1000f) return;      // not set off yet
        if (toTurn > lead || _run == null && !open && toTurn > _legStartLen / 2) return;
        // The way told last is heard and taken first; a stretch short of that was told with the one before.
        if (open && now >= _lastPromptMs && now - _lastPromptMs < _heedMs * 0.8f && toTurn > _speed * 0.25f) return;

        Leg next = _guideLegs[k + 1];
        _legPrompted = true;
        // The way you were just told, still the way after the route was worked out again: "Now
        // down right, 51", then 35, 25, 16 and 7, under a second apart (20 Dec 2026).
        if (now - _lastPromptMs < 4000 && (next.Dir == _lastPromptDir || Vector2.Dot(next.Way, _lastPromptWay) > SameWay)) return;
        // Already said with the short leg before it ("..., then up right, 23").
        if ((next.End - _saidAheadEnd).Length() <= 6f) return;
        // A short next leg (a step or two around a corner) and the one after it in one line: said
        // apart they came a fraction of a second after each other ("Now right, 2", then "Now up
        // right, 23" 0.36 s later, in the logs of 30 Nov 2026).
        if (next.Len < (open ? Math.Max(ShortLegCells, lead) : ShortLegCells) && k + 2 < _guideLegs.Count)
        {
            Leg after = _guideLegs[k + 2];
            _saidAheadEnd = after.End;
            SayTurn(T($"Now {next.Dir}, {Steps(next.Len)}, then {after.Dir}, {Steps(after.Len)}",
                   $"Ahora {next.Dir}, {Steps(next.Len)}, luego {after.Dir}, {Steps(after.Len)}"));
            Told(now, next.Dir, next.Way);
            _lastPromptDir = after.Dir;
            _lastPromptWay = after.Way;
            return;
        }
        SayTurn(T($"Now {next.Dir}, {Steps(next.Len)}", $"Ahora {next.Dir}, {Steps(next.Len)}"));
        Told(now, next.Dir, next.Way);
    }

    public void ToggleGuide(Func<Entity, string> itemName)
    {
        if (_guideTarget != null)
        {
            _say(T("Guide off", "Guía desactivada"));
            _guideTarget = null;
            return;
        }
        if (_scanChoice == null) { _say(T("Choose something with the scanner first", "Primero elige algo con el escáner")); return; }
        StartGuide(itemName, false);
    }

    private void StartGuide(Func<Entity, string> itemName, bool silent)
    {
        if (_scanChoice == null) return;
        _guideTarget = _scanChoice;
        _guideWaits = false;
        DropRun();
        if (_guideTarget.E != null && ReviverAlerts && IsReviver(_guideTarget.E)) _guideTarget.ReviverId = Try(() => (long)_guideTarget.E.Id, 0L);
        _guideCat = _guideTarget.Cat;
        _guideItemName = itemName;
        _guideName = NameOf(_guideTarget, itemName);
        _guideLastPos = PosOf(_guideTarget);
        _guidePath = null;
        _guidePathMs = 0;
        ResetPrompts();
        if (silent) return;
        Vector2 p = PlayerGrid();
        SayName(T($"Guiding to {_guideName}, {RouteText(p, _guideLastPos)}", $"Guiando a {_guideName}, {RouteText(p, _guideLastPos)}"));
    }

    private Vector2 _routeTo;

    /// <summary>Whether you are within two steps of the route, and it still leads to the target.</summary>
    private bool OnRoute(Vector2 p)
    {
        if (_guidePath == null || _run != null || (_routeTo - _guideLastPos).Length() > 4f || BySpikes(p, 70f)) return false;
        foreach (var (x, y) in _guidePath)
            if ((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y) <= 36f) return true;
        return false;
    }

    /// <summary>The route you are on is kept unless the new one is a good deal shorter: worked out
    /// again every few seconds, one as long led round the other side and turned you about.</summary>
    private bool StillGood(Vector2 p, List<(int X, int Y)> found)
    {
        if (found == null || _guidePath == null || !OnRoute(p) || found.Count < 2) return false;
        int near = NearestOn(_guidePath, p, out float off);
        if (off > 6f) return false;
        for (int i = near; i < _guidePath.Count; i++)
            if (!Passable(_guidePath[i].X, _guidePath[i].Y)) return false;
        return PathLength(found) + 9f > PathLength(_guidePath, near) * 0.85f;
    }

    private void TickGuide(long now, Vector2 p)
    {
        if (_guideTarget == null) return;
        if (!FollowReviver(p)) return;

        bool valid = StillThere(_guideTarget);
        if (valid) _guideLastPos = PosOf(_guideTarget);

        float dist = (_guideLastPos - p).Length();

        // Unexplored ground: the guide leads to where the unseen ground began (about 60 cells of
        // new ground on), then the list is worked out again.
        if (ExploreMode && _guideTarget.E == null && _guideTarget.Cat == Cat.Unexplored)
        {
            if (ExitNews() && ExploreNext(p, true)) return;
            if (NothingLeftThere(now) && ExploreNext(p)) return;
        }
        if (_guideTarget.E == null && _guideTarget.Cat is Cat.Unexplored or Cat.Explored && dist < 13f)
        {
            // Explore mode: on to the next unexplored ground (Mapping.cs).
            if (ExploreMode && _guideTarget.Cat == Cat.Unexplored) { if (!ExploreNext(p)) _guideTarget = null; return; }
            Tell(PoE1Access.News.Arrivals, T($"Arrived at {_guideName}. Scan unexplored again to go on.", $"Llegaste a {_guideName}. Escanea de nuevo lo sin explorar para seguir."), true, true);
            _guideTarget = null;
            _uxCache = null;
            return;
        }

        // Arrived: as close as the game lets you walk. NPCs and objects stop you about 12 cells
        // away to interact, so they count from 13 cells; items on the ground from 6.
        float arrive = _guideCat == Cat.Items ? 6f : ArriveCells;
        bool walled = dist < arrive + 4f && BehindWall(p, _guideLastPos, arrive);
        if (dist < arrive && !walled)
        {
            Tell(PoE1Access.News.Arrivals, T($"Arrived at {_guideName}", $"Llegaste a {_guideName}"), true, true);
            _guideTarget = null;
            return;
        }
        if (!valid && dist < arrive + 4f && !walled)
        {
            Tell(PoE1Access.News.Arrivals, T($"Arrived where {_guideName} was", $"Llegaste a donde estaba {_guideName}"), true, true);
            _guideTarget = null;
            return;
        }

        // With no way found, looking for one costs most (the whole area is searched): less often.
        // A route you are still on is kept for a while: worked out anew from your feet each time, it
        // changed sides around a pillar, and the direction with it.
        if (_guidePathMs == 0 || now - _guidePathMs > (_guidePath == null ? 3000 : OnRoute(p) ? 3000 : 700))
        {
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            var run = SpikeRoute(p);                  // over spikes by the plan, not the shortest way (Spikes.cs)
            var found = run ?? FindPath(p, _guideLastPos);
            _guidePath = run == null && StillGood(p, found) ? _guidePath : found;
            _guideGap = run != null ? 0f : _pathGap;
            _guideLegs = BuildLegs(_guidePath);
            _routeTo = _guideLastPos;
            // A long way across a large area takes longer to find: looked for less often.
            _guidePathMs = now + Math.Min(1500, 5 * (long)System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds);
        }

        Vector2 aim;
        float remaining;
        if (_guidePath != null && _guidePath.Count >= 2)
        {
            int nearest = 0;
            float best = float.MaxValue;
            for (int i = 0; i < _guidePath.Count; i += 2)
            {
                float d = (new Vector2(_guidePath[i].X, _guidePath[i].Y) - p).LengthSquared();
                if (d < best) { best = d; nearest = i; }
            }
            (aim, _) = NextLeg(p, _guidePath, nearest);
            remaining = PathLength(_guidePath, nearest);
            if (_guideGap > arrive && remaining < 6f)
            {
                string way = DirName(ScreenDir(p, _guideLastPos));
                Tell(PoE1Access.News.Arrivals, T($"As near as you can get to {_guideName}, {Steps(dist)} steps, {way}", $"Lo más cerca posible de {_guideName}, {Steps(dist)} pasos, {way}"), true, true);
                _guideTarget = null;
                return;
            }
            if (SpikeHold) return;                    // you are to stand: no turn and no sound to go by
            if (RoutePrompts) RoutePrompt(now, p, nearest);
        }
        else
        {
            aim = _guideLastPos;
            remaining = dist;
        }

        if (now < _nextChimeMs) return;

        Vector2 sd = ScreenDir(p, aim);
        float pan = Math.Max(-1f, Math.Min(1f, sd.X));
        float pitch = sd.Y > 0.4f ? 1.25f : sd.Y < -0.4f ? 0.8f : 1f;
        // The chosen guide sound (SoundChoices.Guide): one of the game's, or the mod's chime.
        string guideEvent = SoundChoices.Event(SoundChoices.Guide, GuideSound);
        if (guideEvent == null || GameSfx == null || !GameSfx.Play(guideEvent, pan, pitch, _guideVolume() * AudioEngine.Master))
            _audio.Play("chime:" + Math.Round(pan, 1) + ":" + pitch, () => Synth.Chime((float)Math.Round(pan, 1), pitch), _guideVolume());

        // 1.2 s far away down to 0.25 s close.
        float t = Math.Min(1f, remaining / 120f);
        _nextChimeMs = now + (long)(250 + 950 * t);
    }
}
