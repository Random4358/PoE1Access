using System;
using System.Linq;
using System.Threading.Tasks;

namespace PoE1Access;

// The game's item-type and modifier tables, loaded off the main loop (18 Dec 2026). ExileApi
// reads a whole table the first time it is asked for, and the first item the mod named (the
// worn gear, a second after start) asked for the item types on the main loop: the mod froze,
// speech included, for 1 to 5 seconds at every start (logged as "Slow: inventory moves took
// 1300 ms", up to 5063 ms). Both tables now load on a background task at the first tick;
// until the item types are in, an item is named without its kind ("helmet"), and nothing waits.
// The research dump of the game's texts and the settings explanations (1.3 s and 0.6 s at
// start) are read in the background too.
public partial class PoE1AccessCore
{
    private volatile bool _itemTypesReady, _warmupDone;
    private bool _warmupStarted;

    private readonly System.Collections.Generic.Dictionary<string, Task> _background = new System.Collections.Generic.Dictionary<string, Task>();

    /// <summary>Runs a slow read of the game's tables on a background task, one at a time per
    /// name; the call returns at once. The work keeps its own "done" and retry timing.</summary>
    private void InBackground(string name, Action work)
    {
        if (_background.TryGetValue(name, out Task t) && !t.IsCompleted) return;
        _background[name] = Task.Run(() =>
        {
            var t0 = Environment.TickCount64;
            try { work(); }
            catch (Exception ex) { PluginLog.Write("ERROR in " + name + " (background): " + ex.Message); }
            long ms = Environment.TickCount64 - t0;
            if (ms > 300) PluginLog.Write("Background: " + name + " took " + ms + " ms");
        });
    }

    private void StartGameFilesWarmup()
    {
        if (_warmupStarted) return;
        _warmupStarted = true;
        Task.Run(() =>
        {
            var t0 = Environment.TickCount64;
            try
            {
                var types = GameController.Files.BaseItemTypes;
                int n = types.Contents.Count;
                types.Translate("Metadata/Items/Currency/CurrencyIdentification");
                _itemTypesReady = n > 0;
                PluginLog.Write("Item types loaded in the background: " + n + " in " + (Environment.TickCount64 - t0) + " ms");
            }
            catch (Exception ex) { PluginLog.Write("Item types not loaded in the background: " + ex.Message); }
            try
            {
                var names = GameController.Files.Mods.records.ToDictionary(kv => kv.Key, kv => CleanText(kv.Value?.UserFriendlyName ?? ""));
                if (names.Count > 0) { Navigator.MonsterModNames = names; PluginLog.Write("Modifier names: " + names.Count + " (background)"); }
            }
            catch (Exception ex) { PluginLog.Write("Modifier names not loaded in the background: " + ex.Message); }
            // Too early for the game's file list: the first gem reached tries again.
            if (!LoadGemData()) _gemDataFailed = false;
            Guard("currency texts", LoadCurrencyTexts);   // 2000 rows: not while an item is being read
            _warmupDone = true;
        });
    }
}
