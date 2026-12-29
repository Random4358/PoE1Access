using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;
using ExileCore.Shared.Interfaces;
using static PoE1Access.Loc;

namespace PoE1Access;

// The Challenges window (game menu, challenges/achievements), measured live on 29 Dec 2026.
//
//   window > 0 > 1 > 0     the tabs; the one you are on has the selected-tab mark
//   window > 0 > 1 > 1     a page per tab, one shown; page > 0 > 1 is the achievements' list,
//                          page > 0 > 2 the challenges' (its 1 > 0 says what completing them earns)
//   row > 0 > 1            the row's line: 0 its name, 1 its progress ("1/4", hidden for "0/1"),
//                          2 shown when it is complete, 3 when it is not
//   row > 1                shown when the row is expanded; > 0 > 0 > 2 what to do, > 3 its parts:
//                          each part > 0 holds its name (0) and a tick (1), shown when it is done
//
//   row > 2                the highlight, shown on the row the controller is on and no other
//
// Neither the focus flag nor the interface manager's cursor (GameCursor.cs) moves here. (The in-game
// state's +0x840 also points to a row, but to the one under the mouse.)
public partial class PoE1AccessCore
{
    private Element _challengeWindow;
    private long _nextChallengeMs, _challengeLine, _challengePage, _challengeRowsMs;
    private List<(Element Row, Element Light)> _challengeRows = new List<(Element, Element)>();
    private long _challengePageNext, _challengePageAtMs;
    private bool _challengeOpen;   // the row you are on is expanded

    /// <summary>The page shown and its list of rows, or null when it is not the Challenges window.</summary>
    private (Element Page, List<Element> Rows)? ChallengeList(Element window)
    {
        IMemory mem = Mem;
        Element inner = Down(window, 0, 1);
        var parts = Kids(inner);
        if (parts.Count < 2) return null;
        Element page = Kids(parts[1]).FirstOrDefault(p => UiText.VisibleLocal(mem, p));
        if (page == null) return null;
        foreach (Element list in Kids(Down(page, 0)))
        {
            var rows = Kids(list);
            if (rows.Count >= 5 && Kids(Down(rows[0], 0, 1)).Count >= 4 && Down(rows[0], 1, 0, 0, 2) != null) return (page, rows);
        }
        return null;
    }

    private Element Down(Element e, params int[] path)
    {
        foreach (int i in path)
        {
            var k = Kids(e);
            if (i >= k.Count) return null;
            e = k[i];
        }
        return e;
    }

    private bool IsChallengeWindow(OpenWindow w)
    {
        if (w.Lines.Count < 20 || Try(() => ChallengeList(w.E), null) == null) return false;
        _challengeWindow = w.E;
        _challengeLine = _challengePage = _challengePageNext = 0;
        PluginLog.Write("Challenges window: [" + w.FullPath + "]");
        return true;
    }

    private void PollChallenges(long now)
    {
        if (_challengeWindow == null || now < _nextChallengeMs) return;
        _nextChallengeMs = now + 100;
        IMemory mem = Mem;
        if (!Try(() => UiText.Visible(mem, _challengeWindow), false)) { _challengeWindow = null; return; }

        // The page: its tab, how many are complete.
        Element pages = Down(_challengeWindow, 0, 1, 1);
        long page = Kids(pages).FirstOrDefault(p => UiText.VisibleLocal(mem, p))?.Address ?? 0;
        if (page != 0 && page != _challengePage)
        {
            // In a moment, after the tab's own name (PollFocus).
            if (page != _challengePageNext) { _challengePageNext = page; _challengePageAtMs = now + 300; }
            if (now < _challengePageAtMs) return;
            if (ChallengeList(_challengeWindow) is not { } shown) return;   // still filling in
            bool first = _challengePage == 0;
            _challengePage = page;
            _challengeLine = 0;
            _challengeRowsMs = 0;
            var parts = new List<string>();
            Element tab = Kids(Down(_challengeWindow, 0, 1, 0)).FirstOrDefault(t => UiText.VisibleLocal(mem, t) && UiText.Selection(UiText.ReadSelectionBlock(mem, t)) == TabSelectedValue);
            // Changing tabs says the tab already (PollFocus).
            if (first && tab != null) parts.Add(CleanText(FirstText(tab, 4, null)));
            int done = shown.Rows.Count(r => ChallengeDone(mem, Down(r, 0, 1)));
            parts.Add(T($"{done} of {shown.Rows.Count} complete", $"{done} de {shown.Rows.Count} completados"));
            string earns = UiText.Text(mem, Down(shown.Page, 0, 1, 0));
            if (earns.Split(' ').Length >= 5) parts.Add(CleanText(earns));
            Say(JoinSpeech(parts.Where(p => p.Length > 0).ToList()), false);
        }

        // The rows are looked up now and then, their highlights each time.
        if (now >= _challengeRowsMs)
        {
            _challengeRowsMs = now + 3000;
            if (ChallengeList(_challengeWindow) is { } list) _challengeRows = list.Rows.Select(r => (r, Down(r, 2))).Where(r => r.Item2 != null).ToList();
        }
        var lit = _challengeRows.Where(r => UiText.VisibleLocal(mem, r.Light)).Select(r => r.Row).ToList();
        if (lit.Count == 0 || lit.Count > 2) return;
        Element row = lit.FirstOrDefault(r => r.Address != _challengeLine) ?? lit[0];
        Element head = Down(row, 0, 1);
        if (head == null) return;
        long line = row.Address;
        bool open = Down(row, 1) is { } body && UiText.VisibleLocal(mem, body);
        if (line != _challengeLine)
        {
            bool moved = _challengeLine != 0;   // a tab's first row waits for how many are complete
            _challengeLine = line;
            _challengeOpen = open;
            string text = ChallengeRow(mem, head, row, open);
            if (text.Length == 0) { PluginLog.Write("Challenges: not a row, " + line.ToString("X") + " \"" + FirstText(head, 4, null) + "\""); return; }
            Say(text, moved);
        }
        else if (open != _challengeOpen)
        {
            _challengeOpen = open;
            string parts = open ? ChallengeParts(mem, row) : "";
            Say((open ? T("Expanded", "Desplegado") : T("Collapsed", "Contraído")) + (parts.Length > 0 ? ". " + parts : ""), true);
        }
    }

    private static bool ChallengeDone(IMemory mem, Element head, int mark = 2)
    {
        var k = head == null ? null : Try(() => head.Children, null);
        return k != null && k.Count > mark && UiText.VisibleLocal(mem, k[mark]);
    }

    // "Beginner's Basics, 1/4, 1 of 40. Use each of the following Currency items. ..."
    private string ChallengeRow(IMemory mem, Element head, Element row, bool open)
    {
        var h = Kids(head);
        string name = h.Count >= 4 ? CleanText(UiText.Text(mem, h[0])) : "";
        if (name.Length == 0) return "";
        var rows = Kids(UiText.ParentOf(mem, row));
        int place = rows.FindIndex(r => r.Address == row.Address) + 1;
        var said = new List<string> { name };
        if (ChallengeDone(mem, head)) said.Add(T("complete", "completado"));
        else if (UiText.VisibleLocal(mem, h[1])) said.Add(CleanText(UiText.Text(mem, h[1])));
        if (place > 0) said.Add(T($"{place} of {rows.Count}", $"{place} de {rows.Count}"));
        var parts = new List<string> { string.Join(", ", said.Where(s => s.Length > 0)) };
        Element about = Down(row, 1, 0, 0, 2);
        if (about != null) parts.Add(CleanText(UiText.Text(mem, about)));
        if (open) parts.Add(ChallengeParts(mem, row));
        return JoinSpeech(parts.Where(p => p.Length > 0).ToList());
    }

    // An expanded row's parts: those left first, then those done.
    private string ChallengeParts(IMemory mem, Element row)
    {
        Element list = Down(row, 1, 0, 0, 3);
        if (list == null || !UiText.VisibleLocal(mem, list)) return "";
        var left = new List<string>();
        var done = new List<string>();
        foreach (Element part in Kids(list))
        {
            var k = Kids(Down(part, 0));
            string name = k.Count > 0 ? CleanText(UiText.Text(mem, k[0])) : "";
            if (name.Length > 0) (k.Count > 1 && UiText.VisibleLocal(mem, k[1]) ? done : left).Add(name);
        }
        var said = new List<string>();
        if (left.Count > 0) said.Add(T($"To do: {string.Join(", ", left)}", $"Por hacer: {string.Join(", ", left)}"));
        if (done.Count > 0) said.Add(T($"Done: {string.Join(", ", done)}", $"Hechos: {string.Join(", ", done)}"));
        return string.Join(". ", said);
    }
}
