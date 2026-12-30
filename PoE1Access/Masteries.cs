using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;
using ExileCore.Shared.Enums;
using static PoE1Access.Loc;

namespace PoE1Access;

// Masteries (30 Dec 2026: "the descriptions for masteries on the tree doesn't read").
//
// A mastery has no stats of its own: it offers a list of bonuses, of which you take one. The game shows
// that list when you stand on it, and lets you pick from it when you allocate it. Both were silent.
//
// The lists are in two of the game's tables. A row of PassiveSkillMasteryGroups holds its Id, then how
// many effects it offers and where their list is (16 bytes each). A row of PassiveSkillMasteryEffects
// holds its Id, a two-byte number at +8, how many stats (+0xA), their list (+0x12, 16 bytes each) and
// their values (+0x1A, four bytes each). A node's row in PassiveSkills points to its group at +0xBC.
// What you took is a list of (node number, effect number) beside your passives in the server's data.
public partial class PoE1AccessCore
{
    private sealed class MasteryEffect
    {
        public long Row;
        public ushort Number;
        public List<string> Lines = new List<string>();
        public string Text => string.Join(", ", Lines);
    }

    private DatFile _masteryGroups, _masteryEffects;
    private long _masteryTriedMs = -100000;
    private readonly Dictionary<long, List<MasteryEffect>> _masteryOfGroup = new Dictionary<long, List<MasteryEffect>>();

    private bool LoadMasteryTables()
    {
        if (_masteryGroups != null && _masteryEffects != null) return true;
        long now = Environment.TickCount64;
        if (now - _masteryTriedMs < 15000) return false;
        _masteryTriedMs = now;
        _masteryGroups = Try(() => OpenMasteryTable("PassiveSkillMasteryGroups"), null);
        _masteryEffects = Try(() => OpenMasteryTable("PassiveSkillMasteryEffects"), null);
        PluginLog.Write($"Masteries: {_masteryGroups?.Count ?? 0} kinds, {_masteryEffects?.Count ?? 0} effects");
        return _masteryGroups != null && _masteryEffects != null;
    }

    // In other clients the key names the language first ("es:Data/PassiveSkillMasteryGroups.dat").
    private DatFile OpenMasteryTable(string name)
    {
        var all = GameController.Files.AllFiles;
        string key = all.Keys.FirstOrDefault(k => k.EndsWith("/" + name + ".dat", StringComparison.OrdinalIgnoreCase) || k.EndsWith("/" + name + ".datc64", StringComparison.OrdinalIgnoreCase));
        if (key == null) return null;
        var f = new DatFile(Mem, all[key].Ptr);
        return f.Count > 0 && f.Length > 0 ? f : null;
    }

    /// <summary>The bonuses a mastery node offers, in the game's order; empty for any other node.</summary>
    private List<MasteryEffect> MasteryEffects(long passiveRow)
    {
        var none = new List<MasteryEffect>();
        if (passiveRow == 0 || !LoadMasteryTables()) return none;
        var mem = Mem;
        long group = Try(() => mem.Read<long>(passiveRow + 0xBC), 0L);
        if (!_masteryGroups.Holds(group)) return none;
        if (_masteryOfGroup.TryGetValue(group, out var known)) return known;
        long count = Try(() => mem.Read<long>(group + 8), 0L), list = Try(() => mem.Read<long>(group + 16), 0L);
        if (count < 1 || count > 30) return none;
        var found = new List<MasteryEffect>();
        for (int i = 0; i < count; i++)
        {
            long row = Try(() => mem.Read<long>(list + i * 16), 0L);
            if (!_masteryEffects.Holds(row)) return none;
            var effect = new MasteryEffect { Row = row, Number = Try(() => mem.Read<ushort>(row + 8), (ushort)0) };
            long stats = Try(() => mem.Read<long>(row + 0x0A), 0L), at = Try(() => mem.Read<long>(row + 0x12), 0L);
            for (int s = 0; s < stats && s < 3; s++)
            {
                string key = Try(() => mem.ReadStringU(mem.Read<long>(mem.Read<long>(at + s * 16)), 256), "") ?? "";
                int value = Try(() => mem.Read<int>(row + 0x1A + s * 4), 0);
                if (key.Length == 0 || value == 0) continue;
                var stat = Try(() => GameController.Files.Stats.records.TryGetValue(key, out var r) ? r : null, null);
                var words = stat == null ? new List<string>() : Try(() => PassiveStatText(stat, value), new List<string>());
                if (words.Count > 0) effect.Lines.AddRange(words.Where(w => !effect.Lines.Contains(w)));
                else if (StatWords(key, value) is { Length: > 0 } own) effect.Lines.Add(own);
            }
            found.Add(effect);
        }
        // Kept once the game's wordings are loaded: before that the words are only the stats' names.
        if (StatTextFile("StatDescriptions/passive_skill_stat_descriptions.csd", true).List != 0) _masteryOfGroup[group] = found;
        return found;
    }

    // ---- What you took ----

    private int _masteryTakenAt = -1;      // where the list was found, from the player's information
    private Dictionary<ushort, ushort> _masteryTaken = new Dictionary<ushort, ushort>();
    private long _masteryTakenMs = -100000;

    /// <summary>The effect's number taken at each mastery you have.</summary>
    private Dictionary<ushort, ushort> MasteriesTaken(long now)
    {
        if (now - _masteryTakenMs < 1000) return _masteryTaken;
        _masteryTakenMs = now;
        _masteryTaken = new Dictionary<ushort, ushort>();
        if (!LoadMasteryTables()) return _masteryTaken;
        var mem = Mem;
        long at = Try(() => GameController.IngameState.ServerData.PlayerInformation.Address, 0L);
        var mine = Try(() => GameController.IngameState.ServerData.PassiveSkillIds.Select(i => (ushort)i).ToHashSet(), new HashSet<ushort>());
        if (at == 0 || mine.Count == 0) return _masteryTaken;
        var numbers = MasteryNumbers();

        Dictionary<ushort, ushort> ReadAt(int o)
        {
            long b = Try(() => mem.Read<long>(at + o), 0L), e = Try(() => mem.Read<long>(at + o + 8), 0L);
            if (b < 0x10000 || b > 0x7FFF_FFFF_FFFF || e <= b || (e - b) % 4 != 0 || e - b > 4 * 100) return null;
            return TakenPairs(Try(() => mem.ReadBytes(b, (int)(e - b)), null), mine, numbers);
        }

        var found = _masteryTakenAt >= 0 ? ReadAt(_masteryTakenAt) : ReadAt(0x218);
        if (found != null) { if (_masteryTakenAt < 0) _masteryTakenAt = 0x218; }
        else if (_masteryTakenAt < 0)      // a game version that keeps it elsewhere
            for (int o = 0; o < 0x1000 && found == null; o += 8)
                if ((found = ReadAt(o)) != null) _masteryTakenAt = o;
        return _masteryTaken = found ?? _masteryTaken;
    }

    private HashSet<ushort> _masteryNumbers;
    private HashSet<ushort> MasteryNumbers()
    {
        if (_masteryNumbers != null) return _masteryNumbers;
        int len = (int)_masteryEffects.Length, count = _masteryEffects.Count;
        byte[] rows = Try(() => Mem.ReadBytes(_masteryEffects.First, len * count), null);
        if (rows == null || rows.Length < len * count) return new HashSet<ushort>();
        return _masteryNumbers = Enumerable.Range(0, count).Select(i => BitConverter.ToUInt16(rows, i * len + 8)).ToHashSet();
    }

    /// <summary>The pairs of node and effect in `data`; null when it is some other list.</summary>
    private static Dictionary<ushort, ushort> TakenPairs(byte[] data, HashSet<ushort> nodes, HashSet<ushort> effects)
    {
        if (data == null || data.Length < 4 || data.Length % 4 != 0) return null;
        var pairs = new Dictionary<ushort, ushort>();
        for (int i = 0; i < data.Length; i += 4)
        {
            ushort node = BitConverter.ToUInt16(data, i), effect = BitConverter.ToUInt16(data, i + 2);
            if (!nodes.Contains(node) || !effects.Contains(effect) || !pairs.TryAdd(node, effect)) return null;
        }
        return pairs;
    }

    /// <summary>What a mastery does: the bonus you took, or those it lets you choose from.</summary>
    private List<string> MasteryLines(long passiveRow, ushort node)
    {
        var effects = MasteryEffects(passiveRow);
        if (effects.Count == 0) return new List<string>();
        var taken = MasteriesTaken(Environment.TickCount64);
        return MasteryWords(effects.Select(e => (e.Number, e.Text)).ToList(), taken.TryGetValue(node, out ushort mine) ? mine : (ushort)0,
                            taken.Where(t => t.Key != node).Select(t => t.Value).ToHashSet(), BuildMastery(node));
    }

    /// <summary>The effect the followed build picks at this mastery: in its tree for now, else in the
    /// first later one that has it; 0 when the build does not say.</summary>
    private ushort BuildMastery(ushort node) =>
        _build == null ? (ushort)0 : Try(() => MasteryPick(_build.Specs.Select(s => s.Masteries).ToList(), FollowedSpec(), node), (ushort)0);

    private static ushort MasteryPick(List<Dictionary<ushort, ushort>> trees, int followed, ushort node)
    {
        for (int i = Math.Max(0, followed); i < trees.Count; i++)
            if (trees[i].TryGetValue(node, out ushort pick)) return pick;
        return 0;
    }

    private static List<string> MasteryWords(List<(ushort Number, string Text)> effects, ushort mine, HashSet<ushort> elsewhere, ushort build)
    {
        var chosen = effects.FirstOrDefault(e => mine != 0 && e.Number == mine);
        int pick = effects.FindIndex(e => build != 0 && e.Number == build);
        if (!string.IsNullOrEmpty(chosen.Text))
        {
            var one = new List<string> { T($"Chosen: {chosen.Text}", $"Elegida: {chosen.Text}") };
            if (pick >= 0) one.Add(build == mine ? T("The build's pick", "La que elige la build") : T($"The build picks: {effects[pick].Text}", $"La build elige: {effects[pick].Text}"));
            return one;
        }
        var lines = new List<string>();
        if (pick >= 0) lines.Add(T($"The build picks {pick + 1}: {effects[pick].Text}", $"La build elige {pick + 1}: {effects[pick].Text}"));
        lines.Add(T($"Choose one of {effects.Count}", $"Elige una de {effects.Count}"));
        for (int i = 0; i < effects.Count; i++)
            lines.Add($"{i + 1}: {effects[i].Text}" + (elsewhere.Contains(effects[i].Number) ? ", " + T("already taken", "ya elegida") : ""));
        return lines;
    }

    // ---- Choosing one ----
    //
    // The list that opens when you allocate a mastery. The control the controller is on is known by the
    // effect it points to, or else by its place among as many controls as the mastery has effects.

    private long _nextMasteryPollMs, _masteryChoiceAt, _masteryUnknownAt;
    private int _masteryUnknowns;

    private void PollMasteryChoice(long now)
    {
        if (now < _nextMasteryPollMs) return;
        _nextMasteryPollMs = now + 80;
        // Only after standing on a mastery of your own tree, while the tree is up.
        if (_passiveHoverRow == 0 || _treeNow != null || _passiveHover == null) { _masteryChoiceAt = 0; return; }
        var effects = MasteryEffects(_passiveHoverRow);
        if (effects.Count == 0 || !Try(() => UiText.Visible(Mem, _passiveHover), false)) { _masteryChoiceAt = 0; return; }

        long ist = Try(() => GameController.IngameState.Address, 0L);
        if (ist == 0) return;
        long manager = Try(() => Mem.Read<long>(ist + _cursorHolder), 0L);
        var at = new[]
        {
            manager > 0x10000 ? Try(() => Mem.Read<long>(manager + _cursorSlot), 0L) : 0,
            Try(() => Mem.Read<long>(ist + GamepadFocusOffset), 0L),
            Try(() => GameController.IngameState.UIHover?.Address ?? 0L, 0L),
        };
        Element root = UiRoot();
        if (root == null) return;
        bool elsewhere = false;
        foreach (long a in at.Distinct())
        {
            if (a < 0x10000 || a > 0x7FFF_FFFF_FFFF) continue;
            Element e = Try(() => root.GetObject<Element>(a), null);
            if (!IsUsable(e) || Try(() => UiText.TypeOf(Mem, e) == ElementType.PassivePoint, true) || !Try(() => UiText.Visible(Mem, e), false)) continue;
            elsewhere = true;
            int i = MasteryOption(e, effects);
            if (i < 0) continue;
            if (_masteryChoiceAt == a) return;
            bool first = _masteryChoiceAt == 0;
            _masteryChoiceAt = a;
            var taken = MasteriesTaken(now);
            string text = $"{i + 1}: {effects[i].Text}" + (taken.Values.Contains(effects[i].Number) ? ", " + T("already taken", "ya elegida") : "");
            int pick = effects.FindIndex(x => x.Number != 0 && x.Number == BuildMastery(_passiveIdOfRow.GetValueOrDefault(_passiveHoverRow)));
            if (pick == i) text += ", " + T("the build's pick", "la que elige la build");
            else if (first && pick >= 0) text = T($"The build picks {pick + 1}", $"La build elige {pick + 1}") + ". " + text;
            if (first) text = T($"Choose one of {effects.Count}", $"Elige una de {effects.Count}") + ". " + text;
            MenuMoved();
            Say(text, true);
            _lastSpoken = text;
            return;
        }
        if (!elsewhere) { _masteryChoiceAt = 0; return; }
        // Something else is up over the tree: noted, so a list that is not known here can be.
        long other = at.FirstOrDefault(a => a > 0x10000);
        if (other == _masteryUnknownAt || _masteryUnknowns >= 12) return;
        _masteryUnknownAt = other;
        _masteryUnknowns++;
        foreach (long a in at.Distinct().Where(a => a > 0x10000))
        {
            Element c = Try(() => root.GetObject<Element>(a), null);
            var way = new List<string>();
            for (int up = 0; up < 8 && c != null && c.Address != 0; up++)
            {
                var kids = Try(() => c.Children?.ToList(), null) ?? new List<Element>();
                var words = new List<string>();
                if (up < 5 && kids.Count <= 40) Try(() => { CollectText(c, 3, words); return true; }, false);
                way.Add($"{kids.Count} parts, {kids.Count(k => Try(() => UiText.VisibleLocal(Mem, k), false))} shown [{string.Join(" | ", words.Take(8))}]");
                Element of = c;
                c = Try(() => UiText.ParentOf(Mem, of), null);
            }
            PluginLog.Write("Mastery choice not known: " + string.Join(" < ", way));
        }
    }

    /// <summary>Which of the effects the control stands for; -1 when none.</summary>
    private int MasteryOption(Element e, List<MasteryEffect> effects)
    {
        var mem = Mem;
        int Points(long a)
        {
            byte[] b = Try(() => mem.ReadBytes(a, 0x700), null);
            if (b == null) return -1;
            int found = -1;
            for (int o = 0; o + 8 <= b.Length; o += 8)
            {
                long v = BitConverter.ToInt64(b, o);
                int i = effects.FindIndex(x => x.Row == v);
                if (i < 0 || i == found) continue;
                if (found >= 0) return -1;      // it holds them all: the list itself
                found = i;
            }
            return found;
        }

        int own = Points(e.Address);
        if (own >= 0) return own;
        var kids = Try(() => e.Children?.Take(6).ToList(), null) ?? new List<Element>();
        var held = kids.Select(k => Points(k.Address)).Where(i => i >= 0).Distinct().ToList();
        if (held.Count == 1) return held[0];

        Element c = e;
        for (int up = 0; up < 5 && effects.Count > 1; up++)
        {
            Element p = Try(() => UiText.ParentOf(mem, c), null);
            if (p == null || p.Address == 0 || Try(() => p.ChildCount, 99L) > 40) return -1;
            var row = (Try(() => p.Children?.ToList(), null) ?? new List<Element>()).Where(k => Try(() => UiText.VisibleLocal(mem, k), false)).ToList();
            if (row.Count == effects.Count) return row.FindIndex(k => k.Address == c.Address);
            c = p;
        }
        return -1;
    }
}
