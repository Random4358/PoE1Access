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
        public bool Out, Listed;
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
    private const float SpikeEdge = 4.5f;
    private const int SpikeHurtMs = 150;        // from the start of the rise (0.23 s measured)
    private const int SpikeSoonMs = 1500;       // a hit nearer than this is warned of
    private const float SpikeRouteCells = 18f;  // spikes this near on the way: wait or go

    private readonly Dictionary<long, Spike> _spikes = new Dictionary<long, Spike>();
    private readonly List<SpikeRow> _spikeRows = new List<SpikeRow>();
    private readonly Dictionary<int, byte> _spikeWalk = new Dictionary<int, byte>(), _spikeSight = new Dictionary<int, byte>();
    private long _spikeTickMs, _spikeSaidMs, _spikeAtMs;
    private long _nextSpikeLookMs;
    private Vector2 _spikeToldAt;
    private int _spikeTold;
    private const int SpikeSpareMs = 600;       // told this long before it is too late
    private Vector2 _spikeAt, _spikeMove, _spikeTurn;
    private bool _spikeCourse;                  // more of the way out follows after _spikeTurn
    private float _runSpeed = 30f;
    private enum SpikeCall { None, Wait, Go, Blocked }
    private SpikeCall _spikeCall;
    private Vector2? _spikeVia;                 // the safe spot the guide leads to first
    private long _spikeViaMs = -100000;
    private bool _spikeViaTold;
    private int _spikeNoWay;
    private int _spikeCalls;

    private void ResetSpikes()
    {
        _spikes.Clear();
        _spikeRows.Clear();
        _spikeWalk.Clear();
        _spikeSight.Clear();
        _spikeCall = SpikeCall.None;
        _spikeCalls = 0;
        _spikeVia = null;
        _spikeViaMs = -100000;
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
                bool isOut = SpikeOut(s);
                if (!gap && isOut && !s.Out) SpikeRose(row, s, now);
                else if (!gap && !isOut && s.Out && row.InStep && now - s.RiseMs is > 500 and < 6000) s.OutMs = (int)(now - s.RiseMs);
                s.Out = isOut;
            }
        }
        if (_spikes.Count > 0) CallSpikes(now, p);
    }

    /// <summary>A trap seen rising. Two equal waits, of one trap or of two in the row, are the beat;
    /// after a pause the first rise puts the whole row back in step.</summary>
    private static void SpikeRose(SpikeRow row, Spike s, long now)
    {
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
                else row.Misses = 0;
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

    /// <summary>Whether you get over the spikes ahead on the route, to the next ground without any
    /// or to its end, starting at that time.</summary>
    private bool RunsClear(List<Vector2> way, long start, float speed, int slack)
    {
        float gone = 0, clear = 0;
        bool been = false;
        for (int i = 0; i < way.Count; i++)
        {
            float d = i == 0 ? 0 : (way[i] - way[i - 1]).Length();
            gone += d;
            if (OnSpikes(way[i]))
            {
                been = true;
                clear = 0;
                if (Hurts(way[i], start + (long)(gone / speed * 1000), slack)) return false;
            }
            else if (been && (clear += d) >= 3f) return true;
        }
        return true;
    }

    // ---- What you are told ----

    private void CallSpikes(long now, Vector2 p)
    {
        if (!DodgeWarnings || _wasDead) return;
        bool on = OnSpikes(p);
        // Told before you are there, to stand on it and not run past it into the next spikes.
        if (_spikeVia is Vector2 stop && _guideTarget != null && !_spikeViaTold && _spikeMove.Length() > 12f && (stop - p).Length() < _runSpeed * 0.4f + 3f)
        {
            _spikeViaTold = true;
            _spikeCall = SpikeCall.Wait;
            SaySpikes(T("Stop here", "Para aquí"));
        }
        if (_spikeVia is Vector2 via && (_guideTarget == null || !on && (via - p).Length() < 6f))
        {
            _spikeVia = null;       // there: on from here
            _spikeViaTold = false;
            _spikeViaMs = 0;
            _guidePathMs = 0;
            return;
        }
        if (_guidePathMs == 0 && _guideTarget != null) return;   // a new way is looked for first
        List<Vector2> way = GuideWay(p);
        if (!on)
        {
            float ahead = float.MaxValue, gone = 0;
            for (int i = 1; way != null && i < way.Count && gone <= SpikeRouteCells; i++)
            {
                gone += (way[i] - way[i - 1]).Length();
                if (OnSpikes(way[i])) { ahead = gone; break; }
            }
            if (ahead > SpikeRouteCells) { _spikeCall = SpikeCall.None; _spikeCalls = 0; return; }
            if (!InStepAlong(way)) return;
            if (_spikeCalls >= 12) return;      // you are staying here
            bool Good(long at) => RunsClear(way, at, _runSpeed, 150) && RunsClear(way, at, _runSpeed * 0.9f, 100);
            SpikeCall call;
            if (Good(now + 200) && Good(now + 500)) call = SpikeCall.Go;
            else if (_spikeCall == SpikeCall.Go && Good(now + 50)) call = SpikeCall.Go;
            else
            {
                long period = _spikeRows.Max(r => r.PeriodMs);
                call = SpikeCall.Blocked;
                for (long t = 300; t <= period + 300 && call == SpikeCall.Blocked; t += 150)
                    if (Good(now + t) && Good(now + t + 300)) call = SpikeCall.Wait;
            }
            // No single run gets you there, as against a wave: from one safe spot to the next.
            if (call == SpikeCall.Blocked && now - _spikeViaMs > 3000)
            {
                _spikeViaMs = now;
                _spikeVia = NextSafeSpot(way, p, now);
                _spikeViaTold = false;
                if (_spikeVia != null) { _guidePathMs = 0; return; }   // the guide looks for the way there
            }
            if (call == SpikeCall.Blocked && _spikeVia != null && now - _spikeViaMs < 800) return;
            if (call == SpikeCall.Blocked && ++_spikeNoWay < 80) return;      // a moment later there may be one
            if (call != SpikeCall.Blocked) _spikeNoWay = 0;
            if (call == _spikeCall || call == SpikeCall.Wait && _spikeCall == SpikeCall.Blocked) return;
            _spikeCall = call;
            _spikeCalls++;
            string text = call switch
            {
                SpikeCall.Go => T($"Go now, {DirName(ScreenDir(p, WayPoint(way, 24f)))}", $"Ve ahora, {DirName(ScreenDir(p, WayPoint(way, 24f)))}"),
                SpikeCall.Wait => T("Spikes, wait", "Pinchos, espera"),
                _ => T("Spikes, no clear run this way", "Pinchos, sin paso libre por aquí"),
            };
            SaySpikes(text);
            return;
        }

        if (!_spikeViaTold) _spikeCall = SpikeCall.None;
        _spikeCalls = 0;
        if (now < _nextSpikeLookMs || !_spikes.Values.Where(s => Over(s, p)).All(s => s.Row.InStep)) return;
        _nextSpikeLookMs = now + 150;
        // Told twice and you stay: you know.
        if ((p - _spikeToldAt).Length() > 6f) { _spikeToldAt = p; _spikeTold = 0; }
        if (_spikeTold >= 2) return;
        // Just told: time to do it, unless you are already at the turn.
        if (now - _spikeSaidMs < 1500 && (!_spikeCourse || (_spikeTurn - p).Length() > 5f)) return;
        bool moving = _spikeMove.Length() > 12f;
        bool known = way != null && InStepAlong(way);
        Vector2 on1 = way == null ? Vector2.Zero : WayPoint(way, 12f);
        if (moving && known && RunsClear(way, now, _runSpeed, 60) && Vector2.Dot(_spikeMove, on1 - p) > 0) return;   // on your way, and it is clear
        // Going on as you are, when are you hit?
        int hitMs = -1;
        Vector2 at = p;
        for (int t = 0; t <= 6000 && hitMs < 0; t += 100)
        {
            if (Hurts(at, now + t, 60)) hitMs = t;
            Vector2 next = at + (moving && t < 1500 ? _spikeMove * 0.1f : Vector2.Zero);
            if (Walkable((int)next.X, (int)next.Y)) at = next;
        }
        if (hitMs < 0) return;
        // The spikes behind a wave stay out for long, so a second and a half can be too late to get
        // anywhere: told while there is still a way out, and soon there would be none.
        bool forward = known && RunsClear(way, now + 350, _runSpeed, 60);
        if (forward)
        {
            if (hitMs > SpikeSoonMs && RunsClear(way, now + 350 + SpikeSpareMs, _runSpeed, 60)) return;
            _spikeSaidMs = now;
            _spikeTold++;
            _spikeTurn = on1;
            string dir = DirName(ScreenDir(p, on1));
            SaySpikes(T($"Spikes, go on, {dir}", $"Pinchos, sigue, {dir}"));
            return;
        }
        if (!StepOut(p, now, out Vector2 turn, out bool last)) return;
        // Between two stretches of the way out the next is told at once.
        bool under = _spikeCourse && now - _spikeSaidMs < 8000 && (_spikeTurn - p).Length() <= 5f;
        if (!under && hitMs > SpikeSoonMs && StepOut(p, now + SpikeSpareMs, out _, out _)) return;
        _spikeCourse = !last;
        if (moving && (turn - p).Length() > 1f && Vector2.Dot(Vector2.Normalize(_spikeMove), Vector2.Normalize(turn - p)) > 0.8f) return;   // you are doing it
        _spikeSaidMs = now;
        _spikeTold++;
        _spikeTurn = turn;
        string to = DirName(ScreenDir(p, turn));
        int steps = Steps((turn - p).Length());
        SaySpikes(T($"Spikes, {to}, {steps}", $"Pinchos, {to}, {steps}"));
    }

    private void SaySpikes(string text)
    {
        _say(text);
        PluginLog.Write("Spike call: " + text);
    }

    /// <summary>The guide's way from where you stand, a point every three cells; null without one.</summary>
    private List<Vector2> GuideWay(Vector2 p)
    {
        if (_guideTarget == null || _guideWaits || _guidePath == null || _guidePath.Count < 2) return null;
        int nearest = 0;
        float best = float.MaxValue;
        for (int i = 0; i < _guidePath.Count; i++)
        {
            float d = (new Vector2(_guidePath[i].X, _guidePath[i].Y) - p).LengthSquared();
            if (d < best) { best = d; nearest = i; }
        }
        var way = new List<Vector2> { p };
        for (int i = nearest + 3; i < _guidePath.Count && way.Count < 200; i += 3) way.Add(new Vector2(_guidePath[i].X, _guidePath[i].Y));
        way.Add(new Vector2(_guidePath[^1].X, _guidePath[^1].Y));
        return way;
    }

    private static Vector2 WayPoint(List<Vector2> way, float cells)
    {
        float gone = 0;
        for (int i = 1; i < way.Count; i++) if ((gone += (way[i] - way[i - 1]).Length()) >= cells) return way[i];
        return way[^1];
    }

    /// <summary>Whether the beat of the spikes on this way is known and in step.</summary>
    private bool InStepAlong(List<Vector2> way)
    {
        bool any = false;
        foreach (SpikeRow row in _spikeRows)
        {
            if (!row.All.Any(s => way.Any(w => Over(s, w)))) continue;
            if (row.PeriodMs <= 0 || !row.InStep) return false;
            any = true;
        }
        return any;
    }

    /// <summary>The first of the safe spots (ground without spikes) by which you get along this way,
    /// soonest there, each run between two of them clear at a somewhat slower walk; null without.</summary>
    private Vector2? NextSafeSpot(List<Vector2> way, Vector2 p, long now)
    {
        const int Cell = 3;
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        var known = _spikes.Values.Where(s => s.Row.PeriodMs > 0 && s.Row.InStep).ToList();
        if (known.Count == 0) return null;
        int x0 = (int)known.Min(s => s.Min.X) - 12, y0 = (int)known.Min(s => s.Min.Y) - 12;
        int w = ((int)known.Max(s => s.Max.X) + 12 - x0) / Cell + 1, h = ((int)known.Max(s => s.Max.Y) + 12 - y0) / Cell + 1;
        if (w > 400 || h > 400) return null;
        Vector2 At(int c) => new Vector2(x0 + c % w * Cell, y0 + c / w * Cell);
        int CellOf(Vector2 v, bool safe)
        {
            int cx = (int)Math.Round((v.X - x0) / Cell), cy = (int)Math.Round((v.Y - y0) / Cell), best = -1;
            float near = float.MaxValue;
            for (int y = cy - 2; y <= cy + 2; y++)
                for (int x = cx - 2; x <= cx + 2; x++)
                {
                    if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    Vector2 a = At(y * w + x);
                    if (!Passable((int)a.X, (int)a.Y)) continue;
                    float d = (a - v).Length() + (safe && OnSpikes(a) ? 100f : 0f);
                    if (d < near) { near = d; best = y * w + x; }
                }
            return best;
        }
        // Which spikes cover each spot, and the safe spots that hang together (from 1).
        var ground = new bool[w * h];
        var cover = new Spike[w * h][];
        var spot = new int[w * h];
        for (int c = 0; c < ground.Length; c++)
        {
            Vector2 a = At(c);
            if (!(ground[c] = Passable((int)a.X, (int)a.Y))) continue;
            var over = _spikes.Values.Where(s => Over(s, a)).ToArray();
            if (over.Length > 0) cover[c] = over;
        }
        IEnumerable<int> Next(int c)
        {
            int cx = c % w, cy = c / w;
            Vector2 a = At(c);
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int x = cx + dx, y = cy + dy;
                    if (dx == 0 && dy == 0 || x < 0 || y < 0 || x >= w || y >= h || !ground[y * w + x]) continue;
                    if (Passable((int)a.X + dx, (int)a.Y + dy) && Passable((int)a.X + 2 * dx, (int)a.Y + 2 * dy)) yield return y * w + x;
                }
        }
        int spots = 0;
        for (int c = 0; c < ground.Length; c++)
        {
            if (!ground[c] || cover[c] != null || spot[c] != 0) continue;
            spots++;
            var flood = new Stack<int>();
            flood.Push(c);
            spot[c] = spots;
            while (flood.Count > 0)
                foreach (int n in Next(flood.Pop()))
                    if (cover[n] == null && spot[n] == 0) { spot[n] = spots; flood.Push(n); }
        }
        // Where the way leaves the spikes for good, or its end among them.
        int lastOn = way.FindLastIndex(OnSpikes);
        int goal = CellOf(way[Math.Min(way.Count - 1, lastOn + 2)], lastOn + 1 < way.Count), start = CellOf(p, true);
        if (goal < 0 || start < 0 || spot[start] == 0) return null;
        int goalSpot = spot[goal];

        bool Hit(int c, long time)
        {
            foreach (Spike s in cover[c])
            {
                long period = s.Row.PeriodMs;
                if (period <= 0 || s.RiseMs <= 0) return true;
                long phase = ((time - s.RiseMs) % period + period) % period;
                if (phase > period - 150) phase -= period;
                if (phase >= SpikeHurtMs - 150 && phase <= s.OutMs + 150) return true;
            }
            return false;
        }
        float speed = _runSpeed * 0.9f;
        long beat = known.Max(s => s.Row.PeriodMs);
        var reached = new Dictionary<int, long> { [spot[start]] = now };     // safe spot -> soonest there
        var entry = new Dictionary<int, int> { [spot[start]] = start };
        var first = new Dictionary<int, int>();                              // -> the first spot on the way to it
        var todo = new PriorityQueue<int, long>();
        todo.Enqueue(spot[start], now);
        var done = new HashSet<int>();
        var cost = new float[w * h];
        int end = 0;
        while (end == 0 && todo.TryDequeue(out int from, out _))
        {
            if (!done.Add(from)) continue;
            if (from == goalSpot && goalSpot != 0) { end = from; break; }
            for (long leave = reached[from] + 400; leave <= reached[from] + 400 + beat; leave += 400)
            {
                Array.Fill(cost, float.MaxValue);
                var open = new PriorityQueue<int, float>();
                cost[entry[from]] = 0;
                open.Enqueue(entry[from], 0);
                while (open.TryDequeue(out int c, out float d))
                {
                    if (d > cost[c]) continue;
                    int here = spot[c];
                    if (here != 0 && here != from || c == goal && goalSpot == 0)
                    {
                        int to = here != 0 ? here : -1;
                        long at = leave + (long)(d / speed * 1000);
                        if (!reached.TryGetValue(to, out long sooner) || at < sooner)
                        {
                            reached[to] = at;
                            entry[to] = c;
                            first[to] = from == spot[start] ? to : first[from];
                            if (to == -1) end = -1; else todo.Enqueue(to, at);
                        }
                        continue;
                    }
                    Vector2 a = At(c);
                    foreach (int n in Next(c))
                    {
                        Vector2 b = At(n);
                        float nd = d + (b - a).Length() + (Clearance((int)b.X, (int)b.Y) < 5 ? 0.5f : 0f);
                        if (nd >= cost[n] || cover[n] != null && Hit(n, leave + (long)(nd / speed * 1000))) continue;
                        cost[n] = nd;
                        open.Enqueue(n, nd);
                    }
                }
            }
        }
        PluginLog.Write($"Spikes: {spots} safe spots, {(end == 0 ? "no way by them" : $"on in {(reached[end] - now) / 1000.0:0.0} s")}, at {_runSpeed:0} cells a second, looked for {System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms");
        if (end == 0 || !first.TryGetValue(end, out int hop)) return null;
        if (hop == -1) return At(goal);
        // Not its very edge: a spot with only safe ground around it, if there is one near.
        Vector2 into = At(entry[hop]);
        var inner = Enumerable.Range(0, ground.Length).Where(c => spot[c] == hop && (At(c) - into).Length() < 15f && Next(c).All(n => cover[n] == null) && Next(c).Count() >= 5)
            .OrderBy(c => (At(c) - into).Length()).Select(c => (Vector2?)At(c)).FirstOrDefault();
        return inner ?? into;
    }

    /// <summary>The nearest ground you reach unhurt and where nothing comes up for a while: beside
    /// the spikes, else where they have just gone in. Gives the end of the first straight stretch.</summary>
    private bool StepOut(Vector2 p, long now, out Vector2 turn, out bool last)
    {
        const int Cell = 3, Around = 70;
        turn = p;
        last = true;
        var cost = new Dictionary<(int, int), float> { [(0, 0)] = 0 };
        var from = new Dictionary<(int, int), (int, int)>();
        var open = new PriorityQueue<(int X, int Y), float>();
        open.Enqueue((0, 0), 0);
        Vector2 At((int X, int Y) c) => p + new Vector2(c.X * Cell, c.Y * Cell);
        (int X, int Y)? found = null;
        while (open.TryDequeue(out var c, out float d))
        {
            if (d > cost[c]) continue;
            if (c != (0, 0) && !OnSpikes(At(c))) { found = c; break; }
            // Without any in reach, ground the spikes have just left: the longest rest there is.
            long there = now + 350 + (long)(d / _runSpeed * 1000);
            if (found == null && c != (0, 0) && !HurtsWithin(At(c), there, 4000, 60)) found = c;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    var n = (c.X + dx, c.Y + dy);
                    if (Math.Abs(n.Item1) > Around || Math.Abs(n.Item2) > Around) continue;
                    Vector2 g = At(n);
                    if (!Passable((int)g.X, (int)g.Y) || !LineWalkable(At(c), g)) continue;
                    float nd = d + Cell * (dx != 0 && dy != 0 ? 1.414f : 1f) + (Clearance((int)g.X, (int)g.Y) < 5 ? 1.5f : 0f);   // not along the walls
                    if (cost.TryGetValue(n, out float o) && o <= nd) continue;
                    if (Hurts(g, now + 350 + (long)(nd / _runSpeed * 1000), 50)) continue;
                    cost[n] = nd;
                    from[n] = c;
                    open.Enqueue(n, nd);
                }
        }
        if (found == null) return false;
        // In real stretches, as the guide tells them: no step or two round a corner.
        var path = new List<(int X, int Y)>();
        for (var k = found.Value; ; k = from[k]) { Vector2 g = At(k); path.Insert(0, ((int)g.X, (int)g.Y)); if (k == (0, 0)) break; }
        turn = At(found.Value);
        var legs = BuildLegs(path);
        if (legs.Count > 1) { turn = legs[0].End; last = false; }
        return true;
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
