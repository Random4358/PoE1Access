using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ExileCore.PoEMemory;
using ExileCore.Shared.Enums;

namespace PoE1Access;

// The control under the controller, as the game itself keeps it (rebuilt 17 Dec 2026 on Poe2Access's
// design, which reads every menu this way and so keeps working across patches).
//
// The game's interface manager holds a pointer to the control the controller is on. Measured live
// on 17 Dec 2026 (shift 8 game version): the in-game state's +0x918 points to that manager, whose
// +0x6A8 followed the game menu's buttons, the world map's waypoints and quests, and passive tree
// nodes one by one. (The in-game state's own +0x810 follows whole panes and lists; the Trade Market
// reads that one, GamepadFocusOffset in Trade.cs.)
//
// It is read alongside the focus flags the mod has always read (PollFocus): whichever sees a move
// first says it, and the other stays quiet for the same control or one inside or around it. So a
// screen the flags miss is still read, and a screen the pointer misses (the options) as before.
//
// After a game patch the two numbers may move. The mod notices: directions pressed in windows
// while the slot never follows. It then watches every slot of the in-game state and of the
// objects it points to that hold controls, and takes the one that changes, to a shown control,
// within a moment of three presses in a row. What it finds is kept per game version in
// app\layout-memory.txt, so it is found once.
public partial class PoE1AccessCore
{
    private int _cursorHolder = 0x918, _cursorSlot = 0x6A8;   // in-game state -> manager -> control
    private long _cursorLast, _nextCursorPollMs, _cursorSaidMs;
    private long _cursorSaidAddr;
    private bool _cursorLayoutLoaded;
    private string _gameBuild = "";

    // Checking that the slot follows the controller, and finding it again when it does not.
    private int _navPresses, _navFollowed;
    private long _lastNavPressMs = -100000;
    private bool _navStickOut;
    private Dictionary<(long Holder, int Off), long> _searchLast;
    private Dictionary<(long Holder, int Off), int> _searchMoves;
    private List<(long Addr, int HolderOff)> _searchHolders;
    private long _cursorFollowedMs;

    private void PollCursor(long now, bool uiBusy)
    {
        if (now < _nextCursorPollMs) return;
        _nextCursorPollMs = now + 100;
        if (!_cursorLayoutLoaded) { _cursorLayoutLoaded = true; Try(() => { LoadCursorLayout(); return true; }, false); }
        long ist = Try(() => GameController.IngameState.Address, 0L);
        if (ist == 0) return;

        bool window = _escWasOpen || (_openPanels != null && _openPanels.Count > 0) || _marketIn;
        bool pressed = NavPressed();
        if (pressed && window) _lastNavPressMs = now;
        // The check counts presses in the game menu only: the slot was measured to follow there, while
        // some screens (the options) move without it.
        if (pressed && _escWasOpen) _navPresses++;

        long manager = Try(() => Mem.Read<long>(ist + _cursorHolder), 0L);
        long c = manager > 0x10000 ? Try(() => Mem.Read<long>(manager + _cursorSlot), 0L) : 0;
        if (c != _cursorLast && c != 0 && _escWasOpen && now - _lastNavPressMs < 500) { _navFollowed++; _cursorFollowedMs = now; }

        // Directions pressed in windows, the slot never following: look for where it went.
        if (_navPresses >= 8 && _navFollowed == 0 && _escWasOpen) SearchCursor(now, ist, pressed);
        if (_navFollowed > 0 && _searchHolders != null) { _searchHolders = null; _searchLast = null; _searchMoves = null; }

        if (c == _cursorLast) return;
        _cursorLast = c;
        if (!window || c < 0x10000 || c > 0x7FFF_FFFF_FFFF || MenuOpen) return;
        if (_focusState == null || !_focusState.ContainsKey(c)) return;   // only a control shown now
        Element root = UiRoot();
        Element e = root != null ? Try(() => root.GetObject<Element>(c), null) : null;
        if (e == null || e.Address == 0) return;

        // Left to their own readers: the Trade Market, the passive tree, the world map, items.
        if (Try(() => MarketPage(e), null) != null) return;
        string name = UiText.Name(Mem, e);
        if (name == "PassiveSkillNodeControl") return;
        if (_worldPanel != null && Try(() => UiText.Visible(Mem, _worldPanel), false)) return;
        if (Try(() => UiText.TypeOf(Mem, e) == ElementType.InventoryItem, false)) return;

        // Said already by the focus flags, or they will say it (same control, or one in or around it).
        if (c == _lastFocusAddr || (now - _lastFocusEventMs < 300 && Related(c, _lastFocusAddr))) return;
        PluginLog.Write("Cursor: " + c.ToString("X") + " name=" + name);
        _cursorSaidAddr = c;
        _cursorSaidMs = now;
        AnnounceFocus(c, e, "cursor", "Cursor");
    }

    /// <summary>The focus flags found a control: not said again if the game's cursor just said it,
    /// or one in or around it (PollFocus asks before speaking).</summary>
    private bool CursorJustSaid(long addr) =>
        _cursorSaidAddr != 0 && _clock.ElapsedMilliseconds - _cursorSaidMs < 400 && (addr == _cursorSaidAddr || Related(addr, _cursorSaidAddr));

    /// <summary>One control holds the other (up to six levels).</summary>
    private bool Related(long a, long b)
    {
        if (a == 0 || b == 0) return false;
        if (a == b) return true;
        Element root = UiRoot();
        if (root == null) return false;
        bool Holds(long outer, long inner)
        {
            Element cur = Try(() => root.GetObject<Element>(inner), null);
            for (int up = 0; up < 6 && cur != null && cur.Address != 0; up++)
            {
                cur = UiText.ParentOf(Mem, cur);
                if (cur != null && cur.Address == outer) return true;
            }
            return false;
        }
        return Holds(a, b) || Holds(b, a);
    }

    private bool NavPressed()
    {
        if (!Settings.ControllerCommands.Value || _pad == null) return false;
        bool stickOut = Try(() => _pad.LeftStick.Length() > 0.6f, false);
        bool pressed = Try(() => _pad.DPadPressed, 0) != 0 || (stickOut && !_navStickOut);
        _navStickOut = stickOut;
        return pressed;
    }

    // ---- Finding the slot again after a patch ----

    private void SearchCursor(long now, long ist, bool pressed)
    {
        var shown = _focusState;
        if (shown == null) return;
        if (_searchHolders == null)
        {
            // The in-game state, and every object it points to that holds two shown controls or more.
            _searchHolders = new List<(long, int)> { (ist, -1) };
            byte[] b = Try(() => Mem.ReadBytes(ist, 0x1000), null);
            if (b == null) return;
            for (int o = 0; o + 8 <= b.Length; o += 8)
            {
                long p = BitConverter.ToInt64(b, o);
                if (p < 0x10000 || p > 0x7FFF_FFFF_FFFF || _searchHolders.Any(h => h.Addr == p)) continue;
                byte[] pb = Try(() => Mem.ReadBytes(p, 0x1000), null);
                if (pb == null || pb.Length < 0x1000) continue;
                int hits = 0;
                for (int q = 0; q + 8 <= pb.Length && hits < 2; q += 8) if (shown.ContainsKey(BitConverter.ToInt64(pb, q))) hits++;
                if (hits >= 2) _searchHolders.Add((p, o));
            }
            _searchLast = new Dictionary<(long, int), long>();
            _searchMoves = new Dictionary<(long, int), int>();
            PluginLog.Write("Cursor: the slot does not follow the controller; watching " + _searchHolders.Count + " objects for it");
        }
        bool recent = now - _lastNavPressMs < 500;
        foreach (var (addr, holderOff) in _searchHolders)
        {
            byte[] b = Try(() => Mem.ReadBytes(addr, 0x1000), null);
            if (b == null) continue;
            for (int o = 0; o + 8 <= b.Length; o += 8)
            {
                long v = BitConverter.ToInt64(b, o);
                var key = (addr, o);
                if (_searchLast.TryGetValue(key, out long was) && was != v && recent && shown.ContainsKey(v))
                {
                    int n = _searchMoves[key] = _searchMoves.GetValueOrDefault(key) + 1;
                    if (n >= 3 && holderOff >= 0)
                    {
                        _cursorHolder = holderOff;
                        _cursorSlot = o;
                        PluginLog.Write("Cursor: found again at in-game state +0x" + holderOff.ToString("X") + " -> +0x" + o.ToString("X"));
                        SaveCursorLayout();
                        _navPresses = 0; _navFollowed = 1;
                        _searchHolders = null;
                        return;
                    }
                }
                _searchLast[key] = v;
            }
        }
    }

    // ---- Kept per game version ----

    private static string LayoutFile => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "layout-memory.txt"));

    private string GameBuild()
    {
        if (_gameBuild.Length > 0) return _gameBuild;
        try
        {
            int pid = GameController.Memory.Process.Id;
            string exe = GameClient.ImagePath(pid);
            if (exe != null && File.Exists(exe)) _gameBuild = new FileInfo(exe).Length + ":" + File.GetLastWriteTimeUtc(exe).Ticks;
        }
        catch { }
        return _gameBuild;
    }

    private void LoadCursorLayout()
    {
        string build = GameBuild();
        if (build.Length == 0 || !File.Exists(LayoutFile)) return;
        foreach (string line in File.ReadAllLines(LayoutFile))
        {
            var f = line.Split('\t');
            if (f.Length < 4 || f[0] != build || f[1] != "cursor") continue;
            if (int.TryParse(f[2], System.Globalization.NumberStyles.HexNumber, null, out int h) &&
                int.TryParse(f[3], System.Globalization.NumberStyles.HexNumber, null, out int s))
            {
                _cursorHolder = h; _cursorSlot = s;
                PluginLog.Write("Cursor: layout kept for this game version, +0x" + h.ToString("X") + " -> +0x" + s.ToString("X"));
            }
        }
    }

    private void SaveCursorLayout()
    {
        string build = GameBuild();
        if (build.Length == 0) return;
        try
        {
            var lines = File.Exists(LayoutFile) ? File.ReadAllLines(LayoutFile).Where(l => !l.StartsWith(build + "\tcursor\t")).ToList() : new List<string>();
            lines.Add(build + "\tcursor\t" + _cursorHolder.ToString("X") + "\t" + _cursorSlot.ToString("X"));
            File.WriteAllLines(LayoutFile, lines);
        }
        catch (Exception ex) { PluginLog.Write("Cursor layout not kept: " + ex.Message); }
    }
}
