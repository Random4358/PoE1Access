using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;

namespace PoE1Access;

// Text that changes in place on the character creation screens (asked for 17 Dec 2026: toggling
// Solo Self-Found and Ruthless said nothing). With a controller the league screen toggles them
// with buttons (its legend, 28 Nov 2026: "Left bumper: Toggle Solo Self-Found. R3: Toggle
// Ruthless"), which change what is shown without moving the selection, so the focus reader had
// nothing to say. Here, on those screens, a text that is shown before and after but reads
// differently (a banner renamed, a label "On" / "Off") is said, and logged as "Changed text".
// Only text the game shows; timers and the controls' legend are left out.
public partial class PoE1AccessCore
{
    private Dictionary<long, string> _shownTexts;
    private string _shownTextsState = "";

    private void SayChangedText(Dictionary<long, (Element E, string Path)> elements, long now)
    {
        bool creation = _preGameState == "CreateCharacterState";
        if (!creation) { _shownTexts = null; return; }
        var mem = Mem;
        var texts = new Dictionary<long, string>(elements.Count);
        foreach (var kv in elements)
        {
            string t = CleanText(UiText.Text(mem, kv.Value.E));
            if (t.Length > 0) texts[kv.Key] = t;
        }
        var prev = _shownTexts;
        bool sameScreen = _shownTextsState == _preGameState;
        _shownTexts = texts;
        _shownTextsState = _preGameState;
        if (prev == null || !sameScreen || now - _panelsChangedMs < 600) return;

        var legendTexts = new HashSet<string>(_legendNow ?? new List<string>());
        var changed = new List<string>();
        foreach (var kv in texts)
        {
            if (!prev.TryGetValue(kv.Key, out string was) || was == kv.Value) continue;
            // Clocks and counters tick by themselves; the legend is read by its own reader.
            if (kv.Value.Any(char.IsDigit) && was.Any(char.IsDigit) && Strip(kv.Value) == Strip(was)) continue;
            if (legendTexts.Contains(kv.Value)) continue;
            changed.Add(kv.Value);
            PluginLog.Write("Changed text: [" + elements[kv.Key].Path + "] \"" + was + "\" -> \"" + kv.Value + "\"");
        }
        if (changed.Count > 0 && changed.Count <= 4) Say(JoinSpeech(changed.Distinct().ToList()), true);
    }

    private static string Strip(string s) => new string(s.Where(c => !char.IsDigit(c)).ToArray());
}
