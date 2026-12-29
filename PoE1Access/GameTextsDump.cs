using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PoE1Access;

// Research (17 Dec 2026): where the game keeps the words of its tooltips, help texts and in-game
// tutorials, so the mod can read them from the game's own data. Once per start, when the game's
// tables are loaded, PoE1Access_dumps\game-texts.txt gets: every data table's name; every text in
// the tables whose names speak of tutorials, hints, help or tips; and the ClientStrings rows whose
// Ids do. Read only; nothing is said.
public partial class PoE1AccessCore
{
    private bool _gameTextsDumped;
    private int _gameTextsTries;
    private long _nextGameTextsTryMs;

    private static readonly Regex HelpTable = new Regex("(?i)tutorial|hint|help|tip|popup|guide|advice|reminder|instruction|explanation|description", RegexOptions.Compiled);
    private static readonly Regex HelpId = new Regex("(?i)tutorial|hint|help|tooltip|tip|desc|explain|explanation|info|guide|advice|reminder", RegexOptions.Compiled);

    private void DumpGameTexts(long now)
    {
        if (_gameTextsDumped || _gameTextsTries >= 6 || now < _nextGameTextsTryMs) return;
        _nextGameTextsTryMs = now + 10000;
        _gameTextsTries++;
        var all = Try(() => GameController.Files.AllFiles, null);
        if (all == null || all.Count == 0 || !all.Keys.Any(k => k.IndexOf("/ClientStrings.", StringComparison.OrdinalIgnoreCase) >= 0)) return;
        _gameTextsDumped = true;

        var sb = new StringBuilder();
        var keys = all.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        sb.AppendLine("# Data tables loaded: " + keys.Count);
        foreach (string k in keys) sb.AppendLine((HelpTable.IsMatch(Path.GetFileName(k)) ? "* " : "  ") + k);

        // Every text in the tables named for tutorials, hints, help or tips.
        foreach (string k in keys.Where(k => HelpTable.IsMatch(Path.GetFileName(k)) && (k.EndsWith(".dat", StringComparison.OrdinalIgnoreCase) || k.EndsWith(".datc64", StringComparison.OrdinalIgnoreCase))))
        {
            var f = Try(() => new DatFile(Mem, all[k].Ptr), null);
            if (f == null || f.Count <= 0 || f.Length <= 0 || f.Length > 0x400) { sb.AppendLine("## " + k + ": not readable"); continue; }
            sb.AppendLine("## " + k + ": " + f.Count + " rows of " + f.Length + " bytes");
            int rows = Math.Min(f.Count, 3000);
            byte[] block = Try(() => Mem.ReadBytes(f.First, (int)(rows * f.Length)), null);
            if (block == null) continue;
            for (int i = 0; i < rows; i++)
            {
                var texts = new List<string>();
                for (int o = 0; o + 8 <= f.Length; o += 4)
                {
                    long p = BitConverter.ToInt64(block, (int)(i * f.Length) + o);
                    string s = DataText(p);
                    if (s.Length > 0) texts.Add("+" + o.ToString("X") + " " + s);
                }
                if (texts.Count > 0) sb.AppendLine("  row " + i + ": " + string.Join(" | ", texts));
            }
        }

        // ClientStrings rows whose Ids speak of help, tooltips, tutorials or descriptions.
        foreach (string k in keys.Where(k => k.IndexOf("/ClientStrings.", StringComparison.OrdinalIgnoreCase) >= 0))
        {
            var f = Try(() => new DatFile(Mem, all[k].Ptr), null);
            if (f == null || f.Count <= 0 || f.Length < 0x18) continue;
            sb.AppendLine("## " + k + ": " + f.Count + " rows; those whose Id speaks of help");
            byte[] block = Try(() => Mem.ReadBytes(f.First, (int)(f.Count * f.Length)), null);
            if (block == null) continue;
            int shown = 0;
            for (int i = 0; i < f.Count && shown < 6000; i++)
            {
                int at = (int)(i * f.Length);
                string id = DataText(BitConverter.ToInt64(block, at));
                if (id.Length == 0 || !HelpId.IsMatch(id)) continue;
                string text = DataText(BitConverter.ToInt64(block, at + 8)), pad = DataText(BitConverter.ToInt64(block, at + 0x10));
                sb.AppendLine("  " + id + " = " + text + (pad.Length > 0 && pad != text ? "  [controller: " + pad + "]" : ""));
                shown++;
            }
        }

        try
        {
            Directory.CreateDirectory(PluginLog.Folder);
            string file = Path.Combine(PluginLog.Folder, "game-texts.txt");
            File.WriteAllText(file, sb.ToString());
            PluginLog.Write("Game texts written for research: " + file + " (" + keys.Count + " tables)");
            Guard("trees check", DumpTrees);
        }
        catch (Exception ex) { PluginLog.Write("Game texts not written: " + ex.Message); }
    }

    private string DataText(long p, int max = 600)
    {
        if (p < 0x10000 || p > 0x7FFF_FFFF_FFFF) return "";
        string s = Try(() => Mem.ReadStringU(p, max), "") ?? "";
        if (s.Length < 2 || !s.Any(char.IsLetter)) return "";
        return s.All(ch => ch >= 0x20 && ch < 0xFFF0 && !char.IsSurrogate(ch) || ch == '\n' || ch == '\r') ? s.Replace("\r", "").Replace("\n", " / ") : "";
    }
}
