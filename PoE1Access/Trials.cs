using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore;
using ExileCore.PoEMemory;
using ExileCore.PoEMemory.FilesInMemory;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Interfaces;
using static PoE1Access.Loc;

namespace PoE1Access;

// The Trials of Ascendancy: which area holds one and which you have done. From the game's own
// table of them (18: six for the Labyrinth, three for the Cruel one, three for the Merciless one,
// six in maps) and your quest flags, checked 29 Dec 2026: the Lower Prison's flag was set once its
// plaque had been used. (The player's TrialStates are read from the wrong place: all not done.)
//
// Asked for 29 Dec 2026: to hear on arriving that an area has a trial, without a website; and the
// plaque's window, which shows six symbols and not a word, opened unsaid and held the player still.
internal static class Trials
{
    internal sealed record Trial(string AreaId, string Area, int Act, string Flag, bool? Done);

    /// <summary>All trials in the game's order; empty while its files are not read yet.</summary>
    public static List<Trial> All(FilesContainer files, ServerData server)
    {
        var result = new List<Trial>();
        try
        {
            Dictionary<string, bool> flags = null;
            try { flags = server?.QuestFlags?.GroupBy(f => f.Key.ToString()).ToDictionary(g => g.Key, g => g.First().Value); } catch { }
            if (flags != null && !flags.Values.Any(v => v)) flags = null;      // not read: no word of done or not
            foreach (LabyrinthTrial t in files.LabyrinthTrials.EntriesList)
            {
                WorldArea area = t?.Area;
                string id = area?.Id ?? "", flag = (t?.CompletionFlag?.ToString() ?? "").Split('/')[0];
                if (id.Length == 0) continue;
                result.Add(new Trial(id, area.Name ?? "", area.Act, flag, flags != null && flags.TryGetValue(flag, out bool done) ? done : null));
            }
        }
        catch { }
        return result;
    }

    /// <summary>The trial of an area, by its id; null for none. ("..._sawblades_#" stands for several.)</summary>
    public static Trial Of(List<Trial> all, string areaId) => string.IsNullOrEmpty(areaId) ? null
        : all.FirstOrDefault(t => t.AreaId == areaId || t.AreaId.EndsWith("#") && areaId.StartsWith(t.AreaId.TrimEnd('#'), StringComparison.Ordinal));

    /// <summary>Those asked for by the same Labyrinth: "NormalLabyrinthCompleted...", "Cruel...".</summary>
    public static List<Trial> SameLabyrinth(List<Trial> all, Trial one)
    {
        int cut = one.Flag.IndexOf("Labyrinth", StringComparison.Ordinal);
        return cut < 0 ? new List<Trial> { one } : all.Where(t => t.Flag.StartsWith(one.Flag.Substring(0, cut + 9), StringComparison.Ordinal)).ToList();
    }

    /// <summary>"It has a Trial of Ascendancy, not done yet".</summary>
    public static string Line(Trial t) => t.Done switch
    {
        true => T("It has a Trial of Ascendancy, done", "Tiene una Prueba de Ascendencia, hecha"),
        false => T("It has a Trial of Ascendancy, not done yet", "Tiene una Prueba de Ascendencia, sin hacer"),
        _ => T("It has a Trial of Ascendancy", "Tiene una Prueba de Ascendencia"),
    };

    /// <summary>What the plaque's symbols show: "1 of 6 trials done: The Lower Prison, act 1. Still to do: ...".</summary>
    public static string Plaque(List<Trial> all, string areaId)
    {
        Trial here = Of(all, areaId);
        if (here == null || here.Done == null) return "";
        var set = SameLabyrinth(all, here);
        string Names(bool done) => string.Join(". ", set.Where(t => t.Done == done).Select(t => t.Act is >= 1 and <= 10 ? T($"{t.Area}, act {t.Act}", $"{t.Area}, acto {t.Act}") : t.Area));
        int count = set.Count(t => t.Done == true);
        string text = T($"{count} of {set.Count} trials done", $"{count} de {set.Count} pruebas hechas");
        if (count > 0) text += ": " + Names(true);
        if (count < set.Count) text += ". " + T($"Still to do: {Names(false)}", $"Por hacer: {Names(false)}");
        return text;
    }

    /// <summary>The title of a window that lies among the parts of the play screen (the trial's
    /// plaque, the Labyrinth's map and its entrance), or "". Such a window has its own close button
    /// and, two steps down, a title beside a picture; the screen's other parts have not.</summary>
    public static string HudWindowTitle(IMemory mem, Element e)
    {
        try
        {
            string title = "";
            bool closes = false;
            foreach (Element k in e.Children.Take(12))
            {
                if (k == null || k.Address == 0) continue;
                closes |= UiText.Read(mem, k, 0x2D0 + UiText.Shift).StartsWith("Audio/", StringComparison.Ordinal);
                if (title.Length == 0 && k.ChildCount == 2) title = (UiText.Text(mem, k.Children[1]) ?? "").Trim();
            }
            return closes && !title.Contains("<<") ? title : "";       // "<<xbox_button_a>> Send" is the chat, always there
        }
        catch { return ""; }
    }

    /// <summary>The plaque's window: at least six symbols of one size, without children or text.</summary>
    public static bool IsPlaque(Element e)
    {
        try { return e.Children.Where(k => k != null && k.Address != 0 && k.ChildCount == 0 && k.Width > 40 && Math.Abs(k.Width - k.Height) < 1).GroupBy(k => (int)k.Width).Any(g => g.Count() == 6); }
        catch { return false; }
    }
}

internal sealed partial class Navigator
{
    /// <summary>The trial of the area you are in, or null.</summary>
    private Trials.Trial TrialOfArea() => Try(() => Trials.Of(Trials.All(_gc.Files, _gc.IngameState.ServerData), _gc.IngameState.Data.CurrentArea?.Id), null);
}

public partial class PoE1AccessCore
{
    private string PlaqueText() => Try(() => Trials.Plaque(Trials.All(GameController.Files, GameController.IngameState.ServerData), GameController.IngameState.Data.CurrentArea?.Id), "") ?? "";

    /// <summary>For a place on the world map: its trial, where the map shows a symbol. By its name
    /// and the act shown, since names come twice ("The Lower Prison" in acts 1 and 6).</summary>
    private string TrialOnMap(string place, IEnumerable<string> actText)
    {
        var named = Try(() => Trials.All(GameController.Files, GameController.IngameState.ServerData), null)?.Where(t => t.Area.Equals(place, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named == null || named.Count == 0) return "";
        int? act = actText.Select(FirstNumber).FirstOrDefault(n => n != null);
        if (named.Count > 1 && act != null) named = named.Where(t => t.Act == act).ToList();
        return named.Count == 1 ? Trials.Line(named[0]) : "";
    }
}
