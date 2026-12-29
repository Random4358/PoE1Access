using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ExileCore.PoEMemory;
using static PoE1Access.Loc;

namespace PoE1Access;

// The game's button legend: the row of controller prompts it shows for the current screen
// ("Navigate Skills", "Select Skill", "Back", "Use Skill" in skill binding mode). Each entry is a
// button picture and a label. The pictures are boxes cut from one sheet of controller icons
// (Gamepad/XboxOne/1.dds|left,top,right,bottom), matched to buttons by the game's own
// picture names (see GlyphSheets). A box the game's list lacks is read by its label only.
//
// Also skill binding mode (R3 in play, as the game does it on controller): its start and end
// are said, and the details box of the selected skill is read when it changes.
public partial class PoE1AccessCore
{
    // The controller pictures, from the game's own image list (read from its memory on 18 Dec
    // 2026: every picture's name, its sheet and its box, e.g. "XboxOne/1.dds" at c2,39 is
    // "Button4"). The pictures are boxes cut from a sheet per controller family (XboxOne,
    // DualSense, DUALSHOCK4, SteamDeck) and screen size (4K), and the same box is a different
    // button on each: on a PlayStation sheet 123,120 is Share and 184,120 the left shoulder, on
    // the Xbox sheet the left and right bumpers. The names are the game's ("Button4" is A or
    // Cross); GlyphWord says them for the family. This replaced a table of boxes matched by
    // hand, which held every Xbox button right but one (0,0, the flask strip, called View).
    private static readonly Dictionary<string, string> GlyphSheets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["DUALSHOCK4/1.dds"] = "14e,0=Button1 0,39=Button2 61,39=Button3 c2,39=Button4 123,60=DPad 184,60=DPadDown 0,99=DPadLeft 61,99=DPadRight c2,99=DPadUp 123,c0=LeftStick 184,c0=LeftStickButton 0,f9=MenuButton 61,f9=RightStick c2,f9=RightStickButton 123,120=ShareButton 184,120=ShoulderButtonLeft 0,159=ShoulderButtonRight 61,159=TriggerHoverLeft c2,159=TriggerHoverRight 123,180=TriggerLeft 184,180=TriggerRight",
        ["DUALSHOCK4/4K/1.dds"] = "0,4a=Button1 80,4a=Button2 100,4a=Button3 180,4a=Button4 0,c9=DPad 80,c9=DPadDown 100,c9=DPadLeft 180,c9=DPadRight 0,148=DPadUp 80,148=LeftStick 100,148=LeftStickButton 180,148=MenuButton",
        ["DUALSHOCK4/4K/2.dds"] = "0,0=RightStick 80,0=RIghtStickButton 100,0=ShareButton 180,0=ShoulderLeft 0,7f=ShoulderRight 80,7f=TriggerHoverLeft 100,7f=TriggerHoverRight 180,7f=TriggerLeft 0,fe=TriggerRight 80,fe=ViewButton",
        ["DUALSHOCK4/ViewButton.dds"] = "0,0=ViewButton",
        ["DualSense/1.dds"] = "14e,0=Button1 0,39=Button2 61,39=Button3 c2,39=Button4 123,60=DPad 184,60=DPadDown 0,99=DPadLeft 61,99=DPadRight c2,99=DPadUp 123,c0=LeftStick 184,c0=LeftStickButton 0,f9=MenuButton 61,f9=RightStick c2,f9=RightStickButton 123,120=ShareButton 184,120=ShoulderButtonLeft 0,159=ShoulderButtonRight 61,159=TriggerHoverLeft c2,159=TriggerHoverRight 123,180=TriggerLeft 184,180=TriggerRight",
        ["DualSense/4K/1.dds"] = "0,4a=Button1 80,4a=Button2 100,4a=Button3 180,4a=Button4 0,c9=DPad 80,c9=DPadDown 100,c9=DPadLeft 180,c9=DPadRight 0,148=DPadUp 80,148=LeftStick 100,148=LeftStickButton 180,148=MenuButton",
        ["DualSense/4K/2.dds"] = "0,0=RightStick 80,0=RIghtStickButton 100,0=ShareButton 180,0=ShoulderLeft 0,7f=ShoulderRight 80,7f=TriggerHoverLeft 100,7f=TriggerHoverRight 180,7f=TriggerLeft 0,fe=TriggerRight 80,fe=ViewButton",
        ["DualSense/ViewButton.dds"] = "0,0=ViewButton",
        ["SteamDeck/1.dds"] = "14e,0=BackButtonLeft1 0,39=BackButtonLeft2 61,39=BackButtonRight1 c2,39=BackButtonRight2 123,60=Button1 184,60=Button2 0,99=Button3 61,99=Button4 c2,99=DPad 123,c0=DPadDown 184,c0=DPadLeft 0,f9=DPadRight 61,f9=DPadUp c2,f9=LeftStick 123,120=LeftStickButton 184,120=MenuButton 0,159=RightStick 61,159=RightStickButton c2,159=ShoulderButtonLeft 123,180=ShoulderButtonRight 184,180=TrackPad",
        ["SteamDeck/2.dds"] = "0,0=TriggerHoverLeft 61,0=TriggerHoverRight c2,0=TriggerLeft 123,0=TriggerRight 184,0=ViewButton",
        ["SteamDeck/4K/1.dds"] = "0,4a=BackButtonLeft1 80,4a=BackButtonLeft2 100,4a=BackButtonRight1 180,4a=BackButtonRight2 0,c9=Button1 80,c9=Button2 100,c9=Button3 180,c9=Button4 0,148=DPad 80,148=DPadDown 100,148=DPadLeft 180,148=DPadRight",
        ["SteamDeck/4K/2.dds"] = "0,0=DPadUp 80,0=LeftStick 100,0=LeftStickButton 180,0=MenuButton 0,7f=RightStick 80,7f=RIghtStickButton 100,7f=ShoulderLeft 180,7f=ShoulderRight 0,fe=TrackPad 80,fe=TriggerHoverLeft 100,fe=TriggerHoverRight 180,fe=TriggerLeft 0,17d=TriggerRight 80,17d=ViewButton",
        ["XboxOne/1.dds"] = "14e,0=Button1 0,39=Button2 61,39=Button3 c2,39=Button4 123,60=DPad 184,60=DPadDown 0,99=DPadLeft 61,99=DPadRight c2,99=DPadUp 123,c0=LeftStick 184,c0=LeftStickButton 0,f9=MenuButton 61,f9=RightStick c2,f9=RightStickButton 123,120=ShoulderButtonLeft 184,120=ShoulderButtonRight 0,159=TriggerHoverLeft 61,159=TriggerHoverRight c2,159=TriggerLeft 123,180=TriggerRight 184,180=ViewButton",
        ["XboxOne/4K/1.dds"] = "0,4a=Button1 80,4a=Button2 100,4a=Button3 180,4a=Button4 0,c9=DPad 80,c9=DPadDown 100,c9=DPadLeft 180,c9=DPadRight 0,148=DPadUp 80,148=LeftStick 100,148=LeftStickButton 180,148=MenuButton",
        ["XboxOne/4K/2.dds"] = "0,0=RightStick 80,0=RightStickButton 100,0=ShoulderButtonLeft 180,0=ShoulderButtonRight 0,7f=TriggerHoverLeft 80,7f=TriggerHoverRight 100,7f=TriggerLeft 180,7f=TriggerRight 0,fe=ViewButton",
    };

    private static Dictionary<string, string> _glyphs;

    /// <summary>The game's name of the picture "XboxOne/1.dds|c2,39" ("Button4"), or null.</summary>
    private static string GlyphOf(string key)
    {
        if (_glyphs == null)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in GlyphSheets)
                foreach (string pair in kv.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = pair.IndexOf('=');
                    d[kv.Key + "|" + pair.Substring(0, eq)] = pair.Substring(eq + 1);
                }
            _glyphs = d;
        }
        return _glyphs.TryGetValue(key, out string g) ? g : null;
    }

    /// <summary>The spoken button of a picture key ("XboxOne/1.dds|c2,39" -> "A"), or null when
    /// the game's list does not have it.</summary>
    private static string ButtonOf(string key)
    {
        string glyph = GlyphOf(key);
        if (glyph == null) return null;
        string family = key.Split('/')[0];
        return GlyphWord(glyph, family);
    }

    private List<Element> _legends = new List<Element>();
    private readonly HashSet<string> _unnamedPictures = new HashSet<string>();
    private readonly HashSet<string> _legendPicturesLogged = new HashSet<string>();
    private long _legendRoot;
    private long _nextLegendSearchMs, _nextLegendPollMs, _legendFullSearchMs;
    private string _legendSig = "", _actionMenuSig = "", _legendPendingSig = "";
    private long _legendPendingSinceMs;
    private const int LegendSettleMs = 400;
    private List<string> _legendNow = new List<string>();
    private List<string> _bindingPrompts = new List<string>();
    private bool _bindingMode, _legendWasBusy, _bindingHowSaid, _bindingListOpen;
    private string _bindingDetailsPending = "";
    private long _bindingDetailsSinceMs;
    private long _guideCommandMs = -100000, _nextBindSlotPollMs;
    private long _bindingLastSeenMs;
    private string _bindingDetailsSig = "";
    private string _bindingStickDir = "";

    private void PollButtonLegend(long now, bool uiBusy)
    {
        // A slot shows it is selected for only a moment, so slots are checked every tick.
        // In the skill list the slots flicker as you move, so their names are left out there.
        if (_bindingMode)
        {
            var rs = _pad.RightStick;
            string dir = rs.Length() < 0.5f ? "" : Math.Abs(rs.X) > Math.Abs(rs.Y) ? (rs.X > 0 ? "right" : "left") : (rs.Y > 0 ? "up" : "down");
            if (dir != _bindingStickDir)
            {
                _bindingStickDir = dir;
                if (dir.Length > 0) PluginLog.Write("Skill binding: right stick " + dir);
            }
        }
        if (_bindingMode && !_bindingListOpen && now >= _nextBindSlotPollMs)
        {
            _nextBindSlotPollMs = now + 40;
            Try(() => { PollBindingSlots(now); return 0; }, 0);
        }
        if (now < _nextLegendPollMs) return;
        _nextLegendPollMs = now + (_bindingMode ? 40 : 250);   // a slot's mark lasts a third of a second

        var entries = LegendEntries(now);
        _legendNow = entries;

        // An item's action menu (B on an item: unsocket, sell, split): said as it opens and as
        // its actions change.
        // Its entries stay "visible" while it is closed, changing with the selected item, so it
        // is said only right after a face button is pressed.
        if (_sale == null && now - _pad.FacePressedMs < 1500)   // in a sale, what the button did is said (Selling.cs)
        {
            var actions = Try(ActionMenuEntries, new List<string>());
            string asig = _pad.FacePressedMs + "|" + string.Join("|", actions);
            if (asig != _actionMenuSig && actions.Count > 0)
            {
                _actionMenuSig = asig;
                Say(T($"More actions: {string.Join(". ", actions)}", $"Más acciones: {string.Join(". ", actions)}"), true);
            }
        }
        // Skill binding mode is the legend offering to navigate and select skills, in play (the
        // skills panel offers "Select Skill" too, which is not the mode).
        bool panelOpen = WindowOpen;
        bool binding = !panelOpen && entries.Any(e => EndsWithGameWord(e, NavigateSkillsWord) || EndsWithGameWord(e, SelectSkillWord));
        var details = binding ? SkillBindingDetails() : new List<string>();

        // The prompts change for a moment as you move in the mode, so it counts as closed only
        // after a second without them.
        if (binding) _bindingLastSeenMs = now;
        if (binding && !_bindingMode)
        {
            _bindingMode = true;
            _slotSaid = "";
            _slotJustOpened = true;
            _bindingDetailsSig = "";
            string why = "";
            string how = _bindingHowSaid ? "" : ". " + T("Push the stick toward a button's slot and its skill is said; A opens the skills you can put there, and the one you move to is read; B goes back", "Empuja el stick hacia la ranura de un botón y se dice su habilidad; A abre las habilidades que puedes poner ahí, y se lee la que seleccionas; B vuelve atrás") + ". " + T("Hold the left or right trigger for each button's other skills", "Mantén el gatillo izquierdo o derecho para las otras habilidades de cada botón");
            _bindingHowSaid = true;
            Say(T("Skill binding", "Asignación de habilidades") + why + (entries.Count > 0 ? ". " + string.Join(". ", entries) : "") + how, true);
            _bindingPrompts = entries;
            _legendSig = string.Join("|", entries.OrderBy(x => x, StringComparer.Ordinal));
            return;
        }
        if (!binding && _bindingMode && now - _bindingLastSeenMs > 1200)
        {
            _bindingMode = false;
            _bindingListOpen = false;
            Say(T("Skill binding closed", "Asignación de habilidades cerrada"), true);
            _legendSig = string.Join("|", entries.OrderBy(x => x, StringComparer.Ordinal));
            return;
        }
        binding = _bindingMode;
        if (binding)
        {
            if (_skillsBar == null) SkillBindingDetails();   // finds the skill bar
            // The skill list is open while its details box shows. Its skill is said once the box
            // has settled (it fills in over a moment), and cuts off whatever was being said.
            bool listWas = _bindingListOpen;
            _bindingListOpen = details.Count > 0;
            if (listWas && !_bindingListOpen) _slotSaid = "";   // back at the slot: said again, with the skill you put there
            if (!_bindingListOpen) _bindingDetailsSig = "";   // opening the list again says its skill again
            string dsig = string.Join("|", details);
            if (dsig != _bindingDetailsPending) { _bindingDetailsPending = dsig; _bindingDetailsSinceMs = now; }
            else if (dsig != _bindingDetailsSig && details.Count > 0 && now - _bindingDetailsSinceMs >= 60)
            {
                _bindingDetailsSig = dsig;
                var say = new List<string>(details);
                string place = BindingListPlace(details[0]);
                if (place.Length > 0) say.Insert(1, place);
                Say(JoinSpeech(say), true);
            }
        }

        // The legend is said as it changes in windows and menus (in play it changes with
        // whatever you stand by, which would be chatter; hold L3 hears it there).
        string sig = string.Join("|", entries.OrderBy(x => x, StringComparer.Ordinal));
        // A window or menu becoming active says its controls even when they were already on
        // screen (the mod started with the window open, or noticed it late).
        if (uiBusy && !_legendWasBusy) _legendSig = "";
        _legendWasBusy = uiBusy;
        // The game builds a window's legend over a moment, adding and dropping entries as it
        // opens (the logs held a third of the legends said twice within a second: "A: Select. B:
        // Back", then half a second later the same with "L3: Edit Search" added). A legend is
        // said once it has stayed the same for LegendSettleMs, so only the finished one is heard.
        if (sig != _legendPendingSig) { _legendPendingSig = sig; _legendPendingSinceMs = now; }
        if (sig == _legendSig) return;
        if (now - _legendPendingSinceMs < LegendSettleMs) return;
        _legendSig = sig;
        // Said when they appear (a window opening, an item selected) and when they change.
        if (binding && !uiBusy)
        {
            // Moving between slots adds and drops prompts ("X: Cycle Behaviour"): only the new ones.
            var fresh = entries.Where(e => !_bindingPrompts.Contains(e)).ToList();
            _bindingPrompts = entries;
            if (fresh.Count > 0) Say(string.Join(". ", fresh), false);
        }
        else if (uiBusy && entries.Count > 0)
            Say(T($"Controls: {string.Join(". ", entries)}", $"Controles: {string.Join(". ", entries)}"), false);
    }

    /// <summary>The legend as "X: Select Skill", one entry each, in screen order. There are
    /// several legends (play, the inventory's, ...); every shown entry of each counts.</summary>
    private List<string> LegendEntries(long now)
    {
        var mem = Mem;
        var result = new List<string>();
        Element root = UiRoot();
        // Before the game the legend is not below the screen's own root but beside it, under the
        // root above (found 20 Nov 2026: root > [8] > [1], 61 entries, on the class screen).
        if (_preGameState.Length > 0 && root != null && UiText.Name(mem, root) != "root")
        {
            Element above = UiText.ParentOf(mem, root);
            if (above != null && above.Address != 0) root = above;
        }
        long rootAddr = root?.Address ?? 0;
        if (rootAddr != _legendRoot) { _legends.Clear(); _legendRoot = rootAddr; _nextLegendSearchMs = 0; }
        if (_legends.Count == 0 || now >= _nextLegendSearchMs)
        {
            if (now >= _nextLegendSearchMs)
            {
                // The search walks much of the interface (120 to 280 ms in play, seen 28 Nov
                // 2026) and the mod's sounds wait for it, so while the legends found still look
                // like legends it is done only once a minute (every 5 s while none is found).
                bool stillThere = _legends.Count > 0 && now - _legendFullSearchMs < 60000 &&
                                  _legends.All(l => Try(() => l.ChildCount, 0L) >= 20);
                if (!stillThere) { _legends = FindLegends(root); _legendFullSearchMs = now; }
                _nextLegendSearchMs = now + 5000;
            }
            if (_legends.Count == 0) return result;
        }
        foreach (Element legend in _legends)
        {
            if (!Try(() => UiText.Visible(mem, legend), false)) continue;
            var kids = Try<IList<Element>>(() => legend.Children, null);
            if (kids == null) continue;
            foreach (Element entry in kids)
            {
                if (!Try(() => UiText.VisibleLocal(mem, entry), false)) continue;
                string line = LegendLine(entry);
                if (line.Length > 0 && !result.Contains(line)) result.Add(line);
            }
        }
        return result;
    }

    /// <summary>One legend entry as "X: Select Skill", or "" when it is not one.</summary>
    private string LegendLine(Element entry)
    {
        var mem = Mem;
        {
            {
                var parts = Try<IList<Element>>(() => entry.Children, null);
                if (parts == null || parts.Count < 2) return "";
                var labels = new List<string>();
                CollectText(entry, 3, labels);
                string label = string.Join(" ", labels.Where(l => l != "+"));
                if (label.Length == 0) return "";
                // The button picture. An entry is a picture part and a label part, both reused
                // from a pool: the picture part's main picture (+0x510) is the button, and the
                // label part keeps the same one second (+0x230) while its main picture is left
                // over from an earlier use (found 20 Nov 2026: "Back" showed B on the picture part
                // and +0x230, X as the label part's leftover).
                var buttons = new List<string>();
                var shown = parts.Where(pt => Try(() => UiText.VisibleLocal(mem, pt), false)).ToList();
                Element labelPart = shown.FirstOrDefault(pt => { var t = new List<string>(); CollectTextAll(pt, 3, t); return t.Count > 0; });
                // The label part's copy (+0x230) names the button; the picture parts' own picture
                // is used only when it names none, since after leaving the game it keeps the
                // picture of an earlier use (found 20 Nov 2026: R3 for the login screen's "L1
                // Current League Info", while the label part still had L1).
                foreach (Element part in new[] { labelPart }.Concat(shown.Where(pt => pt != labelPart)))
                {
                    if (part == null || (part != labelPart && buttons.Count > 0)) continue;
                    string box = part == labelPart ? IconBox(part, 0x230, 0x280) : IconBox(part, 0x510, 0x560);
                    if (box.Length > 0 && ButtonOf(box) is string b) buttons.Add(b);
                    else if (box.Length > 0 && _unnamedPictures.Add(box)) PluginLog.Write("Legend picture not named: " + box + " (" + label + ")");
                }
                // Research (17 Dec 2026): every picture copy of each entry, once per label, to find
                // a button the label part's leftover copy names wrongly (the league screen's
                // "R3: Toggle Ruthless", which R3 does not do).
                if (_legendPicturesLogged.Add(label))
                    PluginLog.Write("Legend pictures: " + label + " -> " + string.Join(", ", shown.Select((pt, i) =>
                        (pt == labelPart ? "label" : "part" + i) + " 230=" + IconBox(pt, 0x230, 0x280) + " 510=" + IconBox(pt, 0x510, 0x560))));
                // A combination: "[A] + [Y] Delete Character" (found 27 Nov 2026 on the delete
                // confirmation: the label part names A, then a "+" part, then a picture part with
                // Y in its second picture, +0x230). Every button after the "+" is added, and the
                // line says they go together ("A and Y together: Delete Character").
                // The "+" may sit in a child of its part (found 17 Dec 2026 on the league screen's
                // "Toggle Ruthless": left bumper + R3, read as R3 alone).
                bool PlusIn(Element pt) => UiText.IsPlus(mem, pt) ||
                    (Try<IList<Element>>(() => pt.Children, null) ?? new List<Element>()).Take(6).Any(k => UiText.IsPlus(mem, k) ||
                        (Try<IList<Element>>(() => k.Children, null) ?? new List<Element>()).Take(6).Any(g => UiText.IsPlus(mem, g)));
                int plus = shown.FindIndex(PlusIn);
                // Else a part with no button picture between pictured parts is the "+" (the same entry).
                if (plus < 0)
                {
                    int li = shown.IndexOf(labelPart);
                    for (int i = Math.Max(1, li + 1); i < shown.Count - 1 && plus < 0; i++)
                        if (IconBox(shown[i], 0x230, 0x280, 0x510, 0x560).Length == 0 &&
                            shown.Skip(i + 1).Any(pt => IconBox(pt, 0x230, 0x280, 0x510, 0x560).Length > 0))
                            plus = i;
                }
                bool combo = plus >= 0;
                if (combo)
                    foreach (Element part in shown.Skip(plus + 1))
                    {
                        string box = IconBox(part, 0x230, 0x280, 0x510, 0x560);
                        if (box.Length > 0 && ButtonOf(box) is string b) buttons.Add(b);
                        else if (box.Length > 0 && _unnamedPictures.Add(box)) PluginLog.Write("Legend picture not named: " + box + " (" + label + ", after +)");
                    }
                buttons = buttons.Where(x => x.Length > 0).Distinct().ToList();
                if (combo && buttons.Count > 1) return string.Join(T(" and ", " y "), buttons) + T(" together", " a la vez") + ": " + label;
                return buttons.Count > 0 ? string.Join(T(" and ", " y "), buttons) + ": " + label : label;
            }
        }
    }

    /// <summary>An item's action menu ("Compare / More Actions": "Unsocket", "Pick Up Gem",
    /// "Sell Item"), beside the legend under the same parent: each action an entry wrapped in a
    /// box, as "X: Unsocket" (found 21 Nov 2026 at root/1/67/2/n/0, the legend at root/1/67/1).</summary>
    private List<string> ActionMenuEntries()
    {
        var mem = Mem;
        var result = new List<string>();
        foreach (Element legend in _legends)
        {
            Element parent = UiText.ParentOf(mem, legend);
            var groups = parent != null && parent.Address != 0 ? Try<IList<Element>>(() => parent.Children, null) : null;
            if (groups == null || groups.Count > 12) continue;
            // The menu comes after the legend; before it is the selected item's name.
            bool pastLegend = false;
            foreach (Element group in groups)
            {
                if (group != null && group.Address == legend.Address) { pastLegend = true; continue; }
                if (group == null || !pastLegend || _legends.Any(l => l.Address == group.Address)) continue;
                if (!Try(() => UiText.Visible(mem, group), false)) continue;
                var boxes = Try<IList<Element>>(() => group.Children, null);
                if (boxes == null || boxes.Count > 12) continue;
                foreach (Element box in boxes)
                {
                    if (!Try(() => UiText.VisibleLocal(mem, box), false)) continue;
                    Element entry = Try<Element>(() => box.GetChildAtIndex(0), null);
                    if (entry == null || entry.Address == 0 || !Try(() => UiText.VisibleLocal(mem, entry), false)) continue;
                    string line = LegendLine(entry);
                    if (line.Length > 0 && !result.Contains(line)) result.Add(line);
                }
            }
        }
        return result;
    }

    // The legends: elements holding prompt entries (dozens of them, mostly hidden, with labels
    // such as "Pick Up", "Move", "Close", "Navigate", in the client's language: LegendWords).
    private int _preGameLegendCount = -1;

    private List<Element> FindLegends(Element root)
    {
        var found = new List<Element>();
        if (root == null) return found;
        var queue = new Queue<(Element E, int D)>();
        queue.Enqueue((root, 0));
        int visited = 0;
        bool preGame = _preGameState.Length > 0;
        var known = new HashSet<string>((preGame ? PreGameLegendWords : LegendWords).SelectMany(WordsFor), StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0 && visited < 8000)
        {
            var (e, d) = queue.Dequeue();
            visited++;
            var kids = Try<IList<Element>>(() => e.Children, null);
            if (kids == null || kids.Count > 500) continue;
            if (kids.Count >= 20)
            {
                int hits = 0;
                foreach (Element k in kids.Skip(Math.Max(0, kids.Count - 16)))
                {
                    var t = new List<string>();
                    CollectTextAll(k, 3, t);
                    if (t.Any(x => known.Contains(x))) hits++;
                }
                if (hits >= 2) { found.Add(e); continue; }
            }
            if (d >= 5) continue;
            foreach (Element k in kids) queue.Enqueue((k, d + 1));
        }
        if (preGame && found.Count != _preGameLegendCount) PluginLog.Write("Legends before the game: " + found.Count);
        _preGameLegendCount = preGame ? found.Count : -1;
        return found;
    }

    // Text in an element and its children, shown or not (the legend keeps hidden entries).
    private void CollectTextAll(Element e, int depth, List<string> into)
    {
        if (e == null || depth < 0) return;
        string t = CleanText(UiText.Text(Mem, e));
        if (t.Length > 0) into.Add(t);
        var kids = Try<IList<Element>>(() => e.Children, null);
        if (kids == null || kids.Count > 30) return;
        foreach (Element k in kids) CollectTextAll(k, depth - 1, into);
    }

    // "XboxOne/1.dds|0,39" for a picture cut from that controller sheet at 0,39 (its top-left corner).
    private string IconBox(Element e) => IconBox(e, 0x510, 0x560, 0x230, 0x280);

    private string IconBox(Element e, params int[] offsets)
    {
        var mem = Mem;
        foreach (int off in offsets)
        {
            try
            {
                long p = mem.Read<long>(e.Address + off + UiText.Shift);
                if (p < 0x10000 || p > 0x7FFF_FFFF_FFFF) continue;
                long s = mem.Read<long>(p + 8);
                if (s < 0x10000 || s > 0x7FFF_FFFF_FFFF) continue;
                string name = ReadAsciiOrWide(s);
                int bar = name.IndexOf('|');
                if (bar < 0 || name.IndexOf("Gamepad", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var nums = name.Substring(bar + 1).Split(',', '|');
                int gp = name.IndexOf("Gamepad/", StringComparison.OrdinalIgnoreCase);
                if (nums.Length >= 2 && gp >= 0) return name.Substring(gp + 8, bar - gp - 8) + "|" + nums[0] + "," + nums[1];
            }
            catch { }
        }
        return "";
    }

    private string ReadAsciiOrWide(long addr)
    {
        byte[] b = Try(() => Mem.ReadBytes(addr, 240), null);
        if (b == null) return "";
        // Wide text: every second byte zero.
        if (b.Length > 3 && b[1] == 0 && b[3] == 0)
        {
            var sb = new StringBuilder();
            for (int i = 0; i + 1 < b.Length; i += 2) { char c = (char)BitConverter.ToUInt16(b, i); if (c == 0) break; sb.Append(c); }
            return sb.ToString();
        }
        var a = new StringBuilder();
        foreach (byte x in b) { if (x == 0) break; a.Append((char)x); }
        return a.ToString();
    }

    // The selected skill's details box in binding mode: the skill bar ("skills_bar")'s second
    // part ("Default Attack", "DPS 12.9", "Attack Time 0.71 sec", its description, its damage).
    private List<string> SkillBindingDetails()
    {
        var details = new List<string>();
        var mem = Mem;
        Element bar = _skillsBar;
        if (bar == null || bar.Address == 0)
        {
            if (Environment.TickCount64 < _nextSkillsBarSearchMs) return details;
            _nextSkillsBarSearchMs = Environment.TickCount64 + 3000;
            _skillsBar = bar = ChildNamed(UiRoot(), "skills_bar", 4);
            if (bar == null) return details;
        }
        // Read afresh each time: ExileApi caches an element's children and refreshes them only
        // when it ticks, and the details box is rebuilt for each skill.
        bar = Fresh(bar);
        var kids = Try<IList<Element>>(() => bar?.Children, null);
        if (kids != null && kids.Count > 1 && Try(() => UiText.Visible(mem, kids[1]), false))
            CollectText(kids[1], 10, details);
        return details;
    }

    private Element _skillsBar;

    // The same element read anew, so none of ExileApi's cached children are reused.
    private Element Fresh(Element e) =>
        e == null || e.Address == 0 ? null : Try<Element>(() => Game.GetObject<Element>(e.Address), null);
    private long _nextSkillsBarSearchMs;

    // ---- Binding mode: the slot you are on ----
    //
    // The skill bar keeps the slot you are on as a number: 0 A, 1 B, 2 X, 3 Y (the right stick's
    // down, right, left and up), found 29 Dec 2026 by recording the whole bar while the stick was
    // moved; it changes at once and stays. It lies right before the bar's pointer to its skill
    // list (its second part), after the number of the mode, near the end of a large object
    // (+0x6B70 on that version), so it is found by that pointer and a patch may move it.
    //
    // Until then the mod took a byte at +0x130 of the slots for "you moved here". That byte comes
    // and goes by itself on every element: the names said were of random slots, late or never.
    private long _slotFieldBar;
    private int _slotFieldAt = -1;
    private string _slotSaid = "";
    private bool _slotJustOpened;

    private int SelectedSlot(Element bar)
    {
        var mem = Mem;
        if (_slotFieldBar != bar.Address)
        {
            _slotFieldBar = bar.Address;
            _slotFieldAt = -1;
            var kids = Try<IList<Element>>(() => bar.Children, null);
            int size = (int)Math.Max(0x1000, Math.Min(0x10000, Try(() => mem.Read<long>(bar.Address + 8), 0L)));   // an element begins with its size
            byte[] b = Try(() => mem.ReadBytes(bar.Address, size), null);
            _slotFieldAt = b == null || kids == null || kids.Count < 2 ? -1 : SlotFieldIn(b, kids[1].Address);
            PluginLog.Write("Skill binding: the selected slot is " + (_slotFieldAt < 0 ? "not found" : "at +0x" + _slotFieldAt.ToString("X")) + " of " + size.ToString("X"));
        }
        if (_slotFieldAt < 0) return -1;
        int slot = Try(() => mem.Read<int>(bar.Address + _slotFieldAt), -1);
        return slot >= 0 && slot < 8 ? slot : -1;
    }

    /// <summary>Where the slot number is in the bar's bytes: before the last pointer to its skill
    /// list, two small numbers, the mode and the slot; -1 when there is none.</summary>
    private static int SlotFieldIn(byte[] bar, long list)
    {
        for (int o = (bar.Length - 8) & ~7; o >= 0x208; o -= 8)
            if (BitConverter.ToInt64(bar, o) == list)
            {
                int mode = BitConverter.ToInt32(bar, o - 8), slot = BitConverter.ToInt32(bar, o - 4);
                if (mode >= 0 && mode < 16 && slot >= -1 && slot < 16) return o - 4;
            }
        return -1;
    }

    // "2 of 3" for the skill shown in the list, from the list's entries (the skill bar's second
    // part, then its second part: an entry per skill, each with the skill's picture). With only
    // one, it says so, since moving then does nothing.
    private string BindingListPlace(string skillName)
    {
        var mem = Mem;
        Element bar = Fresh(_skillsBar);
        var list = Try(() => bar?.Children[1]?.Children[1]?.Children[0], null);
        var entries = Try<IList<Element>>(() => list?.Children, null);
        if (entries == null) return "";
        var names = new List<string>();
        foreach (Element entry in entries)
        {
            string icon = "";
            var stack = new Stack<(Element E, int D)>();
            stack.Push((entry, 0));
            while (stack.Count > 0 && icon.Length == 0)
            {
                var (e, d) = stack.Pop();
                try
                {
                    long p = mem.Read<long>(e.Address + 0x230 + UiText.Shift);
                    long t = p > 0x10000 ? mem.Read<long>(p + 8) : 0;
                    string path = t > 0x10000 ? ReadAsciiOrWide(t) : "";
                    if (PictureFile(path).Length > 0) icon = path;
                }
                catch { }
                if (d >= 3) continue;
                var kids = Try<IList<Element>>(() => e.Children, null);
                if (kids != null) foreach (Element k in kids) stack.Push((k, d + 1));
            }
            if (icon.Length == 0) continue;
            names.Add(SkillNameForIcon(PictureFile(icon)));
        }
        if (names.Count == 0) return "";
        if (names.Count == 1) return T("the only skill you can put here; socket skill gems in your gear for more", "la única habilidad que puedes poner aquí; engarza gemas de habilidad en tu equipo para tener más");
        int at = names.FindIndex(n => string.Equals(n, skillName, StringComparison.OrdinalIgnoreCase));
        return at >= 0 ? T($"{at + 1} of {names.Count}", $"{at + 1} de {names.Count}") : T($"{names.Count} skills", $"{names.Count} habilidades");
    }

    private void PollBindingSlots(long now)
    {
        var mem = Mem;
        Element bar = Fresh(_skillsBar);
        if (bar == null) return;
        int at = SelectedSlot(bar);
        if (at < 0) return;
        Element main = ChildNamed(bar, "main", 1);
        Element container = ChildNamed(main ?? bar, "skills_container", 2);
        // In the order the bar holds them: A, B, X, Y, then the D-pad's.
        var parts = Try<IList<Element>>(() => container?.Children, null) ?? new List<Element>();
        var slots = parts.Where(p => { string n = UiText.Name(mem, p); return n.StartsWith("skill") && n.Length <= 10; }).ToList();
        if (at >= slots.Count) return;
        Element slot = slots[at];
        // A held trigger shows each button's other skill.
        bool Held(string icon) { Element e = parts.FirstOrDefault(p => UiText.Name(mem, p) == icon); return e != null && Try(() => UiText.VisibleLocal(mem, e), false); }
        string with = (Held("left_trigger_icon_pressed") ? GlyphWord("triggerleft", "") + ", " : "") + (Held("right_trigger_icon_pressed") ? GlyphWord("triggerright", "") + ", " : "");
        string skill = SlotSkill(slot);
        string text = with + SlotButton(UiText.Name(mem, slot)) + ": " + (skill.Length > 0 ? skill : T("empty", "vacía"));
        if (text == _slotSaid) return;
        _slotSaid = text;
        Say(text, !_slotJustOpened);   // the first one waits for "Skill binding" to be said
        _slotJustOpened = false;
    }

    private static string SlotButton(string slot) => slot switch
    {
        "skillA" => "A", "skillB" => "B", "skillX" => "X", "skillY" => "Y",
        "skillDpadU" => GlyphWord("DPadUp", ""), "skillDpadR" => GlyphWord("DPadRight", ""), "skillDpadD" => GlyphWord("DPadDown", ""), "skillDpadL" => GlyphWord("DPadLeft", ""),
        _ => slot,
    };

    // A button's spoken name, from the game's picture name, for the controller family: Xbox
    // names on an Xbox pad and the Steam Deck, PlayStation names on a DualSense or DUALSHOCK 4
    // (as Poe2Access names the same pictures).
    private static string GlyphWord(string glyph, string family)
    {
        bool ps = family.Equals("DualSense", StringComparison.OrdinalIgnoreCase) || family.Equals("DUALSHOCK4", StringComparison.OrdinalIgnoreCase);
        bool deck = family.Equals("SteamDeck", StringComparison.OrdinalIgnoreCase);
        switch (glyph.ToLowerInvariant())
        {
            case "button4": return ps ? T("Cross", "Equis") : "A";
            case "button3": return ps ? T("Circle", "Círculo") : "B";
            case "button1": return ps ? T("Square", "Cuadrado") : "X";
            case "button2": return ps ? T("Triangle", "Triángulo") : "Y";
            case "shoulderbuttonleft": case "shoulderleft": return ps || deck ? "L1" : T("Left bumper", "LB");
            case "shoulderbuttonright": case "shoulderright": return ps || deck ? "R1" : T("Right bumper", "RB");
            case "triggerleft": case "triggerhoverleft": return ps || deck ? "L2" : T("Left trigger", "Gatillo izquierdo");
            case "triggerright": case "triggerhoverright": return ps || deck ? "R2" : T("Right trigger", "Gatillo derecho");
            case "leftstickbutton": return "L3";
            case "rightstickbutton": return "R3";
            case "leftstick": return T("Left stick", "Stick izquierdo");
            case "rightstick": return T("Right stick", "Stick derecho");
            case "dpad": return T("D-pad", "Cruceta");
            case "dpadup": return T("D-pad up", "Cruceta arriba");
            case "dpaddown": return T("D-pad down", "Cruceta abajo");
            case "dpadleft": return T("D-pad left", "Cruceta izquierda");
            case "dpadright": return T("D-pad right", "Cruceta derecha");
            case "menubutton": return ps ? T("Options button", "Botón Options") : "Start";
            case "viewbutton": return T("View button", "Botón View");
            case "sharebutton": return family.Equals("DualSense", StringComparison.OrdinalIgnoreCase) ? T("Create button", "Botón Crear") : T("Share button", "Botón Share");
            case "trackpad": return T("Trackpad", "Trackpad");
            case "backbuttonleft1": return "L4";
            case "backbuttonleft2": return "L5";
            case "backbuttonright1": return "R4";
            case "backbuttonright2": return "R5";
            default: return glyph;
        }
    }

    // The skill on a slot, named from its icon: the skill on your bar with that icon, or the
    // icon's own file name in words.
    private string SlotSkill(Element slot)
    {
        var mem = Mem;
        var kids = Try<IList<Element>>(() => slot.Children, null);
        if (kids == null) return "";
        foreach (Element k in kids)
        {
            string n = UiText.Name(mem, k);
            if (!n.StartsWith("icon")) continue;
            if (!Try(() => UiText.VisibleLocal(mem, k), false)) continue;
            string icon = "";
            try
            {
                long p = mem.Read<long>(k.Address + 0x230 + UiText.Shift);
                long s = p > 0x10000 ? mem.Read<long>(p + 8) : 0;
                if (s > 0x10000) icon = ReadAsciiOrWide(s);
            }
            catch { }
            string file = PictureFile(icon);
            if (file.Length > 0) return SkillNameForIcon(file);
        }
        return "";
    }

    /// <summary>The file name of a skill's picture ("Art/2DArt/SkillIcons/ghostlythrow.dds|0,0" ->
    /// "ghostlythrow"), "" for any other picture. A skill may borrow a buff's: Blood and Sand
    /// shows "BuffIcons/SandStance", which was read as an empty slot until 29 Dec 2026.</summary>
    private static string PictureFile(string path)
    {
        if (path.IndexOf("Icons/", StringComparison.OrdinalIgnoreCase) < 0) return "";
        int end = path.IndexOf(".dds", StringComparison.OrdinalIgnoreCase);
        if (end < 0) return "";
        return path.Substring(path.LastIndexOf('/', end) + 1, end - path.LastIndexOf('/', end) - 1);
    }

    private string SkillNameForIcon(string iconFile)
    {
        var actor = GetComp<ExileCore.PoEMemory.Components.Actor>(GameController.Player);
        var skills = actor != null ? Try(() => actor.ActorSkills, null) : null;
        if (skills != null)
            foreach (var s in skills)
            {
                var active = Try(() => s.EffectsPerLevel?.SkillGemWrapper?.ActiveSkill, null);
                string icon = Try(() => active?.Icon, "") ?? "";
                if (icon.Length > 0 && icon.IndexOf(iconFile, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string name = CleanText(Try(() => active.DisplayName, "") ?? "");
                    if (name.Length > 0) return name;
                }
            }
        // Blood and Sand shows the stance you are in, a picture its own data does not name.
        if (skills != null && iconFile.EndsWith("Stance", StringComparison.OrdinalIgnoreCase))
            foreach (var s in skills)
            {
                var active = Try(() => s.EffectsPerLevel?.SkillGemWrapper?.ActiveSkill, null);
                string inner = Try(() => active?.InternalName, "") ?? "";
                if (inner.IndexOf("blood", StringComparison.OrdinalIgnoreCase) < 0 || inner.IndexOf("sand", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string name = CleanText(Try(() => active.DisplayName, "") ?? "");
                if (name.Length > 0) return name;
            }
        // Words from the file name: "ghostlythrow" stays as it is, "iconbasicattack" -> "basic attack".
        string w = iconFile.StartsWith("icon", StringComparison.OrdinalIgnoreCase) ? iconFile.Substring(4) : iconFile;
        w = System.Text.RegularExpressions.Regex.Replace(w, "([a-z])([A-Z])", "$1 $2");
        if (w.Equals("basicattack", StringComparison.OrdinalIgnoreCase)) return "Default Attack";
        return w.Length > 0 ? w : iconFile;
    }
}
