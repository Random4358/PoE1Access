using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static PoE1Access.Loc;

namespace PoE1Access;

// Explore mode: which unexplored ground comes next, and when (30 Dec 2026, "we should be able to
// play at the same speed as someone with sight"). Tried out on made-up areas, by how far you walk
// until you find the exit and until you have seen nine tenths:
//   * the next ground is the one with the shortest walk to it, over ground you have seen, not the
//     shortest line, with a little added for turning round and for small pockets;
//   * once everything around the place you are led to has come into view (a dead end), the guide
//     goes on from where you are, as anyone looking at the map would.
internal sealed partial class Navigator
{
    private static float TurnCost = 40f, SmallCost = 0f, NookCost = 60f;
    private static bool OldWay;               // the choice until 30 Dec 2026, to compare with
    private const float DeadEndCells = 75f;
    private const int LeftNear = 25;          // cells around the place that must hold something unseen
    private long _nextLeftMs;

    /// <summary>All the ground around the place the guide leads to has been seen by now.</summary>
    private bool NothingLeftThere(long now)
    {
        if (OldWay || now < _nextLeftMs || _seen == null || _grid == null) return false;
        _nextLeftMs = now + 300;
        int cx = (int)_guideLastPos.X, cy = (int)_guideLastPos.Y;
        for (int y = cy - LeftNear; y <= cy + LeftNear; y++)
            for (int x = cx - LeftNear; x <= cx + LeftNear; x++)
                if (InGrid(x, y) && !Seen(x, y) && Passable(x, y)) return false;
        return true;
    }

    private ScanItem ChooseNext(List<ScanItem> options, Vector2 p)
    {
        if (OldWay) return options.FirstOrDefault();
        Vector2 going = _velocity.Length() > 5f ? Vector2.Normalize(_velocity) : Vector2.Zero;
        float Cost(ScanItem s)
        {
            Vector2 to = PosOf(s) - p;
            float turn = going == Vector2.Zero || to.Length() < 1f ? 0f : (1f - Vector2.Dot(going, Vector2.Normalize(to))) / 2f;
            return s.Walk + TurnCost * turn + (s.Rank == 3 ? NookCost : s.Rank == 2 ? SmallCost : 0f);
        }
        return options.OrderBy(Cost).FirstOrDefault();
    }

    // An exit comes first (asked for 30 Dec 2026: "it should always pick unexplored ground that goes
    // towards the exit, not away"): one not found yet, by the way on through unseen ground; then
    // the one last told as "New exit", as long as there is unseen ground nearer to it than you are.
    private Vector2? _towardExit;
    private bool _exitNews;
    private long _exitsArea;
    private int _exitsCount;

    /// <summary>Since the last look an exit was told, or the game sent one you have not seen.</summary>
    private bool ExitNews()
    {
        long area = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
        int count = AreaExits().Count;
        if (area != _exitsArea) { (_exitsArea, _exitsCount, _exitNews) = (area, count, false); _towardExit = null; return false; }
        bool news = _exitNews || count > _exitsCount;
        (_exitsCount, _exitNews) = (count, false);
        return news;
    }

    private ScanItem TowardExit(List<ScanItem> options, Vector2 p)
    {
        var hidden = options.Where(s => s.ToExit >= 0f).OrderBy(s => s.Walk + s.ToExit).FirstOrDefault();
        if (hidden != null) return hidden;
        if (_towardExit is not Vector2 exit) return null;
        float off = (exit - p).Length();
        var nearer = off < 30f ? null : options.Where(s => (PosOf(s) - exit).Length() < off - 10f).OrderBy(s => s.Walk + (PosOf(s) - exit).Length()).FirstOrDefault();
        if (nearer == null) _towardExit = null;     // there, or all seen on that side: on as usual
        return nearer;
    }

    /// <summary>At unexplored ground the guide was leading to: the next one, or false when there is none.
    /// `better`: not there yet, but an exit came up.</summary>
    private bool ExploreNext(Vector2 p, bool better = false)
    {
        _uxCache = null;
        var options = UnexploredList(p).Where(s => (PosOf(s) - p).Length() > 20f).ToList();
        var next = (OldWay ? null : TowardExit(options, p)) ?? ChooseNext(options, p);
        if (better && (next == null || (PosOf(next) - _guideLastPos).Length() < 30f)) return false;    // it leads there already
        if (next == null) { _say(T("Area explored", "Área explorada")); return false; }
        // Nothing unseen is left anywhere near where you were going: a dead end, said once it shows.
        bool deadEnd = !OldWay && !better && (_guideLastPos - p).Length() > 13f && !options.Any(s => (PosOf(s) - _guideLastPos).Length() < DeadEndCells);
        string was = _guideName;
        _guideTarget = next;
        _scanChoice = next;
        _guideName = NameOf(next, _guideItemName);
        _guideLastPos = PosOf(next);
        _guidePath = null;
        _guidePathMs = 0;
        string route = RouteText(p, _guideLastPos);
        // The same kind of ground, on the way you were last told: you just go on.
        if (!OldWay && !deadEnd && was == _guideName && _lastPromptWay != Vector2.Zero &&
            WayFrom(p) is Leg on && Vector2.Dot(on.Way, _lastPromptWay) > SameWay) { _legEnd = new Vector2(-1, -1); _gainMs = 0; return true; }
        ResetPrompts();
        // The kind of ground is said when it is another than before.
        string next1 = was == _guideName && !OldWay ? route : $"{_guideName}, {route}";
        // A dead end is told the way a new exit is, not to be cut off, and not in the first words: it
        // was sent to the screen reader eight times and never heard (30 Dec 2026).
        if (deadEnd)
        {
            string text = T($"This way is a dead end. Next: {next1}", $"Este camino no tiene salida. Siguiente: {next1}");
            _nameSaid = text;
            Tell(PoE1Access.News.Arrivals, text, true, true);
        }
        else SayName(T($"Next: {next1}", $"Siguiente: {next1}"));
        return true;
    }

}
