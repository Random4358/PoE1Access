using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ExileCore.PoEMemory;
using ExileCore.PoEMemory.Elements;
using ExileCore.PoEMemory.Elements.Village;
using ExileCore.PoEMemory.MemoryObjects;
using BaseComp = ExileCore.PoEMemory.Components.Base;
using static PoE1Access.Loc;

namespace PoE1Access;

// Trade screens (asked for 1 Dec 2026): none of them were read at all.
//   - The Currency Exchange: the currency you give and the one you get, the market rate, what
//     others have listed, your orders, and the currency picker ("Divine Orb, you have 3").
//   - The market search's results: each listing's item, its price and when it was listed, then
//     the item's tooltip lines as in the inventory (tap L3 for the next line).
//   - The merchant panel and any stash item with a price note: "Asking 5 Chaos Orb".
//   - The price menu: its amount box.
// Read from ExileApi's own panels for these screens, which carry the game's data, rather than
// the screen's words. Each panel is logged as it opens, so a screen that still says nothing can
// be found. Not tested in the game yet.
public partial class PoE1AccessCore
{
    private readonly HashSet<string> _tradeOpen = new HashSet<string>();
    private long _nextTradePollMs;
    private MarketSearchResult _tradeResult;   // the listing last read, for the price key
    private bool TradeOpen => _tradeOpen.Count > 0;

    private bool TradeShown(Element e) =>
        e != null && e.Address != 0 && Try(() => UiText.Visible(Mem, e) && ReachesRoot(e), false);

    // ExileApi's addresses for these windows are for another version of the game: the market
    // search's led to other memory whose bits read as "shown", so it counted as open in town
    // (29 Dec 2026). A real window's parents lead to the interface's root.
    private bool ReachesRoot(Element e)
    {
        for (int up = 0; up < 40 && e != null && e.Address != 0; up++)
        {
            if (UiText.IsRoot(Mem, e)) return true;
            e = UiText.ParentOf(Mem, e);
        }
        return false;
    }

    private IngameUIElements TradeUi() => Try(() => GameController.IngameState.IngameUi, null);

    private CurrencyExchangePanel OpenExchange()
    {
        var p = Try(() => TradeUi()?.CurrencyExchangePanel, null);
        return TradeShown(p) ? p : null;
    }

    private MarketSearchResultsPanel OpenResults()
    {
        var p = Try(() => TradeUi()?.MarketSearchResultsPanel, null);
        return TradeShown(p) ? p : null;
    }

    private void PollTrade(long now)
    {
        if (now < _nextTradePollMs) return;
        _nextTradePollMs = now + 1000;
        var ui = TradeUi();
        if (ui == null) return;

        var panels = new (string Key, Func<Element> Get)[]
        {
            ("exchange", () => ui.CurrencyExchangePanel),
            ("search", () => ui.MarketSearchPanel),
            ("results", () => ui.MarketSearchResultsPanel),
            ("merchant", () => ui.OfflineMerchantPanel),
            ("price", () => ui.ItemRightClickPriceMenu),
            ("async price", () => ui.AsyncItemRightClickPriceMenu),
        };
        foreach (var (key, get) in panels)
        {
            Element e = Try(get, null);
            bool shown = TradeShown(e);
            if (shown && _tradeOpen.Add(key))
            {
                PluginLog.Write("Trade panel open: " + key + " at " + e.Address.ToString("X") +
                                " children=" + Try(() => e.ChildCount, -1L));
                // ExileApi's pointers to these panels can be wrong on this game version: one read
                // as "shown" with no window open (1 Dec 2026), which said "Market results" and kept
                // navigation paused. So a trade panel is spoken of only while the game shows a
                // window with a title.
                string say = _openPanels != null && _openPanels.Count > 0 ? Try(() => TradeOpening(key), "") : "";
                if (say.Length > 0) Say(say, false);
            }
            else if (!shown && _tradeOpen.Remove(key))
            {
                PluginLog.Write("Trade panel closed: " + key);
                if (key == "results") _tradeResult = null;
            }
        }
    }

    // What is said as a trade screen opens (after the panel's own title, if the game has one).
    private string TradeOpening(string key)
    {
        switch (key)
        {
            case "exchange":
                return T("Currency Exchange. ", "Intercambio de moneda. ") + ExchangeSummary(false);
            case "search":
                return T("Market search", "Búsqueda en el mercado");
            case "results":
            {
                int n = Try(() => OpenResults()?.Results?.Count ?? 0, 0);
                return n > 0 ? T($"Market results, {n} listings", $"Resultados del mercado, {n} anuncios")
                             : T("Market results", "Resultados del mercado");
            }
            case "merchant":
                return T("Merchant", "Mercader");
            case "price":
            case "async price":
                return T("Set price", "Fijar precio");
        }
        return "";
    }

    // ---- The Trade Market (the game menu's market panel) ----

    // The Trade Market keeps no focus flag on its controls: the game keeps the control the
    // controller is on as a pointer in the in-game state, at +0x810 (found 1 Dec 2026 by watching
    // the whole screen while moving; it switched between the filters pane and the results pane
    // as the left stick moved). +0x818 holds that control's screen rectangle. The screen's pages
    // are named ETradeMarketSearchPage and ETradeMarketIgnoreListPage, in any client language.
    private const int GamepadFocusOffset = 0x810;
    private long _marketFocus;
    private long _nextMarketPollMs;

    private string _marketPage = "";

    private static string MarketTabName(string page) =>
        page == null ? "" : page.Contains("IgnoreList") ? T("Ignore list tab", "Pestaña de lista de ignorados")
                          : page.Contains("Search") ? T("Search tab", "Pestaña de búsqueda") : "";
    // The listing's lines, kept apart: other readers may empty the shared ones (1 Dec 2026, a
    // tap on a listing said nothing).
    private List<string> _marketTipLines = new List<string>();

    /// <summary>Before L3 steps through lines: the listing's, while the Trade Market has the controller on one.</summary>
    private void RestoreMarketTip()
    {
        if (_marketTipLines.Count == 0 || _marketFocus == 0) return;
        PluginLog.Write("Market lines: " + _tipLines.Count + " shared, " + _marketTipLines.Count + " kept");
        if (_tipLines.Count == 0) { _tipLines = new List<string>(_marketTipLines); _tipIndex = 0; }
    }

    /// <summary>The Trade Market page an element is in ("ETradeMarketSearchPage"), or null
    /// when it is not in the Trade Market. `names` collects the names on the way up.</summary>
    private string MarketPage(Element e, List<string> names = null)
    {
        Element cur = e;
        for (int up = 0; up < 30 && cur != null && cur.Address != 0; up++)
        {
            string n = UiText.Name(Mem, cur);
            if (n.StartsWith("ETradeMarket", StringComparison.Ordinal)) return n;
            if (n.Length > 0) names?.Add(n);
            cur = UiText.ParentOf(Mem, cur);
        }
        return null;
    }

    private bool _marketIn;          // the controller was in the Trade Market at the last look
    // On opening, what the controller is on is said a moment later: right away the screen is
    // still filling in ("search, right bumper" instead of the filters) and "Trade Market open"
    // cut it off (1 Dec 2026).
    private long _marketOpenSayMs = -1;
    private long _nextMarketOpenCheckMs;

    private void PollMarketFocus(long now)
    {
        if (now < _nextMarketPollMs) return;
        _nextMarketPollMs = now + 100;
        long ist = Try(() => GameController.IngameState.Address, 0L);
        if (ist == 0) return;
        long f = Try(() => Mem.Read<long>(ist + GamepadFocusOffset), 0L);
        bool changed = f != _marketFocus;
        if (_marketOpenSayMs >= 0 && _marketIn && now >= _marketOpenSayMs)
        {
            _marketOpenSayMs = -1;
            if (!changed)
            {
                Element now0 = Try(() => UiRoot()?.GetObject<Element>(f), null);
                if (now0 != null)
                {
                    string first = MarketFocusText(now0);
                    string tab = MarketTabName(_marketPage);
                    if (tab.Length > 0) first = first.Length > 0 ? tab + ". " + first : tab;
                    PluginLog.Write("Market opened on: \"" + first + "\"");
                    _lastFocusText = first;
                    if (first.Length > 0) Say(first, false);
                }
            }
        }
        if (!changed && _marketIn)
        {
            // The filter's choice changing (its list open and moving, or a choice made).
            if (_marketDropdown != null)
            {
                string v = Try(() => DropdownValue(_marketDropdown), "");
                if (v.Length > 0 && v != _marketDropdownValue)
                {
                    _marketDropdownValue = v;
                    PluginLog.Write("Market choice: " + v);
                    MenuMoved();
                    Say(v, true);
                }
            }
            return;
        }
        // The same control, not in the market last time: the market may just have opened on it
        // (the game keeps its last spot), so look again now and then.
        if (!changed)
        {
            if (now < _nextMarketOpenCheckMs) return;
            _nextMarketOpenCheckMs = now + 400;
        }
        _marketFocus = f;
        Element e = null;
        if (f >= 0x10000 && f <= 0x7FFF_FFFF_FFFF)
        {
            Element root = UiRoot();
            e = root != null ? Try(() => root.GetObject<Element>(f), null) : null;
        }
        // Only inside the Trade Market: other menus are read by their focus flag.
        var names = new List<string>();
        string page = e != null && e.Address != 0 && Try(() => UiText.Visible(Mem, e), false) ? MarketPage(e, names) : null;
        if (page == null)
        {
            if (_marketIn) { _marketIn = false; _marketPage = ""; _marketDropdown = null; _marketTipLines = new List<string>(); }
            return;
        }
        bool opening = !_marketIn;
        _marketIn = true;
        if (!changed && !opening) return;
        _marketDropdown = null;

        if (opening)
        {
            // Said a moment later, once the screen has filled in (above).
            _marketPage = page;
            _marketOpenSayMs = now + 900;
            PluginLog.Write("Market opened: " + page);
            return;
        }
        string text = MarketFocusText(e);
        // A tab entered: its name first ("Search tab. Type Filters").
        if (page != _marketPage)
        {
            _marketPage = page;
            string tab = MarketTabName(page);
            if (tab.Length > 0) text = text.Length > 0 ? tab + ". " + text : tab;
        }
        PluginLog.Write("Market focus" + (opening ? " (opened)" : "") + ": " + f.ToString("X") + " name=" + UiText.Name(Mem, e) + " kids=" + Try(() => e.ChildCount, -1L) +
                        " up=" + string.Join("<", names.Take(6)) + " -> \"" + text + "\"");
        _lastFocusEventMs = _clock.ElapsedMilliseconds;   // navigation stays quiet meanwhile
        if (!opening) MenuMoved();
        // On opening, after "Trade Market open" rather than over it.
        if (text.Length > 0) Say(text, !opening);
        // Its tooltip or explanation, if the game shows one (TooltipCatcher.cs).
        _lastFocusText = text;
        if (!opening) TooltipAnchor(f, text);
    }

    // What the control says: its own words, else its neighbours' (a label beside a box), and for
    // a whole pane, how it starts.
    private Element _marketDropdown;
    private string _marketDropdownValue = "";

    // A dropdown: an element with a "scrollbar" or "textField" child (as in the Options menu).
    private Element FindDropdown(Element e, int depth)
    {
        if (e == null || depth < 0) return null;
        var kids = Try<IList<Element>>(() => e.Children, null);
        if (kids == null || kids.Count > 40) return null;
        if (kids.Any(k => { string n = UiText.Name(Mem, k); return n == "scrollbar" || n == "textField"; })) return e;
        foreach (Element k in kids)
        {
            if (!UiText.VisibleLocal(Mem, k)) continue;
            Element d = FindDropdown(k, depth - 1);
            if (d != null) return d;
        }
        return null;
    }

    // The choice shown (or highlighted while its list is open), with its place: "Any, 1 of 7".
    private string DropdownValue(Element control)
    {
        byte[] b = TextProbe.ReadUpTo(Mem, control.Address, 0x1000);
        if (b == null || b.Length < UiText.DropdownOpenOffset + 4) return "";
        bool open = BitConverter.ToInt32(b, UiText.DropdownOpenOffset) == 1;
        int index = BitConverter.ToInt32(b, open ? UiText.DropdownHighlightOffset : UiText.DropdownIndexOffset);
        string name = "";
        int count = 0;
        if (index >= 0 && index < 500) name = CleanText(UiText.DropdownChoice(Mem, control.Address, index, out count));
        if (name.Length == 0)
        {
            // A box you type into: its text.
            Element field = Try(() => control.Children.FirstOrDefault(k => UiText.Name(Mem, k) == "textField"), null);
            name = field != null ? CleanText(FirstText(field, 2, null)) : "";
            return name.Length > 0 ? name : T("empty", "vacío");
        }
        return count > 0 ? name + ", " + T($"{index + 1} of {count}", $"{index + 1} de {count}") : name;
    }

    private string MarketFocusText(Element e)
    {
        string listing = Try(() => MarketListing(e), null);
        if (!string.IsNullOrEmpty(listing)) return listing;
        _tipLines = new List<string>();   // not a listing: L3 no longer steps through an old one
        _marketTipLines = new List<string>();
        var parts = new List<string>();
        CollectText(e, 8, parts);
        parts = parts.Where(t => !t.Equals("Loading...", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        // A filter: its name, then its dropdown's choice ("Item Rarity, Any, 1 of 7").
        _marketDropdown = FindDropdown(e, 4);
        if (_marketDropdown != null)
        {
            _marketDropdownValue = DropdownValue(_marketDropdown);
            if (parts.Count <= 3) return JoinSpeech(parts.Concat(new[] { _marketDropdownValue }).Where(x => x.Length > 0).ToList());
        }
        if (parts.Count > 6)
            return JoinSpeech(new List<string> { parts[0], parts[1], parts[2],
                T($"and {parts.Count - 3} more", $"y {parts.Count - 3} más") });
        if (parts.Count > 0) return JoinSpeech(parts);
        // No words of its own (a box, a switch): the label beside it.
        Element p = UiText.ParentOf(Mem, e);
        for (int up = 0; up < 3 && p != null && p.Address != 0; up++)
        {
            var near = new List<string>();
            CollectText(p, 4, near);
            if (near.Count > 0 && near.Count <= 4) return JoinSpeech(near);
            p = UiText.ParentOf(Mem, p);
        }
        return Try(() => UnreadSelection(e, "market"), "");
    }

    private static Element ChildAt(Element e, params int[] path)
    {
        Element cur = e;
        foreach (int i in path)
        {
            if (cur == null) return null;
            cur = Try(() => cur.ChildCount > i ? cur.GetChildAtIndex(i) : null, null);
        }
        return cur != null && cur.Address != 0 ? cur : null;
    }

    private bool HasArt(Element e, string word, int depth = 2)
    {
        if (e == null) return false;
        if (ArtPathOf(e).IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (depth == 0) return false;
        var kids = Try<IList<Element>>(() => e.Children, null);
        return kids != null && kids.Count < 20 && kids.Any(k => HasArt(k, word, depth - 1));
    }

    // A search result (found 1 Dec 2026): the item in [0/1/1] (its name in /0, its lines in /1),
    // the sale in [0/1/2/0], one block each: the price ("Negotiable Price:", "3x", "Regal Orb"),
    // the fee in gold, the seller, when it was listed. Said: name, price, fee, seller, listed,
    // place in the list; L3 then steps through the item's lines.
    private string MarketListing(Element e)
    {
        Element item = ChildAt(e, 0, 1, 1), sale = ChildAt(e, 0, 1, 2, 0);
        if (item == null || sale == null) return null;
        var name = new List<string>();
        CollectText(ChildAt(item, 0), 3, name);
        if (name.Count == 0) return null;

        var lines = new List<string> { JoinSpeech(name) };
        var blocks = Try<IList<Element>>(() => sale.Children, null) ?? new List<Element>();
        foreach (Element b in blocks)
        {
            var t = new List<string>();
            CollectText(b, 6, t);
            if (t.Count == 0) continue;
            string line = string.Join(" ", t.Select(x => Regex.Replace(x, @"^(\d+)\s*[x×]$", "$1")));
            if (HasArt(b, "HireFireWorkers") || HasArt(b, "Gold")) line += " " + T("gold", "oro");
            lines.Add(line);
        }
        Element parent = UiText.ParentOf(Mem, e);
        var siblings = parent != null ? Try<IList<Element>>(() => parent.Children, null) : null;
        if (siblings != null)
        {
            int index = siblings.ToList().FindIndex(k => k.Address == e.Address);
            int count = siblings.Count(k => UiText.VisibleLocal(Mem, k));
            if (index >= 0) lines.Add(T($"{index + 1} of {count}", $"{index + 1} de {count}"));
        }

        // The item's lines, with "Requires" joined to what follows it.
        var raw = new List<string>();
        CollectText(ChildAt(item, 1), 12, raw);
        var mods = new List<string>();
        for (int i = 0; i < raw.Count; i++)
        {
            if (i + 1 < raw.Count && !raw[i].Any(char.IsDigit) && raw[i].Split(' ').Length == 1 && !raw[i].EndsWith(".")) { mods.Add(raw[i] + " " + raw[i + 1]); i++; }
            else mods.Add(raw[i]);
        }
        // All of it, said at once (moving on cuts it off): the name and price, the item's lines,
        // then the fee, seller, age and place.
        var all = new List<string> { lines[0] };
        if (lines.Count > 1) all.Add(lines[1]);
        all.AddRange(mods);
        all.AddRange(lines.Skip(2));
        _tipLines = new List<string>(all);
        _marketTipLines = new List<string>(all);
        _tipIndex = 0;
        _tipItemAddr = 0;
        _tipItem = null;
        return JoinSpeech(all);
    }

    // ---- The Currency Exchange ----

    private static string BaseNameOf(ExileCore.PoEMemory.Models.BaseItemType t) =>
        t == null ? "" : CleanText(Try(() => t.BaseName, "") ?? "");

    private string ExchangeSummary(bool full)
    {
        var p = OpenExchange();
        if (p == null) return "";
        string give = BaseNameOf(Try(() => p.OfferedItemType, null));
        string get = BaseNameOf(Try(() => p.WantedItemType, null));
        var parts = new List<string>();
        if (give.Length == 0 && get.Length == 0)
            parts.Add(T("No currencies chosen", "No hay monedas elegidas"));
        else
        {
            string none = T("nothing chosen", "nada elegido");
            string giveW = give.Length > 0 ? give : none, getW = get.Length > 0 ? get : none;
            parts.Add(T($"Give {giveW}", $"Das {giveW}"));
            parts.Add(T($"get {getW}", $"recibes {getW}"));
            int rGive = Try(() => (int)p.MarketRateGive, 0), rGet = Try(() => (int)p.MarketRateGet, 0);
            if (rGive > 0 && rGet > 0 && give.Length > 0 && get.Length > 0)
                parts.Add(T($"market rate {rGive} {give} for {rGet} {get}", $"tasa del mercado {rGive} {give} por {rGet} {get}"));
        }
        if (full)
        {
            // What other players have listed: the best few.
            var stock = Try(() => p.WantedItemStock, null);
            if (stock != null && stock.Count > 0)
            {
                parts.Add(T($"{stock.Count} rates listed", $"{stock.Count} tasas anunciadas"));
                foreach (var s in stock.Take(3))
                {
                    int sg = Try(() => s.Give, 0), sw = Try(() => s.Get, 0), n = Try(() => s.ListedCount, 0);
                    if (sg > 0 && sw > 0) parts.Add(T($"{sg} for {sw}, {n} listed", $"{sg} por {sw}, {n} anunciados"));
                }
            }
        }
        var orders = Try(() => p.Orders, null);
        int open = orders?.Count(o => !Try(() => o.IsCompleted, false) && !Try(() => o.IsCanceled, false)) ?? 0;
        int done = orders?.Count(o => Try(() => o.IsCompleted, false)) ?? 0;
        if (open > 0) parts.Add(T($"{open} open orders", $"{open} órdenes abiertas"));
        if (done > 0) parts.Add(T($"{done} completed orders to collect", $"{done} órdenes completadas para recoger"));
        return JoinSpeech(parts);
    }

    private string OrderText(PlacedCurrencyExchangeOrder o)
    {
        string give = BaseNameOf(Try(() => o.OfferedItemType, null));
        string get = BaseNameOf(Try(() => o.WantedItemType, null));
        int left = Try(() => o.OfferedItemStackSize, 0), first = Try(() => o.OriginalOfferedItemStackSize, 0);
        int want = Try(() => o.WantedItemStackSize, 0);
        var parts = new List<string> { T($"Order: {first} {give} for {want} {get}", $"Orden: {first} {give} por {want} {get}") };
        if (Try(() => o.IsCompleted, false)) parts.Add(T("completed", "completada"));
        else if (Try(() => o.IsCanceled, false)) parts.Add(T("cancelled", "cancelada"));
        else if (left < first) parts.Add(T($"{left} {give} still offered", $"aún se ofrecen {left} {give}"));
        else parts.Add(T("waiting", "en espera"));
        return JoinSpeech(parts);
    }

    // ---- What a selection inside a trade screen is ----

    /// <summary>Text for a selected element inside a trade screen, or "" when it is not in one
    /// (or nothing better than the screen's own words is known).</summary>
    private string TradeFocusText(Element e)
    {
        if (!TradeOpen || e == null || e.Address == 0) return "";
        var chain = new HashSet<long>();
        Element cur = e;
        for (int up = 0; up < 10 && cur != null && cur.Address != 0; up++)
        {
            chain.Add(cur.Address);
            cur = UiText.ParentOf(Mem, cur);
        }
        bool In(Element x) => x != null && x.Address != 0 && chain.Contains(x.Address);

        var ex = OpenExchange();
        if (ex != null)
        {
            var picker = Try(() => ex.CurrencyPicker, null);
            if (TradeShown(picker))
            {
                var options = Try(() => picker.Options, null);
                if (options != null)
                    for (int i = 0; i < options.Count; i++)
                    {
                        if (!In(options[i])) continue;
                        string name = BaseNameOf(Try(() => options[i].ItemType, null));
                        int owned = Try(() => options[i].Owned, 0);
                        return T($"{name}, you have {owned}, {i + 1} of {options.Count}", $"{name}, tienes {owned}, {i + 1} de {options.Count}");
                    }
            }
            var orderEls = Try(() => ex.OrderElements, null);
            if (orderEls != null)
                foreach (var oe in orderEls)
                {
                    if (!In(oe)) continue;
                    int id = Try(() => oe.OrderId, -1);
                    var order = Try(() => ex.Orders, null)?.FirstOrDefault(o => Try(() => o.PlayerOrderId, -2) == id);
                    if (order != null) return OrderText(order);
                }
            if (In(Try(() => ex.OfferedItemCountInput, null)))
                return T($"Amount to give, {FieldText(ex.OfferedItemCountInput)}", $"Cantidad que das, {FieldText(ex.OfferedItemCountInput)}");
            if (In(Try(() => ex.WantedItemCountInput, null)))
                return T($"Amount to get, {FieldText(ex.WantedItemCountInput)}", $"Cantidad que recibes, {FieldText(ex.WantedItemCountInput)}");
            if (In(Try(() => ex.RatioElement, null)))
                return T($"Ratio, {FieldText(ex.RatioElement)}", $"Proporción, {FieldText(ex.RatioElement)}");
        }

        var results = OpenResults();
        if (results != null)
        {
            var list = Try(() => results.Results, null);
            if (list != null)
                for (int i = 0; i < list.Count; i++)
                {
                    if (!In(Try(() => list[i].DisplayElement, null))) continue;
                    return ResultText(list[i], i, list.Count, e);
                }
        }

        var ui = TradeUi();
        foreach (var menu in new Element[] { Try(() => ui?.ItemRightClickPriceMenu, null), Try(() => ui?.AsyncItemRightClickPriceMenu, null) })
        {
            if (!TradeShown(menu)) continue;
            Element amount = menu is ItemRightClickPriceMenu m1 ? Try(() => m1.PriceAmountInput, null)
                           : menu is AsyncItemRightClickPriceMenu m2 ? Try(() => m2.PriceAmountInput, null) : null;
            if (In(amount)) return T($"Price amount, {FieldText(amount)}", $"Cantidad del precio, {FieldText(amount)}");
        }
        return "";
    }

    private string FieldText(Element e)
    {
        string t = CleanText(FirstText(e, 4, null));
        return t.Length > 0 ? t : T("empty", "vacío");
    }

    // "Rare Grim Bane, Iron Hat, 5 Chaos Orb, fixed price, listed 2 hours ago, 3 of 20", then the
    // item's lines for the tooltip keys.
    private string ResultText(MarketSearchResult r, int index, int count, Element e)
    {
        _tradeResult = r;
        Entity item = Try(() => r.Entity, null);
        var lines = new List<string>();
        string head = item != null && item.Address != 0 ? ItemTitle(item) : T("Listing", "Anuncio");
        lines.Add(head);
        string price = ResultPrice(r);
        if (price.Length > 0) lines.Add(price);
        lines.Add(T($"{index + 1} of {count}", $"{index + 1} de {count}"));
        if (item != null && item.Address != 0)
        {
            string missing = MissingRequirement(item);
            if (missing.Length > 0) lines.Add(missing);
            var tip = new List<string>(lines);
            tip.AddRange(ItemLines(item));
            _tipLines = tip;
            _tipIndex = 0;
            _tipItemAddr = item.Address;
            _tipItem = item;
            _tipElement = e;
        }
        return JoinSpeech(lines);
    }

    private string ResultPrice(MarketSearchResult r)
    {
        int amount = Try(() => r.PriceAmount, 0);
        string currency = CurrencyWord(Try(() => r.PriceCurrencyString, "") ?? "");
        string kind = PriceKindWord(Try(() => r.PriceTypeString, "") ?? "");
        string listed = CleanText(Try(() => r.ListedTimeString, "") ?? "");
        var parts = new List<string>();
        if (amount > 0 && currency.Length > 0) parts.Add(amount + " " + currency);
        else parts.Add(T("no price", "sin precio"));
        if (kind.Length > 0) parts.Add(kind);
        if (listed.Length > 0) parts.Add(T($"listed {listed}", $"anunciado {listed}"));
        return JoinSpeech(parts);
    }

    // ---- Prices written as notes ("~price 5 chaos", "~b/o 1 divine") ----

    private static readonly Dictionary<string, string> CurrencyCodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["chaos"] = "Chaos Orb", ["divine"] = "Divine Orb", ["exalted"] = "Exalted Orb", ["exa"] = "Exalted Orb",
        ["alch"] = "Orb of Alchemy", ["alt"] = "Orb of Alteration", ["fusing"] = "Orb of Fusing", ["jew"] = "Jeweller's Orb",
        ["chrom"] = "Chromatic Orb", ["chance"] = "Orb of Chance", ["regal"] = "Regal Orb", ["vaal"] = "Vaal Orb",
        ["gcp"] = "Gemcutter's Prism", ["scour"] = "Orb of Scouring", ["regret"] = "Orb of Regret", ["blessed"] = "Blessed Orb",
        ["mirror"] = "Mirror of Kalandra", ["annul"] = "Orb of Annulment", ["chisel"] = "Cartographer's Chisel",
        ["transmute"] = "Orb of Transmutation", ["aug"] = "Orb of Augmentation", ["wisdom"] = "Scroll of Wisdom",
        ["portal"] = "Portal Scroll", ["silver"] = "Silver Coin", ["bauble"] = "Glassblower's Bauble", ["whetstone"] = "Blacksmith's Whetstone",
        ["scrap"] = "Armourer's Scrap",
    };

    private static string CurrencyWord(string code)
    {
        code = CleanText(code);
        if (code.Length == 0) return "";
        return CurrencyCodes.TryGetValue(code, out string name) ? name : code;
    }

    private static string PriceKindWord(string kind)
    {
        kind = CleanText(kind).TrimStart('~');
        if (kind.Equals("price", StringComparison.OrdinalIgnoreCase)) return T("fixed price", "precio fijo");
        if (kind.Equals("b/o", StringComparison.OrdinalIgnoreCase)) return T("asking price", "precio pedido");
        return kind;
    }

    /// <summary>An item's price: its market listing's when it is one, else its price note
    /// (merchant and premium stash tabs). "" when it has none.</summary>
    private string TradePriceFor(Entity item)
    {
        if (item == null || item.Address == 0) return "";
        var list = TradeOpen ? Try(() => OpenResults()?.Results, null) : null;
        var r = list?.FirstOrDefault(x => Try(() => x.Entity?.Address ?? 0, 0L) == item.Address);
        if (r != null) { _tradeResult = r; return ResultPrice(r); }
        string note = CleanText(Try(() => GetComp<BaseComp>(item)?.PublicPrice, "") ?? "");
        if (note.Length == 0) return "";
        var m = Regex.Match(note, @"^~(price|b/o)\s+([\d./]+)\s+(\S+)", RegexOptions.IgnoreCase);
        if (!m.Success) return T($"Note: {note}", $"Nota: {note}");
        return T($"Asking {m.Groups[2].Value} {CurrencyWord(m.Groups[3].Value)}, {PriceKindWord(m.Groups[1].Value)}",
                 $"Pide {m.Groups[2].Value} {CurrencyWord(m.Groups[3].Value)}, {PriceKindWord(m.Groups[1].Value)}");
    }

    /// <summary>The price key in a trade screen: the exchange's full state, or the listing's price.</summary>
    private bool SayTradeAgain()
    {
        if (!TradeOpen) return false;
        if (OpenExchange() != null) { Say(ExchangeSummary(true), true); return true; }
        if (_tradeResult != null && OpenResults() != null) { Say(ResultPrice(_tradeResult), true); return true; }
        return false;
    }
}
