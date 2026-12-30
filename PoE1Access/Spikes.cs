using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using static PoE1Access.Loc;

namespace PoE1Access;

// When to run through spike traps, and where to step out of them (29 Dec 2026: "I don't think the
// mod really communicates much about where the traps are properly or where you should go").
//
// Measured in the Lower Prison's trial: 16 LabyrinthCascadeSpikeTrap in a ring, 23 cells apart,
// each covering the corridor 11.5 cells either way. They rise one after another, 0.43 s apart, every
// 7.2 s: a wave of 53 cells a second, faster than a character. A trap's Transitionable goes to 2
// as it starts to rise; 0.23 s later the ground is shut and hurts, until just before it goes back
// to 1, 2.06 s after. Running behind the wave, the way it goes, it does not catch you up.
//
// All of it is what anyone watching sees: which spikes are out, and their steady beat.
internal sealed partial class Navigator
{
    private sealed class Spike
    {
        public long Id;
        public Entity E;
        public Vector2 G, Min, Max;       // the ground its blockage covers, with a margin of its own
        public bool Out, Listed, Near;
        public long SeenMs, OwnMs;        // its last rise watched from near by, as it was; the wait between two
        public long RiseMs, WaitMs;       // its last rise seen; the wait before that one
        public int OutMs = 2060;
        public SpikeRow Row;
    }

    /// <summary>Spikes next to each other: they share one beat.</summary>
    private sealed class SpikeRow
    {
        public readonly List<Spike> All = new List<Spike>();
        public long PeriodMs, SaidMs = -100000;
        public bool InStep;               // a rise seen since the last interruption
        public int Misses;
    }

    private const float SpikeRowCells = 40f;    // nearer than this, two traps are of one row
    // The margin in a trap's box that does not hurt: the box is 33 cells wide, the ground that
    // shuts 23, one trap to the next. (With 2.5 a player safe by the lever was told to step aside
    // at every wave, 29 Dec 2026.)
    // But they hurt farther out than they shut: a player was hit 13 to 15 cells from the middle. A
    // plan that keeps so far off finds too few gaps and is hit more; it only stands farther off.
    private const float SpikeEdge = 4.5f, SpikeReach = 16f;
    private const int SpikeHurtMs = 150;        // from the start of the rise (0.23 s measured)

    private readonly Dictionary<long, Spike> _spikes = new Dictionary<long, Spike>();
    private readonly List<SpikeRow> _spikeRows = new List<SpikeRow>();
    private readonly Dictionary<int, byte> _spikeWalk = new Dictionary<int, byte>(), _spikeSight = new Dictionary<int, byte>();
    private long _spikeTickMs, _spikeAtMs;
    private Vector2 _spikeToldAt;
    private int _spikeTold;
    private Vector2 _spikeAt, _spikeMove;
    private float _runSpeed = 30f;

    private void ResetSpikes()
    {
        _spikes.Clear();
        _spikeRows.Clear();
        _spikeWalk.Clear();
        _spikeSight.Clear();
        _run = null;
        _running = _stopSaid = _noWaySaid = false;
        _spikeTold = 0;
        _nextPlanMs = _noWaySinceMs = 0;
    }

    // ---- The map: raised spikes are not walls ----

    /// <summary>Puts the ground as it is with the spikes in under those that are out, in the game's
    /// map bytes: else routes came and went with every wave ("no way there yet").</summary>
    private void LowerSpikes(byte[] map, int row, Dictionary<int, byte> kept)
    {
        if (map == null || row <= 0 || _spikes.Count == 0) return;
        int height = map.Length / row;
        var shut = new HashSet<int>();
        var free = new HashSet<int>();
        foreach (Spike s in _spikes.Values)
        {
            bool held = !s.Listed || SpikeOut(s);
            for (int y = Math.Max(0, (int)s.Min.Y); y <= (int)s.Max.Y && y < height; y++)
                for (int x = Math.Max(0, (int)s.Min.X); x <= (int)s.Max.X && x / 2 < row; x++)
                    (held ? shut : free).Add(y * row * 2 + x);
        }
        foreach (int cell in free)
            if (!shut.Contains(cell)) kept[cell] = (byte)(map[cell / 2] >> ((cell & 1) * 4) & 15);
        foreach (int cell in shut)
            if (kept.TryGetValue(cell, out byte v))
                map[cell / 2] = (byte)(map[cell / 2] & ~(15 << ((cell & 1) * 4)) | v << ((cell & 1) * 4));
    }

    private static bool SpikeOut(Spike s) =>
        s.E == null ? s.Out : Try(() => s.E.GetComponent<Transitionable>().Flag1, (byte)(s.Out ? 2 : 1)) >= 2;

    // ---- The beat ----

    private void TickSpikes(long now, Vector2 p)
    {
        if (!TrialArea || now - _spikeTickMs < 50) return;
        foreach (Spike s in _spikes.Values) s.Listed = false;
        bool added = false;
        foreach (Entity e in Entities())
        {
            if (LabObject(e) != LabKind.Trap) continue;
            string path = Try(() => e.Path, "") ?? "";
            if (path.IndexOf("SpikeTrap", StringComparison.OrdinalIgnoreCase) < 0) continue;
            long id = Try(() => (long)e.Id, 0L);
            if (id == 0) continue;
            if (!_spikes.TryGetValue(id, out Spike s))
            {
                Vector2 g = Try(() => e.GridPosNum, Vector2.Zero);
                if (g == Vector2.Zero) continue;
                s = new Spike { Id = id, G = g, Min = g - new Vector2(16, 16), Max = g + new Vector2(16, 16) };
                var block = Try(() => e.GetComponent<TriggerableBlockage>(), null);
                if (block != null && block.Address != 0)
                {
                    var min = Try(() => new Vector2(block.Min.X, block.Min.Y), Vector2.Zero);
                    var max = Try(() => new Vector2(block.Max.X, block.Max.Y), Vector2.Zero);
                    if (max.X > min.X && max.Y > min.Y && (max - min).Length() < 200 && ((max + min) / 2 - g).Length() < 30) { s.Min = min; s.Max = max; }
                }
                _spikes[id] = s;
                added = true;
            }
            s.E = e;
            s.Listed = true;
        }
        if (added) RowSpikes();
        SpikeStep(now, p);
    }

    /// <summary>Sorts the traps into rows of neighbours; a row that grows keeps its beat.</summary>
    private void RowSpikes()
    {
        var left = _spikes.Values.OrderBy(s => s.Id).ToList();
        _spikeRows.Clear();
        while (left.Count > 0)
        {
            var row = new SpikeRow();
            var open = new Queue<Spike>();
            open.Enqueue(left[0]);
            left.RemoveAt(0);
            while (open.Count > 0)
            {
                Spike s = open.Dequeue();
                if (s.Row != null)
                {
                    if (s.Row.PeriodMs > 0) { row.PeriodMs = s.Row.PeriodMs; row.InStep |= s.Row.InStep; }
                    row.SaidMs = Math.Max(row.SaidMs, s.Row.SaidMs);
                }
                row.All.Add(s);
                foreach (Spike o in left.Where(o => (o.G - s.G).Length() <= SpikeRowCells).ToList()) { left.Remove(o); open.Enqueue(o); }
            }
            foreach (Spike s in row.All) s.Row = row;
            _spikeRows.Add(row);
        }
    }

    private void SpikeStep(long now, Vector2 p)
    {
        // A pause or a window: the spikes went on, or stood still, unseen.
        bool gap = now - _spikeTickMs > 400;
        _spikeTickMs = now;
        if (gap) { _spikeAt = p; _spikeAtMs = now; _spikeMove = Vector2.Zero; }
        else if (now - _spikeAtMs >= 100)
        {
            _spikeMove = (p - _spikeAt) * 1000f / (now - _spikeAtMs);
            float v = _spikeMove.Length();
            if (v > 15f && v < 90f) _runSpeed = Math.Clamp(_runSpeed * 0.9f + v * 0.1f, 20f, 70f);
            _spikeAt = p;
            _spikeAtMs = now;
        }
        foreach (SpikeRow row in _spikeRows)
        {
            if (gap)
            {
                row.InStep = false;
                if (row.PeriodMs == 0) foreach (Spike s in row.All) s.RiseMs = s.WaitMs = 0;
            }
            foreach (Spike s in row.All)
            {
                if (!s.Listed) continue;
                s.Near = Math.Abs(s.G.X - p.X) < BeatCells && Math.Abs(s.G.Y - p.Y) < BeatCells;
                if (gap || !s.Near) s.SeenMs = s.OwnMs = 0;
                bool isOut = SpikeOut(s);
                if (!gap && isOut && !s.Out) SpikeRose(row, s, now);
                else if (!gap && !isOut && s.Out && row.InStep && now - s.RiseMs is > 500 and < 6000) s.OutMs = (int)(now - s.RiseMs);
                s.Out = isOut;
            }
        }
        if (_spikes.Count > 0) CallSpikes(now, p);
    }

    private const float BeatCells = 100f;       // from farther off the game's news of a trap comes in jumps

    /// <summary>A beat learned from afar can be wrong (4.3 s and 6.2 s for 5 s, 29 Dec 2026), and
    /// putting the others in step hid it. Two waits alike, watched from near by, overrule it.</summary>
    private static bool BeatPutRight(SpikeRow row, Spike s, long now)
    {
        if (!s.Near) return false;
        s.OwnMs = s.SeenMs > 0 ? now - s.SeenMs : 0;
        s.SeenMs = now;
        if (row.PeriodMs <= 0 || s.OwnMs < 1500 || s.OwnMs > 20000 || Math.Abs(s.OwnMs - row.PeriodMs) <= 200) return false;
        Spike like = row.All.FirstOrDefault(o => o != s && o.OwnMs > 0 && Math.Abs(o.OwnMs - s.OwnMs) <= 120);
        if (like == null) return false;
        PluginLog.Write($"Spikes: {row.All.Count} in a row, every {(s.OwnMs + like.OwnMs) / 2} ms, not {row.PeriodMs}");
        row.PeriodMs = (s.OwnMs + like.OwnMs) / 2;
        row.Misses = 0;
        row.InStep = true;
        foreach (Spike o in row.All) { o.RiseMs = o.SeenMs; o.WaitMs = 0; }
        return true;
    }

    /// <summary>A trap seen rising. Two equal waits, of one trap or of two in the row, are the beat;
    /// after a pause the first rise puts the whole row back in step.</summary>
    private static void SpikeRose(SpikeRow row, Spike s, long now)
    {
        if (BeatPutRight(row, s, now)) return;
        if (row.PeriodMs > 0)
        {
            if (s.RiseMs > 0)
            {
                long off = (now - s.RiseMs) % row.PeriodMs;
                if (off > row.PeriodMs / 2) off -= row.PeriodMs;
                if (Math.Abs(off) > 300)
                {
                    if (row.InStep && ++row.Misses >= 3)
                    {
                        row.PeriodMs = 0;
                        row.Misses = 0;
                        row.InStep = false;
                        foreach (Spike o in row.All) o.RiseMs = o.WaitMs = 0;
                    }
                    else foreach (Spike o in row.All) if (o != s && o.RiseMs > 0) o.RiseMs += off;
                }
                else
                {
                    row.Misses = 0;
                    if (now - s.RiseMs < row.PeriodMs * 3 / 2) row.PeriodMs += off / 8;     // measured ever better
                }
                row.InStep = row.PeriodMs > 0;
            }
            s.RiseMs = now;
            return;
        }
        long wait = s.RiseMs > 0 ? now - s.RiseMs : 0;
        s.RiseMs = now;
        if (wait < 1500 || wait > 20000) return;
        long before = s.WaitMs;
        s.WaitMs = wait;
        Spike like = row.All.FirstOrDefault(o => o != s && o.WaitMs > 0 && Math.Abs(o.WaitMs - wait) <= 250);
        long other = like != null ? like.WaitMs : Math.Abs(before - wait) <= 250 ? before : 0;
        if (other == 0) return;
        row.PeriodMs = (wait + other) / 2;
        row.InStep = true;
        PluginLog.Write($"Spikes: {row.All.Count} in a row, every {row.PeriodMs} ms");
    }

    private static bool Over(Spike s, Vector2 at) =>
        at.X >= s.Min.X + SpikeEdge && at.X <= s.Max.X - SpikeEdge && at.Y >= s.Min.Y + SpikeEdge && at.Y <= s.Max.Y - SpikeEdge;

    private const float BySpikesCells = 45f;    // about a second's run

    /// <summary>So near spikes that a turn taken late ends on them.</summary>
    private bool BySpikes(Vector2 at, float cells = BySpikesCells) => _spikes.Values.Any(s => Math.Abs(s.G.X - at.X) < cells && Math.Abs(s.G.Y - at.Y) < cells);

    private bool OnSpikes(Vector2 at) => _spikes.Values.Any(s => Over(s, at));

    /// <summary>Whether spikes hurt here at that time, `slack` ms early or late; a trap whose beat
    /// is not known counts as out.</summary>
    private bool Hurts(Vector2 at, long time, int slack)
    {
        foreach (Spike s in _spikes.Values)
        {
            if (!Over(s, at)) continue;
            long period = s.Row.PeriodMs;
            if (period <= 0 || s.RiseMs <= 0) return true;
            long phase = ((time - s.RiseMs) % period + period) % period;
            if (phase > period - slack) phase -= period;
            if (phase >= SpikeHurtMs - slack && phase <= s.OutMs + slack) return true;
        }
        return false;
    }

    private bool HurtsWithin(Vector2 at, long from, int ms, int slack)
    {
        for (int t = 0; t <= ms; t += 100) if (Hurts(at, from + t, slack)) return true;
        return false;
    }

    // ---- What you are told ----
    //
    // A plan leads from where you stand to ground without spikes on your way (or, with the guide
    // off, to the nearest): runs, and stops between them on safe ground or in the middle of a trap
    // that stays in long enough. The trial's second room is a chessboard, two halves taking turns
    // every 2.5 s with half a second between: no single run crosses it, and the guide's own
    // shortest way, told on while you should have stood, led into it (29 Dec 2026, two deaths).
    //   "Spikes, wait, then up, 8" ... "Go" ... "Now right, 5" ... "Stop" ... "Wait, then ..."

    private sealed class SpikeRun
    {
        public long Depart;
        public List<(int X, int Y)> Path;
        public Vector2 End;
        public bool Last;           // it ends on safe ground on your way, not at a stop
    }

    // How long it takes you from "Go" to walking and from "Stop" to standing, learned as you do it:
    // both words are said that much ahead.
    private float _goLagMs = 500f, _stopLagMs = 450f;
    private int _goExtraMs;          // "Go up, 8" takes longer to hear than "Go"
    private const int HearWayMs = 200;
    private bool _goSeen, _stopSeen;
    private SpikeRun _run;
    private Vector2 _runFrom;
    private bool _running, _stopSaid, _runGuided;
    private long _ranAtMs, _stopMs, _nextPlanMs, _noWaySinceMs;
    private bool _noWaySaid, _learnSaid;
    private long _haltSaidMs;

    /// <summary>You are to stand still: no turns and no guide sound meanwhile.</summary>
    private bool SpikeHold => _outTo != null || _foesSinceMs > 0 || _haltSaidMs > 0 && _spikeTickMs - _haltSaidMs < 1500 || _run != null && !_running || _run != null && _stopSaid && !_run.Last;

    /// <summary>The run you are on, for the guide's turns and sound; null without one.</summary>
    private List<(int X, int Y)> SpikeRoute(Vector2 p)
    {
        if (_run == null) return null;
        var path = _run.Path;
        int from = NearestOn(path, p, out _);
        return path.Count - from >= 2 ? path.GetRange(from, path.Count - from) : null;
    }

    private static int NearestOn(List<(int X, int Y)> path, Vector2 p, out float off)
    {
        int nearest = 0;
        off = float.MaxValue;
        for (int i = 0; i < path.Count; i++)
        {
            float d = (new Vector2(path[i].X, path[i].Y) - p).Length();
            if (d < off) { off = d; nearest = i; }
        }
        return nearest;
    }

    private bool PathClear(List<(int X, int Y)> path, Vector2 p, long start, int slack)
    {
        int from = NearestOn(path, p, out float off);
        float gone = off;
        for (int i = from; i < path.Count; i++)
        {
            if (i > from) gone += path[i].X != path[i - 1].X && path[i].Y != path[i - 1].Y ? 1.414f : 1f;
            if (i % 2 == 0 && Hurts(new Vector2(path[i].X, path[i].Y), start + (long)(gone / _runSpeed * 1000), slack)) return false;
        }
        return true;
    }

    private void DropRun()
    {
        if (_run == null) return;
        _run = null;
        _running = _stopSaid = false;
        _guidePathMs = 0;
        ResetPrompts();
    }

    // One way at a time: 41 of 71 lines came within 0.75 s of the one before (29 Dec 2026).
    private const int WayGapMs = 900, OutAgainMs = 3000, OutTurnMs = 1500;
    private long _wayMs = -100000, _outSaidMs, _outFoesMs;
    private Vector2? _outTo, _stoodSafe;
    private string _outDir = "";
    private bool _outAhead;

    /// <summary>The first ground out of the spikes' reach beyond them, on the way to the guide's goal.</summary>
    private Vector2? AheadOfSpikes(Vector2 p)
    {
        var path = FindPath(p, _guideLastPos);
        if (path == null) return null;
        for (int i = 0, seen = 0; i < path.Count; i += 2)
        {
            var at = new Vector2(path[i].X, path[i].Y);
            if (InReach(at)) seen++;
            else if (seen > 0) return at;
        }
        return null;
    }

    /// <summary>Enemies on you within the spikes' reach: one steady way to safe ground and nothing
    /// else, the same place until you are there. True while that is all there is to say.</summary>
    private bool FightOut(long now, Vector2 p, bool guided, bool on)
    {
        bool reach = InReach(p);
        if (!reach && !_spikes.Values.Any(s => Math.Abs(s.G.X - p.X) < SpikeReach + 6f && Math.Abs(s.G.Y - p.Y) < SpikeReach + 6f)) _stoodSafe = p;
        float near = _inSight.Count == 0 ? float.MaxValue : _inSight.Min(x => (x.G - p).Length());
        if (near < FoesCloseCells || near < FoesNearCells && now - _foesLetMs >= FoesLetMs) _outFoesMs = now;
        if (!reach || !guided && !on || _outFoesMs == 0 || now - _outFoesMs > FoesGoneMs)
        {
            if (_outTo != null) { _outTo = null; _guidePathMs = 0; ResetPrompts(); _foesSaidMs = now; }
            return false;
        }
        DropRun();
        if (_outTo == null)
        {
            // The far side, if that is where you are going and it is not much farther.
            var plan = OffSpikes(now, p, guided ? AheadOfSpikes(p) : null);
            if (plan == null) return false;
            (_outPath, _outGoMs, _outAhead) = plan.Value;
            _outTo = new Vector2(_outPath[_outPath.Count - 1].X, _outPath[_outPath.Count - 1].Y);
            _outSaidMs = 0;
            _outDir = "";
            if (_outGoMs - now > 300)
            {
                _outSaidMs = now;
                SaySpikes(T("Stand", "Quieto"));
                return true;
            }
        }
        if (now < _outGoMs) return true;
        int from = NearestOn(_outPath, p, out float off);
        if (off > 9f) { _outTo = null; return true; }          // pushed, or another way: worked out anew
        if (_outDir != "" && now - _outSaidMs < OutTurnMs) return true;
        var legs = BuildLegs(_outPath.GetRange(from, _outPath.Count - from));
        if (legs.Count == 0) return true;
        if (legs[0].Dir == _outDir && now - _outSaidMs < OutAgainMs) return true;
        _outSaidMs = now;
        _outDir = legs[0].Dir;
        SaySpikes(_outAhead ? T($"On {legs[0].Dir}, {Steps(legs[0].Len)}", $"Adelante {legs[0].Dir}, {Steps(legs[0].Len)}")
            : T($"Back {legs[0].Dir}, {Steps(legs[0].Len)}", $"Atrás {legs[0].Dir}, {Steps(legs[0].Len)}"));
        return true;
    }

    private List<(int X, int Y)> _outPath;
    private long _outGoMs;
    private const int OutWaitMs = 2400, OutHitMs = 6000, OutTurnCostMs = 500;

    /// <summary>Out of the spikes' reach in a fight: the way, and when to set off, on which they hurt
    /// you least. The nearest ground, told at once, was 1.1 hits each time on a made-up
    /// chessboard (30 Dec 2026). `ahead` is ground on the way to where you want to go.</summary>
    private (List<(int X, int Y)> Path, long GoMs, bool Ahead)? OffSpikes(long now, Vector2 p, Vector2? ahead)
    {
        const int Cell = 3;
        var near = _spikes.Values.Where(s => (s.G - p).Length() < 160f).ToList();
        if (near.Count == 0) return null;
        int left = (int)Math.Min(p.X, near.Min(s => s.Min.X)) - 24, low = (int)Math.Min(p.Y, near.Min(s => s.Min.Y)) - 24;
        int x0 = (int)p.X - ((int)p.X - left) / Cell * Cell, y0 = (int)p.Y - ((int)p.Y - low) / Cell * Cell;
        int w = ((int)Math.Max(p.X, near.Max(s => s.Max.X)) + 24 - x0) / Cell + 1, h = ((int)Math.Max(p.Y, near.Max(s => s.Max.Y)) + 24 - y0) / Cell + 1;
        if (w > 150 || h > 150) return null;
        Vector2 At(int c) => new Vector2(x0 + c % w * Cell, y0 + c / w * Cell);
        int start = ((int)p.Y - y0) / Cell * w + ((int)p.X - x0) / Cell;
        var ground = new bool[w * h];
        var reach = new bool[w * h];
        for (int c = 0; c < ground.Length; c++)
        {
            Vector2 a = At(c);
            ground[c] = c == start || Passable((int)a.X, (int)a.Y) && Clearance((int)a.X, (int)a.Y) >= 3;
            reach[c] = near.Any(s => Math.Abs(s.G.X - a.X) < SpikeReach + 6f && Math.Abs(s.G.Y - a.Y) < SpikeReach + 6f);   // with room to fight
        }
        float speed = Math.Max(15f, _runSpeed);
        int heard = (int)_goLagMs + HearWayMs;
        float bonus = 25f / speed * 1000f, best = float.MaxValue;
        List<(int X, int Y)> way = null;
        long go = now;
        bool on = false;
        for (int wait = 0; wait <= OutWaitMs; wait += 300)
        {
            // Hurt while you stand and hear it.
            float stood = wait;
            bool was = false;
            for (int t = 0; t < wait + heard; t += 100) { bool hurt = Hurts(p, now + t, 60); if (hurt && !was) stood += OutHitMs; was = hurt; }
            if (stood >= best) continue;
            var cost = new float[ground.Length * 9];
            Array.Fill(cost, float.MaxValue);
            var from = new int[ground.Length * 9];
            var open = new PriorityQueue<(int Key, long Time, bool Hurt), float>();
            int first = start * 9 + 8;
            cost[first] = stood;
            from[first] = -1;
            open.Enqueue((first, now + wait + heard, was), stood);
            while (open.TryDequeue(out var node, out float sum))
            {
                if (sum > cost[node.Key] || sum - bonus >= best) continue;
                int c = node.Key / 9, dir = node.Key % 9;
                if (!reach[c])
                {
                    bool far = ahead is Vector2 q && (At(c) - q).Length() < 20f;
                    float total = sum - (far ? bonus : 0f);
                    if (total < best)
                    {
                        best = total;
                        (go, on) = (now + wait, far);
                        way = new List<(int X, int Y)>();
                        for (int k = node.Key; k >= 0; k = from[k]) way.Add(((int)At(k / 9).X, (int)At(k / 9).Y));
                        way.Reverse();
                    }
                    if (far || ahead == null) break;
                    continue;
                }
                for (int d = 0; d < 8; d++)
                {
                    int dx = d is 0 or 1 or 7 ? 1 : d is 3 or 4 or 5 ? -1 : 0, dy = d is 1 or 2 or 3 ? 1 : d is 5 or 6 or 7 ? -1 : 0;
                    int x = c % w + dx, y = c / w + dy, n = y * w + x;
                    if (x < 0 || y < 0 || x >= w || y >= h || !ground[n]) continue;
                    if (dx != 0 && dy != 0 && (!ground[c + dx] || !ground[c + dy * w])) continue;
                    long took = (long)((dx != 0 && dy != 0 ? 1.414f : 1f) * Cell / speed * 1000f), time = node.Time + took;
                    bool hurt = Hurts(At(n), time, 80);
                    float next = sum + took + (hurt && !node.Hurt ? OutHitMs : 0) + (dir != 8 && dir != d ? OutTurnCostMs : 0);
                    if (next >= cost[n * 9 + d]) continue;
                    cost[n * 9 + d] = next;
                    from[n * 9 + d] = node.Key;
                    open.Enqueue((n * 9 + d, time, hurt), next);
                }
            }
        }
        return way == null || way.Count < 2 ? null : (way, go, on);
    }

    private void CallSpikes(long now, Vector2 p)
    {
        bool guided = _guideTarget != null && !_guideWaits;
        if (!guided || !DodgeWarnings || _wasDead) _foesSinceMs = 0;
        if (!DodgeWarnings || _wasDead) { DropRun(); _outTo = null; return; }
        if (_run != null && _runGuided != guided) DropRun();
        bool on = OnSpikes(p);
        bool moving = _spikeMove.Length() > 12f, again = false;
        if ((p - _spikeToldAt).Length() > 9f) { _spikeToldAt = p; _spikeTold = 0; }

        if (FightOut(now, p, guided, on)) return;

        // An enemy shows itself before you are on the spikes: not onto them now.
        if (guided && !on && _run != null && FoesFirst(now, p))
        {
            DropRun();
            _nextPlanMs = now + 200;
            return;
        }

        if (_run != null && !_running)
        {
            if ((p - _runFrom).Length() > 9f) DropRun();         // you went on, or were pushed
            else if (now >= _run.Depart - (long)_goLagMs)
            {
                _running = true;
                _goSeen = moving;
                _goExtraMs = 0;
                _spikeTold++;
                _ranAtMs = now;
                _guidePathMs = 0;
                ResetPrompts();
                SaySpikes(T("Go", "Ya"));
                return;
            }
            else return;
        }
        else if (_run != null)
        {
            // (The walk is measured over the last tenth of a second.)
            if (!_goSeen && moving) { _goSeen = true; if (now - _ranAtMs - _goExtraMs is > 300 and < 1500) _goLagMs = Math.Clamp(_goLagMs * 0.6f + (now - _ranAtMs - _goExtraMs - 80) * 0.4f, 150f, 900f); }
            if (_stopSaid && !_stopSeen && !moving) { _stopSeen = true; _stopLagMs = Math.Clamp(_stopLagMs * 0.6f + (now - _stopMs - 80) * 0.4f, 350f, 750f); }
            float left = (_run.End - p).Length();
            // Not walking yet: from when you will have been.
            bool nearEnd = _goSeen ? left < _runSpeed * _stopLagMs / 1000f : now - _ranAtMs > _goLagMs + _goExtraMs + left / _runSpeed * 1000f - _stopLagMs + 100;
            if (!_goSeen && now - _ranAtMs < _goLagMs + _goExtraMs) nearEnd = false;       // "Go" first
            if (!_run.Last && !_stopSaid && nearEnd)
            {
                _stopSaid = true;
                _stopSeen = !moving;
                _stopMs = now;
                SaySpikes(T("Stop", "Para"));
            }
            // What was just said is let be until you have heard it and done it.
            if (!_stopSaid && (now - _ranAtMs < _goLagMs + _goExtraMs + 300 || now - _turnSaidMs < _goLagMs + HearWayMs + 150)) return;
            NearestOn(_run.Path, p, out float off);
            if (_run.Last && !on && left < 8f)
            {
                DropRun();
                if (!guided) return;
                // Over: the guide's way from here, which it would take as known.
                var onward = BuildLegs(FindPath(p, _guideLastPos));
                if (onward.Count > 0) _say(T($"Now {onward[0].Dir}, {Steps(onward[0].Len)}", $"Ahora {onward[0].Dir}, {Steps(onward[0].Len)}"));
                return;
            }
            if (_stopSaid) { if (now - _stopMs < 400 || moving && now - _stopMs < 1000) return; DropRun(); }
            else if (now - _ranAtMs > _goLagMs + _goExtraMs + 500 && (p - _runFrom).Length() < 4f) DropRun();    // not gone
            else if (off > 9f) DropRun();
            else if (!PathClear(_run.Path, p, now + (moving ? 0 : Math.Max(0, (long)_goLagMs + _goExtraMs - (now - _ranAtMs))), -80)) { again = true; DropRun(); }
            else return;
        }

        if (_spikeTold >= 4 && now - _ranAtMs > (on ? 5000 : 10000)) _spikeTold = 0;     // still there: told again
        if (now - _wayMs < WayGapMs) return;                     // one way at a time
        if (now < _nextPlanMs || _spikeTold >= 4) return;        // told four times and you stay: you know
        Vector2? goal = null;
        var rows = _spikeRows.Where(q => q.All.Any(s => Over(s, p))).ToList();
        if (guided)
        {
            var path = FindPath(p, _guideLastPos);
            if (path == null || path.Count < 2) { _nextPlanMs = now + 600; return; }
            float gone = 0;
            int firstOn = -1, lastOn = -1;
            float ahead = 0;
            for (int i = 0; i < path.Count; i++)
            {
                if (i > 0) gone += 1.2f;
                if (!OnSpikes(new Vector2(path[i].X, path[i].Y))) continue;
                if (firstOn < 0) { firstOn = i; ahead = gone; }
                if (lastOn < 0 || i - lastOn < 60) lastOn = i;           // these spikes; the next ones when you are over
            }
            // Seen in time to stop before them.
            if (firstOn < 0 || !on && ahead > _runSpeed * (_stopLagMs / 1000f + 0.5f) + 6f + (_haltSaidMs > 0 && now - _haltSaidMs < 4000 ? 15f : 0f)) 
            {
                _nextPlanMs = now + 100;
                _noWaySinceMs = 0;
                _noWaySaid = false;
                _foesSinceMs = 0;
                KeepOff(now, p, on, moving);
                return;
            }
            foreach (SpikeRow q in _spikeRows)
                if (!rows.Contains(q) && Enumerable.Range(firstOn, lastOn - firstOn + 1).Any(i => q.All.Any(s => Over(s, new Vector2(path[i].X, path[i].Y))))) rows.Add(q);
            int end = Math.Min(path.Count - 1, lastOn + 6);
            goal = new Vector2(path[end].X, path[end].Y);
        }
        else
        {
            if (!on) return;
            // Going on as you are, are you hit soon?
            bool hit = false;
            Vector2 at = p;
            int ahead = moving ? 1500 : 2500;
            for (int t = 0; t <= ahead && !hit; t += 100)
            {
                hit = Hurts(at, now + t, 60);
                Vector2 next = at + (moving ? _spikeMove * 0.1f : Vector2.Zero);
                if (Walkable((int)next.X, (int)next.Y)) at = next;
            }
            if (!hit) { _nextPlanMs = now + 100; return; }
        }

        if (on) _foesSinceMs = 0;
        else if (guided && FoesFirst(now, p)) { _nextPlanMs = Math.Max(_nextPlanMs, now + 200); return; }

        // Stand first: the way is told from where you are, not from where you were walking by.
        if (!on && moving)
        {
            if (now - _haltSaidMs > 2500) { _haltSaidMs = now; SaySpikes(T("Spikes, stop", "Pinchos, para")); }
            return;
        }
        _haltSaidMs = 0;
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        int delay = (int)_goLagMs + HearWayMs + (on ? 100 : 300);
        // With room to spare where there is any: you are not a clock.
        SpikeRun run = PlanSpikes(p, now, goal, rows, delay, 220) ?? PlanSpikes(p, now, goal, rows, delay, 150);
        // No whole way from here in time: the next safe place, on the way to where you want to go
        // if there is one, and back only if not.
        if (run == null && on && goal != null) run = PlanSpikes(p, now, goal, rows, delay, 150, 0f, false, true)
            ?? PlanSpikes(p, now, goal, rows, (int)_goLagMs + HearWayMs, 20, 0f, false, true);
        if (run == null && on) run = PlanSpikes(p, now, null, rows, delay, 150) ?? PlanSpikes(p, now, null, rows, (int)_goLagMs + HearWayMs, 20, 0f)
            ?? (goal != null ? PlanSpikes(p, now, goal, rows, (int)_goLagMs + HearWayMs, 20, 0f, true, true) : null)
            ?? PlanSpikes(p, now, null, rows, (int)_goLagMs + HearWayMs, 20, 0f, true);       // hit in any case: off them all the same
        PluginLog.Write($"Spikes: {(run == null ? "no way" : $"go in {run.Depart - now} ms, {run.Path.Count} cells{(run.Last ? ", then through" : "")}")}, at {_runSpeed:0} cells a second, at {p.X:0},{p.Y:0}, answers in {_goLagMs:0} and {_stopLagMs:0} ms, looked for {System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms");
        if (run == null)
        {
            _nextPlanMs = now + 500;
            if (_noWaySinceMs == 0) _noWaySinceMs = now;
            if (!on && !_learnSaid && now - _noWaySinceMs > 1000 && rows.Any(w => !w.InStep || w.All.Any(s => s.RiseMs <= 0)))
            {
                _learnSaid = true;
                SaySpikes(T("Spikes, stay, learning their beat", "Pinchos, quédate, aprendiendo su ritmo"));
            }
            // No way for so long: the beat may be wrong. Watched anew.
            if (now - _noWaySinceMs > 12000)
            {
                PluginLog.Write("Spikes: no way for 12 s, the beat is learned anew");
                foreach (SpikeRow w in rows)
                {
                    w.PeriodMs = 0;
                    w.InStep = false;
                    foreach (Spike s in w.All) s.RiseMs = s.WaitMs = s.SeenMs = s.OwnMs = 0;
                }
                _noWaySinceMs = now;
                _learnSaid = _noWaySaid = false;
            }
            if (!on && !_noWaySaid && now - _noWaySinceMs > 3000 && _spikeRows.Any(w => w.InStep))
            {
                _noWaySaid = true;
                SaySpikes(T("Spikes, no clear run this way", "Pinchos, sin paso libre por aquí"));
            }
            return;
        }
        _noWaySinceMs = 0;
        _noWaySaid = _learnSaid = false;
        _run = run;
        _runFrom = p;
        _runGuided = guided;
        _stopSaid = false;
        _guidePathMs = 0;
        ResetPrompts();
        var legs = BuildLegs(run.Path);
        string dir = legs.Count > 0 ? legs[0].Dir : DirName(ScreenDir(p, run.End));
        int steps = Steps(legs.Count > 0 ? legs[0].Len : (run.End - p).Length());
        _running = run.Depart - now <= delay + 200;
        _goSeen = moving;
        _goExtraMs = HearWayMs;
        if (_running) _spikeTold++;
        _ranAtMs = now;
        // Already going that way: nothing new to say.
        if (_running && again && moving && legs.Count > 0 && Vector2.Dot(Vector2.Normalize(ScreenDir(p, p + _spikeMove)), legs[0].Way) > 0.9f) return;
        _wayMs = now;
        SaySpikes(_running ? T($"Go {dir}, {steps}", $"Ve {dir}, {steps}")
            : on ? T($"Wait, then {dir}, {steps}", $"Espera, luego {dir}, {steps}")
            : T($"Spikes, wait, then {dir}, {steps}", $"Pinchos, espera, luego {dir}, {steps}"));
    }

    /// <summary>A word that leads over spikes is being said: nothing holds it up or cuts it off.</summary>
    public bool SpikeWord { get; private set; }

    private long _turnSaidMs;
    private void SayTurn(string text) { if (_run != null) { _turnSaidMs = _wayMs = _spikeTickMs; SaySpikes(text); } else if (_turnWaits) _sayQueued(text); else _say(text); }
    private bool _turnWaits;      // a place's name may still be being said (Navigation.cs)

    private const float FoesNearCells = 45f, FoesCloseCells = 20f;
    private const int FoesWaitMs = 12000, FoesLetMs = 20000, FoesGoneMs = 4000;    // an archer steps out of sight and back
    private long _foesSinceMs, _foesSeenMs, _foesSaidMs, _foesLetMs = -100000;

    /// <summary>Enemies in sight before the spikes: fought on safe ground, for on the spikes a blow
    /// holds you where the next beat hits (29 Dec 2026: two deaths so). Those that keep away are
    /// waited for only so long.</summary>
    private bool FoesFirst(long now, Vector2 p)
    {
        var near = _inSight.Where(x => (x.G - p).Length() < FoesNearCells).OrderBy(x => (x.G - p).Length()).ToList();
        bool close = near.Count > 0 && (near[0].G - p).Length() < FoesCloseCells;
        if (near.Count > 0) _foesSeenMs = now;
        else if (_foesSinceMs == 0 || now - _foesSeenMs > FoesGoneMs) { _foesSinceMs = 0; return false; }
        else                                                       // out of sight for a moment
        {
            if (InReach(p) && now - _foesSaidMs > 3000) SayBack(now, p, null);
            return true;
        }
        if (!close && now - _foesLetMs < FoesLetMs) return false;
        if (_foesSinceMs == 0) { _foesSinceMs = now; _foesSaidMs = 0; }
        if (close) _foesSinceMs = now;
        else if (now - _foesSinceMs > FoesWaitMs)
        {
            _foesLetMs = now;
            _foesSinceMs = 0;
            SaySpikes(T("Enemies keep away, going on", "Los enemigos no se acercan, seguimos"));
            _nextPlanMs = now + 1500;
            return true;
        }
        // Within the spikes' reach you are hit while you fight: told again soon.
        if (_foesSaidMs == 0 || now - _foesSaidMs > (InReach(p) ? 3000 : 10000))
        {
            SayBack(now, p, near);
        }
        return true;
    }

    private bool InReach(Vector2 p) => _spikes.Values.Any(s => Math.Abs(s.G.X - p.X) < SpikeReach && Math.Abs(s.G.Y - p.Y) < SpikeReach);

    private void SayBack(long now, Vector2 p, List<(Vector2 G, float Dist, ExileCore.Shared.Enums.MonsterRarity Rarity)> near)
    {
        bool again = _foesSaidMs != 0;
        _foesSaidMs = now;
        string dir = near == null ? "" : DirName(ScreenDir(p, near[0].G));
        // Room to fight: not where a step aside is onto the spikes.
        Vector2? back = BackFromSpikes(p);
        var legs = back is Vector2 b ? BuildLegs(FindPath(p, b)) : null;
        if (legs != null && legs.Count > 0)
            SaySpikes(again || near == null ? T($"Back {legs[0].Dir}, {Steps(legs[0].Len)}", $"Atrás {legs[0].Dir}, {Steps(legs[0].Len)}")
                : T($"Enemies {dir}, back {legs[0].Dir}, {Steps(legs[0].Len)}, fight there", $"Enemigos {dir}, atrás {legs[0].Dir}, {Steps(legs[0].Len)}, lucha allí"));
        else if (near != null) SaySpikes(T($"Stay, fight here, {near.Count}, {dir}", $"Quédate, lucha aquí, {near.Count}, {dir}"));
    }

    private const float FightRoom = 12f;

    /// <summary>The nearest ground a good way from every spike; null when you stand on such, or
    /// there is none near.</summary>
    private Vector2? BackFromSpikes(Vector2 p)
    {
        bool Clear(Vector2 at) => !_spikes.Values.Any(s => at.X >= s.Min.X - FightRoom && at.X <= s.Max.X + FightRoom && at.Y >= s.Min.Y - FightRoom && at.Y <= s.Max.Y + FightRoom);
        if (Clear(p) || _grid == null || !InGrid((int)p.X, (int)p.Y)) return null;
        RegionMap ground = RegionsOf(MinPassable);
        int start = StartCell(ground, p);
        if (start < 0) return null;
        int c = NearestCell(p, 60, i => ground.Of[i] == ground.Of[start] && Clearance(i % _gridW, i / _gridW) >= 3 && Clear(new Vector2(i % _gridW, i / _gridW)));
        return c < 0 ? null : new Vector2(c % _gridW, c / _gridW);
    }

    private bool _keptOff;

    /// <summary>The way does not lead over the spikes, but you are walking onto them: stop, then
    /// the way on from there.</summary>
    private void KeepOff(long now, Vector2 p, bool on, bool moving)
    {
        if (_keptOff)
        {
            if (moving && now - _haltSaidMs < 1200) return;
            _keptOff = false;
            _haltSaidMs = 0;
            ResetPrompts();
            var onward = BuildLegs(FindPath(p, _guideLastPos));
            if (onward.Count > 0) SaySpikes(T($"Now {onward[0].Dir}, {Steps(onward[0].Len)}", $"Ahora {onward[0].Dir}, {Steps(onward[0].Len)}"));
            _turnSaidMs = now;
            return;
        }
        if (on || !moving || now - _turnSaidMs < _goLagMs + HearWayMs) return;
        Vector2 at = p;
        for (int t = 0; t < _stopLagMs + 200; t += 50)
        {
            at += _spikeMove * 0.05f;
            if (!Walkable((int)at.X, (int)at.Y)) return;
            if (!OnSpikes(at)) continue;
            _keptOff = true;
            _haltSaidMs = now;
            SaySpikes(T("Spikes, stop", "Pinchos, para"));
            return;
        }
    }

    private void SaySpikes(string text)
    {
        SpikeWord = true;
        try { _say(text); }
        finally { SpikeWord = false; }
        PluginLog.Write("Spike call: " + text);
    }

    private const int RefugeMs = 2200, AwayCost = 300;
    private const float PlanEdge = 2f;          // kept this far from ground that shuts, beside the way

    /// <summary>The first run of the soonest way over the spikes, by runs and stops, to the safe
    /// ground at `goal` (null: to any). Stops are on safe ground or in the middle of a trap. `slack`
    /// is how many ms the spikes are taken to be earlier and later than they are. `through`: the trap
    /// you stand on hits you whatever you do, so its own ground is no bar to leaving it.</summary>
    private SpikeRun PlanSpikes(Vector2 p, long now, Vector2? goal, List<SpikeRow> rows, int delay, int slack, float least = 18f, bool through = false, bool escape = false)
    {
        const int Cell = 3, Horizon = 30000, MostNodes = 500000, BucketMs = 100;
        // The rows on the way, which share a beat; any others are ground to keep off.
        var near = rows.SelectMany(s => s.All).ToList();
        if (near.Count == 0) return null;
        long beat = rows.Max(s => s.PeriodMs);
        if (beat <= 0) return null;
        bool oneBeat = rows.Count == 1;
        int buckets = (int)((oneBeat ? beat : Horizon + 2000) / BucketMs) + 1;
        // The squares lie so that you stand on one.
        int left = (int)Math.Min(p.X, near.Min(s => s.Min.X)) - 15, low = (int)Math.Min(p.Y, near.Min(s => s.Min.Y)) - 15;
        int x0 = (int)p.X - ((int)p.X - left) / Cell * Cell, y0 = (int)p.Y - ((int)p.Y - low) / Cell * Cell;
        int w = ((int)Math.Max(p.X, near.Max(s => s.Max.X)) + 15 - x0) / Cell + 1, h = ((int)Math.Max(p.Y, near.Max(s => s.Max.Y)) + 15 - y0) / Cell + 1;
        if (w > 300 || h > 300) return null;
        Vector2 At(int c) => new Vector2(x0 + c % w * Cell, y0 + c / w * Cell);
        int start = ((int)p.Y - y0) / Cell * w + ((int)p.X - x0) / Cell;

        var ground = new bool[w * h];
        var cover = new Spike[w * h][];
        var beside = new Spike[w * h][];       // spikes within a few cells of it
        for (int c = 0; c < ground.Length; c++)
        {
            Vector2 a = At(c);
            if (!(ground[c] = Passable((int)a.X, (int)a.Y) || c == start)) continue;
            if (_spikeRows.Count > rows.Count && c != start && _spikes.Values.Any(s => !rows.Contains(s.Row) && Over(s, a))) { ground[c] = false; continue; }
            List<Spike> over = null, next = null;
            float edge = c == start ? 0.5f : PlanEdge;       // where you are, only what is really under you
            foreach (Spike s in near)
            {
                if (a.X >= s.Min.X - 2f && a.X <= s.Max.X + 2f && a.Y >= s.Min.Y - 2f && a.Y <= s.Max.Y + 2f) (next ??= new List<Spike>()).Add(s);
                if (a.X >= s.Min.X + SpikeEdge - edge && a.X <= s.Max.X - SpikeEdge + edge && a.Y >= s.Min.Y + SpikeEdge - edge && a.Y <= s.Max.Y - SpikeEdge + edge)
                    (over ??= new List<Spike>()).Add(s);
            }
            if (next != null) beside[c] = next.ToArray();
            if (over != null) cover[c] = over.ToArray();
        }
        bool Hit(int c, long time, int slack) => Struck(cover[c], time, slack);
        bool Struck(Spike[] by, long time, int slack)
        {
            foreach (Spike s in by)
            {
                long period = s.Row.PeriodMs;
                if (period <= 0 || !s.Row.InStep || s.RiseMs <= 0) return true;
                long phase = ((time - s.RiseMs) % period + period) % period;
                if (phase > period - slack) phase -= period;
                if (phase >= SpikeHurtMs - slack && phase <= s.OutMs - 100 + slack) return true;
            }
            return false;
        }
        // Where you may stand and wait: safe ground beside spikes, the middle of a single trap.
        // (Off the middle already, a straight hop on ends off the middle too.)
        float middle = cover[start] != null ? 5f : 2.5f;
        bool Stand(int c)
        {
            if (c == start) return true;
            Vector2 a = At(c);
            if (Clearance((int)a.X, (int)a.Y) < 4) return false;
            if (cover[c] == null && near.Any(s => Math.Abs(s.G.X - a.X) < SpikeReach && Math.Abs(s.G.Y - a.Y) < SpikeReach)) return false;
            if (cover[c] == null) return c % w % 2 == 0 && c / w % 2 == 0 && near.Any(s => Math.Abs(s.G.X - a.X) < 26f && Math.Abs(s.G.Y - a.Y) < 26f);
            return cover[c].Length == 1 && Math.Abs(cover[c][0].G.X - a.X) <= middle && Math.Abs(cover[c][0].G.Y - a.Y) <= middle;
        }
        int goalCell = -1;
        if (goal is Vector2 g)
        {
            float best = 15f;
            for (int c = 0; c < ground.Length; c++)
            {
                if (!ground[c]) continue;
                float d = (At(c) - g).Length() + (cover[c] != null ? 8f : 0f);
                if (d < best) { best = d; goalCell = c; }
            }
            if (goalCell < 0) return null;
        }
        // Any ground that hangs together with the goal's will do.
        var there = new bool[w * h];
        if (goalCell >= 0)
        {
            there[goalCell] = true;
            var flood = new Stack<int>();
            if (cover[goalCell] == null) flood.Push(goalCell);
            while (flood.Count > 0)
            {
                int c = flood.Pop();
                foreach (int n in new[] { c - 1, c + 1, c - w, c + w })
                    if (n >= 0 && n < ground.Length && Math.Abs(n % w - c % w) <= 1 && ground[n] && cover[n] == null && !there[n]) { there[n] = true; flood.Push(n); }
            }
            if (there[start]) { Array.Clear(there); there[goalCell] = true; }     // round about on safe ground
        }
        else for (int c = 0; c < ground.Length; c++) there[c] = ground[c] && cover[c] == null;

        // An escape: steps to where the goal is nearer are free, steps away from it dear.
        int[] far = null;
        if (escape && goalCell >= 0)
        {
            far = new int[w * h];
            Array.Fill(far, int.MaxValue);
            far[goalCell] = 0;
            var spread = new Queue<int>();
            spread.Enqueue(goalCell);
            while (spread.Count > 0)
            {
                int c = spread.Dequeue();
                foreach (int n in new[] { c - 1, c + 1, c - w, c + w })
                    if (n >= 0 && n < ground.Length && Math.Abs(n % w - c % w) <= 1 && ground[n] && far[n] == int.MaxValue) { far[n] = far[c] + 1; spread.Enqueue(n); }
            }
        }
        bool Refuge(int c, long time)
        {
            if (cover[c] == null) return true;
            if (!Stand(c) || far[c] > far[start]) return false;
            for (int t = 0; t <= RefugeMs; t += 200) if (Hit(c, time + t, slack)) return false;
            return true;
        }

        int rest = (int)(_stopLagMs + _goLagMs) + 400;
        var nodes = new List<(int Cell, long Time, int From, int Dir, bool Waits, long Since, int At)>();
        var open = new PriorityQueue<int, float>();
        var seen = new bool[(long)ground.Length * 2 * buckets];
        void Add(int c, long time, int from, int dir, bool waits, float cost, long since, int at) { nodes.Add((c, time, from, dir, waits, since, at)); open.Enqueue(nodes.Count - 1, cost); }
        Add(start, now, -1, -1, true, 0, now, start);
        int end = -1;
        while (open.TryDequeue(out int k, out float cost) && nodes.Count < MostNodes)
        {
            var (c, time, from, dir, waits, since, setOff) = nodes[k];
            // The same place at the same point of the beat: the first there is the best.
            long key = Math.Min(buckets - 1, (oneBeat ? (time - now) % beat : time - now) / BucketMs) * ground.Length * 2 + c + (waits ? ground.Length : 0);
            if (seen[key]) continue;
            seen[key] = true;
            if ((far != null ? c != start && Refuge(c, time) : there[c]) && from >= 0 && !waits) { end = k; break; }
            if (time - now > Horizon) continue;
            // No run shorter than half a second: by ear you cannot stop sooner.
            if (Stand(c) && (waits || (At(c) - At(setOff)).Length() >= least) && (cover[c] == null || !Hit(c, time + 100, slack)) && (cover[c] != null || !waits || time - now < 12000))
            {
                Vector2 a = At(c);
                // Not at the very edge, and in a trap's middle: said with some room for a late stop.
                float poor = waits ? 0 : 350 + (cover[c] != null ? 100 + 25 * Math.Max(Math.Abs(cover[c][0].G.X - a.X), Math.Abs(cover[c][0].G.Y - a.Y))
                    : near.Any(s => Math.Abs(s.G.X - a.X) < 19f && Math.Abs(s.G.Y - a.Y) < 19f) ? 300 : 0);
                Add(c, time + 100, k, -1, true, cost + 100 + poor, waits ? since : time, c);
            }
            // A stop takes its time: to stand, to hear the next word, to set off.
            if (waits && from >= 0 && time - since < (c == start ? delay : rest)) continue;
            if (waits) since = time;
            if (from < 0) { if (cover[c] == null) continue; time = since = now + delay; }     // no time to stand: as soon as you can
            int cx = c % w, cy = c / w;
            Vector2 v = At(c);
            for (int dy = -1, i = 0; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++, i++)
                {
                    int x = cx + dx, y = cy + dy, n = y * w + x;
                    if (dx == 0 && dy == 0 || x < 0 || y < 0 || x >= w || y >= h || !ground[n]) continue;
                    if (!Walkable((int)v.X + dx, (int)v.Y + dy) || !Walkable((int)v.X + 2 * dx, (int)v.Y + 2 * dy)) continue;
                    float len = Cell * (dx != 0 && dy != 0 ? 1.414f : 1f);
                    long at = time + (long)(len / _runSpeed * 1000);
                    // The longer the run, the less sure when you are where.
                    if (cover[n] != null && Hit(n, at, slack + (int)Math.Min(150, (at - since) * 0.08f)))
                    {
                        if (!through || cover[start] == null || cover[n].Any(s => !cover[start].Contains(s))) continue;
                    }
                    // Few turns, least of all among spikes, and not along the walls.
                    float more = (at - time) + (dir >= 0 && dir != i ? cover[n] != null || beside[n] != null ? 5000 : 1200 : 0) + (Clearance(x0 + x * Cell, y0 + y * Cell) < 5 ? 15 : 0)
                        + (beside[n] != null && Struck(beside[n], at, 0) ? 150 : 0);           // nor beside spikes that are out
                    if (far != null && far[n] != int.MaxValue && far[c] != int.MaxValue) more += Math.Max(0, far[n] - far[c]) * AwayCost;
                    Add(n, at, k, i, false, cost + more, since, setOff);
                }
        }
        if (end < 0) return null;
        var chain = new List<int>();
        for (int k = end; k >= 0; k = nodes[k].From) chain.Add(k);
        chain.Reverse();
        int go = chain.FindIndex(k => !nodes[k].Waits);          // the first step away
        if (go <= 0) return null;
        int stop = chain.FindIndex(go, k => nodes[k].Waits);
        var run = new SpikeRun { Last = stop < 0 && (far == null || there[nodes[end].Cell]), Path = new List<(int X, int Y)>() };
        run.Depart = nodes[chain[go - 1]].From < 0 ? now + delay : nodes[chain[go - 1]].Time;
        Vector2 last = At(nodes[chain[go - 1]].Cell);
        run.Path.Add(((int)last.X, (int)last.Y));
        for (int i = go; i < (stop < 0 ? chain.Count : stop); i++)
        {
            Vector2 to = At(nodes[chain[i]].Cell), step = (to - last) / Cell;
            for (int j = 1; j <= Cell; j++) run.Path.Add(((int)(last.X + step.X * j), (int)(last.Y + step.Y * j)));
            last = to;
        }
        run.End = last;
        return run;
    }

    /// <summary>A row of spikes is named once, not trap by trap; null when it was just named, the
    /// trap's own name when it stands alone.</summary>
    private string SpikeRowName(long id, string own, long now)
    {
        if (!_spikes.TryGetValue(id, out Spike s) || s.Row == null || s.Row.All.Count < 3) return own;
        if (now - s.Row.SaidMs < RearmMs) return null;
        s.Row.SaidMs = now;
        return T($"{s.Row.All.Count} spike traps in a row", $"{s.Row.All.Count} trampas de pinchos en fila");
    }
}
