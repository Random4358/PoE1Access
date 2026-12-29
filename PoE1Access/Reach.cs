using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static PoE1Access.Loc;

namespace PoE1Access;

// What can be walked to. The map is cut into regions: ground you can walk between without opening
// anything. So whether there is a way is known before one is looked for, and a search that starts
// always ends at its goal. Before (29 Dec 2026, "it seems inconsistent") a route was missing when:
//   - the search gave up after a number of cells, on large areas;
//   - it aimed at the nearest bit of ground beside the target, which could be cut off;
//   - the only way led through a shut door that had left the game's range and was forgotten (The
//     Lower Prison is two halves with one door between them).
internal sealed partial class Navigator
{
    private const int SnapCells = 8;          // from a target to the ground beside it
    private const int TinyRegion = 200;       // a scrap of ground no one stands on
    private const int PocketRegion = 3000;    // ground closed off around a thing (a Coven's Cauldron)
    private const int NearCellsShort = 30;    // how far from such a thing a way may end

    private sealed class RegionMap
    {
        public int[] Of;                                    // region of each cell, 0 for none
        public readonly List<int> Size = new List<int> { 0 };
    }

    // For ground of 2 or more and of 3 or more; worked out again when the map changes.
    private readonly RegionMap[] _regions = new RegionMap[2];
    private float _pathGap;                   // how far short of the target the last route ends

    private void ForgetRegions() { _regions[0] = _regions[1] = null; }

    private RegionMap RegionsOf(int min)
    {
        ref RegionMap slot = ref _regions[min - MinPassable];
        if (slot != null && slot.Of.Length == _gridW * _gridH) return slot;
        var r = new RegionMap { Of = new int[_gridW * _gridH] };
        var stack = new Stack<int>();
        for (int i = 0; i < r.Of.Length; i++)
        {
            if (r.Of[i] != 0 || Clearance(i % _gridW, i / _gridW) < min) continue;
            int id = r.Size.Count, count = 0;
            r.Of[i] = id;
            stack.Push(i);
            while (stack.Count > 0)
            {
                int c = stack.Pop(), x = c % _gridW, y = c / _gridW;
                count++;
                // Corners are never cut, so four neighbours say all.
                if (x > 0) Take(c - 1, x - 1, y);
                if (x < _gridW - 1) Take(c + 1, x + 1, y);
                if (y > 0) Take(c - _gridW, x, y - 1);
                if (y < _gridH - 1) Take(c + _gridW, x, y + 1);
            }
            r.Size.Add(count);

            void Take(int cell, int cx, int cy)
            {
                if (r.Of[cell] != 0 || Clearance(cx, cy) < min) return;
                r.Of[cell] = id;
                stack.Push(cell);
            }
        }
        return slot = r;
    }

    /// <summary>The nearest cell to a place, within some cells, that passes the test; -1 for none.</summary>
    private int NearestCell(Vector2 at, int within, Func<int, bool> ok)
    {
        int ax = (int)at.X, ay = (int)at.Y, best = -1, bestD = within * within + 1;
        for (int y = Math.Max(0, ay - within); y <= Math.Min(_gridH - 1, ay + within); y++)
            for (int x = Math.Max(0, ax - within); x <= Math.Min(_gridW - 1, ax + within); x++)
            {
                int d = (x - ax) * (x - ax) + (y - ay) * (y - ay);
                if (d < bestD && ok(y * _gridW + x)) { bestD = d; best = y * _gridW + x; }
            }
        return best;
    }

    /// <summary>Where a route from here starts: not on a scrap of ground if there is better by it.</summary>
    private int StartCell(RegionMap r, Vector2 a)
    {
        int c = NearestCell(a, 4, i => r.Size[r.Of[i]] >= TinyRegion);
        return c >= 0 ? c : NearestCell(a, 4, i => r.Of[i] != 0);
    }

    /// <summary>The region a target stands in, 0 when it stands on none worth the name.</summary>
    private int RegionAt(RegionMap r, Vector2 b)
    {
        int id = r.Of[(int)b.Y * _gridW + (int)b.X];
        return r.Size[id] >= TinyRegion ? id : 0;
    }

    /// <summary>The way from a to b, null when none is known. Sets _pathThroughDoor (it leads
    /// through a shut door) and _pathGap (it ends that far from the target, which is closed off).</summary>
    private List<(int X, int Y)> FindPath(Vector2 a, Vector2 b)
    {
        _doorway = null;
        _pathThroughDoor = false;
        _pathGap = 0;
        if (_grid == null || !InGrid((int)a.X, (int)a.Y) || !InGrid((int)b.X, (int)b.Y)) return null;
        RegionMap ground = RegionsOf(MinPassable);
        int start = StartCell(ground, a);
        if (start < 0) return null;
        int home = ground.Of[start], there = RegionAt(ground, b);

        if (there == 0 || there == home)
        {
            // Clear of the walls if that works, else along them.
            RegionMap wide = RegionsOf(3);
            int s3 = StartCell(wide, a);
            int g3 = s3 < 0 ? -1 : NearestCell(b, SnapCells, i => wide.Of[i] == wide.Of[s3] && ground.Of[i] == home);
            if (g3 >= 0) return SearchPath(s3, g3, 3);
            int g2 = NearestCell(b, SnapCells, i => ground.Of[i] == home);
            if (g2 >= 0) return SearchPath(start, g2, MinPassable);
        }

        // Through a door you can open (LiveMap.cs).
        var doors = (_shutDoors ??= ShutDoors)(a);
        if (doors.Count > 0)
        {
            var open = ThroughDoors(ground, home, doors);
            int goal = open.Count > 1 ? NearestCell(b, SnapCells, i => ground.Of[i] != 0 && open.Contains(ground.Of[i]) && (there == 0 || ground.Of[i] == there)) : -1;
            if (goal >= 0)
            {
                _doorway = DoorwayCells(doors);
                var path = SearchPath(start, goal, MinPassable);
                _pathThroughDoor = path != null;
                if (path != null) return path;
                _doorway = null;
            }
        }

        // The ground around it is closed off: as near as you can get.
        if (ground.Size[there] >= PocketRegion) return null;
        int near = NearestCell(b, NearCellsShort, i => ground.Of[i] == home);
        if (near < 0) return null;
        _pathGap = (new Vector2(near % _gridW, near / _gridW) - b).Length();
        return SearchPath(start, near, MinPassable);
    }

    private HashSet<int> DoorwayCells(List<Vector2> doors)
    {
        var cells = new HashSet<int>();
        foreach (var d in doors)
            for (int y = -DoorCells; y <= DoorCells; y++)
                for (int x = -DoorCells; x <= DoorCells; x++)
                    if (x * x + y * y <= DoorCells * DoorCells && InGrid((int)d.X + x, (int)d.Y + y)) cells.Add(((int)d.Y + y) * _gridW + (int)d.X + x);
        return cells;
    }

    /// <summary>The regions you get to from one, opening the shut doors known.</summary>
    private HashSet<int> ThroughDoors(RegionMap r, int home, List<Vector2> doors)
    {
        var beside = doors.Select(d => new HashSet<int>(DoorwayCells(new List<Vector2> { d }).Select(c => r.Of[c]).Where(id => id != 0))).ToList();
        var reached = new HashSet<int> { home };
        for (bool more = true; more;)
        {
            more = false;
            foreach (var b in beside)
                if (b.Overlaps(reached) && !b.IsSubsetOf(reached)) { reached.UnionWith(b); more = true; }
        }
        return reached;
    }

    /// <summary>Things there is a way to first, each group nearest first as given.</summary>
    private List<ScanItem> ReachableFirst(List<ScanItem> items, Vector2 p, List<Vector2> doors)
    {
        if (items.Count < 2 || _grid == null || !InGrid((int)p.X, (int)p.Y)) return items;
        RegionMap ground = RegionsOf(MinPassable);
        int start = StartCell(ground, p);
        if (start < 0) return items;
        var reached = ThroughDoors(ground, ground.Of[start], doors);
        bool Way(Vector2 b)
        {
            if (!InGrid((int)b.X, (int)b.Y)) return false;
            int there = RegionAt(ground, b);
            if (reached.Contains(there)) return true;
            if (ground.Size[there] >= PocketRegion) return false;
            return NearestCell(b, NearCellsShort, i => ground.Of[i] != 0 && reached.Contains(ground.Of[i])) >= 0;
        }
        return items.OrderBy(s => Way(PosOf(s)) ? 0 : 1).ToList();
    }
}
