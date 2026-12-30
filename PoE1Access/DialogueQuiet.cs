using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore.PoEMemory;
using ExileCore.PoEMemory.Components;

namespace PoE1Access;

// The mod's sounds stay off while you talk to someone (asked for 30 Dec 2026).
//
// They used to stop only because something had just been read from the screen, so they came through as
// a dialogue opened and between its pages. The game has one window for all talk, a child of its "HUD"
// panel, shown for as long as the talk lasts: that is looked at instead. Which child it is, is known
// from the option lists found in it (Dialogue.cs); 22 is where it was on 30 Dec 2026.
//
// Walking off ends a talk. Should another version of the game have something else in that place that is
// always shown, you will have walked with it shown, and it no longer counts.
public partial class PoE1AccessCore
{
    private const int TalkLingerMs = 700;      // from one page of the talk to the next
    private const float TalkWalkCells = 8f;

    private Element _hudPanel;
    private int _talkIndex = 22;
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
        Element w = _hudPanel.GetChildAtIndex(_talkIndex);
        return w != null && w.Address != 0 && UiText.Visible(mem, w) && Kids(w).Any(k => UiText.VisibleLocal(mem, k));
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
        Element c = _dialogueFrame;
        for (int up = 0; up < 12 && c != null && c.Address != 0; up++)
        {
            Element of = UiText.ParentOf(Mem, c);
            if (of == null || of.Address != _hudPanel.Address) { c = of; continue; }
            int i = Kids(_hudPanel).ToList().FindIndex(k => k.Address == c.Address);
            if (i >= 0 && i != _talkIndex) { PluginLog.Write($"The talk's window is part {i} of the HUD, not {_talkIndex}"); _talkIndex = i; }
            return;
        }
    }
}
