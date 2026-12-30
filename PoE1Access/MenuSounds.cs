using System;

namespace PoE1Access;

// Menu sounds (asked for 1 Dec 2026): the game's own menu sounds are inconsistent, so the mod
// plays a soft tick of its own each time the selection moves to something new in a window or
// menu (whatever reads it: the focus reader, the Trade Market, the hover reader, dialogue
// options, empty equipment slots). Nothing plays when nothing moves: at the end of a list there
// is silence. (A bump for that was tried the same night and taken out: too quiet, then too
// loud, and wrong where the stick moves freely.) Setting "Menu sounds" (Sounds on or off).
//
// Also here: pushing the right stick in a window (the game's "Show Help") makes the tooltip
// catcher read the text that appears.
public partial class PoE1AccessCore
{
    private bool _menuRightOut;

    /// <summary>The selection moved to something new: the tick.</summary>
    private void MenuMoved(bool sample = false)
    {
        if ((!Settings.MenuSounds.Value && !sample) || _audio == null) return;
        if (!sample && OnlyTalking) return;   // no sounds of the mod's in a dialogue (DialogueQuiet.cs)
        // The chosen sound (SoundChoices.Menu): the game's own click, or the mod's tick.
        string ev = SoundChoices.Event(SoundChoices.Menu, Settings.MenuSoundChoice.Value);
        if (sample) AudioEngine.Master = Settings.MasterVolume.Value / 100f;
        if (ev != null && _gameSounds != null && _gameSounds.Play(ev, 0f, 1f, 0.7f * AudioEngine.Master)) return;
        _audio.Play("menu:move", Synth.MenuMove, 0.55f);
    }

    private void PollMenuSounds(long now, bool uiBusy)
    {
        if (!Settings.ControllerCommands.Value) return;
        bool window = _escWasOpen || WindowOpen || _marketIn;
        bool rightOut = Try(() => _pad.RightStick.Length() > 0.6f, false);
        if (window && !MenuOpen && rightOut && !_menuRightOut)
        {
            long anchor = _marketIn ? _marketFocus : _lastFocusAddr;
            if (anchor != 0) { _tipAnchorAddr = 0; TooltipAnchor(anchor, _lastFocusText); PluginLog.Write("Help asked: looking for new text"); }
        }
        _menuRightOut = rightOut;
    }
}
