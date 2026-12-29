using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;
using ExileCore.Shared.Interfaces;
using static PoE1Access.Loc;

namespace PoE1Access;

// The Social window (game menu, social screen), measured live on 29 Dec 2026.
//
//   window > 0 > 0 to 4    what is above the tabs, one shown: 1 a text box with "update", 2 a text
//                          box and "Create Public", 3 the new guild's name (3 > 0 when in a guild),
//                          4 a text box and a button without words; each with its button's picture
//   window > 0 > 6         the tabs: > 0 > n (the selected-tab mark), > 1 > n their pages, one shown
//   a page                 its groups ("- 0 Online -", which A opens), the people in them, and its
//                          prompts: "Friend Invite: [Y] + [D-pad up]" and the box that opens
//
// The text boxes and the filter are not moved to: a button or two together open them, shown only as
// pictures. The control the controller is on is the in-game state's +0x810 (GamepadFocusOffset,
// Trade.cs); no focus flag is set.
public partial class PoE1AccessCore
{
    private Element _socialWindow;
    private long _nextSocialMs, _socialPage, _socialPageNext, _socialPageAtMs, _socialFocus, _nextSocialPageMs;
    private string _socialSaid = "", _socialPageText = "";
    private readonly Dictionary<long, (string Text, string Said, long Ms)> _socialBoxes = new Dictionary<long, (string, string, long)>();
    private List<(Element Box, string Label)> _socialBoxList = new List<(Element, string)>();

    private bool IsSocialWindow(OpenWindow w)
    {
        // By its build: the six named tabs' bar and as many pages, in any language.
        Element six = Try(() => Down(w.E, 0, 6), null);
        if (six == null) return false;
        var k = Kids(six);
        if (k.Count < 2 || UiText.Name(Mem, k[0]) != "buttons_container" || UiText.Name(Mem, k[1]) != "pages_container" || Kids(k[1]).Count != 6 || Kids(Down(w.E, 0)).Count < 7) return false;
        _socialWindow = w.E;
        _socialPage = _socialPageNext = _socialFocus = 0;
        _socialSaid = _socialPageText = "";
        _socialBoxes.Clear();
        _socialBoxList.Clear();
        PluginLog.Write("Social window: [" + w.FullPath + "]");
        return true;
    }

    private void PollSocial(long now)
    {
        if (_socialWindow == null || now < _nextSocialMs) return;
        _nextSocialMs = now + 100;
        IMemory mem = Mem;
        if (!Try(() => UiText.Visible(mem, _socialWindow), false)) { _socialWindow = null; return; }

        Element pageE = Kids(Down(_socialWindow, 0, 6, 1)).FirstOrDefault(p => UiText.VisibleLocal(mem, p));
        long page = pageE?.Address ?? 0;
        if (page == 0) return;
        if (page != _socialPage)
        {
            // In a moment: after the tab's own name (PollFocus), and once the page has filled in.
            if (page != _socialPageNext) { _socialPageNext = page; _socialPageAtMs = now + 400; }
            if (now < _socialPageAtMs) return;
            bool first = _socialPage == 0;
            _socialPage = page;
            _socialFocus = 0;
            _nextSocialPageMs = now + 1000;
            var parts = new List<string>();
            if (first)
            {
                Element tab = Kids(Down(_socialWindow, 0, 6, 0)).FirstOrDefault(t => UiText.VisibleLocal(mem, t) && UiText.Selection(UiText.ReadSelectionBlock(mem, t)) == TabSelectedValue);
                if (tab != null) parts.Add(T($"{CleanText(FirstText(tab, 4, null))} tab", $"Pestaña {CleanText(FirstText(tab, 4, null))}"));
            }
            _socialPageText = SocialGroups(mem, pageE);
            parts.Add(_socialPageText);
            parts.AddRange(SocialPrompts(mem, pageE));
            Say(JoinSpeech(parts.Where(p => p.Length > 0).ToList()), false);
        }
        else if (now >= _nextSocialPageMs)
        {
            // A friend came online, an invitation came, the game's message changed.
            _nextSocialPageMs = now + 1000;
            string groups = SocialGroups(mem, pageE);
            if (groups != _socialPageText)
            {
                var was = _socialPageText.Split(". ");
                string news = string.Join(". ", groups.Split(". ").Where(g => !was.Contains(g)));
                _socialPageText = groups;
                if (news.Length > 0) Say(news, false);
            }
        }

        // What is typed, once it has stood a moment.
        foreach (var (box, label) in _socialBoxList)
        {
            string t = CleanText(UiText.Text(mem, box));
            if (!_socialBoxes.TryGetValue(box.Address, out var was)) { _socialBoxes[box.Address] = (t, t, now); continue; }
            if (t != was.Text) _socialBoxes[box.Address] = (t, was.Said, now);
            else if (t != was.Said && now - was.Ms >= 600)
            {
                _socialBoxes[box.Address] = (t, t, now);
                Say(label + ": " + (t.Length > 0 ? t : T("empty", "vacío")), false);
            }
        }

        long at = Try(() => mem.Read<long>(GameController.IngameState.Address + GamepadFocusOffset), 0L);
        if (at < 0x10000 || at > 0x7FFF_FFFF_FFFF) return;
        Element e = Try(() => _socialWindow.GetObject<Element>(at), null);
        if (e == null || e.Address == 0 || !Try(() => UiText.Visible(mem, e), false) || !SocialHolds(e)) return;
        string text = SocialControl(mem, e);
        if (at == _socialFocus && text == _socialSaid) return;
        bool moved = at != _socialFocus;
        // The first one of a tab waits for what the tab holds.
        bool cut = moved && _socialFocus != 0;
        if (moved) PluginLog.Write("Social: on " + at.ToString("X") + " name=" + UiText.Name(mem, e) + " kids=" + Kids(e).Count + " -> \"" + text + "\"");
        _socialFocus = at;
        string before = _socialSaid;
        _socialSaid = text;
        _lastFocusEventMs = now;
        if (text.Length > 0 && (moved || text != before)) Say(text, cut || !moved);
    }

    private bool SocialHolds(Element e)
    {
        for (int up = 0; up < 20 && e != null && e.Address != 0; up++)
        {
            if (e.Address == _socialWindow.Address) return true;
            e = UiText.ParentOf(Mem, e);
        }
        return false;
    }

    // "- 0 Online -" is "0 Online"; a group also says whether it is open, and where it is in the list.
    private string SocialControl(IMemory mem, Element e)
    {
        var texts = new List<string>();
        CollectText(e, 8, texts);
        texts = texts.Select(t => t.Trim('-', ' ')).Where(t => t.Length > 0 && t != "+").Distinct().ToList();
        Element holder = UiText.ParentOf(mem, e);
        if (texts.Count == 0)
        {
            if (Try(() => IsButton(e), false)) return T("Button without words", "Botón sin texto");
            return "";
        }
        string said = string.Join(", ", texts);
        if (IsSocialGroup(mem, holder)) said += ", " + (Kids(Kids(holder)[1]).Any(k => UiText.VisibleLocal(mem, k) && Kids(k).Count > 0) && UiText.VisibleLocal(mem, Kids(holder)[1])
                ? T("expanded", "desplegado") : T("collapsed", "contraído"));
        return said;
    }

    // A group: its line (> 0 > 1 > 0 "- 0 Online -"), then its people.
    private bool IsSocialGroup(IMemory mem, Element g)
    {
        if (g == null || g.Address == 0) return false;
        string t = Down(g, 0, 1, 0) is { } line && Kids(g).Count == 2 ? UiText.Text(mem, line) : "";
        return t.Length > 3 && t.StartsWith("-") && t.EndsWith("-");
    }

    // What the page holds: its messages ("No pending invitations") and its groups.
    private string SocialGroups(IMemory mem, Element page)
    {
        var said = new List<string>();
        void Look(Element e, int depth)
        {
            if (e == null || depth > 7 || !UiText.VisibleLocal(mem, e)) return;
            if (IsSocialGroup(mem, e)) { said.Add(CleanText(UiText.Text(mem, Down(e, 0, 1, 0))).Trim('-', ' ')); return; }
            string t = CleanText(UiText.Text(mem, e));
            if (t.Split(' ').Length >= 3 && depth <= 2) said.Add(t.TrimEnd('.'));
            foreach (var k in Kids(e).Take(60)) Look(k, depth + 1);
        }
        Look(page, 0);
        return string.Join(". ", said.Distinct());
    }

    // The buttons shown only as pictures, for the page and for what is above the tabs.
    private List<string> SocialPrompts(IMemory mem, Element page)
    {
        var said = new List<string>();
        _socialBoxList = new List<(Element, string)>();

        var top = Kids(Down(_socialWindow, 0));
        void Box(Element box, Element button, string label)
        {
            if (box == null || !UiText.VisibleLocal(mem, box)) return;
            _socialBoxList.Add((box, label));
            string b = SocialPicture(mem, button, 0);
            if (b.Length > 0) said.Add(b + ": " + label);
        }
        for (int i = 0; i < 5 && i < top.Count; i++)
        {
            if (!UiText.VisibleLocal(mem, top[i])) continue;
            string box = T("text box", "cuadro de texto");
            if (i == 1) Box(Down(top[i], 0), Down(top[i], 2), box);
            else if (i == 2)
            {
                Box(Down(top[i], 0), Down(top[i], 3), T("party description", "descripción del grupo"));
                string make = SocialPicture(mem, Down(top[i], 2), 0), words = CleanText(FirstText(Down(top[i], 2), 4, null));
                if (make.Length > 0 && words.Length > 0) said.Add(make + ": " + words);
            }
            else if (i == 3 && Down(top[i], 1) is { } create && UiText.VisibleLocal(mem, create)) Box(Down(create, 1), Down(create, 2), T("guild name", "nombre del gremio"));
            else if (i == 4)
            {
                Box(Down(top[i], 0), Down(top[i], 3), box);
                string other = SocialPicture(mem, Down(top[i], 2), 0);
                if (other.Length > 0) said.Add(other + ": " + T("button without words", "botón sin texto"));
            }
        }

        void Look(Element e, int depth)
        {
            if (e == null || depth > 7 || !UiText.VisibleLocal(mem, e) || IsSocialGroup(mem, e)) return;
            var k = Kids(e).Where(x => UiText.VisibleLocal(mem, x)).ToList();
            var pictures = k.Select(x => SocialPicture(mem, x, 9)).ToList();
            if (k.Count <= 10 && pictures.Any(p => p.Length > 0))
            {
                if (k.Any(x => UiText.IsPlus(mem, x)))
                {
                    // Two together: "Friend Invite: [Y] + [D-pad up]".
                    string label = k.Select(x => CleanText(UiText.Text(mem, x)).TrimEnd(':', ' ')).FirstOrDefault(t => t.Length > 1) ?? "";
                    if (label.Length > 0)
                    {
                        said.Add(string.Join(T(" and ", " y "), pictures.Where(p => p.Length > 0)) + T(" together", " a la vez") + ": " + label);
                        // The box it opens is the next thing without words beside it.
                        Element box = Kids(UiText.ParentOf(mem, e)).FirstOrDefault(x => x.Address != e.Address && UiText.VisibleLocal(mem, x) && Kids(x).Count == 0);
                        if (box != null && !_socialBoxList.Any(b => b.Box.Address == box.Address)) _socialBoxList.Add((box, label));
                    }
                }
                else
                {
                    // "Status: [box] [D-pad left]": each picture after its label.
                    string label = "";
                    Element box = null;
                    for (int i = 0; i < k.Count; i++)
                    {
                        string t = CleanText(UiText.Text(mem, k[i]));
                        if (pictures[i].Length > 0)
                        {
                            if (label.Length > 0) { said.Add(pictures[i] + ": " + label); if (box != null) _socialBoxList.Add((box, label)); }
                            label = "";
                            box = null;
                        }
                        else if (t.Length > 1 && label.Length == 0) { label = t.TrimEnd(':', ' '); box = i + 1 < k.Count ? k[i + 1] : null; }
                    }
                }
                return;
            }
            foreach (var x in k.Take(60)) Look(x, depth + 1);
        }
        Look(page, 0);
        return said;
    }

    // The button drawn on a part itself (`from` 9), or on it or the parts inside it (`from` 0).
    private string SocialPicture(IMemory mem, Element e, int from)
    {
        if (e == null || !UiText.VisibleLocal(mem, e)) return "";
        // The picture's place depends on the part's kind, 8 bytes apart.
        string key = IconBox(e, 0x230, 0x228);
        if (key.Length > 0 && ButtonOf(key) is string b) return b;
        if (from < 3)
            foreach (var k in Kids(e).Take(6))
                if (SocialPicture(mem, k, from + 1) is { Length: > 0 } inner) return inner;
        return "";
    }
}
