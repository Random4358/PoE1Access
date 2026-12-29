using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ExileCore.PoEMemory;
using ExileCore.PoEMemory.MemoryObjects;
using StackComp = ExileCore.PoEMemory.Components.Stack;
using static PoE1Access.Loc;

namespace PoE1Access;

// Selling to a vendor (and trading with a player: the same window). You mark items in your bag,
// the vendor's offer for all of them changes, and one button accepts it. On screen it is two
// grids, "Nessa's Offer" and "Your Offer"; with the mod until 29 Dec 2026 you heard only your bag
// and "More actions: B: Remove", since the window was looked for by the title "Sell", which it
// keeps hidden with a controller.
//
// Said now: who you sell to and how, as it opens; each item put in or taken out, with what the
// vendor offers for all of it; "in the sale" on a bag item that is in it; that nothing was sold when it
// is closed so. Hold L3 and push the right stick down for the whole sale.
//
// The window: the part holding the text "Your Offer" (seen 29 Dec 2026) has the vendor's grid
// first, yours second, then the two titles.
public partial class PoE1AccessCore
{
    private static readonly GameWord YourOfferWord = new("Your Offer", "TradeWindowYourOffer");
    private static readonly GameWord OtherOfferWord = new("{0}'s Offer", "TradeWindowOtherOffer");
    private static readonly GameWord SellTitle = new("Sell", "SellWindowTitle");

    private sealed class SaleNow
    {
        public string Title = "", Who = "";   // "Nessa's Offer", "Nessa"
        public bool Vendor;                   // not a player
        public List<string> Give = new List<string>(), Get = new List<string>();
        public string Sig => string.Join("|", Give) + " > " + string.Join("|", Get);
    }

    private SaleNow _sale;                    // the sale as last said; null when no such window is open
    private string _saleSigLast = "", _saleGridsLogged = "";
    private long _nextSalePollMs, _saleSeenMs = -100000, _soldMs = -100000, _saleClosedMs;
    private bool _saleLeftUnsold;
    private int _saleHowGiven;

    /// <summary>The window's part that holds both grids; null when it is not a sale or trade.</summary>
    private Element SalePart(OpenWindow w)
    {
        var mine = w.Lines.FirstOrDefault(l => SaysWord(l.Text, YourOfferWord));
        return mine.E == null ? null : UiText.ParentOf(Mem, mine.E);
    }

    private OpenWindow SaleWindow() => OpenWindows().FirstOrDefault(w => SalePart(w) != null);

    private SaleNow ReadSale(OpenWindow w)
    {
        Element part = SalePart(w);
        var kids = part == null ? null : Try<IList<Element>>(() => part.Children, null);
        if (kids == null || kids.Count < 3) return null;
        var sale = new SaleNow();
        // The other title: beside yours, of the same part.
        foreach (Element k in kids)
        {
            string t = CleanText(UiText.Text(Mem, k));
            if (t.Length > 0 && !SaysWord(t, YourOfferWord)) { sale.Title = t; break; }
        }
        sale.Who = OfferedBy(sale.Title, WordsFor(OtherOfferWord));
        // The vendor's window keeps its title "Sell", hidden.
        Element up = UiText.ParentOf(Mem, part);
        sale.Vendor = up != null && Numbered(up).Any(a => SaysWord(UiText.Text(Mem, a.E), SellTitle) || Numbered(a.E).Any(b => SaysWord(UiText.Text(Mem, b.E), SellTitle)));
        var get = ReadWindow(kids[0], "", "").Items;
        var give = ReadWindow(kids[1], "", "").Items;
        // How the grids hold their items, for the log.
        string Grid(Element g, int items) => items + " items of " + string.Join(",", Numbered(g).Select(k => (UiText.VisibleLocal(Mem, k.E) ? "" : "-") + Try(() => UiText.TypeOf(Mem, k.E).ToString(), "?") + "/" + Try(() => k.E.ChildCount, 0L)));
        string grids = "theirs " + Grid(kids[0], get.Count) + "; yours " + Grid(kids[1], give.Count);
        if (grids != _saleGridsLogged) { _saleGridsLogged = grids; PluginLog.Write("Sale grids: " + (grids.Length > 400 ? grids.Substring(0, 400) : grids)); }
        sale.Get = Counted(get);
        sale.Give = give.Select(i => SaleName(i, StackOf(i))).ToList();
        return sale;
    }

    /// <summary>"Nessa's Offer" -> "Nessa", by the game's own pattern; the title itself when it does not fit.</summary>
    private static string OfferedBy(string title, IEnumerable<string> patterns)
    {
        foreach (string p in patterns)
        {
            int at = p.IndexOf("{0}", StringComparison.Ordinal);
            if (at < 0) continue;
            string before = p.Substring(0, at), after = p.Substring(at + 3);
            if (title.Length > before.Length + after.Length && title.StartsWith(before, StringComparison.OrdinalIgnoreCase) && title.EndsWith(after, StringComparison.OrdinalIgnoreCase))
                return title.Substring(before.Length, title.Length - before.Length - after.Length);
        }
        return title;
    }

    private string SaleName(Entity item, int count)
    {
        string name = NameOnly(ItemTitle(item, false));
        return count > 1 ? count + " " + name : name;
    }

    private List<string> Counted(List<Entity> items) =>
        items.GroupBy(i => NameOnly(ItemTitle(i, false))).Where(g => g.Key.Length > 0)
             .Select(g => (Count: g.Sum(StackOf), g.Key)).Select(g => g.Count > 1 ? g.Count + " " + g.Key : g.Key).ToList();

    private void PollSellOffer(long now)
    {
        if (now < _nextSalePollMs) return;
        _nextSalePollMs = now + 150;
        var w = SaleWindow();
        var sale = w == null ? null : ReadSale(w);
        if (sale == null)
        {
            if (_sale != null && now - _saleSeenMs > 500)
            {
                _saleLeftUnsold = _sale.Vendor && _sale.Give.Count > 0;
                _saleClosedMs = now;
                _sale = null;
            }
            // What was sold is said by the bag (BagChanges.cs); without that, that nothing was.
            if (_saleLeftUnsold && now - _saleClosedMs > 1500)
            {
                _saleLeftUnsold = false;
                if (now - _soldMs > 5000) Say(T("Nothing sold", "Nada vendido"), false);
            }
            return;
        }
        _saleSeenMs = now;
        _saleLeftUnsold = false;
        if (_sale == null)
        {
            _sale = sale;
            _saleSigLast = sale.Sig;
            _saleCells.Clear();
            PluginLog.Write("Sale opened: " + sale.Title + " (" + sale.Who + ", " + (sale.Vendor ? "vendor" : "player") + ") at " + w.FullPath);
            string text = sale.Vendor ? T($"Selling to {sale.Who}", $"Vendiendo a {sale.Who}") : T($"Trading with {sale.Who}", $"Comerciando con {sale.Who}");
            if (sale.Give.Count > 0 || sale.Get.Count > 0) text += ". " + SaleSummary(sale);
            if (sale.Vendor && _saleHowGiven++ < 2)
            {
                string family = _legendNow.Any(l => l.StartsWith(GlyphWord("button4", "DualSense") + ":", StringComparison.Ordinal)) ? "DualSense" : "";
                string put = GlyphWord("button1", family), take = GlyphWord("button3", family), sell = GlyphWord("button4", family);
                text += ". " + T($"On an item in your bag, {put} puts it in the sale and {take} takes it out. {sell} sells everything you put in",
                                 $"En un objeto de tu bolsa, {put} lo pone en la venta y {take} lo saca. {sell} vende todo lo que pusiste");
            }
            // The selected item is read after it, not over it.
            Say(text, true);
            _holdUntilMs = _clock.ElapsedMilliseconds + 1500;
            _lastHoverSpoken = "";
            return;
        }
        // Said once it has looked the same twice: the vendor's offer follows your item.
        string sig = sale.Sig;
        bool same = sig == _saleSigLast;
        _saleSigLast = sig;
        if (!same || sig == _sale.Sig) return;
        string news = SaleNews(_sale.Give, sale.Give, sale.Title, sale.Get);
        SaleCells(_saleCells, _bagCell, _sale.Give, sale.Give);
        _sale = sale;
        PluginLog.Write("Sale: " + sig + " (cells " + string.Join(", ", _saleCells.Select(c => c.Name + " " + c.Col + "/" + c.Row)) + ")");
        Say(news, true);
    }

    /// <summary>What went in or out, how many are in when more than one, and the offer for them.</summary>
    private static string SaleNews(List<string> was, List<string> give, string title, List<string> get)
    {
        var parts = new List<string>();
        var added = give.ToList(); foreach (string x in was) added.Remove(x);
        var gone = was.ToList(); foreach (string x in give) gone.Remove(x);
        if (added.Count > 0) { string names = string.Join(", ", added); parts.Add(T($"In: {names}", $"Dentro: {names}")); }
        if (gone.Count > 0) { string names = string.Join(", ", gone); parts.Add(T($"Out: {names}", $"Fuera: {names}")); }
        parts.Add(OfferText(title, get));
        int n = give.Count;
        if (n > 1) parts.Add(T($"{n} items in the sale", $"{n} objetos en la venta"));
        return string.Join(". ", parts);
    }

    private static string OfferText(string title, List<string> get) =>
        title + ": " + (get.Count > 0 ? string.Join(", ", get) : T("nothing", "nada"));

    private static string SaleSummary(SaleNow s) =>
        (s.Give.Count == 0 ? T("Nothing in the sale", "Nada en la venta")
                           : T($"In the sale: {string.Join(", ", s.Give)}", $"En la venta: {string.Join(", ", s.Give)}")) + ". " + OfferText(s.Title, s.Get);

    private static string InSaleWords => ", " + T("in the sale", "en la venta");

    // The window holds copies of your items, at addresses of their own (29 Dec 2026), so a bag item
    // in the sale is known by its cell: the one selected when its name came into the sale.
    private readonly List<(string Name, int Col, int Row)> _saleCells = new List<(string, int, int)>();
    private (string Name, int Col, int Row) _bagCell;   // the bag item last selected

    /// <summary>Keeps the cells in step with the sale: the item selected is the one put in or taken out.</summary>
    private static void SaleCells(List<(string Name, int Col, int Row)> cells, (string Name, int Col, int Row) selected, List<string> was, List<string> give)
    {
        var added = give.ToList(); foreach (string x in was) added.Remove(x);
        var gone = was.ToList(); foreach (string x in give) gone.Remove(x);
        foreach (string x in added) if (x == selected.Name && !cells.Contains(selected)) cells.Add(selected);
        foreach (string x in gone)
            if (!(x == selected.Name && cells.Remove(selected)))
            {
                int i = cells.FindIndex(c => c.Name == x);
                if (i >= 0) cells.RemoveAt(i);
            }
    }

    /// <summary>A bag item that is in the open sale.</summary>
    private bool InSale(Entity item, int col, int row) => _sale != null && _saleCells.Contains((SaleName(item, StackOf(item)), col, row));
}
