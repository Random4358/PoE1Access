using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;

namespace PoE1Access;

// Enemies that stand there and are not in play yet: the boss frozen beside a boss cauldron until
// it is used, Legion's soldiers and generals held in time. The game counts them as living enemies
// you can aim at, so they growled, were named and made a fight of a quiet room (told 29 Dec 2026).
// They are left out of all of that until they wake, and are then told as coming into view.
//
// Seen on the Lower Prison's boss: buff "augury_boss_frozen", stats CannotBeDamaged and
// VirtualIsHiddenMonster. Legion's: the stat FrozenInTime (from the game's names; not seen yet).
// One that only cannot be damaged for a moment, as bosses between phases, still counts as awake.
internal sealed partial class Navigator
{
    private readonly Dictionary<long, (bool Dormant, bool Unhurt, long NextMs)> _dormant = new Dictionary<long, (bool, bool, long)>();

    /// <summary>Whether an enemy is not in play yet, and whether it cannot be damaged.</summary>
    internal static (bool Dormant, bool Unhurt) DormantState(Entity e)
    {
        var stats = Try(() => e.GetComponent<Stats>()?.StatDictionary, null);
        bool Has(GameStat s) => stats != null && Try(() => stats.TryGetValue(s, out int v) && v > 0, false);
        bool unhurt = Has(GameStat.CannotBeDamaged);
        if (Has(GameStat.FrozenInTime) || unhurt && Has(GameStat.VirtualIsHiddenMonster)) return (true, unhurt);
        var buffs = Try(() => e.GetComponent<Buffs>()?.BuffsList, null);
        bool held = buffs != null && buffs.Any(b => Try(() => b.Name, "") is "augury_boss_frozen" or "frozen_in_time");
        return (held, unhurt);
    }

    // Read again soon while it sleeps, so that its waking is told at once; seldom once awake.
    private (bool Dormant, bool Unhurt) DormantNow(Entity e, long id, long now)
    {
        if (_dormant.TryGetValue(id, out var was) && now < was.NextMs) return (was.Dormant, was.Unhurt);
        if (_dormant.Count > 2000) _dormant.Clear();
        var (dormant, unhurt) = DormantState(e);
        if (was.Dormant != dormant) PluginLog.Write("Enemy " + (dormant ? "not in play yet: " : "awake: ") + NameOf(e, _ => null) + " (" + Try(() => e.Path, "") + ")");
        _dormant[id] = (dormant, unhurt, now + (dormant ? 150 : 1000));
        return (dormant, unhurt);
    }
}
