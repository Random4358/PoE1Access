using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static PoE1Access.Loc;

namespace PoE1Access;

// What lies beyond a door, in the scanner: every door is only "Door" in the game, and six of them in
// a list said nothing of where they go (asked for 29 Dec 2026). Worked out from the area's ground
// with the door taken as a wall: what is then cut off from you is what the door leads to. Told of it:
// the exits, waypoint and quest things you know there, whether it is a small room, and whether you
// have explored it. An exit not seen yet is only "a new exit", as for unexplored ground.
internal sealed partial class Navigator
{
    private Vector2 _doorHintAt, _doorHintFrom;
    private long _doorHintMs = -100000;
    private string _doorHint = "";

    /// <summary>The ground a door leads to, seen from where you stand: how large, how much of it is
    /// unseen, and which of the places given are on it. Null when there is another way round;
    /// size 0 when the door is in a part you cannot walk to from here.</summary>
    internal static (int Size, int Unseen, bool[] Has)? BeyondDoor(int[][] grid, bool[] seen, int w, int h, int minPass, Vector2 door, Vector2 from, IReadOnlyList<Vector2> places)
    {
        bool Pass(int x, int y) => y >= 0 && y < h && x >= 0 && x < w && grid[y] != null && x < grid[y].Length && grid[y][x] >= minPass;
        int dx = (int)door.X, dy = (int)door.Y;
        var side = new byte[w * h];
        bool apart = false;
        var queue = new Queue<int>();
        foreach (int r in new[] { 6, 9, 12, 16 })
        {
            if ((from - door).Length() <= r + 1) return null;   // in the doorway: neither side is beyond
            Array.Clear(side, 0, side.Length);
            bool Free(int x, int y) => Pass(x, y) && (x - dx) * (x - dx) + (y - dy) * (y - dy) > r * r;
            (int Size, int Unseen) Flood(int x0, int y0, byte mark)
            {
                int size = 0, unseen = 0;
                queue.Clear();
                side[y0 * w + x0] = mark;
                queue.Enqueue(y0 * w + x0);
                while (queue.Count > 0)
                {
                    int c = queue.Dequeue(), cx = c % w, cy = c / w;
                    size++;
                    if (!seen[c]) unseen++;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = cx + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = cy + (k == 2 ? 1 : k == 3 ? -1 : 0);
                        if (!Free(nx, ny) || side[ny * w + nx] != 0) continue;
                        side[ny * w + nx] = mark;
                        queue.Enqueue(ny * w + nx);
                    }
                }
                return (size, unseen);
            }
            // Your side: from the free square nearest to you.
            int best = -1;
            float bestD = float.MaxValue;
            for (int y = (int)from.Y - 5; y <= from.Y + 5; y++)
                for (int x = (int)from.X - 5; x <= from.X + 5; x++)
                    if (Free(x, y) && (new Vector2(x, y) - from).LengthSquared() is var d && d < bestD) { bestD = d; best = y * w + x; }
            if (best < 0) return null;
            Flood(best % w, best / w, 1);

            // A door in a part of the area you cannot walk to from here (the prison's cells, seen from
            // The Warden's Quarters) has no side of yours: everything there would count as beyond it.
            bool mine = false;
            for (int y = dy - r - 3; y <= dy + r + 3 && !mine; y++)
                for (int x = dx - r - 3; x <= dx + r + 3 && !mine; x++)
                    mine = Free(x, y) && side[y * w + x] == 1;
            if (!mine) { apart = true; continue; }

            // Ground just outside the door that you cannot reach: beyond it.
            int total = 0, dark = 0;
            for (int y = dy - r - 3; y <= dy + r + 3; y++)
                for (int x = dx - r - 3; x <= dx + r + 3; x++)
                {
                    if (!Free(x, y) || side[y * w + x] != 0) continue;
                    var (size, unseen) = Flood(x, y, 2);
                    if (size < 100) continue;   // a corner cut off by the door itself
                    total += size;
                    dark += unseen;
                }
            if (total == 0) continue;
            bool On(Vector2 at)
            {
                for (int y = (int)at.Y - 8; y <= at.Y + 8; y++)
                    for (int x = (int)at.X - 8; x <= at.X + 8; x++)
                        if (x >= 0 && x < w && y >= 0 && y < h && side[y * w + x] == 2) return true;
                return false;
            }
            return (total, dark, places.Select(On).ToArray());
        }
        return apart ? (0, 0, new bool[places.Count]) : null;
    }

    /// <summary>", leads to The Lower Prison, unexplored beyond"; "" for anything but a door.</summary>
    private string DoorHint(ScanItem s, string described, Vector2 p, long now)
    {
        if (s.Cat != Cat.Doors && s.Cat != Cat.Trial || _grid == null || _seen == null) return "";
        if (!new[] { T(", open", ", abierta"), T(", closed", ", cerrada"), T(", locked, a lever opens it", ", cerrada con llave, la abre una palanca") }.Any(e => described.EndsWith(e, StringComparison.Ordinal))) return "";
        Vector2 at = PosOf(s);
        if (now - _doorHintMs < 5000 && (at - _doorHintAt).Length() < 2f && (p - _doorHintFrom).Length() < 10f) return _doorHint;
        _doorHintAt = at; _doorHintFrom = p; _doorHintMs = now;
        return _doorHint = Try(() => DoorHintNow(at, p), "") ?? "";
    }

    private string DoorHintNow(Vector2 at, Vector2 p)
    {
        if ((p - at).Length() <= 17) return "";   // you are at it
        // The places you know: the scanner's own exits, waypoint and quest things.
        var places = new[] { Cat.Exits, Cat.Waypoints, Cat.Quest }.SelectMany(c => ListedNearest(c, p))
            .Select(i => (Pos: PosOf(i), Name: NameOf(i, _ => null))).Where(i => i.Name.Length > 0).ToList();
        int known = places.Count;
        // Exits the game has sent, on ground you have not seen: that there is one, not which.
        foreach (var x in AreaExits().Values)
            if (!ExitSeen(x.Pos) && !places.Any(k => (k.Pos - x.Pos).Length() < 5)) places.Add((x.Pos, ""));

        var beyond = BeyondDoor(_grid, _seen, _gridW, _gridH, MinPassable, at, p, places.Select(k => k.Pos).ToList());
        if (beyond == null)
        {
            // Not the only way: what is still unexplored close to it.
            int dark = 0;
            for (int y = (int)at.Y - 100; y <= at.Y + 100; y++)
                for (int x = (int)at.X - 100; x <= at.X + 100; x++)
                    if (Passable(x, y) && !Seen(x, y)) dark++;
            return T(", there is another way round", ", hay otro camino") + (dark >= RevealDisc / 4 ? T(", unexplored ground near it", ", terreno sin explorar cerca") : "");
        }
        var (size, unseen, has) = beyond.Value;
        if (size == 0) return "";
        string text = "";
        var names = places.Take(known).Where((_, i) => has[i]).Select(k => k.Name).Distinct().Take(3).ToList();
        if (names.Count > 0) { string to = JoinAnd(names); text += T($", leads to {to}", $", lleva a {to}"); }
        if (places.Skip(known).Where((_, i) => has[known + i]).Any()) text += T(", leads to a new exit", ", lleva a una salida nueva");
        if (text.Length == 0 && size < 2 * RevealDisc) text += T(", a small room", ", una sala pequeña");
        // Less unseen than a quarter of what one look shows is corners.
        return text + (unseen >= RevealDisc / 4 || unseen * 2 > size ? T(", unexplored beyond", ", sin explorar al otro lado") : T(", explored beyond", ", explorado al otro lado"));
    }
}
