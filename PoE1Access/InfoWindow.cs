using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;
using static PoE1Access.Loc;

namespace PoE1Access;

// A window of text with nothing to select (asked for 17 Dec 2026: the login screen's League Info
// said nothing). It opens as a new layer of the screen holding headings and paragraphs (found the
// same day at root/5/0/0/0/k: heading at /k/1/0, text at /k/2/0, eleven sections), and no control
// in it takes the controller's selection, so neither the focus reader nor the message reader spoke.
// Now, on the screens before the game, such a window says how many sections it has and reads the
// first; tap L3 for the next, double tap for the previous, hold for all of it. Panels in the game
// are left out: opening one also brings many new texts at once.
public partial class PoE1AccessCore
{
    /// <summary>Before the game, L3 steps through what was read (an information window, a
    /// tooltip): tap the next part, double tap the previous, hold all of it, or the controls.
    /// Only these: the other L3 gestures belong to play.</summary>
    private void PreGameTooltipKeys(long now)
    {
        if (!Settings.ControllerCommands.Value) return;
        _pad.Game ??= new GameXInput(() => Mem);
        _pad.AllowPlayStation = Settings.ReadPlayStationController.Value;
        var cmd = _pad.Poll(now);
        switch (cmd)
        {
            case ControllerInput.Command.Tap:
                PluginLog.Write("Controller: Tap");
                if (!TooltipNext(1) && _lastSpoken.Length > 0) _speech.Speak(_lastSpoken, true);
                break;
            case ControllerInput.Command.DoubleTap:
                PluginLog.Write("Controller: DoubleTap");
                TooltipNext(-1);
                break;
            case ControllerInput.Command.Hold:
                PluginLog.Write("Controller: Hold");
                if (!TooltipAll()) SayControlsAgain();
                break;
        }
    }

    /// <summary>New texts in one new layer, read as an information window; the keys it read, or none.</summary>
    private HashSet<long> ReadInfoWindow(List<(long Key, string Text)> texts, Dictionary<long, (Element E, string Path)> elements,
                                         Dictionary<long, (bool Flag, int Sel, bool Lit)> prevState)
    {
        var read = new HashSet<long>();
        if (string.IsNullOrEmpty(_preGameState) || texts.Count < 4 || _accountOpen.Length > 0) return read;   // (AccountScreens.cs)

        // The layer: the first two steps of the path ("root/5"), which must be new.
        static string Layer(string p) { var s = p.Split('/'); return s.Length >= 2 ? s[0] + "/" + s[1] : p; }
        var group = texts.GroupBy(x => Layer(elements[x.Key].Path)).OrderByDescending(g => g.Count()).First();
        if (group.Count() < 4 || group.Sum(x => x.Text.Length) < 200) return read;
        long layerAddr = elements.FirstOrDefault(kv => kv.Value.Path == group.Key).Key;
        if (layerAddr != 0 && prevState != null && prevState.ContainsKey(layerAddr)) return read;   // not a new window

        // Sections: texts under the same element two steps up ("heading" and "text" of one part).
        static string Section(string p) { int a = p.LastIndexOf('/'); a = a > 0 ? p.LastIndexOf('/', a - 1) : -1; a = a > 0 ? p.LastIndexOf('/', a - 1) : -1; return a > 0 ? p.Substring(0, a) : p; }
        var sections = group.OrderBy(x => elements[x.Key].Path, PathOrder.Instance)
            .GroupBy(x => Section(elements[x.Key].Path))
            .Select(g => JoinSpeech(g.Select(x => x.Text).Distinct().ToList()))
            .Where(s => s.Length > 0).ToList();
        if (sections.Count == 0) return read;
        foreach (var x in group) read.Add(x.Key);

        _menuTipLines = sections;
        _menuTipIndex = 0;
        string head = sections.Count > 1
            ? T($"{sections.Count} sections. Tap L3 for the next.", $"{sections.Count} secciones. Pulsa L3 para la siguiente.")
            : "";
        PluginLog.Write("Information window: [" + group.Key + "] " + sections.Count + " sections");
        Say(head.Length > 0 ? head + " " + sections[0] : sections[0], true);
        return read;
    }
}
