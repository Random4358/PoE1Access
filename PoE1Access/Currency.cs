using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ExileCore.PoEMemory;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;
using BaseComp = ExileCore.PoEMemory.Components.Base;
using StackComp = ExileCore.PoEMemory.Components.Stack;
using RenderComp = ExileCore.PoEMemory.Components.RenderItem;
using static PoE1Access.Loc;

namespace PoE1Access;

// Currency and vendor prices.
//
// Path of Exile 1 has no single money: vendors price items in currency items (Scrolls of Wisdom,
// Portal Scrolls, Orbs of Transmutation, Alteration, Chance, Alchemy, Chaos Orbs and the rest, and
// their shards). Since 3.19 a purchase takes the currency from your bag and from any stash tabs
// you have opened. Gold (since 3.25) pays for passive respecs and the Currency Exchange, not for
// vendors' items.
//
//   Your currency: in a window or menu, hold L3 and push the right stick down: your gold, then
//   every currency in your bag, and in the open stash tab, by name and count. (A key can be set
//   for it in Exile API's menu, CurrencyHotkey.)
//
//   A vendor's price: the game shows it only in the selected item's tooltip, as "Cost:", "1x",
//   "Orb of Transmutation", each a text of its own (seen 26 Dec 2026 at Nessa's). The tooltip is
//   found through the item (TooltipLink.cs) and the amounts with the name after each are said:
//   "Price: 1 Orb of Transmutation, you have 3". Hold L3 and push the right stick up to hear it
//   again. The names are the game's, in its language. ExileApi's pointer to the purchase window
//   is stale on this game version, so whether a shop is open is not asked: only an item for sale
//   has these lines.
//
//   Selling: what the vendor offers in return is read as it changes ("Vendor offers: 3 Alteration
//   Shard"), from the sell window's own list.
public partial class PoE1AccessCore
{
    private long _priceAnchorMs = -100000, _priceItemAddr;
    private bool _priceDone = true;
    private string _priceText = "";
    private Element _priceElement;
    private long _priceSeenMs = -100000;   // a price was read: a shop is open

    // ---- What you have ----

    private static bool IsCurrency(Entity item) =>
        (Try(() => item.Path, "") ?? "").StartsWith("Metadata/Items/Currency/", StringComparison.OrdinalIgnoreCase);

    private static string ArtOfItem(Entity item) =>
        Try(() => item.GetComponent<RenderComp>()?.ResourcePath, "") ?? "";

    /// <summary>Currency in the bag and the open stash tab: name -> (count, picture).</summary>
    private Dictionary<string, (int Count, string Art)> CurrencyHeld(out bool stashCounted)
    {
        var held = new Dictionary<string, (int Count, string Art)>(StringComparer.OrdinalIgnoreCase);
        void Add(Entity item)
        {
            if (item == null || item.Address == 0 || !IsCurrency(item)) return;
            string name = CleanText(Try(() => GetComp<BaseComp>(item)?.Name, "") ?? "");
            if (name.Length == 0) return;
            int n = Math.Max(1, Try(() => GetComp<StackComp>(item)?.Size ?? 1, 1));
            held.TryGetValue(name, out var was);
            held[name] = (was.Count + n, was.Art ?? ArtOfItem(item));
        }
        var server = GetServerData();
        if (server != null) foreach (var s in Slots(server, InventorySlotE.MainInventory1)) Add(s.Item);
        stashCounted = false;
        // The open stash tab: the items shown in the stash's window (OpenWindows.cs).
        Element stash = _openPanels != null && _openPanels.Any(t => IsGameWord(t, StashTitle)) ? _visiblePanels?.FirstOrDefault(p => IsGameWord(p.Title, StashTitle)).E : null;
        if (stash != null)
        {
            // The window is the stash's title's own, whichever of the two holds the other.
            var window = OpenWindows().FirstOrDefault(w => w.E.Address == stash.Address || Within(stash, w.E.Address) || Within(w.E, stash.Address));
            var bag = new HashSet<long>(server == null ? new List<long>() : Slots(server, InventorySlotE.MainInventory1).Select(s => s.Item.Address));
            if (window != null)
            {
                stashCounted = true;
                foreach (var it in window.Items.Where(i => !bag.Contains(i.Address))) Add(it);
            }
        }
        return held;
    }

    /// <summary>The element lies somewhere inside the one at `parent`.</summary>
    private bool Within(Element e, long parent)
    {
        for (int up = 0; up < 20 && e != null && e.Address != 0; up++)
        {
            e = UiText.ParentOf(Mem, e);
            if (e != null && e.Address == parent) return true;
        }
        return false;
    }

    private void SayCurrency()
    {
        var held = CurrencyHeld(out bool stash);
        int gold = Try(() => GameController.IngameState.ServerData.Gold, -1);
        var parts = new List<string>();
        if (gold > 0) parts.Add(T($"Gold {gold}", $"Oro {gold}"));
        if (held.Count == 0) parts.Add(stash ? T("No currency in your bag or this stash tab", "No hay moneda en tu bolsa ni en esta pestaña del alijo") : T("No currency in your bag", "No hay moneda en tu bolsa"));
        else
        {
            parts.Add(stash ? T("Currency in your bag and this stash tab", "Moneda en tu bolsa y esta pestaña del alijo") : T("Currency in your bag", "Moneda en tu bolsa"));
            parts.AddRange(held.OrderByDescending(kv => kv.Value.Count).Select(kv => kv.Value.Count + " " + kv.Key));
        }
        Say(JoinSpeech(parts), true);
    }

    // ---- A vendor's price ----

    /// <summary>Whether a vendor's item was selected a moment ago.</summary>
    private bool PurchaseOpen() => _clock.ElapsedMilliseconds - _priceSeenMs < 5000;

    /// <summary>An item was selected; when it is not yours, its price is looked for in its tooltip.</summary>
    private void PriceAnchor(Entity item, Element at, bool yours)
    {
        if (item == null) return;
        // Your own flasks wait for their tooltip too: what they do is read from it (FlaskLines).
        _tipIsYours = yours;
        if (yours && GetComp<ExileCore.PoEMemory.Components.Charges>(item) == null) { _priceDone = true; _pricePending = false; _priceInItem = false; _priceText = ""; _priceItemAddr = 0; return; }
        if (item.Address == _priceItemAddr) { TryPrice(); return; }
        _priceItemAddr = item.Address;
        _priceElement = at;
        _priceAnchorMs = _clock.ElapsedMilliseconds;
        _priceDone = false;
        _priceText = "";
        _priceInItem = false;
        _gameTip = null;
        _pricePending = true;
        TryPrice();
    }

    // The item is held back for up to 0.3 s until its tooltip is there, so that the price comes
    // right after its name; a tooltip that takes longer has its price said after the item.
    private bool _pricePending, _priceInItem, _tipIsYours;
    private List<string> _gameTip;   // the selected item's tooltip in the game's words, once shown
    private string _noPriceLogged = "", _flaskLogged = "";
    private const int PriceWaitMs = 300;
    private bool PriceAwaited => _pricePending && _clock.ElapsedMilliseconds - _priceAnchorMs < PriceWaitMs + 100;

    /// <summary>Called while the selected item is being read, until its price is settled.</summary>
    private void TryPrice()
    {
        if (!_pricePending) return;
        long now = _clock.ElapsedMilliseconds;
        if (LookForPrice(now, out bool tooltip)) { _priceInItem = true; _pricePending = false; }
        else if (tooltip) _pricePending = false;   // it is there, without a price (looked at a little longer)
        else if (now - _priceAnchorMs >= PriceWaitMs) _pricePending = false;
    }

    private void CatchPrice(long now)
    {
        if (_priceDone || _tipIsYours || PriceAwaited || _pendingText != _lastHoverSpoken) return;
        if (LookForPrice(now, out _)) Say(_priceText, false);
        else if (now - _priceAnchorMs >= 1500)
        {
            _priceDone = true;
            string seen = string.Join(" | ", LinkedTooltipLines(_priceElement, false, out _));
            if (seen != _noPriceLogged) PluginLog.Write("No price found in the item's tooltip: " + seen);
            _noPriceLogged = seen;
        }
    }

    private bool LookForPrice(long now, out bool tooltip)
    {
        var lines = LinkedTooltipLines(_priceElement, false, out _);
        var cost = PriceIn(lines);
        tooltip = lines.Count > 1;
        if (tooltip) _gameTip = lines;
        if (_tipIsYours) return false;
        if (cost.Count == 0) return false;

        _priceDone = true;
        _priceSeenMs = now;
        var held = CurrencyHeld(out _);
        var parts = new List<string>();
        foreach (var (amount, name) in cost)
        {
            int have = held.TryGetValue(name, out var h) ? h.Count : 0;
            string afford = have >= amount ? T($"you have {have}", $"tienes {have}")
                : have == 0 ? T("you have none", "no tienes")
                : T($"you have {have}, {amount - have} more needed", $"tienes {have}, faltan {amount - have}");
            parts.Add(amount + " " + name + ", " + afford);
        }
        _priceText = T("Price: ", "Precio: ") + string.Join(". ", parts);
        PluginLog.Write("Vendor " + _priceText + " after " + (now - _priceAnchorMs) + " ms");
        return true;
    }

    /// <summary>A flask's lines from the game's tooltip: what it does ("Recovers 360 Life over 3.50
    /// Seconds"), what a use takes, the uses left, then the rest (its level, modifiers and how a
    /// flask works). Null when the tooltip was not there. (Only the charges were read before
    /// 26 Dec 2026.)</summary>
    private List<string> FlaskLines(Entity item)
    {
        var c = GetComp<ExileCore.PoEMemory.Components.Charges>(item);
        if (c == null || _gameTip == null || _gameTip.Count < 3 || item.Address != _priceItemAddr) return null;
        var tip = _gameTip.ToList();
        // Up to the price ("Cost:", "3x", ...), which is said with the name.
        int cost = tip.FindIndex(l => Regex.IsMatch(l, @"^\d[\d,.]*\s*[x\u00D7]$"));
        if (cost > 0) tip = tip.Take(cost - 1).ToList();
        // Its name is said already (one line, or two for a named one).
        string title = ItemTitle(item);
        tip = tip.SkipWhile(l => title.IndexOf(l, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        // "Consumes 10 of 32 Charges on use", then "Currently has 0 Charges": the second as uses left.
        string per = Try(() => c.ChargesPerUse, 0).ToString(), max = Try(() => c.ChargesMax, 0).ToString();
        int uses = tip.FindIndex(l => Regex.Matches(l, @"\d+").Select(m => m.Value).ToList() is var n && n.Count == 2 && n.Contains(per) && n.Contains(max));
        string left = FlaskChargesText(item);
        if (uses >= 0 && left.Length > 0)
        {
            if (uses + 1 < tip.Count) tip[uses + 1] = left; else tip.Add(left);
        }
        string whole = string.Join(" | ", _gameTip);
        if (whole != _flaskLogged) PluginLog.Write("Flask tooltip: " + whole);
        _flaskLogged = whole;
        return tip;
    }

    /// <summary>The amounts and currencies of a tooltip's price: "1x" then "Orb of Transmutation".</summary>
    private static List<(int Amount, string Name)> PriceIn(List<string> lines)
    {
        var cost = new List<(int, string)>();
        for (int i = 0; i + 1 < lines.Count; i++)
        {
            var m = Regex.Match(lines[i], @"^(\d[\d,.\u00A0 ]*)\s*[x\u00D7]$");
            if (!m.Success || !int.TryParse(Regex.Replace(m.Groups[1].Value, @"\D", ""), out int n) || n <= 0) continue;
            cost.Add((n, lines[++i]));
        }
        return cost;
    }

    private void SayPriceAgain()
    {
        if (SayTradeAgain()) return;   // the exchange or a market listing (Trade.cs)
        Say(_priceText.Length > 0 ? _priceText : T("No price found for this item", "No se encontró precio para este objeto"), true);
    }

    // ---- Currency pictures (the crafting bench's costs, Hideout.cs) ----

    // The number beside a currency picture: in it, its parent's other children, or its
    // grandparent's ("1x", "x1", "3").
    private int AmountBeside(Element icon)
    {
        var mem = Mem;
        int Parse(string t)
        {
            var m = Regex.Match(CleanText(t ?? ""), @"^(?:[x×]\s*(\d+)|(\d+)\s*[x×]?)$", RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            return int.TryParse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, out int n) ? n : 0;
        }
        int own = Parse(UiText.Text(mem, icon));
        if (own > 0) return own;
        Element cur = icon;
        for (int up = 0; up < 2; up++)
        {
            Element parent = UiText.ParentOf(mem, cur);
            if (parent == null || parent.Address == 0) break;
            var kids = Try<IList<Element>>(() => parent.Children, null);
            if (kids == null || kids.Count > 12) break;
            foreach (Element k in kids)
            {
                if (k.Address == cur.Address) continue;
                var texts = new List<string>();
                CollectText(k, 2, texts);
                foreach (string t in texts) { int n = Parse(t); if (n > 0) return n; }
            }
            cur = parent;
        }
        return 0;
    }

    // The first art file an element shows ("Art/2DItems/Currency/CurrencyUpgradeToMagic.dds").
    private string ArtPathOf(Element e)
    {
        var mem = Mem;
        foreach (int off in new[] { 0x230, 0x510 })
        {
            try
            {
                long p = mem.Read<long>(e.Address + off + UiText.Shift);
                if (p < 0x10000 || p > 0x7FFF_FFFF_FFFF) continue;
                long s = mem.Read<long>(p + 8);
                if (s < 0x10000 || s > 0x7FFF_FFFF_FFFF) continue;
                string file = ReadAsciiOrWide(s);
                if (file.StartsWith("Art/", StringComparison.OrdinalIgnoreCase)) return file.Split('|')[0];
            }
            catch { }
        }
        return "";
    }

    // A currency's name from its picture: the game's name for your own currency with that
    // picture, else a known picture, else the file's name in words.
    private static readonly Dictionary<string, string> CurrencyArt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["CurrencyIdentification"] = "Scroll of Wisdom", ["CurrencyIdentificationShard"] = "Scroll Fragment",
        ["CurrencyPortal"] = "Portal Scroll", ["CurrencyUpgradeToMagic"] = "Orb of Transmutation",
        ["CurrencyUpgradeToMagicShard"] = "Transmutation Shard", ["CurrencyRerollMagic"] = "Orb of Alteration",
        ["CurrencyRerollMagicShard"] = "Alteration Shard", ["CurrencyAddModToMagic"] = "Orb of Augmentation",
        ["CurrencyUpgradeRandomly"] = "Orb of Chance", ["CurrencyUpgradeToRare"] = "Orb of Alchemy",
        ["CurrencyUpgradeToRareShard"] = "Alchemy Shard", ["CurrencyRerollRare"] = "Chaos Orb",
        ["CurrencyUpgradeMagicToRare"] = "Regal Orb", ["CurrencyRerollSocketColours"] = "Chromatic Orb",
        ["CurrencyRerollSocketNumbers"] = "Jeweller's Orb", ["CurrencyRerollSocketLinks"] = "Orb of Fusing",
        ["CurrencyConvertToNormal"] = "Orb of Scouring", ["CurrencyPassiveRefund"] = "Orb of Regret",
        ["CurrencyRerollImplicit"] = "Blessed Orb", ["CurrencyModValues"] = "Divine Orb",
        ["CurrencyAddModToRare"] = "Exalted Orb", ["CurrencyVaal"] = "Vaal Orb", ["CurrencyGemQuality"] = "Gemcutter's Prism",
        ["CurrencyArmourQuality"] = "Armourer's Scrap", ["CurrencyWeaponQuality"] = "Blacksmith's Whetstone",
        ["CurrencyFlaskQuality"] = "Glassblower's Bauble", ["CurrencyMapQuality"] = "Cartographer's Chisel",
    };

    private static string CurrencyNameForArt(string art, Dictionary<string, (int Count, string Art)> held)
    {
        string file = System.IO.Path.GetFileNameWithoutExtension(art ?? "");
        foreach (var kv in held)
            if (string.Equals(System.IO.Path.GetFileNameWithoutExtension(kv.Value.Art ?? ""), file, StringComparison.OrdinalIgnoreCase)) return kv.Key;
        if (CurrencyArt.TryGetValue(file, out string known)) return known;
        string w = file.StartsWith("Currency", StringComparison.OrdinalIgnoreCase) ? file.Substring(8) : file;
        return Regex.Replace(w, "(?<=[a-z])(?=[A-Z0-9])", " ");
    }

    // ---- Selling: what the vendor offers ----

    private long _nextOfferPollMs;
    private string _offerSig = "";
    private bool _sellLogged;
    private static readonly GameWord SellTitle = new("Sell", "SellWindowTitle");

    private void PollSellOffer(long now)
    {
        if (now < _nextOfferPollMs) return;
        _nextOfferPollMs = now + 300;
        // The window titled "Sell" (OpenWindows.cs). What you put in stays marked in your bag; an
        // item of the bag that is shown in the window all the same is yours, not the vendor's.
        var sell = WindowSaying(t => SaysWord(t, SellTitle));
        if (sell == null) { _offerSig = ""; return; }
        var server = GetServerData();
        var mine = new HashSet<long>(server == null ? new List<long>() : Slots(server, InventorySlotE.MainInventory1).Select(s => s.Item.Address));
        var names = sell.Items.Where(i => !mine.Contains(i.Address)).GroupBy(i => ItemTitle(i, false))
            .Where(g => g.Key.Length > 0)
            .Select(g => (Count: g.Sum(i => Math.Max(1, Try(() => GetComp<StackComp>(i)?.Size ?? 1, 1))), g.Key))
            .Select(g => g.Count > 1 ? g.Count + " " + g.Key : g.Key).ToList();
        if (!_sellLogged)
        {
            _sellLogged = true;
            PluginLog.Write("Sell window at " + sell.Path + ": " + sell.Items.Count + " items, texts " + string.Join(" | ", sell.Texts.Take(20)));
        }
        string sig = string.Join("|", names);
        if (sig == _offerSig) return;
        bool first = _offerSig.Length == 0 && names.Count == 0;
        _offerSig = sig;
        if (first) return;
        PluginLog.Write("Vendor's offer: " + (sig.Length > 0 ? sig : "nothing") + " (" + sell.Items.Count + " items in the window)");
        Say(names.Count > 0 ? T($"Vendor offers: {string.Join(". ", names)}", $"El vendedor ofrece: {string.Join(". ", names)}")
                            : T("Vendor offers nothing", "El vendedor no ofrece nada"), false);
    }
}
