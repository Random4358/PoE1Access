using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore.Shared.Enums;
using static PoE1Access.Loc;

namespace PoE1Access;

// The map kept as the game has it now. ExileApi's RawPathfindingData and RawTerrainTargetingData
// are read once per area (AreaCache), so a door opened after arriving stayed shut in the mod's map:
// everything behind it had "no route", and enemies there made no sound (29 Dec 2026, The Lower
// Prison; the live map had it all reachable). The game's own bytes are looked at twice a second
// (half a millisecond) and only the rows that changed are taken over.
//   A cell is half a byte, the low half first; a row is BytesPerRow bytes.
internal sealed partial class Navigator
{
    private const int MapCheckMs = 500;
    private byte[] _walkBytes, _sightBytes;

    /// <summary>Takes over what changed in the game's map since the last look.</summary>
    private void UpdateMap()
    {
        var terrain = _gc.IngameState.Data.Terrain;
        int row = terrain.BytesPerRow;
        // Read while the area was still loading: another map's size, or no map to see through. The
        // whole of it is read again.
        if (OtherMap(_gridW, _gridH, row, terrain.LayerMelee.Last - terrain.LayerMelee.First) || _sightGrid == null)
        {
            if (_sightGrid != null) PluginLog.Write("Map of another size: read again");
            LoadMap();
            return;
        }
        byte[] Bytes(long first, long last)
        {
            long size = last - first;
            return first < 0x10000 || row <= 0 || size != (long)row * _gridH || size > 64_000_000 ? null : _gc.Memory.ReadBytes(first, (int)size);
        }
        int walk = TakeRows(_grid, ref _walkBytes, Bytes(terrain.LayerMelee.First, terrain.LayerMelee.Last), row);
        int sight = _sightGrid == null ? 0 : TakeRows(_sightGrid, ref _sightBytes, Bytes(terrain.LayerRanged.First, terrain.LayerRanged.Last), row);
        if (walk == 0 && sight == 0) return;
        PluginLog.Write($"Map changed: {walk} cells to walk on, {sight} to see through");
        _uxCache = null;
        _exploredCache = null;
        _guidePathMs = 0;   // the guide looks for its way again at once
    }

    /// <summary>Whether the game's map (bytes a row, bytes in all) has another size than the grid.
    /// No map at all, between two areas, is not another one.</summary>
    private static bool OtherMap(int width, int height, int row, long size) =>
        row > 0 && size > 0 && size <= 64_000_000 && size % row == 0 && (row * 2 != width || size / row != height);

    /// <summary>Writes the rows that differ from the last look into the grid; how many cells changed.</summary>
    private static int TakeRows(int[][] grid, ref byte[] last, byte[] now, int row)
    {
        if (grid == null || now == null || row <= 0 || now.Length != (long)row * grid.Length) return 0;
        bool known = last != null && last.Length == now.Length;
        if (known && now.AsSpan().SequenceEqual(last)) return 0;
        int changed = 0;
        for (int y = 0; y < grid.Length; y++)
        {
            int at = y * row;
            if (known && now.AsSpan(at, row).SequenceEqual(last.AsSpan(at, row))) continue;
            int[] cells = grid[y];
            for (int x = 0; x < cells.Length && x / 2 < row; x++)
            {
                int v = now[at + x / 2] >> ((x & 1) * 4) & 15;
                if (cells[x] != v) { cells[x] = v; changed++; }
            }
        }
        last = now;
        return changed;
    }

    // ---- A way that is only closed by a door you can open ----

    private const int DoorCells = 8;              // about half a doorway
    private HashSet<int> _doorway;                // cells of shut doors, open to the search now running
    private bool _pathThroughDoor;                // the last route found goes through a shut door
    private Func<Vector2, List<Vector2>> _shutDoors;

    /// <summary>Doors known here that are shut: the map has no ground where they stand. Not the
    /// locked ones, which a lever opens.</summary>
    private List<Vector2> ShutDoors(Vector2 p) => Try(() => List(Cat.Doors, p)
        .Where(d => Clearance((int)PosOf(d).X, (int)PosOf(d).Y) < MinPassable)
        .Where(d => ((d.Label ?? "") + (d.E == null ? "" : Try(() => d.E.RenderName, ""))).IndexOf("Locked", StringComparison.OrdinalIgnoreCase) < 0)
        .Select(PosOf).ToList(), new List<Vector2>());

    private List<(int X, int Y)> PathThroughDoors(Vector2 a, Vector2 b, int maxExpand)
    {
        var doors = (_shutDoors ??= ShutDoors)(a);
        if (doors.Count == 0) return null;
        var cells = new HashSet<int>();
        foreach (var d in doors)
            for (int y = -DoorCells; y <= DoorCells; y++)
                for (int x = -DoorCells; x <= DoorCells; x++)
                    if (x * x + y * y <= DoorCells * DoorCells && InGrid((int)d.X + x, (int)d.Y + y)) cells.Add(((int)d.Y + y) * _gridW + (int)d.X + x);
        _doorway = cells;
        var path = FindPathWith(a, b, maxExpand, MinPassable);
        _pathThroughDoor = path != null;
        if (path == null) _doorway = null;
        return path;
    }
}
