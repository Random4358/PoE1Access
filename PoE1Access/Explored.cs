using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;
using static PoE1Access.Loc;

namespace PoE1Access;

// Explored ground (the scanner's "Explored", asked for 30 Nov 2026): the ground you have already
// seen, in stretches about 40 cells across, nearest first, the one you stand in left out, so you
// can head back into a part you know. Each names what you know there, when anything: an exit you
// have seen, a waypoint, the trial ("Explored ground, by The Climb"). Built from the mod's own
// record of what you have seen; nothing is revealed.
internal sealed partial class Navigator
{
    private const int ExploredBlock = 40, ExploredStep = 2, ExploredMinSamples = 25;
    private List<ScanItem> _exploredCache;
    private long _exploredCacheMs;
    private Vector2 _exploredCachePos;
    private long _exploredArea;

    /// <summary>Listed only once no unexplored ground is left (asked for 29 Dec 2026). Not while the
    /// map is not read yet, or you stand where it is not known: the list is empty then too.</summary>
    private bool NothingUnexplored(Vector2 p) =>
        _grid != null && _seen != null && (Passable((int)p.X, (int)p.Y) || NearestPassable((int)p.X, (int)p.Y, 4) != null) && UnexploredList(p).Count == 0;

    private List<ScanItem> ExploredList(Vector2 p)
    {
        long now = Environment.TickCount64;
        long area = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
        if (_exploredCache != null && area == _exploredArea && now - _exploredCacheMs < 2000 && (p - _exploredCachePos).Length() < 10) return _exploredCache;
        _exploredArea = area;
        var result = new List<ScanItem>();
        if (_seen == null || _grid == null || _gridW <= 0 || _gridH <= 0) return result;

        int bw = (_gridW + ExploredBlock - 1) / ExploredBlock, bh = (_gridH + ExploredBlock - 1) / ExploredBlock;
        var count = new int[bw * bh];
        var sumX = new long[bw * bh];
        var sumY = new long[bw * bh];
        // Seen walkable ground, every other cell (enough to find the stretches, a quarter of the work).
        for (int y = 0; y < _gridH; y += ExploredStep)
            for (int x = 0; x < _gridW; x += ExploredStep)
            {
                int i = y * _gridW + x;
                if (i >= _seen.Length || !_seen[i] || !Passable(x, y)) continue;
                int b = (y / ExploredBlock) * bw + x / ExploredBlock;
                count[b]++; sumX[b] += x; sumY[b] += y;
            }
        int mine = ((int)p.Y / ExploredBlock) * bw + (int)p.X / ExploredBlock;

        // What you know of in the area, to name a stretch by.
        var marks = new List<(Vector2 Pos, string Name)>();
        foreach (var kv in AreaExits().Values)
            if (ExitSeen(kv.Pos)) marks.Add((kv.Pos, kv.Name));
        foreach (var kv in _trialSpots.Values) marks.Add((kv.Pos, kv.Label));
        foreach (Entity e in Entities())
            if (Try(() => e.Type, EntityType.Error) == EntityType.Waypoint)
            {
                Vector2 g = Try(() => e.GridPosNum, Vector2.Zero);
                if (g != Vector2.Zero && ExitSeen(g)) marks.Add((g, T("the waypoint", "el transportador")));
            }

        var entries = new List<(float Dist, ScanItem Item)>();
        for (int b = 0; b < count.Length; b++)
        {
            if (b == mine || count[b] < ExploredMinSamples) continue;
            var centre = new Vector2(sumX[b] / (float)count[b], sumY[b] / (float)count[b]);
            // Lead to seen walkable ground near the middle of the stretch.
            var at = NearestSeenPassable((int)centre.X, (int)centre.Y, ExploredBlock / 2);
            if (at == null) continue;
            var pos = new Vector2(at.Value.X + 0.5f, at.Value.Y + 0.5f);
            int bx = b % bw, by = b / bw;
            var mark = marks.Where(m => (int)m.Pos.X / ExploredBlock == bx && (int)m.Pos.Y / ExploredBlock == by)
                            .OrderBy(m => (m.Pos - pos).LengthSquared()).Select(m => m.Name).FirstOrDefault();
            // How much of it you have seen: a stretch of open ground or a narrow way.
            int cells = count[b] * ExploredStep * ExploredStep;
            string label = cells >= ExploredBlock * ExploredBlock / 3 ? T("Wide explored ground", "Terreno explorado amplio") : T("Explored ground", "Terreno explorado");
            if (!string.IsNullOrEmpty(mark)) label += T($", by {mark}", $", junto a {mark}");
            entries.Add(((pos - p).Length(), new ScanItem { Pos = pos, Label = label, Cat = Cat.Explored }));
        }
        result = entries.OrderBy(e => e.Dist).Take(20).Select(e => e.Item).ToList();
        _exploredCache = result;
        _exploredCacheMs = now;
        _exploredCachePos = p;
        return result;
    }

    /// <summary>The seen walkable cell nearest (x, y) within `radius`, or null.</summary>
    private (int X, int Y)? NearestSeenPassable(int x, int y, int radius)
    {
        for (int r = 0; r <= radius; r++)
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                    int cx = x + dx, cy = y + dy;
                    if (cx < 0 || cy < 0 || cx >= _gridW || cy >= _gridH) continue;
                    int i = cy * _gridW + cx;
                    if (i < _seen.Length && _seen[i] && Passable(cx, cy)) return (cx, cy);
                }
        return null;
    }
}
