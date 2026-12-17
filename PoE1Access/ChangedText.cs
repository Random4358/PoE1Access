using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;
using static PoE1Access.Loc;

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
    private Dictionary<long, byte> _tickBoxes;
    private long _toggleSaidMs = -100000;

    // The league screen's toggles are tick boxes (found 17 Dec 2026): each banner has a row of
    // them, each holding one text ("Toggle Hardcore", "Toggle Solo Self-Found", "Toggle Ruthless"),
    // and the box's state is the byte the options' tick boxes use (UiText.CheckboxStateOffset),
    // which flipped 0 -> 1 -> 0 with each press. A box that flips is said with its name and state,
    // whichever button flipped it ("Solo Self-Found, on").
    private void SayToggledBoxes(Dictionary<long, (Element E, string Path)> elements)
    {
        var mem = Mem;
        var boxes = new Dictionary<long, byte>();
        var labels = new Dictionary<long, string>();
        foreach (var kv in elements)
        {
            var kids = Try<IList<Element>>(() => kv.Value.E.Children, null);
            if (kids == null || kids.Count != 1) continue;
            string label = CleanText(UiText.Text(mem, kids[0]));
            if (label.Length == 0 || CleanText(UiText.Text(mem, kv.Value.E)).Length > 0) continue;
            byte b = Try(() => mem.Read<byte>(kv.Key + UiText.CheckboxStateOffset), (byte)255);
            if (b > 1) continue;
            boxes[kv.Key] = b;
            labels[kv.Key] = label.StartsWith("Toggle ", StringComparison.Ordinal) ? label.Substring(7) : label;
        }
        var prev = _tickBoxes;
        _tickBoxes = boxes;
        if (prev == null) return;
        foreach (var kv in boxes)
        {
            if (!prev.TryGetValue(kv.Key, out byte was) || was == kv.Value) continue;
            string say = kv.Value == 1 ? T($"{labels[kv.Key]}, on", $"{labels[kv.Key]}, activado") : T($"{labels[kv.Key]}, off", $"{labels[kv.Key]}, desactivado");
            PluginLog.Write("Tick box: [" + elements[kv.Key].Path + "] " + say);
            _toggleSaidMs = _clock.ElapsedMilliseconds;
            Say(say, true);
        }
    }
    private string _shownTextsState = "";

    private void SayChangedText(Dictionary<long, (Element E, string Path)> elements, long now)
    {
        bool creation = _preGameState == "CreateCharacterState";
        if (!creation) { _shownTexts = null; _tickBoxes = null; return; }
        Try(() => { SayToggledBoxes(elements); return true; }, false);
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
