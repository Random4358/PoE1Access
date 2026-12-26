using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;
using ExileCore.PoEMemory.Components;
using static PoE1Access.Loc;

namespace PoE1Access;

// The death screen (18 Dec 2026, after Poe2Access's DeathWatch). Dying was not said: the logs of
// three deaths show "No longer bleeding", a flask ready again, the next turn of the guide, and
// once "No button prompts on screen" before the game menu was opened, but never the death or
// the way back. The death screen is two panels of the in-game interface, hidden while you live
// (seen 18 Dec 2026: root/1/19 "You have died!" with "resurrect at checkpoint", and root/1/18
// with "resurrect at checkpoint" and "resurrect in town"; ExileApi's ResurrectPanel pointer is
// stale on this game version). As you die, the panels hidden then are noted; whichever shows in
// the next seconds is read once, in the game's own words and language. If none shows within
// four seconds (it came 2.0 s after each of the four deaths of 20 Dec 2026), "You died" is said with the controls the button legend shows.
public partial class PoE1AccessCore
{
    private bool _deadNow, _deathSaid;
    private long _diedAtMs;
    private HashSet<long> _hiddenAtDeath = new HashSet<long>();

    private void PollDeathScreen(long now)
    {
        bool dead;
        try
        {
            var life = GetComp<Life>(GameController.Player);
            dead = life != null && life.MaxHP > 0 && life.CurHP <= 0;
        }
        catch { return; }

        if (!dead)
        {
            if (_deadNow) PluginLog.Write("Death screen: alive again");
            _deadNow = false;
            return;
        }

        var layers = Try(() => GameController.IngameState.IngameUi.Children, null);
        if (!_deadNow)
        {
            _deadNow = true;
            _deathSaid = false;
            _diedAtMs = now;
            // The panels hidden as you die; the death screen is among them.
            _hiddenAtDeath = new HashSet<long>();
            if (layers != null)
                foreach (Element l in layers)
                    if (l != null && l.Address != 0 && !Try(() => UiText.VisibleLocal(Mem, l), false)) _hiddenAtDeath.Add(l.Address);
            PluginLog.Write("Death screen: died, " + _hiddenAtDeath.Count + " panels hidden");
        }
        if (_deathSaid) return;

        // A panel hidden at the death and shown now, with text: the death screen.
        if (layers != null)
        {
            var said = new List<string>();
            for (int i = 0; i < layers.Count; i++)
            {
                Element l = layers[i];
                if (l == null || !_hiddenAtDeath.Contains(l.Address)) continue;
                if (!Try(() => UiText.VisibleLocal(Mem, l), false)) continue;
                var parts = new List<string>();
                Try(() => { CollectText(l, 8, parts); return 0; }, 0);
                if (parts.Count == 0) continue;
                PluginLog.Write("Death screen: panel " + i + ": " + string.Join(" | ", parts));
                foreach (string t in parts)
                    if (!said.Contains(t, StringComparer.OrdinalIgnoreCase)) said.Add(t);
            }
            if (said.Count > 0)
            {
                _deathSaid = true;
                Say(JoinSpeech(said), true);
                return;
            }
        }

        // Nothing readable came: say it plainly, with the controls on screen if there are any.
        if (now - _diedAtMs >= 4000)
        {
            _deathSaid = true;
            string controls = _legendNow != null && _legendNow.Count > 0 ? ". " + string.Join(". ", _legendNow) : "";
            Say(T("You died", "Has muerto") + controls, true);
            PluginLog.Write("Death screen: no panel was read; said the death" + (controls.Length > 0 ? " with the legend" : ""));
        }
    }
}
