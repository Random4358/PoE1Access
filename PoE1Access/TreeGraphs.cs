using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ExileCore.PoEMemory;
using ExileCore.PoEMemory.Elements;
using ExileCore.Shared.Enums;
using static PoE1Access.Loc;

namespace PoE1Access;

// The game's other trees of nodes, besides your character's: the Atlas tree and a league's own
// (the Genesis Tree of the Breach league: four trees, for equipment, currency, unique and
// mysterious items, each from an item womb). Before 29 Dec 2026 every tree was read as the
// character's: no links, and "not linked" for nodes you may well have.
//
// Each tree has its graph file, laid out as the character's (PassiveTree.cs), its nodes are
// PassiveSkills rows too, and its elements are passive points as well (checked in the game on 29
// Dec 2026, with the trees closed: Atlas 2,210 nodes, 1,052 links; Genesis 144 nodes, 131 links).
//
// The nodes you have: the game keeps each tree's as a list of node numbers in the player's server
// data. It is found by what it holds, not by a fixed place: a list whose every number is a
// node of that tree and which hangs together from the tree's start.
public partial class PoE1AccessCore
{
    private enum TreeKind { Character, Atlas, League }

    private sealed class SkillTree
    {
        public TreeKind Kind;
        public string File = "";
        public Dictionary<long, List<long>> Links;
        public Dictionary<ushort, long> RowOf = new Dictionary<ushort, long>();
        public HashSet<long> Starts = new HashSet<long>();   // nodes you have from the beginning
        public HashSet<ushort> Have;                         // null: not known
        public long HaveMs = -60000;
    }

    private List<SkillTree> _otherTrees;
    private long _otherTreesTriedMs = -60000;
    private SkillTree _treeNow;   // the tree of the node under the cursor; null for the character's

    /// <summary>The Atlas's and the league's trees, read once.</summary>
    private List<SkillTree> OtherTrees()
    {
        long now = Environment.TickCount64;
        if (_otherTrees != null || now - _otherTreesTriedMs < 30000) return _otherTrees ?? new List<SkillTree>();
        _otherTreesTriedMs = now;
        LearnPassiveRows();
        var all = Try(() => GameController.Files.AllFiles, null);
        if (all == null || _passiveNameOfRow.Count == 0) return new List<SkillTree>();
        var trees = new List<SkillTree>();
        foreach (string k in all.Keys.Where(k => k.EndsWith(".psg", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            bool atlas = k.IndexOf("/AtlasSkillGraphs/", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!atlas && k.IndexOf("/LeagueSkillGraphs/", StringComparison.OrdinalIgnoreCase) < 0) continue;
            var links = Try(() => ReadSkillGraph(all[k].Ptr), null);
            if (links == null || links.Count == 0) { PluginLog.Write("Tree not read: " + k); continue; }
            var tree = new SkillTree { Kind = atlas ? TreeKind.Atlas : TreeKind.League, File = k, Links = links };
            foreach (long row in links.Keys)
            {
                if (_passiveIdOfRow.TryGetValue(row, out ushort id)) tree.RowOf[id] = row;
                if (IsTreeStart(row)) tree.Starts.Add(row);
            }
            trees.Add(tree);
            PluginLog.Write("Tree " + k + ": " + links.Count + " nodes, " + links.Values.Sum(l => l.Count) / 2 + " links, " + tree.Starts.Count + " starts");
        }
        if (trees.Count == 0) return trees;
        _otherTrees = trees;
        return trees;
    }

    /// <summary>A tree's starting node ("atlas_start_node", "ChayulaTreeCurrencyStartNode").</summary>
    private bool IsTreeStart(long row) =>
        _passiveIdTextOfRow.TryGetValue(row, out string id) &&
        (id.EndsWith("StartNode", StringComparison.OrdinalIgnoreCase) || id.EndsWith("start_node", StringComparison.OrdinalIgnoreCase));

    /// <summary>The tree a node belongs to; null for the character's.</summary>
    private SkillTree TreeOf(long row) => OtherTrees().FirstOrDefault(t => t.Links.ContainsKey(row));

    /// <summary>Whether the cursor is on the open Atlas tree or a league's.</summary>
    private bool OtherTreeOpen() => _treeNow != null && _passiveHover != null && Try(() => UiText.Visible(Mem, _passiveHover), false);

    /// <summary>The links of the tree under the cursor.</summary>
    private Dictionary<long, List<long>> TreeLinks(long now) => _treeNow != null ? _treeNow.Links : PassiveLinks(now);

    /// <summary>The nodes you have on the tree under the cursor; null when not known.</summary>
    private HashSet<ushort> TreeHave()
    {
        if (_treeNow == null) return AllocatedPassives();
        var tree = _treeNow;
        long now = Environment.TickCount64;
        if (now - tree.HaveMs < 1000) return tree.Have;
        tree.HaveMs = now;
        var found = Try(() => FindTakenList(tree.RowOf.ContainsKey, ids => HangsTogether(tree, ids)), null);
        if (found == null && tree.Kind == TreeKind.Atlas && TakenListsReadable()) found = new HashSet<ushort>();   // no Atlas points spent yet
        if (found != null)
            foreach (long s in tree.Starts)
                if (_passiveIdOfRow.TryGetValue(s, out ushort id)) found.Add(id);
        if ((tree.Have?.Count ?? -1) != (found?.Count ?? -1))
            PluginLog.Write("Taken on " + tree.File + ": " + (found == null ? "not known" : found.Count.ToString()));
        tree.Have = found;
        return found;
    }

    // Each of these nodes can be reached from a start through the others.
    private bool HangsTogether(SkillTree tree, HashSet<ushort> ids)
    {
        var mine = ids.Select(i => tree.RowOf[i]).ToHashSet();
        var seen = new HashSet<long>(tree.Starts);
        var queue = new Queue<long>(tree.Starts);
        while (queue.Count > 0)
            foreach (long n in tree.Links[queue.Dequeue()])
                if (mine.Contains(n) && seen.Add(n)) queue.Enqueue(n);
        return mine.All(seen.Contains);
    }

    /// <summary>The list of node numbers in the player's server data that passes; null without one.</summary>
    private HashSet<ushort> FindTakenList(Func<ushort, bool> isNode, Func<HashSet<ushort>, bool> passes)
    {
        var mem = Mem;
        HashSet<ushort> best = null;
        foreach (long at in ServerDataPlaces())
        {
            const int Size = 0x8000;
            byte[] block = Try(() => mem.ReadBytes(at, Size), null);
            if (block == null || block.Length < Size) continue;
            for (int o = 0; o + 16 <= Size; o += 8)
            {
                long b = BitConverter.ToInt64(block, o), e = BitConverter.ToInt64(block, o + 8);
                if (b < 0x10000 || b > 0x7FFF_FFFF_FFFF || e <= b || (e - b) % 2 != 0 || e - b > 2 * 600) continue;
                int n = (int)((e - b) / 2);
                if (best != null && n <= best.Count) continue;
                if (!isNode(Try(() => mem.Read<ushort>(b), (ushort)0))) continue;
                byte[] list = Try(() => mem.ReadBytes(b, n * 2), null);
                if (list == null || list.Length < n * 2) continue;
                var ids = new HashSet<ushort>();
                for (int i = 0; i < n; i++) ids.Add(BitConverter.ToUInt16(list, i * 2));
                if (ids.Count == n && ids.All(isNode) && Try(() => passes(ids), false)) best = ids;
            }
        }
        return best;
    }

    private List<long> ServerDataPlaces()
    {
        var sd = GameController.IngameState.ServerData;
        return new List<long> { Try(() => sd.PlayerInformation.Address, 0L), Try(() => sd.Address, 0L) }.Where(a => a > 0x10000).Distinct().ToList();
    }

    // Whether the lists are where they are looked for: the character's own is found there.
    private bool TakenListsReadable()
    {
        var mine = Try(() => GameController.IngameState.ServerData.PassiveSkillIds.Select(i => (ushort)i).ToHashSet(), new HashSet<ushort>());
        return mine.Count > 0 && FindTakenList(mine.Contains, ids => ids.SetEquals(mine)) != null;
    }

    /// <summary>The game's words for a stat, from the wording of the tree under the cursor.</summary>
    private List<string> TreeStatText(ExileCore.PoEMemory.FilesInMemory.StatsDat.StatRecord stat, int value)
    {
        // Atlas nodes have wordings of their own ("Your Maps have +12% chance to contain an
        // Abyss"), where the character's file says something else for the same stat.
        if (_treeNow?.Kind == TreeKind.Atlas && stat != null && value != 0)
        {
            var file = StatTextFile("StatDescriptions/atlas_stat_descriptions.csd", true);
            var lines = file.List == 0 ? new List<string>() : StatTextIn(file, stat, value);
            if (lines.Count > 0) return lines;
        }
        return PassiveStatText(stat, value);
    }

    /// <summary>What each tree holds, for research: written beside the log (tree-check.txt).</summary>
    private void DumpTrees()
    {
        // Only when asked for, with a file of this name beside the log.
        if (!File.Exists(Path.Combine(PluginLog.Folder, "tree-check.on"))) return;
        var sb = new StringBuilder();
        var was = _treeNow;
        try
        {
            sb.AppendLine("The character's list found by what it holds: " + TakenListsReadable());
            var character = PassiveLinks(Environment.TickCount64);
            foreach (var tree in OtherTrees())
            {
                _treeNow = tree;
                tree.HaveMs = -60000;
                var have = TreeHave();
                sb.AppendLine("## " + tree.File + ": " + tree.Links.Count + " nodes, taken: " + (have == null ? "not known" : string.Join(" ", have)) +
                              "; numbers shared with the character's tree: " + (character == null ? -1 : character.Keys.Count(r => _passiveIdOfRow.TryGetValue(r, out ushort id) && tree.RowOf.ContainsKey(id))));
                foreach (long row in tree.Links.Keys.Where(r => tree.Links[r].Count > 0))
                    sb.AppendLine("  " + _passiveIdTextOfRow.GetValueOrDefault(row, "") + ": " + NodeName(row) + ", " + NodeKind(row) + ". " + string.Join(". ", PassiveStatLines(row)));
            }
            foreach (var tree in OtherTrees()) TryReading(tree, sb);
        }
        finally { _treeNow = was; _passiveHover = null; _passiveHoverRow = 0; _finderTarget = 0; _finderList = 0; }
        File.WriteAllText(Path.Combine(PluginLog.Folder, "tree-check.txt"), sb.ToString());
        PluginLog.Write("Trees written for research: tree-check.txt");
    }

    // The reading and the finder's lists on the tree's real elements, first as they are, then as
    // if the nodes nearest the start were taken.
    private void TryReading(SkillTree tree, StringBuilder sb)
    {
        var mem = Mem;
        sb.AppendLine("### Reading " + tree.File);
        var queue = new Queue<(Element E, int D)>();
        queue.Enqueue((UiRoot(), 0));
        var nodes = new Dictionary<long, Element>();
        for (int visited = 0; queue.Count > 0 && visited < 90000; visited++)
        {
            var (e, d) = queue.Dequeue();
            if (Try(() => UiText.TypeOf(mem, e) == ElementType.PassivePoint, false))
            {
                long row = Try(() => e.AsObject<TreePassiveElement>().PassiveSkill?.Address ?? 0, 0L);
                if (tree.Links.ContainsKey(row)) nodes[row] = e;
                continue;
            }
            var kids = d > 9 ? null : Try<IList<Element>>(() => e.Children, null);
            if (kids != null && kids.Count < 6000) foreach (Element k in kids) queue.Enqueue((k, d + 1));
        }
        sb.AppendLine("elements: " + nodes.Count);
        if (nodes.Count == 0) return;
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 1)
            {
                var near = new HashSet<long>(tree.Starts);
                for (int i = 0; i < 2; i++) foreach (long r in near.ToList()) near.UnionWith(tree.Links[r]);
                tree.Have = near.Where(_passiveIdOfRow.ContainsKey).Select(r => _passiveIdOfRow[r]).ToHashSet();
                tree.HaveMs = Environment.TickCount64 + 600000;
                sb.AppendLine("--- as if " + tree.Have.Count + " were taken; hangs together: " + HangsTogether(tree, tree.Have));
            }
            foreach (long row in tree.Starts.SelectMany(s => tree.Links[s]).Concat(tree.Starts.SelectMany(s => tree.Links[s]).SelectMany(r => tree.Links[r]).SelectMany(r => tree.Links[r])).Distinct().Where(nodes.ContainsKey).Take(8))
                sb.AppendLine("said: " + DescribePassive(nodes[row], new List<string>()));
            foreach (int list in new[] { 1, 2, 4 })
            {
                var found = FinderNodes(list);
                sb.AppendLine("finder " + FinderListName(list) + ": " + found.Count + "; " + string.Join("; ", found.Take(4).Select(n => n.Name + " " + n.Cost + (n.Path?.Count > 0 ? " first " + NodeName(n.Path[0]) : ""))));
            }
        }
        tree.HaveMs = -60000;
    }
}
