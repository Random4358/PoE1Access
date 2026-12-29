using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;
using ExileCore.Shared.Enums;
using static PoE1Access.Loc;

namespace PoE1Access;

// Every window of the game, as it opens (asked for 29 Dec 2026: menus that do not read, those of
// later acts and the endgame too). Only windows with a title field were announced (PollPanels:
// Inventory, World, Trade Market...); most others hold their title as an ordinary text, so the
// corruption altars, the Syndicate's bench, Heist, Rituals, Expedition, the Sanctum's altar, the
// Currency Exchange and some thirty more opened with no word of what they were or asked for.
// Said, all of it text the window shows:
//   - its title and its instructions, and a line of state ("Points: 370"),
//   - later: an error message, a new sentence, a state that changed; a running clock only at 30,
//     20, 10 and 5,
//   - the first time a window opens, the game's own explanation of it, which the game shows on the
//     window's info icon (ClientStrings "...WindowInfo", "...InfoHover").
// Checked against the 67 windows the game keeps in memory, hidden, copied on 29 Dec 2026.
public partial class PoE1AccessCore
{
    // The titles known, with the rows of the game's explanation of that window. Any other title is
    // found by its place (TitleOf).
    private static readonly (GameWord Title, string[] Help)[] WindowTitles =
    {
        (new("Purchase", "PurchaseWindowTitle"), null), (new("Sell", "SellWindowTitle"), null), (new("Divine Font"), null), (new("Map Receptacle"), null),
        (new("Card Trade"), null), (new("Corruption Altar"), null), (new("Altar of Sacrifice"), null),
        (new("Lapidary Lens"), null), (new("Dais of Corruption"), null), (new("Unveiling"), new[] { "UnveilingUIInformation" }),
        (new("Trapped Stash"), null), (new("Syndicate Crafting Bench"), null), (new("Anointing"), new[] { "BlightCraftingUIInfo" }),
        (new("Hideout Music"), null), (new("Horticrafting"), new[] { "HarvestCraftingUIInfo" }), (new("Heist Perks"), null),
        (new("Heist Locker"), null), (new("Favours"), null), (new("Expedition Locker"), null),
        (new("Take a Chance"), new[] { "GwennenCraftingUIInformation" }), (new("Scoreboard"), null),
        (new("Sentinel Locker"), null), (new("Relic Altar", "SanctumRelicObjectWorldDescriptionTitle"), new[] { "RelicAltarWindowInfo" }),
        (new("Reflection"), null), (new("Forge of the Titans"), null), (new("Necropolis Locker"), null),
        (new("Disenchanting"), new[] { "KalguurDisenchantingWindowInfoHover" }), (new("Mapping"), new[] { "KalguurMappingInfoHover" }),
        (new("Currency Exchange"), null), (new("Cadiro's Offer"), null), (new("Afarud Shrine"), null),
        (new("Allflame Crafting"), new[] { "DeepwaterCraftingUIInfo" }), (new("Wickerman"), new[] { "VisceraEffigyWindowInfo" }), (new("Grim Fates", "AuguryPinnacleCardCollectionWindowTitle"), new[] { "AuguryPinnacleCardCollectionWindowInfo" }),
        (new("Allflame Capsule", "DeepwaterRequestExtractionWorldDescription"), new[] { "DeepwaterExtractionWindowInfo" }),
        (new("Instance Manager"), null), (new("Set Item Price"), null), (new("Reward Received"), null), (new("Workers"), null),
        (new("Stash Options"), null), (new("Crucible Forge"), null), (new("Crucible Passive Skill Tree"), null),
        (new("The Genesis Tree", "BrequelSkillTreeTitle"), null), (new("Atlas Skills", "AtlasSkillTreeTitle"), null),
    };

    // Windows with readers of their own: only their error messages are said here.
    private static readonly GameWord[] OwnWindows =
    {
        InventoryTitle, CharacterTitle, SkillsTitle, WorldTitle, PassivesTitle, StashTitle, new("Trade Market"), new("Cosmetics"), new("Options"), new("Atlas"),
    };

    // Windows without a title of their own, by a text only they hold.
    private static readonly (string Text, Func<string> Title, string[] Help)[] UntitledWindows =
    {
        ("dismiss", () => T("Mercenary", "Mercenario"), new[] { "MercenaryLoadoutWindowInfoHover" }),
        ("recombine", () => T("Recombinator", "Recombinador"), new[] { "RecombinatorInfoHover" }),
        ("No Recipes Unlocked", () => T("Bestiary recipes", "Recetas del bestiario"), null),
        ("Capture some Beasts", () => T("Bestiary recipes", "Recetas del bestiario"), null),
        ("Create a Rare...", () => T("Bestiary recipes", "Recetas del bestiario"), null),
        ("Search Decor By", () => T("Decorations", "Decoraciones"), null),
        ("Filter Recipes", () => T("Crafting bench", "Mesa de artesanía"), null),
        ("Hiveblood:", () => T("Hiveblood", "Hiveblood"), null),
    };

    private sealed class WindowState
    {
        public long FirstMs, SeenMs;
        public bool Opened, Own;
        public string HudTitle = "";
        public readonly HashSet<string> Said = new HashSet<string>(StringComparer.Ordinal);
        public readonly Dictionary<string, (string Text, long SinceMs, string Said, int Steps)> Lines = new Dictionary<string, (string, long, string, int)>(StringComparer.Ordinal);
    }

    private readonly Dictionary<long, WindowState> _windowStates = new Dictionary<long, WindowState>();
    private readonly HashSet<string> _windowHelpGiven = new HashSet<string>(StringComparer.Ordinal);
    private Dictionary<string, string> _windowHelp;   // row Id -> the game's explanation (filled with the game help)
    private long _nextWindowPollMs;

    // A window is on the screen, whether or not it has a title field. Until 29 Dec 2026 only those
    // with one counted: in all others the mod took it that you were playing, left the game's cursor
    // unread and its buttons unsaid.
    private bool _windowsOpen;
    private bool WindowOpen => _openPanels != null && _openPanels.Count > 0 || _windowsOpen;

    private void PollWindows(long now)
    {
        if (now < _nextWindowPollMs) return;
        _nextWindowPollMs = now + 350;
        if (_deadNow) { _windowsOpen = false; return; }   // the death screen has its reader
        var layers = OpenLayers();
        // Outside the container lie notices of play too ("FIGHT!", "Reward Received"): one is a
        // window when the game's cursor is in it.
        _windowsOpen = OpenWindows().Count > 0 || layers.Any(l => l.Hud || CursorIn(l.E.Address));
        foreach (var w in OpenWindows().Concat(layers))
        {
            if (!_windowStates.TryGetValue(w.E.Address, out var s)) _windowStates[w.E.Address] = s = new WindowState { FirstMs = now };
            s.SeenMs = now;
            if (s.Opened) WindowChanges(w, s, now);
            // Read once it has stood a moment: its texts fill in as it opens.
            else if (now - s.FirstMs >= (w.Hud ? 700 : 300)) { s.Opened = true; WindowOpened(w, s, now); }
        }
        foreach (var closed in _windowStates.Values.Where(v => v.HudTitle.Length > 0 && now - v.SeenMs > 700)) Say(T($"{closed.HudTitle} closed", $"{closed.HudTitle} cerrado"), false);
        foreach (long gone in _windowStates.Where(kv => now - kv.Value.SeenMs > 700).Select(kv => kv.Key).ToList()) _windowStates.Remove(gone);
    }

    private static readonly GameWord UnstackWord = new("Unstack", "ConsoleActionUnstack");

    /// <summary>The numbers of the box that splits a stack, as shown; null for any other window. It
    /// holds numbers only (seen 29 Dec 2026: "1", "1" for a stack of two).</summary>
    private string SplitNumbers(OpenWindow w) =>
        w.Lines.Count is >= 1 and <= 3 && w.Lines.All(l => l.Text.All(c => char.IsDigit(c) || " /,.".IndexOf(c) >= 0)) && _legendNow.Any(l => EndsWithGameWord(l, UnstackWord))
            ? string.Join(", ", w.Lines.Select(l => l.Text).Distinct()) : null;

    private bool CursorIn(long window)
    {
        if (_cursorLast < 0x10000 || _cursorLast > 0x7FFF_FFFF_FFFF) return false;
        Element cur = Try(() => RemoteMemoryObject.GetObjectStatic<Element>(_cursorLast), null);
        for (int up = 0; up < 20 && cur != null && cur.Address != 0; up++)
        {
            if (cur.Address == window) return true;
            cur = UiText.ParentOf(Mem, cur);
        }
        return false;
    }

    private void WindowOpened(OpenWindow w, WindowState s, long now)
    {
        var titled = (_visiblePanels ?? new List<(string Title, Element E, string Path)>())
            .Where(p => p.Path == w.FullPath || p.Path.StartsWith(w.FullPath + "/", StringComparison.Ordinal)).Select(p => p.Title).ToList();
        s.Own = titled.Any(t => OwnWindows.Any(o => IsGameWord(t, o)));
        foreach (var l in w.Lines) s.Said.Add(DigitsHidden(l.Text));
        if (SalePart(w) != null) s.Own = true;   // Selling.cs
        if (IsFateWindow(w)) s.Own = true;       // FateCards.cs
        if (IsChallengeWindow(w) || IsSocialWindow(w)) s.Own = true;  // Challenges.cs, Social.cs
        if (SplitNumbers(w) is string split) { s.Lines["split"] = (split, now, split, 0); PluginLog.Write("Split box: " + split); Say(T($"Splitting the stack: {split}", $"Dividiendo el montón: {split}"), false); return; }
        if (s.Own) return;

        if (w.Hud)
        {
            // It holds you still until it is closed: what it is, what it shows, how to close it.
            s.Own = true;
            s.HudTitle = Trials.HudWindowTitle(Mem, w.E);
            string shows = Trials.IsPlaque(w.E) ? PlaqueText() : string.Join(". ", w.Lines.Where(l => l.Text != s.HudTitle && !l.Prompt).Select(l => l.Text).Distinct().Take(12));
            var said = new List<string> { T($"{s.HudTitle} open", $"{s.HudTitle} abierto") };
            if (_legendNow.Count is > 0 and <= 4) said.Add(string.Join(". ", _legendNow));
            if (shows.Length > 0) said.Add(shows);
            PluginLog.Write("Window on the play screen: [" + w.FullPath + "] " + string.Join(" | ", said) + " (legend: " + string.Join(", ", _legendNow) + ")");
            Say(JoinSpeech(said), false);
            return;
        }

        string title = TitleOf(w, out string[] help);
        var parts = new List<string>();
        // Announced already by its title field ("Trade Market open").
        if (title.Length > 0 && !titled.Any(t => t.Equals(title, StringComparison.OrdinalIgnoreCase))) parts.Add(title);
        if (WickermanWords(w.E) is { Length: > 0 } worn) parts.Add(worn);   // FateCards.cs
        parts.AddRange(Sentences(w).Where(t => t != title).Take(3));
        foreach (var l in StateLines(w))
        {
            s.Lines[l.Path] = (l.Text, now, l.Text, 0);
            if (s.Lines.Count <= 2) parts.Add(l.Text);
        }
        PluginLog.Write("Window opened: [" + w.FullPath + "] \"" + title + "\"" + (titled.Count > 0 ? " (title field: " + string.Join(", ", titled) + ")" : "") +
                        ", " + w.Lines.Count + " texts, " + w.Items.Count + " items: " + string.Join(" | ", w.Lines.Take(25).Select(l => l.Path + " " + l.Text)));
        string key = title.Length > 0 ? title : titled.FirstOrDefault() ?? "";
        if (help != null && key.Length > 0 && _windowHelp != null && !_windowHelpGiven.Contains(key))
        {
            string text = help.Select(h => _windowHelp.TryGetValue(h, out string t) ? t : "").FirstOrDefault(t => t.Length > 0) ?? "";
            if (text.Length > 0 && !parts.Contains(text)) parts.Add(text);
            if (text.Length > 0) _windowHelpGiven.Add(key);
        }
        parts.RemoveAll(t => SaidJustNow(t, now));
        // After what the selection said, so that moving on cuts it off.
        if (parts.Count > 0) Say(JoinSpeech(parts), false);
    }

    private void WindowChanges(OpenWindow w, WindowState s, long now)
    {
        // Why something did not work ("error_message_label", in every window with a button).
        var errors = w.Lines.Where(l => l.Name == "error_message_label").ToList();
        foreach (var l in errors)
            if (!s.Lines.TryGetValue("error", out var last) || last.Text != l.Text)
            {
                s.Lines["error"] = (l.Text, now, l.Text, 0);
                if (SaidJustNow(l.Text, now)) continue;
                PluginLog.Write("Window message: [" + l.Path + "] " + l.Text);
                Say(l.Text, true);
            }
        if (errors.Count == 0) s.Lines.Remove("error");
        if (s.Own) return;
        if (s.Lines.TryGetValue("split", out var number))
        {
            string shown = SplitNumbers(w);
            if (shown != null && shown != number.Text) { s.Lines["split"] = (shown, now, shown, 0); Say(shown, true); }
            return;
        }

        // New sentences: a few; many at once are a new page or a list.
        var fresh = Sentences(w).Where(t => !s.Said.Contains(DigitsHidden(t))).ToList();
        foreach (string t in fresh) s.Said.Add(DigitsHidden(t));
        fresh.RemoveAll(t => SaidJustNow(t, now));
        if (fresh.Count > 0 && fresh.Count <= 3)
        {
            PluginLog.Write("New in the window: " + string.Join(" | ", fresh));
            Say(JoinSpeech(fresh), false);
        }

        foreach (var l in StateLines(w))
        {
            if (!s.Lines.TryGetValue(l.Path, out var was)) { s.Lines[l.Path] = (l.Text, now, l.Text, 0); continue; }
            if (l.Text != was.Text)
            {
                int steps = was.Steps + 1;
                // A running clock: only its marks.
                int? before = FirstNumber(was.Text), after = FirstNumber(l.Text);
                int mark = before == null || after == null || steps < 3 ? 0 : new[] { 5, 10, 20, 30 }.FirstOrDefault(m => after <= m && before > m);
                string said = was.Said;
                if (mark > 0) { said = l.Text; Say(l.Text, false); }
                s.Lines[l.Path] = (l.Text, now, said, steps);
            }
            else if (now - was.SinceMs >= 1200 && (was.Steps > 0 || was.Said != l.Text))
            {
                // Settled on another value.
                if (was.Said != l.Text) { PluginLog.Write("State in the window: " + was.Said + " -> " + l.Text); Say(l.Text, false); }
                s.Lines[l.Path] = (l.Text, was.SinceMs, l.Text, 0);
            }
        }
    }

    /// <summary>A selection without words in a window: the item in it, or an empty slot.</summary>
    private string SlotText(Element e)
    {
        if (!_windowsOpen || e == null) return "";
        if (Try(() => WickermanPart(e), null) is string part) return part;
        var mem = Mem;
        var stack = new Stack<(Element E, int D)>();
        stack.Push((e, 0));
        bool slot = false;
        for (int seen = 0; stack.Count > 0 && seen < 40; seen++)
        {
            var (x, d) = stack.Pop();
            if (d > 0 && !UiText.VisibleLocal(mem, x)) continue;
            slot |= UiText.Name(mem, x).IndexOf("item_slot", StringComparison.Ordinal) >= 0;
            if (Try(() => UiText.TypeOf(mem, x) == ElementType.InventoryItem, false))
            {
                var item = Try(() => x.AsObject<ExileCore.PoEMemory.Elements.InventoryElements.NormalInventoryItem>()?.Item, null);
                if (item != null && item.Address != 0) return ItemTitle(item);
            }
            if (d < 4) foreach (var (k, _) in Numbered(x)) stack.Push((k, d + 1));
        }
        return slot ? T("Item slot, empty", "Ranura de objeto, vacía") : "";
    }

    private static int? FirstNumber(string t)
    {
        var m = System.Text.RegularExpressions.Regex.Match(t, @"\d+");
        return m.Success && int.TryParse(m.Value, out int n) ? n : (int?)null;
    }

    private bool SaidJustNow(string t, long now) =>
        _gameMessageSaid.TryGetValue(t, out long at) && now - at < 5000 || _lastSpoken != null && _lastSpoken.Contains(t, StringComparison.OrdinalIgnoreCase);

    private string TitleOf(OpenWindow w, out string[] help)
    {
        help = null;
        // The game's own name for it.
        string named = w.Lines.FirstOrDefault(l => l.Name == "title_label" || l.Name == "label_title" || l.Name == "league_name_label").Text ?? "";
        foreach (var (title, rows) in WindowTitles)
            foreach (var l in w.Lines)
                if ((named.Length == 0 || l.Text == named) && !char.IsLower(l.Text[0]) && IsGameWord(l.Text, title) && !(title.English == "Atlas Skills" && OnButton(l))) { help = rows; return l.Text; }
        if (named.Length > 0) return named;
        foreach (var (text, name, rows) in UntitledWindows)
            if (w.Lines.Any(l => l.Text.StartsWith(text, StringComparison.OrdinalIgnoreCase))) { help = rows; return name(); }
        // By its place: a short text nearest the window's top level, not a button's or a tab's.
        // Buttons are in small letters in the English client ("craft", "confirm").
        var best = w.Lines.Where(l => l.Text.Length >= 3 && l.Text.Length <= 45 && l.Name.Length == 0 && l.Path.Count(c => c == '/') <= 5 && !char.IsLower(l.Text[0]) &&
                                      !l.Text.Any(char.IsDigit) && l.Text.Split(' ').Length <= 4 && ".!?,:".IndexOf(l.Text[l.Text.Length - 1]) < 0)
                          .OrderBy(l => l.Path.Count(c => c == '/')).Take(8);
        foreach (var l in best) if (!OnButton(l) && !CommonLabels.Any(c => l.Text.Equals(c, StringComparison.OrdinalIgnoreCase))) return l.Text;
        return "";
    }

    // Labels many windows share, never a title; and a text of the game's makers, not meant to be seen.
    private static readonly string[] CommonLabels = { "Show Inventory Panel", "Show Main Inventory", "Filter", "Clear Filter", "Apply Item Filter", "Loading...", "Search here", "Name", "Unlocked" };
    private const string MakersText = "Ritual error via doing ritual stuff";

    // On a button: it, or one of the two parts that hold it, has a button's click sound. (IsButton
    // looks at the parts beside it too: a title beside its close button would not count as a title.)
    private bool OnButton(WindowLine l) => Try(() =>
    {
        Element e = l.E;
        for (int up = 0; up <= 2 && e != null && e.Address != 0 && l.Path.Count(c => c == '/') - up >= 2; up++)
        {
            if (UiText.Read(Mem, e, 0x2D0 + UiText.Shift).StartsWith("Audio/", StringComparison.Ordinal)) return true;
            e = UiText.ParentOf(Mem, e);
        }
        return false;
    }, false);

    // The window's instructions: whole sentences, not on its buttons, and not one of a list of
    // many such (Harvest's crafts, the Relic Altar's locked places), which are read as they are selected.
    private List<string> Sentences(OpenWindow w)
    {
        var all = w.Lines.Where(l => l.Name != "error_message_label" && IsSentence(l.Text) && !l.Prompt && l.Text != MakersText).ToList();
        var lists = new HashSet<string>(all.GroupBy(l => Above(l.Path, 2)).Where(g => g.Count() > 3).Select(g => g.Key), StringComparer.Ordinal);
        var alone = all.Where(l => !lists.Contains(Above(l.Path, 2))).ToList();
        if (alone.Count > 8) return new List<string>();
        return alone.Where(l => !OnButton(l)).Select(l => l.Text).Distinct().ToList();
    }

    private static string Above(string path, int steps)
    {
        for (; steps > 0; steps--) { int cut = path.LastIndexOf('/'); if (cut < 0) return ""; path = path.Substring(0, cut); }
        return path;
    }

    // Five words, or as long a line in a script that writes without spaces.
    private static bool IsSentence(string t) => t.Split(' ').Length >= 5 || t.Length >= 14 && t.Any(c => c >= 0x0E00 && c < 0x0E80 || c >= 0x3040 && c < 0xD7B0);

    // "Points: 370", "3 Rituals Remaining", "12 seconds remain": few words with a number, high up in the window.
    private static List<WindowLine> StateLines(OpenWindow w) =>
        w.Lines.Where(l => l.Name.Length == 0 && l.Text.Length <= 45 && l.Text.Any(char.IsDigit) && l.Text.Count(char.IsLetter) >= 4 &&
                           l.Path.Count(c => c == '/') <= 4 && l.Text.Split(' ').Length <= 5).Take(4).ToList();
}
