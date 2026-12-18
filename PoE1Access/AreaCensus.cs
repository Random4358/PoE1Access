using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using ExileCore.PoEMemory.MemoryObjects;

namespace PoE1Access;

// Research (18 Dec 2026): what the game has sent in an area against what the scanner makes of
// it. Ten seconds after arriving, and again whenever the game has sent many new objects since,
// PoE1Access_dumps\area-census.txt is rewritten with every object: its distance, type, path,
// name, whether it can be targeted, and the scanner category it lands in ("None" for one the
// scanner does not list). Objects the scanner leaves out are listed first, so one look shows
// what may be missing. Nothing is said.
internal sealed partial class Navigator
{
    private long _censusArea, _censusDueMs = -1;
    private int _censusCount;

    private void TickAreaCensus(long now, Vector2 p)
    {
        long area = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
        if (area != _censusArea) { _censusArea = area; _censusDueMs = now + 10000; _censusCount = 0; return; }
        if (_censusDueMs < 0 || now < _censusDueMs) return;
        var all = Entities().ToList();
        // Written again only when many new objects have come (walking on in a big area).
        if (_censusCount > 0 && all.Count < _censusCount + 40) { _censusDueMs = now + 15000; return; }
        _censusCount = all.Count;
        _censusDueMs = now + 15000;

        var rows = new List<(bool Listed, float Dist, string Line)>();
        foreach (Entity e in all)
        {
            string path = Try(() => e.Path, "") ?? "";
            if (path.Length == 0) continue;
            Cat cat = Try(() => Category(e), Cat.None);
            Vector2 g = Try(() => e.GridPosNum, Vector2.Zero);
            float dist = (g - p).Length();
            string line = dist.ToString("0").PadLeft(5) + " | " + Try(() => e.Type.ToString(), "?").PadRight(16) + " | " + cat.ToString().PadRight(10) +
                          " | " + path + " | name=" + (Try(() => e.RenderName, "") ?? "") + " | targetable=" + Try(() => e.IsTargetable, false);
            rows.Add((cat != Cat.None, dist, line));
        }
        var sb = new StringBuilder();
        sb.AppendLine("# " + Try(() => _gc.Area.CurrentArea.DisplayName, "?") + " (" + AreaKey() + "), " + rows.Count + " objects, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("# Not listed by the scanner:");
        foreach (var r in rows.Where(r => !r.Listed).OrderBy(r => r.Dist)) sb.AppendLine(r.Line);
        sb.AppendLine("# Listed by the scanner:");
        foreach (var r in rows.Where(r => r.Listed).OrderBy(r => r.Dist)) sb.AppendLine(r.Line);
        try
        {
            Directory.CreateDirectory(PluginLog.Folder);
            File.WriteAllText(Path.Combine(PluginLog.Folder, "area-census.txt"), sb.ToString());
            PluginLog.Write("Area census written: " + rows.Count + " objects, " + rows.Count(r => !r.Listed) + " not in the scanner");
        }
        catch (Exception ex) { PluginLog.Write("Area census not written: " + ex.Message); }
    }
}
