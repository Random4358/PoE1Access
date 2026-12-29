using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ExileCore.PoEMemory;

namespace PoE1Access;

// The game's own help texts, from its data (asked for 17 Dec 2026: tooltips and tutorials were
// not read). Found in the game's tables (game-texts.txt research, 17 Dec 2026):
//   - Settings: their explanations are ClientStrings rows named like the setting's name row with
//     "Tooltip", "Description", "Desc", "Popup", "Help" or "Explanation" after it
//     ("GraphicsOptionsTargetFps" "Target Framerate" -> "GraphicsOptionsTargetFpsTooltip"). With a
//     controller the game does not show them when a setting is selected (nothing on screen held
//     them), so the mod says them after the setting, and L3 steps through them.
//   - Tutorials and tips: ClientStrings rows named "Tutorial..." and the Tips table, each with a
//     controller wording. Whenever such a text appears anywhere on screen it is said, once a minute
//     at most, wherever the game draws it.
// All in the client's language, as the game shows it. Nothing the game does not have is said.
public partial class PoE1AccessCore
{
    private Dictionary<string, string> _helpForLabel;      // a setting's name (normalised) -> its explanation
    private List<string> _knownHelp;                        // tutorial and tip texts (normalised beginnings)
    private int _helpTries;
    private long _nextHelpTryMs;
    private readonly Dictionary<string, long> _helpSaid = new Dictionary<string, long>();

    private static readonly string[] HelpSuffixes = { "Tooltip", "Description", "Desc", "Popup", "Help", "Explanation" };
    private static readonly string[] LabelSuffixes = { "", "Label", "Title", "Name", "Text" };

    private static string NormHelp(string s)
    {
        s = Regex.Replace((s ?? "").ToLowerInvariant(), @"\s+", " ").Trim().TrimEnd('.', ':', '!', '?');
        return s;
    }

    private readonly object _helpLock = new object();

    /// <summary>Reads the help texts from the game's data once its tables are loaded; false until then.
    /// Loaded on a background task at start (GameFilesWarmup.cs); the main loop never waits for it.</summary>
    private bool LoadGameHelp(long now)
    {
        if (_helpForLabel != null) return true;
        if (!System.Threading.Monitor.TryEnter(_helpLock)) return false;
        try { return LoadGameHelpLocked(now); }
        finally { System.Threading.Monitor.Exit(_helpLock); }
    }

    private bool LoadGameHelpLocked(long now)
    {
        if (_helpForLabel != null) return true;
        if (_helpTries >= 10 || now < _nextHelpTryMs) return false;
        _nextHelpTryMs = now + 5000;
        _helpTries++;
        var all = Try(() => GameController.Files.AllFiles, null);
        if (all == null || all.Count == 0) return false;
        var keys = all.Keys.Where(k => k.IndexOf("/ClientStrings.", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        string key = keys.FirstOrDefault(k => !k.StartsWith("Data/ClientStrings.", StringComparison.OrdinalIgnoreCase)) ?? keys.FirstOrDefault();
        if (key == null) return false;
        var f = Try(() => new DatFile(Mem, all[key].Ptr), null);
        if (f == null || f.Count <= 0 || f.Length < 0x18) return false;
        byte[] block = Try(() => Mem.ReadBytes(f.First, (int)(f.Count * f.Length)), null);
        if (block == null) return false;

        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < f.Count && (i + 1) * f.Length <= block.Length; i++)
        {
            int at = (int)(i * f.Length);
            string id = DataText(BitConverter.ToInt64(block, at));
            if (id.Length == 0) continue;
            int max = IsWindowHelp(id) ? 4000 : 600;
            // The controller's wording where the row has one.
            string text = CleanText(DataText(BitConverter.ToInt64(block, at + 0x10), max).Replace(" / ", " "));
            if (text.Length == 0) text = CleanText(DataText(BitConverter.ToInt64(block, at + 8), max).Replace(" / ", " "));
            if (text.Length > 0) rows[id] = text;
        }
        if (rows.Count < 1000) return false;

        var help = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in rows)
            foreach (string suffix in HelpSuffixes)
            {
                if (!kv.Key.EndsWith(suffix, StringComparison.Ordinal) || kv.Key.Length <= suffix.Length) continue;
                string explanation = kv.Value;
                if (explanation.Length < 12 || explanation.IndexOf(' ') < 0) continue;
                string stem = kv.Key.Substring(0, kv.Key.Length - suffix.Length);
                foreach (string ls in LabelSuffixes)
                {
                    if (!rows.TryGetValue(stem + ls, out string label) || stem + ls == kv.Key) continue;
                    string n = NormHelp(label);
                    if (n.Length < 3 || n == NormHelp(explanation)) continue;
                    help.TryAdd(n, explanation);
                    break;
                }
            }

        // What the game says of its windows on their info icons (WindowReader.cs).
        _windowHelp = rows.Where(kv => kv.Value.Length >= 20 && IsWindowHelp(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        var known = new List<string>();
        foreach (var kv in rows)
            if (kv.Key.IndexOf("Tutorial", StringComparison.Ordinal) >= 0 && !kv.Key.StartsWith("Options", StringComparison.Ordinal) && kv.Value.Length >= 15)
                known.Add(NormHelp(kv.Value));
        foreach (var t in Try(TipsTexts, new List<string>())) known.Add(NormHelp(t));

        _knownHelp = known.Where(k => k.Length >= 15).Distinct().ToList();
        _helpForLabel = help;   // last: it says the help is loaded
        PluginLog.Write("Game help from " + key + ": " + help.Count + " settings explained, " + _knownHelp.Count + " tutorial and tip texts" +
                        (help.Count > 0 ? "; e.g. \"" + help.First().Key + "\" -> \"" + help.First().Value + "\"" : ""));
        return true;
    }

    private static bool IsWindowHelp(string id) =>
        id.EndsWith("WindowInfo", StringComparison.Ordinal) || id.EndsWith("InfoHover", StringComparison.Ordinal) ||
        id.EndsWith("UIInfo", StringComparison.Ordinal) || id.EndsWith("UIInformation", StringComparison.Ordinal);

    // The Tips table: its controller wording (+0x10) or its text (+8).
    private List<string> TipsTexts()
    {
        var list = new List<string>();
        var all = GameController.Files.AllFiles;
        string key = all.Keys.FirstOrDefault(k => k.EndsWith("Data/Tips.dat", StringComparison.OrdinalIgnoreCase) && k.IndexOf(':') > 0) ??
                     all.Keys.FirstOrDefault(k => k.EndsWith("/Tips.dat", StringComparison.OrdinalIgnoreCase) || k.EndsWith("/Tips.datc64", StringComparison.OrdinalIgnoreCase));
        if (key == null) return list;
        var f = new DatFile(Mem, all[key].Ptr);
        if (f.Count <= 0 || f.Length < 0x18) return list;
        byte[] block = Mem.ReadBytes(f.First, (int)(f.Count * f.Length));
        for (int i = 0; i < f.Count; i++)
        {
            int at = (int)(i * f.Length);
            string t = CleanText(DataText(BitConverter.ToInt64(block, at + 0x10)).Replace(" / ", " "));
            if (t.Length == 0) t = CleanText(DataText(BitConverter.ToInt64(block, at + 8)).Replace(" / ", " "));
            if (t.Length > 0) list.Add(t);
        }
        return list;
    }

    /// <summary>A setting's explanation from the game's data, by the name shown for it; "" if it has none.</summary>
    private string HelpForSetting(Element e, string spoken)
    {
        if (!LoadGameHelp(_clock.ElapsedMilliseconds) || _helpForLabel.Count == 0) return "";
        var tries = new List<string>();
        Element row = FindRow(e);
        if (row != null) tries.Add(CleanText(FirstText(Try<Element>(() => row.GetChildAtIndex(0), null), 5, null)));
        tries.Add(spoken);
        foreach (string part in (spoken ?? "").Split(new[] { ", ", ". " }, StringSplitOptions.RemoveEmptyEntries)) tries.Add(part);
        foreach (string t in tries)
            if (t.Length > 0 && _helpForLabel.TryGetValue(NormHelp(t), out string help)) return help;
        return "";
    }

    /// <summary>Text new on screen that is one of the game's tutorials or tips: said (once a minute at most).</summary>
    private bool SayIfGameHelp(string text, long now)
    {
        if (_knownHelp == null || _knownHelp.Count == 0 || text.Length < 15) return false;
        string n = NormHelp(text);
        // The screen fills in the keys ({0}) the data leaves open: the beginning is compared.
        string head = n.Length > 40 ? n.Substring(0, 40) : n;
        if (!_knownHelp.Any(k => k == n || (k.Length >= 40 && k.StartsWith(head, StringComparison.Ordinal)) || (n.Length >= 40 && n.StartsWith(k.Length > 40 ? k.Substring(0, 40) : k, StringComparison.Ordinal))))
            return false;
        if (_helpSaid.TryGetValue(n, out long at) && now - at < 60000) return true;
        _helpSaid[n] = now;
        PluginLog.Write("Game help on screen: " + text);
        Say(text, false);
        return true;
    }
}
