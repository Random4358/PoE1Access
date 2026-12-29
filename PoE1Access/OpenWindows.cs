using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;
using ExileCore.PoEMemory.Elements.InventoryElements;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;

namespace PoE1Access;

// The windows open now, with their texts and the items shown in them, found by walking the
// interface itself. ExileApi's named windows (SellWindow, StashElement, CraftBench, MapDeviceWindow,
// the market's) are addresses for another version of the game: checked 29 Dec 2026, they lead to
// memory that is no window at all, so what relied on them either never spoke (a vendor's offer, the
// stash tab's currency) or thought a closed window open (the market search, in town).
//
// With a controller every window lies in one container of the interface: the one whose first parts
// are named "nav_bar..." (root/1/12 on that day). It is hidden while no window is open, so
// looking costs nothing in play.
public partial class PoE1AccessCore
{
    private sealed class OpenWindow
    {
        public Element E;
        public string Path, FullPath;   // in the container; from the interface's root
        public bool Hud;                // among the parts of the play screen (Trials.cs)
        public List<string> Texts = new List<string>();
        public List<Entity> Items = new List<Entity>();
        public List<WindowLine> Lines = new List<WindowLine>();   // the texts, with where each is
    }

    private readonly record struct WindowLine(string Text, string Name, string Path, Element E, bool Prompt);   // Prompt: names a controller button

    private string _windowBoxPath = "root";
    private long _hudLayer;
    private readonly HashSet<long> _layersHidden = new HashSet<long>();

    /// <summary>The windows outside the container: layers of the interface that were hidden and show
    /// now (the Sanctum's map, workers, "Reward Received", "Set Item Price").</summary>
    private List<OpenWindow> OpenLayers()
    {
        var found = new List<OpenWindow>();
        var mem = Mem;
        Element box = WindowBox();
        Element holder = box == null ? null : UiText.ParentOf(mem, box);
        if (holder == null || holder.Address == 0) return found;
        foreach (var (e, i) in Numbered(holder))
        {
            if (e.Address == box.Address) continue;
            if (!UiText.VisibleLocal(mem, e)) { _layersHidden.Add(e.Address); continue; }
            if (IsHudLayer(e))
            {
                foreach (var (k, n) in Numbered(e))
                {
                    if (!UiText.VisibleLocal(mem, k)) { _layersHidden.Add(k.Address); continue; }
                    if (!_layersHidden.Contains(k.Address) || Trials.HudWindowTitle(mem, k).Length == 0) continue;
                    var h = ReadWindow(k, i + "/" + n, PathAbove(_windowBoxPath) + "/" + i + "/" + n);
                    h.Hud = true;
                    found.Add(h);
                }
                continue;
            }
            if (!_layersHidden.Contains(e.Address) || UiText.Name(mem, e) == "death_screen") continue;
            var w = ReadWindow(e, i.ToString(), PathAbove(_windowBoxPath) + "/" + i);
            // A dialog's message is said with its button (PollFocus).
            if (w.Lines.Count > 0 && !w.Lines.Any(l => l.Name == "message_label")) found.Add(w);
        }
        return found;

        // The layer of the life orb and the skill bar comes back as a window closes: the chat and
        // the quest list on it were read out as a new window. Of it only the true windows count.
        bool IsHudLayer(Element e)
        {
            if (e.Address == _hudLayer) return true;
            if (!Numbered(e).Any(k => UiText.Name(mem, k.E) is "skills_bar" or "life_orb")) return false;
            _hudLayer = e.Address;
            return true;
        }
        string PathAbove(string p) => p.LastIndexOf('/') is int cut && cut > 0 ? p.Substring(0, cut) : p;
    }

    private long _openWindowsMs = -1000, _windowBoxAddr, _windowBoxTriedMs = -10000;
    private List<OpenWindow> _openWindowsList = new List<OpenWindow>();

    /// <summary>The windows on the screen, read at most three times a second.</summary>
    private List<OpenWindow> OpenWindows()
    {
        long now = _clock.ElapsedMilliseconds;
        if (now - _openWindowsMs < 300) return _openWindowsList;
        _openWindowsMs = now;
        _openWindowsList = Try(FindOpenWindows, null) ?? new List<OpenWindow>();
        return _openWindowsList;
    }

    private OpenWindow WindowSaying(Func<string, bool> text) => OpenWindows().FirstOrDefault(w => w.Texts.Any(text));

    private List<OpenWindow> FindOpenWindows()
    {
        var found = new List<OpenWindow>();
        var mem = Mem;
        Element box = WindowBox();
        if (box == null || !UiText.VisibleLocal(mem, box)) return found;
        // The windows: the box's shown children, and those of its unnamed holders.
        foreach (var (holder, at) in Numbered(box))
        {
            if (!UiText.VisibleLocal(mem, holder) || UiText.Name(mem, holder).StartsWith("nav_bar", StringComparison.Ordinal)) continue;
            var parts = Numbered(holder).Where(k => UiText.VisibleLocal(mem, k.E)).ToList();
            bool holds = parts.Count > 0 && Try(() => holder.ChildCount, 0L) > 20;   // the holder of 67 windows
            if (holds) foreach (var (e, i) in parts) found.Add(ReadWindow(e, at + "/" + i, _windowBoxPath + "/" + at + "/" + i));
            else found.Add(ReadWindow(holder, at.ToString(), _windowBoxPath + "/" + at));
        }
        return found;
    }

    private static IEnumerable<(Element E, int At)> Numbered(Element e)
    {
        var kids = Try<IList<Element>>(() => e.Children, null);
        if (kids == null || kids.Count > 500) yield break;
        for (int i = 0; i < kids.Count; i++)
            if (kids[i] != null && kids[i].Address != 0) yield return (kids[i], i);
    }

    private OpenWindow ReadWindow(Element window, string path, string fullPath)
    {
        var mem = Mem;
        var w = new OpenWindow { E = window, Path = path, FullPath = fullPath };
        var stack = new Stack<(Element E, int D, string P)>();
        stack.Push((window, 0, ""));
        int seen = 0;
        while (stack.Count > 0 && seen++ < 3000)
        {
            var (e, d, p) = stack.Pop();
            if (d > 0 && !UiText.VisibleLocal(mem, e)) continue;
            if (Try(() => UiText.TypeOf(mem, e) == ElementType.InventoryItem, false))
            {
                Entity item = Try(() => e.AsObject<NormalInventoryItem>()?.Item, null);
                if (item != null && item.Address != 0 && !w.Items.Any(i => i.Address == item.Address)) w.Items.Add(item);
                continue;
            }
            string raw = UiText.Text(mem, e);
            string t = CleanText(raw);
            if (t.Length > 0 && w.Texts.Count < 400) { w.Texts.Add(t); w.Lines.Add(new WindowLine(t, UiText.Name(mem, e), p, e, raw.Contains("<<xbox_", StringComparison.OrdinalIgnoreCase) || raw.Contains("<<ps_", StringComparison.OrdinalIgnoreCase))); }
            if (d >= 16) continue;
            foreach (var (k, n) in Numbered(e).Reverse()) stack.Push((k, d + 1, p + "/" + n));
        }
        return w;
    }

    // The container: the layer under the interface root holding a part named "nav_bar".
    private Element WindowBox()
    {
        long now = _clock.ElapsedMilliseconds;
        var mem = Mem;
        if (_windowBoxAddr != 0)
        {
            Element kept = Try(() => Game?.GetObject<Element>(_windowBoxAddr) ?? RemoteMemoryObject.GetObjectStatic<Element>(_windowBoxAddr), null);
            if (kept != null && HoldsNavBar(kept)) return kept;
            _windowBoxAddr = 0;
        }
        if (now - _windowBoxTriedMs < 2000) return null;
        _windowBoxTriedMs = now;
        Element root = UiRoot();
        if (root == null || root.Address == 0) return null;
        foreach (var (layer, a) in Numbered(root))
            foreach (var (e, b) in Numbered(layer))
                if (HoldsNavBar(e))
                {
                    _windowBoxAddr = e.Address;
                    _windowBoxPath = "root/" + a + "/" + b;
                    PluginLog.Write("Windows are held at root/" + a + "/" + b);
                    return e;
                }
        return null;

        bool HoldsNavBar(Element e) => Numbered(e).Take(6).Any(k => UiText.Name(mem, k.E) == "nav_bar");
    }
}
