using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore.PoEMemory;
using ExileCore.PoEMemory.Components;
using static PoE1Access.Loc;

namespace PoE1Access;

// The mod's sounds stay off while you talk to someone (asked for 30 Dec 2026).
//
// They used to stop only because something had just been read from the screen, so they came through as
// a dialogue opened and between its pages. The game has one place for all talk, options and pages of
// text alike: part 7 of child 22 of its "HUD" panel (30 Dec 2026), there for as long as the talk lasts.
// (The child itself is always shown: its part 1 is the name bar of what you face.) Where it is, is
// checked against the option lists found in it (Dialogue.cs).
//
// Walking off ends a talk. Should another version of the game have something else in that place that is
// always shown, you will have walked with it shown, and it no longer counts.
public partial class PoE1AccessCore
{
    private const int TalkLingerMs = 700;      // from one page of the talk to the next
    private const float TalkWalkCells = 8f;

    private Element _hudPanel;
    private int _talkIndex = 22, _talkPart = 7;
    private long _nextTalkMs, _talkSeenMs = -100000;
    private bool _talkShown, _talkWalked;
    private Vector2 _talkFrom;

    /// <summary>Whether you are talking to someone: the talk's window is up, or was a moment ago.</summary>
    private bool Talking(long now) => _talkShown || now - _talkSeenMs < TalkLingerMs;

    /// <summary>Talking, with no shop or other window over it.</summary>
    private bool OnlyTalking => Talking(_clock.ElapsedMilliseconds) && !_escWasOpen && !MenuOpen && !(_openPanels != null && _openPanels.Count > 0);

    private void PollTalk(long now)
    {
        if (now < _nextTalkMs) return;
        _nextTalkMs = now + 40;
        bool shown = Try(TalkWindowShown, false);
        Vector2 p = Try(() => GameController.Player.GetComponent<Positioned>().GridPosNum, Vector2.Zero);
        bool was = _talkShown;
        (_talkShown, _talkWalked, _talkFrom) = TalkStep(shown, _talkWalked, _talkFrom, p, _talkShown);
        if (_talkShown) _talkSeenMs = now;
        if (was != _talkShown) PluginLog.Write(_talkShown ? "Talk begins" : _talkWalked ? "Talk: walked off with its window shown" : "Talk ends");
    }

    /// <summary>Whether the window shown is a talk, given where you stood when it came up.</summary>
    private static (bool Talk, bool Walked, Vector2 From) TalkStep(bool shown, bool walked, Vector2 from, Vector2 p, bool was)
    {
        if (!shown) return (false, false, p);
        if (!was && !walked) from = p;
        if ((p - from).Length() > TalkWalkCells) walked = true;
        return (!walked, walked, from);
    }

    private bool TalkWindowShown()
    {
        var mem = Mem;
        if (_hudPanel == null || UiText.Name(mem, _hudPanel) != "HUD") _hudPanel = FindHudPanel();
        if (_hudPanel == null) return false;
        LearnTalkWindow();
        var parts = Kids(_hudPanel.GetChildAtIndex(_talkIndex));
        return parts.Count > _talkPart && UiText.Visible(mem, parts[_talkPart]);
    }

    private Element FindHudPanel()
    {
        Element root = UiRoot();
        if (root == null) return null;
        foreach (Element top in Kids(root))
            foreach (Element e in Kids(top))
                if (UiText.Name(Mem, e) == "HUD") return e;
        return null;
    }

    // An option list was found: the HUD's child that holds it is the talk's window.
    private long _talkLearnedFrom;
    private void LearnTalkWindow()
    {
        long frame = _dialogueFrame?.Address ?? 0;
        if (frame == 0 || frame == _talkLearnedFrom) return;
        _talkLearnedFrom = frame;
        Element c = _dialogueFrame, part = null;
        for (int up = 0; up < 12 && c != null && c.Address != 0; up++)
        {
            Element of = UiText.ParentOf(Mem, c);
            if (of == null || of.Address != _hudPanel.Address) { part = c; c = of; continue; }
            int i = Kids(_hudPanel).ToList().FindIndex(k => k.Address == c.Address);
            int k7 = part == null ? -1 : Kids(c).FindIndex(k => k.Address == part.Address);
            if (i < 0 || k7 < 0 || i == _talkIndex && k7 == _talkPart) return;
            PluginLog.Write($"The talk is part {k7} of the HUD's child {i}, not {_talkPart} of {_talkIndex}");
            (_talkIndex, _talkPart) = (i, k7);
            return;
        }
    }

    // ---- What they say ----
    //
    // A talk's page of text ("Introduction") was silent but for its buttons (30 Dec 2026). It is read as
    // it comes up; the setting "Read what characters say" turns that off. Going on or closing cuts it
    // off. A page holds the text and one button ("Continue"); a list of options has two rows or more,
    // and only a long text beside those is something said.

    private const int SaidBesideOptions = 60, SaidAlone = 3, SaidHidden = 15;
    private long _nextPageMs, _pageUntilMs;
    private string _pageSaid = "", _pageSeen = "";

    private void PollTalkPage(long now)
    {
        if (now < _nextPageMs) return;
        _nextPageMs = now + 120;
        if (!_talkShown || !Settings.ReadTalk.Value)
        {
            // Closed in the middle of it.
            if (_pageSaid.Length > 0 && now < _pageUntilMs && !_talkShown) Say(T("Dialogue closed", "Diálogo cerrado"), true);
            _pageSaid = _pageSeen = "";
            _pageUntilMs = 0;
            return;
        }
        string page = Try(TalkPage, "") ?? "";
        if (page != _pageSeen) { _pageSeen = page; return; }      // looked at again once it is all there
        if (page == _pageSaid) return;
        bool within = now < _pageUntilMs;
        _pageSaid = page;
        _pageUntilMs = 0;
        if (page.Length > 0)
        {
            _pageUntilMs = now + page.Length * 60;
            PluginLog.Write($"Talk page, {page.Length} letters");
            Say(page, true);
        }
        else if (within && _dialogueOptions.Count > 1)
        {
            // Back at the options in the middle of it.
            int count = _dialogueOptions.Count;
            Say(T($"{count} options. Move to hear each", $"{count} opciones. Muévete para oír cada una"), true);
        }
    }

    private string TalkPage()
    {
        var mem = Mem;
        var parts = Kids(_hudPanel.GetChildAtIndex(_talkIndex));
        if (parts.Count <= _talkPart) return "";
        var texts = new List<string>();
        var rows = new List<string>();
        int seen = 0;
        void Look(Element e, int depth, bool alone)
        {
            if (e == null || depth > 14 || ++seen > 400) return;
            if (!UiText.VisibleLocal(mem, e))
            {
                // The element that holds what is said has its visible flag off while the page is up
                // (seen 30 Dec 2026 with four characters): a lone long text in a part that shows.
                string said = alone ? CleanText(UiText.LongText(mem, e)) : "";
                if (said.Length >= SaidHidden) texts.Add(said);
                return;
            }
            if (UiText.Name(mem, e) == "main_frame") rows.AddRange(OptionRows(e).Select(r => r.Text));
            string t = CleanText(UiText.LongText(mem, e));
            if (t.Length > 0) texts.Add(t);
            var kids = Kids(e);
            foreach (Element k in kids) Look(k, depth + 1, kids.Count == 1);
        }
        // Its first part is the name of who speaks.
        foreach (Element k in Kids(parts[_talkPart]).Skip(1)) Look(k, 0, false);
        return PageWords(texts, rows);
    }

    private static string PageWords(List<string> texts, List<string> rows)
    {
        int least = rows.Count >= 2 ? SaidBesideOptions : SaidAlone;
        return string.Join(" ", texts.Where(t => t.Length >= least && !rows.Contains(t) && t.Any(char.IsLetter)).Distinct());
    }
}
