using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;

namespace PoE1Access;

// The game's own tooltips (found 26 Dec 2026 with a shop item selected, by searching the game's
// memory for its lines). They are ordinary interface elements with the usual text and shown
// flag, but they are not among anyone's children, so the walk over the menus never meets them:
// the selected element keeps a pointer to its tooltip among its own fields (an item at +0x528),
// and the tooltip's parent is the selected element. So a tooltip is found without a fixed place:
// a pointer in the selected element to a shown element whose parent is that element, and which
// is not one of its children. ExileApi's Tooltip and UIHoverTooltip point elsewhere.
public partial class PoE1AccessCore
{
    private const int LinkScanBytes = 0x800;

    /// <summary>The tooltip shown for an element, or null.</summary>
    private Element LinkedTooltip(Element e)
    {
        if (e == null || e.Address == 0) return null;
        var mem = Mem;
        byte[] b = TextProbe.ReadUpTo(mem, e.Address, LinkScanBytes);
        if (b == null) return null;
        HashSet<long> kids = null;
        var tried = new HashSet<long>();
        for (int o = 0; o + 8 <= b.Length; o += 8)
        {
            long q = BitConverter.ToInt64(b, o);
            if (q < 0x10000 || q > 0x7FFF_FFFF_FFFF || (q & 7) != 0 || q == e.Address || !tried.Add(q)) continue;
            Element t = Try(() => e.GetObject<Element>(q), null);
            if (t == null) continue;
            Element up = Try(() => UiText.ParentOf(mem, t), null);
            if (up == null || up.Address != e.Address) continue;
            kids ??= new HashSet<long>((Try<IList<Element>>(() => e.Children, null) ?? new List<Element>()).Where(k => k != null).Select(k => k.Address));
            if (kids.Contains(q) || !Try(() => UiText.VisibleLocal(mem, t), false)) continue;
            return t;
        }
        return null;
    }

    /// <summary>The lines of the tooltip shown for an element: its own, its parts', or that of the
    /// row or button holding it. Empty when none is shown.</summary>
    private List<string> LinkedTooltipLines(Element e, bool near, out long tip)
    {
        tip = 0;
        var mem = Mem;
        var look = new List<Element> { e };
        if (near && e != null && e.Address != 0)
        {
            var kids = Try<IList<Element>>(() => e.Children, null);
            if (kids != null) look.AddRange(kids.Take(8));
            Element up = Try(() => UiText.ParentOf(mem, e), null);
            if (up != null) look.Add(up);
        }
        foreach (Element x in look)
        {
            Element t = LinkedTooltip(x);
            if (t == null) continue;
            var lines = new List<string>();
            CollectText(t, 10, lines);
            if (lines.Count == 0) continue;
            tip = t.Address;
            return lines;
        }
        return new List<string>();
    }
}
