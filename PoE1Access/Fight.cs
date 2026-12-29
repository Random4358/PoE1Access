using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;
using static PoE1Access.Loc;

namespace PoE1Access;

// Speech in a fight (29 Dec 2026). In the logs of 14 deaths about 15 lines were said every 10
// seconds of fighting, most of them not about the fight: the guide's turns (which cut off what was
// being said, life warnings too), items and doors nearby, and the same two monsters' names over
// and over as the game's target moved between them. While you are in danger, that is an enemy in
// sight within six steps, or you were hurt in the last 4 seconds with an enemy in sight:
//  - the guide's turns are said as always (they waited at first: you could not move on through an
//    area while fighting, 29 Dec 2026), but moving about is not "Off the route";
//  - things nearby are named after the fight instead (their sounds go on);
//  - an ordinary or magic monster's name is said again only after 8 seconds;
//  - a state that ends ("No longer chilled") waits its turn instead of cutting in.
// And "status" (double tap L3) says what the fight needs, first of all your life: "Life 40
// percent. Medium Life Flask, 1 use. 5 enemies: right 3, up 2. Clear: down left".
internal sealed partial class Navigator
{
    public bool QuietFights = true;
    public bool InDanger { get; private set; }

    private const float DangerCells = 18f;     // six steps
    private const int HurtMs = 4000, DangerEndMs = 1500, NameAgainMs = 8000;
    private long _hurtMs = -100000, _dangerMs = -100000;
    private int _lastPool = -1;
    private readonly Dictionary<string, long> _targetNamedMs = new Dictionary<string, long>();
    private List<(Vector2 G, float Dist, MonsterRarity Rarity)> _inSight = new List<(Vector2, float, MonsterRarity)>();

    private void TickDanger(List<(Vector2 G, float Dist, MonsterRarity Rarity)> inSight, long now)
    {
        _inSight = inSight;
        var life = Try(() => _gc.Player.GetComponent<Life>(), null);
        int pool = life == null ? -1 : Try(() => life.CurHP + life.CurES, -1);
        int max = life == null ? 0 : Try(() => life.MaxHP + life.MaxES, 0);
        // Hurt: a fiftieth of the whole lost between two looks (not the trickle of a cost paid in life).
        if (pool >= 0 && _lastPool >= 0 && max > 0 && (_lastPool - pool) * 50 >= max) _hurtMs = now;
        _lastPool = pool;
        if (inSight.Any(x => x.Dist <= DangerCells) || inSight.Count > 0 && now - _hurtMs < HurtMs) _dangerMs = now;
        InDanger = QuietFights && now - _dangerMs < DangerEndMs;
    }

    /// <summary>Whether a target's name is left unsaid: an ordinary or magic one named a moment ago.</summary>
    private bool NamedLately(Entity e, long now)
    {
        string name = NameOf(e, null);
        bool lately = InDanger && _targetNamedMs.TryGetValue(name, out long said) && now - said < NameAgainMs &&
                      Try(() => e.Rarity, MonsterRarity.White) is MonsterRarity.White or MonsterRarity.Magic;
        if (!lately) _targetNamedMs[name] = now;
        return lately;
    }

    /// <summary>The enemies in sight by the side they are on, and the clearest way out:
    /// "5 enemies: right 3, up 2. Clear: down left"; "" with none in sight.</summary>
    public string EnemiesAround() => EnemiesAround(PlayerGrid());

    private string EnemiesAround(Vector2 p)
    {
        if (_grid == null || p.X < 0 || _inSight.Count == 0) return "";
        var sides = new Dictionary<string, int>();
        int boss = 0, rare = 0;
        foreach (var x in _inSight.OrderBy(x => x.Dist))
        {
            string side = x.Dist < 2.5f ? T("here", "aquí") : DirName(ScreenDir(p, x.G));
            sides[side] = sides.TryGetValue(side, out int c) ? c + 1 : 1;
            if (x.Rarity == MonsterRarity.Unique) boss++;
            else if (x.Rarity == MonsterRarity.Rare) rare++;
        }
        int n = _inSight.Count;
        string where = n == 1 ? sides.Keys.First() : sides.Count > 5 ? T("on all sides", "por todos lados") : string.Join(", ", sides.OrderByDescending(s => s.Value).Select(s => s.Key + " " + s.Value));
        string text = n == 1 ? T($"1 enemy, {where}", $"1 enemigo, {where}") : T($"{n} enemies: {where}", $"{n} enemigos: {where}");
        if (n == 1 && boss > 0) text = T($"1 boss, {where}", $"1 jefe, {where}");
        else if (boss > 0) text += ", " + (boss == 1 ? T("a boss among them", "un jefe entre ellos") : T($"{boss} bosses among them", $"{boss} jefes entre ellos"));
        else if (rare > 0) text += ", " + (rare == 1 ? T("1 rare", "1 raro") : T($"{rare} rare", $"{rare} raros"));
        string clear = ClearWay(p, _inSight.Select(x => x.G).ToList());
        if (clear.Length > 0) text += ". " + T($"Clear: {clear}", $"Despejado: {clear}");
        return text;
    }

    /// <summary>Of the eight ways, the one you can walk at least seven steps with the enemies
    /// farthest to the side of it; "" when every way is closed or has an enemy in it.</summary>
    private string ClearWay(Vector2 p, List<Vector2> enemies)
    {
        const float Need = 21f;
        string best = "";
        float bestAway = 0.1f;   // no enemy within about 50 degrees
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4;
            Vector2 d = _gridRight * (float)Math.Cos(a) + _gridUp * (float)Math.Sin(a);
            if (d.Length() < 1e-3f) continue;
            d = Vector2.Normalize(d);
            if (MarchOpen(p, d, new Vector2(-d.Y, d.X), Need) < Need) continue;
            // 0 with an enemy straight ahead, 2 with all of them right behind you.
            float away = enemies.Count == 0 ? 2f : enemies.Min(g => (g - p).Length() < 2.5f ? 1f : 1f - Vector2.Dot(Vector2.Normalize(g - p), d));
            if (away > bestAway + 0.25f) { bestAway = Math.Max(0.1f, away); best = DirNameAt(i); }
        }
        return bestAway >= 0.35f ? best : "";
    }
}

public partial class PoE1AccessCore
{
    /// <summary>Life and hybrid flasks worn, and the uses left in them all; (0, 0) without one.</summary>
    private (int Flasks, int Uses) LifeFlasks()
    {
        ServerData srv = GetServerData();
        if (srv == null) return (0, 0);
        int flasks = 0, uses = 0;
        foreach (var f in Slots(srv, InventorySlotE.Flask1))
        {
            string path = Try(() => f.Item.Path, "") ?? "";
            if (path.IndexOf("FlaskLife", StringComparison.OrdinalIgnoreCase) < 0 && path.IndexOf("FlaskHybrid", StringComparison.OrdinalIgnoreCase) < 0) continue;
            int u = FlaskUses(f.Item);
            if (u < 0) continue;
            flasks++;
            uses += u;
        }
        return (flasks, uses);
    }

    /// <summary>", flasks empty" for a life warning when no life flask has a use left.</summary>
    private string EmptyFlasksNote()
    {
        var (flasks, uses) = Try(LifeFlasks, (0, 0));
        return flasks > 0 && uses == 0 ? T(", life flasks empty", ", frascos de vida vacíos") : "";
    }
}
