using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;
using ExileCore.Shared.Enums;
using ExileCore.Shared.Interfaces;
using static PoE1Access.Loc;

namespace PoE1Access;

// The Covens league's Fate window, opened at a Coven's Cauldron (found 21 Nov 2026, read live):
//   window   child 3: its title ("Fates"); child 5 > 0: the count ("0/2");
//            child 6 > 0: the cards offered, one child each (hidden ones are empty places);
//            child 7 > 0: those you have collected in this area, the same way (seen 29 Dec 2026;
//            until then they were read as if offered); child 11: the auto-hold toggle.
//   card     the byte at +0x4FF (+0x507 after the 18 Nov patch's shift) is 1 on the selected card;
//            card > 0 > 0 holds: 4 the name ("Wildfire"), 5 what it does ("Creates walls of
//            blackfire"), 6 > 0 its tier ("1", the feathers on its icon), 8 > 0 its rewards:
//            each shown one has a picture (0) and, hidden, its words (3: "Empowered Monster will
//            drop additional Rare Melee Weapons"); a reward without words is named from its
//            picture (Art/2DItems/Currency/Oils/OpalescentOil.dds -> "Opalescent Oil").
// It is looked for near a Coven's Cauldron or the boss cauldron, where it opens, and in any window
// with its title. "Invoke Fates", at the boss cauldron, is the same window by the game's own texts
// (not seen in the game yet); so are the Wickerman's and "Grim Fates", copied from the game's
// memory, hidden, on 29 Dec 2026.
public partial class PoE1AccessCore
{
    private static int FateSelectedOffset => 0x4FF + UiText.Shift;

    private Element _fateWindow;
    private long _nextFatePollMs, _nextFateSearchMs;
    private int _fateSelected = -1;
    private string _fateCount = "";
    private bool _fateAnnounced;
    private List<string> _fateTexts = new List<string>();

    private static readonly GameWord FatesTitle = new("Fates", "AuguryWindowSelectCard");
    private static readonly GameWord InvokeFatesTitle = new("Invoke Fates", "AuguryWindowPlayCards");
    private const int FateCollectedRow = 7;
    private const int FateInvokeRow = 6;              // at the boss cauldron: those you have selected
    private List<string> _fateChosen = new List<string>();
    private string _fateSelectedName = "";
    private long _fateClosedMs;                       // closed with Fates selected: were they invoked?

    private long _fateDetailAtMs;
    private string _fateDetail = "", _fateBytes = "";
    private int _fateHold = -1;   // the auto-hold toggle: 1 on, 0 off

    private void PollFates(long now)
    {
        if (now < _nextFatePollMs) return;
        _nextFatePollMs = now + 120;
        IMemory mem = Mem;

        if (_fateWindow != null && !Try(() => UiText.Visible(mem, _fateWindow), false))
        {
            _fateWindow = null;
            // Closed with Fates selected and not confirmed, nothing is invoked: looked at in a moment.
            _fateClosedMs = _fateChosen.Count > 0 ? now : 0;
            _fateChosen.Clear();
            _fateSelectedName = "";
            _fateSelected = -1;
            _fateCount = _fateDetail = _fateBytes = "";
            _fateHold = -1;
            _fateDetailAtMs = 0;
            _fateAnnounced = false;
            _fateTexts.Clear();
        }
        if (_fateWindow == null)
        {
            if (_fateClosedMs > 0 && now - _fateClosedMs > 3000)
            {
                _fateClosedMs = 0;
                if (_nav != null && _nav.BossCauldronWaits(40f)) Say(T("Fates not invoked. Select them again, then confirm", "Destinos no invocados. Selecciónalos de nuevo y confirma"), false);
            }
            if (now < _nextFateSearchMs) return;
            _nextFateSearchMs = now + 800;
            if (_nav == null || !_nav.NearCovenCauldron(30f)) return;
            _fateWindow = FindFateWindow(mem, null);
            if (_fateWindow == null) return;
            _fateClosedMs = 0;
            PluginLog.Write("Fate window found");
        }

        var win = Fresh(_fateWindow);
        if (win == null) return;
        var cards = FateCardElements(mem, win);
        if (cards.Count == 0) return;
        _fateTexts = cards.Select(c => FateCardText(mem, c.E)).ToList();

        var wk = Kids(win);
        string title = wk.Count > 3 ? UiText.Text(mem, wk[3]) : "";
        bool choosing = !IsGameWord(title, InvokeFatesTitle);
        _fateInvoking = !choosing;
        string count = "";
        if (wk.Count > 5) { var ck = Kids(wk[5]); if (ck.Count > 0) count = FateCountWords(UiText.Text(mem, ck[0]), choosing); }
        LogFateCards(mem, cards, title);

        int sel = -1;
        for (int i = 0; i < cards.Count; i++)
            if (Try(() => mem.Read<byte>(cards[i].E.Address + FateSelectedOffset), (byte)0) == 1) { sel = i; break; }

        // At the boss cauldron: those selected, by name, as they change ("Crowkeeper selected").
        var chosen = choosing ? new List<string>() : Enumerable.Range(0, cards.Count).Where(i => cards[i].Row == FateInvokeRow).Select(i => FateName(_fateTexts[i])).ToList();

        int hold = -1;
        if (wk.Count > 11 && Try(() => UiText.VisibleLocal(mem, wk[11]), false)) hold = Try(() => (int)mem.Read<byte>(wk[11].Address + UiText.CheckboxStateOffset), -1);

        if (!_fateAnnounced)
        {
            _fateAnnounced = true;
            _fateCount = count;
            _fateHold = hold;
            var parts = new List<string> { string.Join(", ", new[] { title, count }.Where(s => s.Length > 0)) };
            int offered = cards.Count(c => c.Row != FateCollectedRow);
            if (offered > 0 && choosing) parts.Add(offered == 1 ? T("1 to choose from", "1 para elegir") : T($"{offered} to choose from", $"{offered} para elegir"));
            var own = Enumerable.Range(0, cards.Count).Where(i => cards[i].Row == FateCollectedRow).Select(i => FateName(_fateTexts[i])).ToList();
            if (own.Count > 0) parts.Add(T($"Collected: {string.Join(", ", own)}", $"Reunidos: {string.Join(", ", own)}"));
            if (chosen.Count > 0) parts.Add(FateChosenWords(chosen));
            else if (!choosing) parts.Add(T("None selected", "Ninguno seleccionado"));
            _fateChosen = chosen;
            if (hold == 0) parts.Add(T("Auto-hold off", "Retención automática desactivada"));
            Say(JoinSpeech(parts), true);
            if (sel >= 0) SayFate(sel, cards, now, false);
            // The game's own explanation, once, last, so that moving on cuts it off.
            string key = choosing ? "AuguryChooseCardsInfoHover" : "AuguryPlayCardsInfoHover";
            if (_windowHelp != null && _windowHelp.TryGetValue(key, out string help) && _windowHelpGiven.Add(key)) Say(help, false);
            return;
        }
        if (!chosen.SequenceEqual(_fateChosen))
        {
            var off = _fateChosen.Except(chosen).ToList();
            _fateChosen = chosen;
            Say((off.Count > 0 ? T($"{string.Join(", ", off)} taken off", $"{string.Join(", ", off)} quitado") + ". " : "") +
                (chosen.Count > 0 ? FateChosenWords(chosen) : T("None selected", "Ninguno seleccionado")), true);
            // The cards have moved up or down: the one you are on is not said again.
            if (sel >= 0 && FateName(_fateTexts[sel]) == _fateSelectedName) _fateSelected = sel;
        }
        if (sel >= 0 && sel != _fateSelected) SayFate(sel, cards, now, true);
        if (count != _fateCount)
        {
            _fateCount = count;
            if (count.Length > 0) Say(count, false);
        }
        if (hold >= 0 && _fateHold >= 0 && hold != _fateHold)
        {
            var hk = Kids(wk[11]);
            string about = hold == 0 && hk.Count > 1 ? UiText.Text(mem, hk[1]) : "";
            Say(hold == 1 ? T("Auto-hold on", "Retención automática activada") : T("Auto-hold off", "Retención automática desactivada") + (about.Length > 0 ? ". " + about.Replace("|", ". ") : ""), true);
        }
        _fateHold = hold;

        // What the Fate does in full, from the tooltip the game links to the card, once you have
        // stayed on it: "creates two portals nearby. The first of these releases a beam ...".
        if (_fateDetailAtMs > 0 && now >= _fateDetailAtMs && sel >= 0 && sel == _fateSelected)
        {
            string detail = FateDetail(mem, cards[sel].E, _fateTexts[sel]);
            if (detail.Length > 0)
            {
                _fateDetail = detail;
                _fateDetailAtMs = 0;
                Say(_fateDetail, false);
            }
            else if (now - _fateDetailAtMs > 2500) _fateDetailAtMs = 0;   // none shown for it
        }
    }

    // "Conjurer, tier 1. ...", or "Collected: Crowkeeper, tier 1. ..." for one you have already.
    private void SayFate(int i, List<(Element E, int Row)> cards, long now, bool cut)
    {
        _fateSelected = i;
        _fateSelectedName = FateName(_fateTexts[i]);
        _fateDetail = "";
        _fateDetailAtMs = now + 400;
        int row = cards[i].Row, of = cards.Count(c => c.Row == row), place = cards.Take(i + 1).Count(c => c.Row == row);
        string text = _fateTexts[i] + ", " + T($"{place} of {of}", $"{place} de {of}");
        // At the boss cauldron each is selected or not; elsewhere your own are told from those offered.
        bool invoking = _fateInvoking;
        if (invoking) Say((row == FateInvokeRow || _fateChosen.Contains(_fateSelectedName) ? T("Selected", "Seleccionado") : T("Not selected", "No seleccionado")) + ": " + text, cut);
        else Say(row == FateCollectedRow ? T($"Collected: {text}", $"Reunidos: {text}") : text, cut);
    }

    private bool _fateInvoking;

    private static string FateChosenWords(List<string> chosen) => T($"Selected: {string.Join(", ", chosen)}", $"Seleccionados: {string.Join(", ", chosen)}");

    // The card's tooltip without its name and reward, which the card has said already.
    private string FateDetail(IMemory mem, Element card, string said)
    {
        Element tip = LinkedTooltip(card);
        if (tip == null) return "";
        string name = FateName(said);
        var lines = new List<string>();
        void Look(Element e, int depth)
        {
            if (e == null || depth > 8 || depth > 0 && !Try(() => UiText.VisibleLocal(mem, e), false)) return;
            foreach (string l in FateLines(UiText.Text(mem, e)))
                if (l.Length > 3 && l != name && !said.Contains(l, StringComparison.Ordinal) && !lines.Contains(l)) lines.Add(l);
            foreach (var k in Kids(e).Take(40)) Look(k, depth + 1);
        }
        Look(tip, 0);
        return string.Join(". ", lines);
    }

    // A text's lines without the game's marks: "<augurypopuptext>{...}", "[Withered]", "[Hit|Hits]".
    private static IEnumerable<string> FateLines(string text) =>
        System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(text, @"\[(?:[^\]|]*\|)?([^\]|]*)\]", "$1"), @"<[^<>\n]*>|[{}]", "").Split(new[] { '|', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0);

    private static string FateName(string text)
    {
        int cut = text.IndexOfAny(new[] { ',', '.' });
        return cut > 0 ? text.Substring(0, cut) : text;
    }

    // "1/2" beside the cards: how many Fates of this area you have, of those you can collect.
    private static string FateCountWords(string shown, bool choosing)
    {
        var n = shown.Split('/');
        if (n.Length != 2 || !int.TryParse(n[0].Trim(), out int a) || !int.TryParse(n[1].Trim(), out int b)) return shown;
        return choosing ? T($"{a} of {b} collected", $"{a} de {b} reunidos") : T($"{a} of {b}", $"{a} de {b}");
    }

    // The cards' own bytes, logged as they change: how the game marks an invoked or chosen card has
    // not been seen yet (the selected one's byte is left out).
    private void LogFateCards(IMemory mem, List<(Element E, int Row)> cards, string title)
    {
        string all = string.Join(" ", cards.Select((c, i) =>
        {
            byte[] b = Try(() => mem.ReadBytes(c.E.Address + 0x4E8 + UiText.Shift, 0x30), null);
            if (b == null) return "?";
            b[FateSelectedOffset - 0x4E8 - UiText.Shift] = 0;
            return c.Row + ":" + FateName(_fateTexts[i]) + "=" + BitConverter.ToString(b).Replace("-", "");
        }));
        if (all == _fateBytes) return;
        _fateBytes = all;
        PluginLog.Write("Fates \"" + title + "\": " + all);
    }

    /// <summary>A window the game has just opened that is the Fates': found from it, wherever you are
    /// ("Show collected Fates" opens it away from a cauldron).</summary>
    private bool IsFateWindow(OpenWindow w)
    {
        if (!w.Lines.Any(l => IsGameWord(l.Text, FatesTitle) || IsGameWord(l.Text, InvokeFatesTitle))) return false;
        _fateWindow ??= FindFateWindow(Mem, w.E);
        return _fateWindow != null;
    }

    // ---- The Wickerman (Viscera worn on it) ----

    private static readonly GameWord WickermanWord = new("Wickerman", "AuguryPlayerEffigy");

    // Its parts by their place, as drawn: the head above, the torso below it, a limb on each side.
    private static string WickermanPartName(int child) => child switch
    {
        6 => T("Head", "Cabeza"), 7 => T("Left limb", "Extremidad izquierda"), 8 => T("Torso", "Torso"), 9 => T("Right limb", "Extremidad derecha"), _ => "",
    };

    private bool IsWickermanBox(Element e)
    {
        var k = Kids(e);
        return k.Count >= 10 && k.Count < 40 && IsGameWord(UiText.Text(Mem, k[3]), WickermanWord);
    }

    /// <summary>A selection without words in the Wickerman's window: "Head, empty", its button; null elsewhere.</summary>
    private string WickermanPart(Element e)
    {
        Element at = e;
        for (int up = 0; up < 5 && at != null && at.Address != 0; up++)
        {
            Element box = UiText.ParentOf(Mem, at);
            if (box == null || box.Address == 0) return null;
            if (IsWickermanBox(box))
            {
                int i = Kids(box).FindIndex(k => k.Address == at.Address);
                if (i == 5) return T("View Grim Fates, button", "Ver los Destinos sombríos, botón");
                string part = WickermanPartName(i);
                if (part.Length == 0) return null;
                string worn = ItemIn(at);
                return part + ", " + (worn.Length > 0 ? worn : T("empty", "vacío"));
            }
            at = box;
        }
        return null;
    }

    /// <summary>What the Wickerman wears, for its window's opening; "" for another window.</summary>
    private string WickermanWords(Element window)
    {
        Element box = null;
        void Look(Element e, int depth)
        {
            if (box != null || e == null || depth > 3) return;
            if (IsWickermanBox(e)) { box = e; return; }
            foreach (var c in Kids(e).Take(40)) Look(c, depth + 1);
        }
        Look(window, 0);
        if (box == null) return "";
        var k = Kids(box);
        return string.Join(". ", new[] { 6, 8, 7, 9 }.Select(i => { string worn = ItemIn(k[i]); return WickermanPartName(i) + ", " + (worn.Length > 0 ? worn : T("empty", "vacío")); }));
    }

    private string ItemIn(Element e)
    {
        var mem = Mem;
        var stack = new Stack<(Element E, int D)>();
        stack.Push((e, 0));
        for (int seen = 0; stack.Count > 0 && seen < 40; seen++)
        {
            var (x, d) = stack.Pop();
            if (d > 0 && !UiText.VisibleLocal(mem, x)) continue;
            if (Try(() => UiText.TypeOf(mem, x) == ElementType.InventoryItem, false))
            {
                var item = Try(() => x.AsObject<ExileCore.PoEMemory.Elements.InventoryElements.NormalInventoryItem>()?.Item, null);
                if (item != null && item.Address != 0) return ItemTitle(item);
            }
            if (d < 4) foreach (var (kid, _) in Numbered(x)) stack.Push((kid, d + 1));
        }
        return "";
    }

    /// <summary>The hover reader's short version of a card the Fate window reads in full ("Alchemist.
    /// Creates boiling cauldrons of blood"): left to the Fate window, which says the reward too.</summary>
    private bool IsFateCardText(string text)
    {
        if (_fateWindow == null || _fateTexts.Count == 0 || string.IsNullOrEmpty(text)) return false;
        foreach (string card in _fateTexts)
        {
            int cut = card.IndexOf(',');
            int dot = card.IndexOf('.');
            int end = cut >= 0 && (dot < 0 || cut < dot) ? cut : dot;
            if (end > 0 && text.StartsWith(card.Substring(0, end) + ".", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>Everything on the selected Fate card (for hold L3), or null when no Fate window is open.</summary>
    private string FateWindowText() =>
        _fateWindow == null || _fateTexts.Count == 0 ? null
        : _fateSelected >= 0 && _fateSelected < _fateTexts.Count ? _fateTexts[_fateSelected] + (_fateDetail.Length > 0 ? ". " + _fateDetail : "") : string.Join(". ", _fateTexts);

    private List<Element> Kids(Element e)
    {
        var f = Fresh(e);
        var k = f == null ? null : Try(() => f.Children, null);
        return k == null ? new List<Element>() : k.ToList();
    }

    // Every card shown, with its row: 6 those offered, 7 those you have collected, 8 a third
    // place, hidden while choosing (perhaps used at the boss cauldron; not seen filled yet).
    private List<(Element E, int Row)> FateCardElements(IMemory mem, Element win)
    {
        var result = new List<(Element, int)>();
        var wk = Kids(win);
        if (wk.Count < 7) return result;
        for (int row = 6; row <= 8 && row < wk.Count; row++)
        {
            if (!Try(() => UiText.VisibleLocal(mem, wk[row]), false)) continue;
            foreach (var holder in Kids(wk[row]).Take(6))
            {
                if (!Try(() => UiText.VisibleLocal(mem, holder), false)) continue;
                if (FateInner(mem, holder) != null) { result.Add((holder, row)); continue; }
                foreach (var c in Kids(holder).Take(30))
                    if (Try(() => UiText.VisibleLocal(mem, c), false) && FateInner(mem, c) != null) result.Add((c, row));
            }
        }
        return result;
    }

    // card > 0 > 0, with the name at 4 and what it does at 5.
    private Element FateInner(IMemory mem, Element card)
    {
        var a = Kids(card);
        if (a.Count == 0) return null;
        var b = Kids(a[0]);
        if (b.Count == 0) return null;
        var inner = b[0];
        var k = Kids(inner);
        if (k.Count < 9) return null;
        if (UiText.Text(mem, k[4]).Length == 0 || UiText.Text(mem, k[5]).Length == 0) return null;
        return inner;
    }

    // "Wildfire, tier 1. Creates walls of blackfire. Reward: Empowered Monster will drop
    // additional Rare Melee Weapons"
    private string FateCardText(IMemory mem, Element card)
    {
        var inner = FateInner(mem, card);
        if (inner == null) return "";
        var k = Kids(inner);
        string name = UiText.Text(mem, k[4]), does = UiText.Text(mem, k[5]);
        string tier = "";
        var tk = Kids(k[6]);
        if (tk.Count > 0) tier = UiText.Text(mem, tk[0]);
        var rewards = new List<string>();
        var rk = Kids(k[8]);
        if (rk.Count > 0)
            foreach (var slot in Kids(rk[0]))
            {
                if (!Try(() => UiText.VisibleLocal(mem, slot), false)) continue;
                var sk = Kids(slot);
                string words = sk.Count > 3 ? UiText.Text(mem, sk[3]) : "";
                if (words.Length == 0 && sk.Count > 0) words = PictureName(mem, sk[0]);
                // Two lines of one reward ("additional Rare Rings | Rings ... a Speed modifier").
                if (words.Length > 0) rewards.Add(string.Join(". ", FateLines(words)));
            }
        string text = name + (tier.Length > 0 ? T($", tier {tier}", $", nivel {tier}") : "") + ". " + does;
        if (rewards.Count > 0) text += ". " + T("Reward: ", "Recompensa: ") + string.Join(". ", rewards);
        return text;
    }

    // An item picture's name, from its file: "Art/2DItems/Currency/Oils/OpalescentOil.dds" ->
    // "Opalescent Oil".
    private string PictureName(IMemory mem, Element e)
    {
        byte[] b = Try(() => mem.ReadBytes(e.Address, 0x600), null);
        if (b == null) return "";
        for (int o = 0; o + 8 <= b.Length; o += 8)
        {
            long p = BitConverter.ToInt64(b, o);
            if (p < 0x10000 || p > 0x7FFFFFFFFFFF) continue;
            long q = Try(() => mem.Read<long>(p + 8), 0L);
            if (q < 0x10000 || q > 0x7FFFFFFFFFFF) continue;
            string s = Try(() => mem.ReadStringU(q, 200), null);
            if (s == null || !s.StartsWith("Art/2DItems/", StringComparison.OrdinalIgnoreCase)) continue;
            string file = s.Split('|')[0];
            file = System.IO.Path.GetFileNameWithoutExtension(file);
            return System.Text.RegularExpressions.Regex.Replace(file, "(?<=[a-z])(?=[A-Z0-9])", " ");
        }
        return "";
    }

    // The window: shown somewhere under the game's interface, with a card holder at child 6
    // whose cards have a name and what they do.
    private Element FindFateWindow(IMemory mem, Element from)
    {
        Element ui = from ?? Try(() => (Element)GameController.IngameState.IngameUi, null);
        if (ui == null) return null;
        Element found = null;
        void Look(Element e, int depth)
        {
            if (found != null || e == null || depth > 5) return;
            if (depth > 0 && !Try(() => UiText.VisibleLocal(mem, e), false)) return;
            var k = Kids(e);
            if (k.Count > 300) return;
            if (k.Count >= 7 && FateCardElements(mem, e).Count > 0) { found = e; return; }
            foreach (var c in k) Look(c, depth + 1);
        }
        Look(ui, 0);
        return found;
    }
}
