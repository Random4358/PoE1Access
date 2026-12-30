using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static PoE1Access.Loc;

namespace PoE1Access;

// Path of Building's own pages in the mod's menu, for your character or the build you follow (30 Dec
// 2026: "it needs to have every single option that's available in the native software"): the main
// skill, all the numbers beside its window, the whole Configuration page, the passives, skills
// and gems, items and flasks, level and sets, the Calcs page with what each number is made of, the
// power report, the party, and its own windows (the item editor, crafting, the timeless jewel finder,
// the spectre library) from their controls. The lines come from Path of Building itself
// (PoBCalc\driver.lua), in its own words, so nothing is listed here. What you change is kept: for your character in a file of its own, and it
// also counts when an item or a passive is compared.
public partial class PoE1AccessCore
{
    private PoBSession _pob;
    private volatile string _pobOpenKind;      // what the session has open: "character", "build" or null
    private volatile bool _pobSayWaits;        // the next words do not cut what is being said
    private readonly Dictionary<string, Dictionary<string, string>> _pobNumbers = new Dictionary<string, Dictionary<string, string>>();
    private volatile string _pobMainKey;       // your character's skill, as last calculated

    // From the session's thread to the tick: pages to show, and what is behind a line.
    private volatile Tuple<string, List<PoBSession.Node>, bool> _pobPages;
    private volatile Tuple<string, string, List<PoBSession.Node>> _pobBehind;   // which, its name, its lines
    private volatile string _pobCopy;

    // ---- Asking ----

    /// <summary>Asks Path of Building away from the tick; `work` gives what to say after, or null.</summary>
    private bool AskPoB(string first, Func<PoBSession, string> work)
    {
        string pob = PoBFolder();
        if (pob == null) { Say(T("Path of Building Community is not installed. Install it from its GitHub page, then try again.", "Path of Building Community no está instalado. Instálalo desde su página de GitHub y vuelve a intentarlo."), true); return false; }
        string exe = AppFile(Path.Combine("pobcalc", "PoBCalc.exe"));
        string driver = AppFile(Path.Combine("pobcalc", "driver.lua"));
        if (!File.Exists(exe) || !File.Exists(driver)) { Say(T("The mod's Path of Building helper is missing. Reinstall the mod.", "Falta el ayudante de Path of Building del mod. Reinstala el mod."), true); return false; }
        if (_pobRunning) { Say(T("Path of Building is still calculating.", "Path of Building aún está calculando."), true); return false; }
        _pobRunning = true;
        bool opening = _pob == null || !_pob.Alive;
        if (first != null) Say(opening ? first + " " + T("About ten seconds the first time.", "Unos diez segundos la primera vez.") : first, true);
        Task.Run(() =>
        {
            try
            {
                if (_pob == null || !_pob.Alive) { _pobOpenKind = null; _pob?.Dispose(); _pob = null; _pob = new PoBSession(exe, pob, driver); }
                string text = work(_pob);
                if (text != null) _pobSay = text;
            }
            catch (Exception ex)
            {
                PluginLog.Write("Path of Building failed: " + ex.Message);
                _pobOpenKind = null;
                _pobSay = T($"Path of Building could not calculate: {ex.Message}", $"Path of Building no pudo calcular: {ex.Message}");
            }
            finally { _pobRunning = false; }
        });
        return true;
    }

    private static PoBSession.Answer Good(PoBSession.Answer a) => a.Error == null ? a : throw new Exception(a.Error);

    /// <summary>A build or character opened there, with the choices made in the menu; `how` is
    /// "character", "build" or "quick" (a character's main numbers only).</summary>
    private static PoBSession.Answer OpenInPoB(PoBSession s, string xml, string how, List<KeyValuePair<string, string>> choices)
    {
        string name = Path.Combine(Path.GetTempPath(), "poe1access-pob-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(name + ".xml", xml, new UTF8Encoding(false));
            File.WriteAllLines(name + ".txt", choices.Select(c => c.Key + "\t" + c.Value), new UTF8Encoding(false));
            return Good(s.Ask("open\t" + (name + ".xml\t").Replace('\\', '/') + how + "\t" + (name + ".txt").Replace('\\', '/')));
        }
        finally { foreach (string end in new[] { ".xml", ".txt" }) try { File.Delete(name + end); } catch { } }
    }

    private void ClosePoB()
    {
        var s = _pob;
        _pob = null;
        _pobOpenKind = null;
        s?.Dispose();
    }

    // ---- What you changed ----

    // For your character, these are kept over areas and restarts; the rest (a gem's level, another
    // item) is about the gear of the moment, so it lasts while its pages are open. The build you follow
    // is kept whole, as Path of Building saves it.
    private static readonly string[] KeptChoices = { "cfg:", "flask:", "mods:", "modon:", "party:", "full:", "opt:", "main", "part", "stages", "mines", "minion", "mode" };
    private static bool ChoiceKept(string kind, string id) => kind == "character" && KeptChoices.Any(k => id.StartsWith(k, StringComparison.Ordinal)) && !id.StartsWith("party:code", StringComparison.Ordinal);

    private readonly Dictionary<string, List<KeyValuePair<string, string>>> _pobChoices = new Dictionary<string, List<KeyValuePair<string, string>>>();
    private string _pobChoicesOf;

    private string BuildMark() => _buildXml == null ? "" : _buildXml.Length + "-" + FollowedSpec() + "-" + _buildSkillSet;

    private string ChoicesFile(string kind) => PlanFile(TutorialCharacter() + ".pob");

    private List<KeyValuePair<string, string>> PoBChoices(string kind)
    {
        // Another character, or another build, has its own.
        string of = TutorialCharacter() + "|" + BuildMark();
        if (of != _pobChoicesOf) { _pobChoicesOf = of; _pobChoices.Clear(); }
        if (_pobChoices.TryGetValue(kind, out var list)) return list;
        list = new List<KeyValuePair<string, string>>();
        try
        {
            string f = ChoicesFile(kind);
            if (kind == "character" && File.Exists(f))
                foreach (string l in File.ReadAllLines(f))
                {
                    int tab = l.IndexOf('\t');
                    if (tab > 0) list.Add(new KeyValuePair<string, string>(l.Substring(0, tab), l.Substring(tab + 1)));
                }
        }
        catch { }
        return _pobChoices[kind] = list;
    }

    private static void Remember(List<KeyValuePair<string, string>> list, string id, string value)
    {
        list.RemoveAll(c => c.Key == id);
        if (id == "main" && value.Length == 0) return;
        list.Add(new KeyValuePair<string, string>(id, value));
    }

    private void KeepPoBChoice(string kind, string id, string value)
    {
        if (!ChoiceKept(kind, id)) return;
        Remember(PoBChoices(kind), id, value);
        SavePoBChoices(kind);
    }

    private void SavePoBChoices(string kind)
    {
        if (kind != "character") return;
        try
        {
            string f = ChoicesFile(kind);
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            File.WriteAllLines(f, PoBChoices(kind).Select(c => c.Key + "\t" + c.Value));
        }
        catch { }
    }

    // The pages as Path of Building saved them after the last change: opened again after a comparison
    // took their place, and for the build also the next time.
    private readonly Dictionary<string, string> _pobSaved = new Dictionary<string, string>();
    private const string AsIs = "\n<!--asis-->";

    private void NotePoBSaved(string kind, string xml, string mark)
    {
        lock (_pobSaved) { if (xml == null) _pobSaved.Remove(kind); else _pobSaved[kind] = xml; }
        if (kind != "build") return;
        try
        {
            string f = AppFile("build-pob.xml");
            if (xml == null) File.Delete(f); else File.WriteAllText(f, xml + "\n<!--mark:" + mark + "-->", new UTF8Encoding(false));
        }
        catch { }
    }

    private string PoBSaved(string kind)
    {
        lock (_pobSaved) if (kind != "build" && _pobSaved.TryGetValue(kind, out string x)) return x;
        if (kind != "build") return null;
        try
        {
            string f = AppFile("build-pob.xml"), text = File.Exists(f) ? File.ReadAllText(f) : "";
            return text.EndsWith("<!--mark:" + BuildMark() + "-->", StringComparison.Ordinal) ? text : null;
        }
        catch { return null; }
    }

    // ---- The pages ----

    private MenuItem PoBMenu()
    {
        MenuItem A(string label, string hint, Action act) => new MenuItem { Label = label, Text = hint, StartPractice = act, Describe = () => label };
        string right = T("Move right to open.", "Muévete a la derecha para abrir.");
        return new MenuItem
        {
            Label = T("Path of Building, all its options", "Path of Building, todas sus opciones"),
            Children = new List<MenuItem>
            {
                A(T("Your character", "Tu personaje"), right, () => OpenPoBPages("character")),
                A(T("The build you follow", "La build que sigues"), right, () => OpenPoBPages("build")),
                A(T("How this works", "Cómo funciona"), T("Move right to hear it.", "Muévete a la derecha para oírlo."), () => Say(T(
                    "These are Path of Building's own pages, in its own words. Left and right change an option; keep pressing and numbers go up faster. A moment later you hear what it changed. Where a line says more, move right to hear what the number is made of. Texts, such as custom modifiers or an item, are taken from the clipboard. What you set for your character is kept, and counts when you compare items and passives. Nothing changes in the game.",
                    "Son las páginas de Path of Building, con sus palabras. Izquierda y derecha cambian una opción; si sigues pulsando, los números suben más rápido. Un momento después oyes qué ha cambiado. Donde una línea dice más, muévete a la derecha para oír de qué se compone el número. Los textos, como modificadores propios o un objeto, se toman del portapapeles. Lo que ajustas para tu personaje se guarda y cuenta al comparar objetos y pasivas. Nada cambia en el juego."), true)),
            },
        };
    }

    private string PoBXml(string kind, bool goOn = false)
    {
        string saved = kind == "build" || goOn ? PoBSaved(kind) : null;
        return saved != null ? saved + AsIs : kind == "build" ? FollowedBuildXml() : Try(CharacterXml, null);
    }

    private void OpenPoBPages(string kind)
    {
        if (kind == "build" && (_build == null || _buildXml == null)) { Say(NoBuildText(), true); return; }
        string xml = PoBXml(kind);
        if (xml == null) { Say(T("Enter the game with your character first.", "Entra antes en el juego con tu personaje."), true); return; }
        if (_pobRunning) { Say(T("Path of Building is still calculating.", "Path of Building aún está calculando."), true); return; }
        // Your gear as it is now: what was tried on the last time is over.
        if (kind == "character") NotePoBSaved(kind, null, "");
        var choices = PoBChoices(kind).ToList();
        var game = _gameNumbers;
        AskPoB(T("Opening Path of Building.", "Abriendo Path of Building."), s =>
        {
            var a = OpenInPoB(s, xml, kind, choices);
            TakePoB(kind, a, true);
            string off = kind == "character" && AsYouAre(choices) ? NotAsInGame(a.Numbers, game) : "";
            if (off.Length == 0) return null;
            PluginLog.Write("Path of Building: " + off);
            _pobSayWaits = true;
            return off + ".";
        });
    }

    /// <summary>An answer with pages: its numbers noted, its lines handed to the tick.</summary>
    private void TakePoB(string kind, PoBSession.Answer a, bool show)
    {
        lock (_pobNumbers) _pobNumbers[kind] = a.Numbers;
        if (kind == "character" && a.Numbers.TryGetValue("MainKey", out string key)) _pobMainKey = key;
        _pobOpenKind = kind;
        _pobPages = Tuple.Create(kind, a.Nodes, show);
    }

    private Dictionary<string, string> NumbersOf(string kind) { lock (_pobNumbers) return _pobNumbers.TryGetValue(kind, out var n) ? n : null; }

    // The lists shown, kept as they are when their lines are made again, so the menu stays where it is.
    private readonly Dictionary<string, List<MenuItem>> _pobLists = new Dictionary<string, List<MenuItem>>();

    private List<MenuItem> PoBList(string key) => _pobLists.TryGetValue(key, out var l) ? l : _pobLists[key] = new List<MenuItem>();

    /// <summary>The tick's part: pages and answers that have come, and changes waiting to be sent.</summary>
    private void PollPoBPages(long now)
    {
        var pages = _pobPages;
        if (pages != null)
        {
            _pobPages = null;
            string window = FillPoBPages(pages.Item1, pages.Item2);
            if (window != null && MenuOpen && _menuStack.Any(m => m.Items == PoBList(pages.Item1 + ":")))
            {
                // One of its windows has come up: into it.
                _menuStack.Add((PoBList(pages.Item1 + ":" + window), 0));
                _pobSay = null;
                Say(PoBList(pages.Item1 + ":").First(i => i.Id == window).Label + ". " + DescribeMenuItem(), true);
            }
            else if (_pobLeft && MenuOpen) { _pobSay = null; Say(DescribeMenuItem(), true); }
            _pobLeft = false;
            if (pages.Item3 && MenuOpen)
            {
                var root = PoBList(pages.Item1 + ":");
                // Opened again while its pages are shown: back to the first of them.
                int shown = _menuStack.FindIndex(m => m.Items == root);
                if (shown >= 0) _menuStack.RemoveRange(shown, _menuStack.Count - shown);
                _menuStack.Add((root, 0));
                var n = NumbersOf(pages.Item1);
                Say(PoBHead(n) + " " + DescribeMenuItem(), true);
            }
        }
        var behind = _pobBehind;
        if (behind != null)
        {
            _pobBehind = null;
            if (MenuOpen)
            {
                var list = behind.Item3.Select(x => PoBItem(behind.Item1, x)).ToList();
                _menuStack.Add((list, 0));
                Say(behind.Item2 + ". " + DescribeMenuItem(), true);
            }
        }
        string copy = _pobCopy;
        if (copy != null)
        {
            _pobCopy = null;
            Say(SetClipboardText(copy) ? T("Copied to the clipboard.", "Copiado al portapapeles.") : T("It could not be copied.", "No se pudo copiar."), false);
        }
        if (_pobToSet.Count > 0 && now >= _pobSetAtMs && !_pobRunning) SendPoBChanges();
        // Left alone, it is closed: it takes memory.
        if (_pob != null && !_pobRunning && !MenuOpen && DateTime.UtcNow - _pob.LastUse > TimeSpan.FromMinutes(10)) Task.Run(ClosePoB);
    }

    private static string PoBHead(Dictionary<string, string> n)
    {
        if (n == null) return "";
        string damage = DamageWords(n);
        return damage.Length == 0 ? "" : damage + ".";
    }

    /// <summary>The pages made again; the window of Path of Building's that has just come up, or null.</summary>
    private string FillPoBPages(string kind, List<PoBSession.Node> nodes)
    {
        var windows = new[] { "m-window", "m-edit" };
        string Which(string w) => nodes.Where(n => n.Id == w).Select(n => w == "m-edit" ? "" : n.Label).FirstOrDefault();
        var old = windows.ToDictionary(w => w, w => _pobWindow.TryGetValue(kind + w, out string o) ? o : null);
        foreach (string w in windows) _pobWindow[kind + w] = Which(w);
        string came = windows.FirstOrDefault(w => Which(w) != null && Which(w) != old[w]);
        // A window that is gone, or has given way to another, is left.
        foreach (string w in windows)
            if (old[w] != null && old[w] != Which(w))
            {
                int shown = _menuStack.FindIndex(m => m.Items == PoBList(kind + ":" + w));
                if (shown > 0) { _menuStack.RemoveRange(shown, _menuStack.Count - shown); _pobLeft = true; }
            }
        // The lines the menu is on now, to be on them again after.
        var at = _menuStack.Select(m => m.Index < m.Items.Count ? m.Items[m.Index].Id : null).ToList();
        foreach (var kv in _pobLists) if (kv.Key.StartsWith(kind + ":", StringComparison.Ordinal)) kv.Value.Clear();
        var parents = new List<string> { "" };
        foreach (var node in nodes)
        {
            if (node.Depth < 1) continue;
            while (parents.Count > node.Depth) parents.RemoveAt(parents.Count - 1);
            var item = PoBItem(kind, node);
            PoBList(kind + ":" + parents[^1]).Add(item);
            if (node.Kind == "menu") { parents.Add(node.Id); item.Children = PoBList(kind + ":" + node.Id); }
        }
        var root = PoBList(kind + ":");
        string undo = T("Undo everything you changed here", "Deshacer todo lo que has cambiado aquí");
        root.Add(new MenuItem { Id = "undo", Label = undo, Describe = () => undo, Text = T("Move right.", "Muévete a la derecha."), StartPractice = () => UndoPoBChoices(kind) });
        foreach (var kv in _pobLists)
            if (kv.Key.StartsWith(kind + ":", StringComparison.Ordinal) && kv.Value.Count == 0)
                kv.Value.Add(new MenuItem { Label = "", Describe = () => T("Nothing here", "Nada aquí") });
        for (int i = 0; i < _menuStack.Count; i++)
        {
            var (items, index) = _menuStack[i];
            int same = at[i] == null ? -1 : items.FindIndex(x => x.Id == at[i]);
            _menuStack[i] = (items, same >= 0 ? same : Math.Max(0, Math.Min(items.Count - 1, index)));
        }
        return came;
    }

    private readonly Dictionary<string, string> _pobWindow = new Dictionary<string, string>();   // the title of each shown
    private bool _pobLeft;   // the menu went back by itself: where it is now is said

    private MenuItem PoBItem(string kind, PoBSession.Node n)
    {
        var item = new MenuItem { Id = n.Id, Label = PoBLabel(n.Id, n.Label) };
        if (n.Kind == "menu") { if (n.Value.Length > 0) item.Label += ", " + n.Value; return item; }
        item.Text = n.Tip.Length > 0 ? n.Tip.TrimEnd('.') + "." : null;
        item.Describe = () => PoBSaid(item.Label, n);
        if (n.Kind == "more") item.StartPractice = () => ShowBehind(kind, n, item.Label);
        else if (n.Kind == "do") item.StartPractice = () => { Say(item.Label, true); QueuePoB(kind, n.Id, "1", 0); };
        else if (n.Kind == "paste") item.StartPractice = () => PastePoB(kind, n);
        else if (n.Kind != "info") item.Turn = dx => TurnPoB(kind, item, n, dx);
        return item;
    }

    // The pages are in Path of Building's words, which are only English; its names too in the mod's language.
    private static string PoBLabel(string id, string label) => id switch
    {
        "m-main" or "main" => T("Main skill", "Habilidad principal"),
        "m-stats" => T("Damage and defences", "Daño y defensas"),
        "m-config" => T("Configuration", "Configuración"),
        "m-passives" => T("Passives", "Pasivas"),
        "m-gems" => T("Skills and gems", "Habilidades y gemas"),
        "m-items" => T("Items and flasks", "Objetos y frascos"),
        "m-tree" => T("Level, tree and sets", "Nivel, árbol y conjuntos"),
        "m-calcs" => T("Calculations", "Cálculos"),
        "m-power" => T("Power report: the best passives for a number", "Informe de poder: las mejores pasivas para un número"),
        "m-full" => T("Skills counted in Full DPS", "Habilidades que cuentan en Full DPS"),
        "m-notes" => T("Notes", "Notas"),
        "m-compare" => T("Compare with another build", "Comparar con otra build"),
        "m-share" => T("Import, export and general settings", "Importar, exportar y ajustes generales"),
        "m-find" => T("Search all these pages", "Buscar en todas estas páginas"),
        "m-party" => T("Party: what others give you", "Grupo: lo que te dan otros"),
        _ => label,
    };

    private static string PoBSaid(string label, PoBSession.Node n)
    {
        string value = n.Kind switch
        {
            "check" => n.Value == "1" ? T("on", "activado") : T("off", "desactivado"),
            "list" => n.Choices.Where(c => c.Value == n.Value).Select(c => c.Words).FirstOrDefault() ?? n.Value,
            "number" or "integer" => n.Value.Length == 0 ? T("not set", "sin fijar") : n.Value.StartsWith(ByItself, StringComparison.Ordinal) ? T($"{n.Value.Substring(ByItself.Length)} by itself", $"{n.Value.Substring(ByItself.Length)} por sí solo") : n.Value,
            "paste" => n.Value.Length == 0 ? T("empty. Move right to take the clipboard's text", "vacío. Muévete a la derecha para tomar el texto del portapapeles") : n.Value,
            "do" => n.Value.Length > 0 ? n.Value + ", " + T("move right", "muévete a la derecha") : T("move right", "muévete a la derecha"),
            "more" => n.Value.Length > 0 ? n.Value + ", " + T("more", "más") : T("move right", "muévete a la derecha"),
            _ => n.Value,
        };
        return value.Length == 0 ? label : label.Length == 0 ? value : label + ": " + value;
    }

    // ---- Changing an option ----

    private const string ByItself = "by itself ";
    private readonly List<(string Kind, string Id, string Value)> _pobToSet = new List<(string, string, string)>();
    private long _pobSetAtMs, _pobTurnMs = -100000;
    private int _pobTurns, _pobTurnDx;

    /// <summary>The value one press further, and whether it was the end. Numbers go in ones, then in
    /// tens, hundreds and thousands while you keep pressing; below nothing is "not set".</summary>
    private static string TurnedValue(PoBSession.Node n, int dx, int presses, out bool edge)
    {
        edge = false;
        if (n.Kind == "check") return n.Value == "1" ? "0" : "1";
        if (n.Kind == "list")
        {
            // Long lists go faster while you keep pressing.
            int jump = n.Choices.Count < 30 || presses < 8 ? 1 : presses < 20 ? 5 : 25;
            int i = n.Choices.FindIndex(c => c.Value == n.Value), to = Math.Max(0, Math.Min(n.Choices.Count - 1, i + dx * jump));
            edge = to == i;
            return n.Choices[to].Value;
        }
        int step = presses < 8 ? 1 : presses < 16 ? 10 : presses < 26 ? 100 : 1000;
        bool own = n.Value.StartsWith(ByItself, StringComparison.Ordinal);
        string text = own ? n.Value.Substring(ByItself.Length) : n.Value;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
        {
            if (dx < 0 && n.Kind != "integer") { edge = true; return ""; }
            v = dx > 0 ? -1 : 0;
            step = 1;
        }
        else if (own && dx < 0 && v <= 0) { edge = true; return ""; }
        if (n.Kind != "integer" && v <= 0 && dx < 0) return "";
        v += dx * step;
        if (n.Kind != "integer" && v < 0) v = 0;
        return v.ToString("0.####", CultureInfo.InvariantCulture);
    }

    private void TurnPoB(string kind, MenuItem item, PoBSession.Node n, int dx)
    {
        long now = _clock.ElapsedMilliseconds;
        _pobTurns = now - _pobTurnMs < 700 && _pobTurnDx == dx ? _pobTurns + 1 : 0;
        _pobTurnMs = now;
        _pobTurnDx = dx;
        string to = TurnedValue(n, dx, _pobTurns, out bool edge);
        n.Value = to;
        Say(PoBSaid("", n) + (edge ? (dx > 0 ? T(", last", ", último") : T(", first", ", primero")) : ""), true);
        if (!edge) QueuePoB(kind, n.Id, to, 700);
    }

    private void QueuePoB(string kind, string id, string value, int waitMs)
    {
        _pobToSet.RemoveAll(x => x.Kind == kind && x.Id == id);
        _pobToSet.Add((kind, id, value));
        _pobSetAtMs = _clock.ElapsedMilliseconds + waitMs;
    }

    private void PastePoB(string kind, PoBSession.Node n)
    {
        string text = (ClipboardText() ?? "").Trim();
        if (text.Length == 0) { Say(T("The clipboard has no text.", "El portapapeles no tiene texto."), true); return; }
        Say(T($"Taken: {(text.Length > 120 ? text.Substring(0, 120) : text)}", $"Tomado: {(text.Length > 120 ? text.Substring(0, 120) : text)}"), true);
        QueuePoB(kind, n.Id, text.Replace("\r", "").Replace("\t", " ").Replace("\n", "\\n"), 0);
    }

    private void SendPoBChanges()
    {
        string kind = _pobToSet[0].Kind;
        var sets = _pobToSet.Where(x => x.Kind == kind).ToList();
        _pobToSet.RemoveAll(x => x.Kind == kind);
        // What was open before a comparison took its place is opened again, with every choice.
        bool open = _pobOpenKind == kind;
        string xml = open ? null : PoBXml(kind, true);
        if (!open && xml == null) return;
        var before = PoBChoices(kind).ToList();
        foreach (var (_, id, value) in sets) if (!EnemySetting(kind, id, value)) KeepPoBChoice(kind, id, value);
        string mark = BuildMark();
        var choices = PoBChoices(kind).ToList();
        var was = NumbersOf(kind);
        _pobSayWaits = true;
        AskPoB(null, s =>
        {
            PoBSession.Answer a = null;
            string bad = null;
            if (!open) a = OpenInPoB(s, xml, kind, new List<KeyValuePair<string, string>>());
            foreach (var (_, id, value) in sets)
            {
                var one = s.Ask("set\t" + id + "\t" + value, 180000);
                if (one.Numbers.TryGetValue("copy", out string copy)) _pobCopy = copy.Replace("\\n", "\n");
                if (one.Error == null) a = one;
                else { bad = one.Error; choices.RemoveAll(c => c.Key == id && c.Value == value); }
            }
            if (a != null) SaveOpenPoB(s, kind, mark);
            if (bad != null)
            {
                PluginLog.Write("Path of Building option refused: " + bad);
                _pobRefused = Tuple.Create(kind, before.Concat(choices.Where(c => !before.Contains(c))).ToList());
            }
            if (a != null) TakePoB(kind, a, false);
            if (bad != null) return T($"Not possible: {bad}", $"No es posible: {bad}");
            return was == null ? PoBHead(a.Numbers) : DeltaWords(was, a.Numbers);
        });
    }

    private void SaveOpenPoB(PoBSession s, string kind, string mark)
    {
        string f = Path.Combine(Path.GetTempPath(), "poe1access-pob-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            if (s.Ask("save\t" + f.Replace('\\', '/')).Error == null) NotePoBSaved(kind, File.ReadAllText(f), mark);
        }
        catch (Exception ex) { PluginLog.Write("Path of Building's pages were not saved: " + ex.Message); }
        finally { try { File.Delete(f); } catch { } }
    }

    private volatile Tuple<string, List<KeyValuePair<string, string>>> _pobRefused;

    // The enemy your character is calculated against is a setting of the mod already (Build crafting):
    // one place for each, whichever menu changed it.
    private bool EnemySetting(string kind, string id, string value)
    {
        if (kind != "character") return false;
        if (id == "cfg:enemyIsBoss") Settings.PoBEnemyBoss.Value = value switch { "Boss" => 1, "Pinnacle" => 2, "Uber" => 3, _ => 0 };
        else if (id == "cfg:conditionEnemyRareOrUnique") Settings.PoBEnemyRareOrUnique.Value = value == "1";
        else if (id == "cfg:enemyLevel") Settings.PoBEnemyLevel.Value = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? (int)Math.Max(Settings.PoBEnemyLevel.Min, Math.Min(Settings.PoBEnemyLevel.Max, v)) : 0;
        else return false;
        KeepSettings();
        return true;
    }

    private void UndoPoBChoices(string kind)
    {
        PoBChoices(kind).Clear();
        SavePoBChoices(kind);
        NotePoBSaved(kind, null, "");
        string xml = PoBXml(kind);
        if (xml == null) return;
        AskPoB(T("Undoing your changes.", "Deshaciendo tus cambios."), s =>
        {
            var a = OpenInPoB(s, xml, kind, new List<KeyValuePair<string, string>>());
            TakePoB(kind, a, false);
            return T("Undone.", "Deshecho.") + " " + PoBHead(a.Numbers);
        });
    }

    private void ShowBehind(string kind, PoBSession.Node n, string label)
    {
        bool power = n.Id.StartsWith("power:", StringComparison.Ordinal);
        if (_pobOpenKind != kind)
        {
            // A comparison took its place: the pages first, then ask again.
            string xml = PoBXml(kind, true);
            if (xml != null) AskPoB(T("Opening Path of Building.", "Abriendo Path of Building."), s =>
            {
                TakePoB(kind, OpenInPoB(s, xml, kind, new List<KeyValuePair<string, string>>()), false);
                _pobBehind = Tuple.Create(kind, label, Good(s.Ask("more\t" + n.Id, 180000)).Nodes);
                return null;
            });
            return;
        }
        AskPoB(power ? T("Working out every passive near yours. It can take 20 seconds.", "Calculando cada pasiva cercana a las tuyas. Puede tardar 20 segundos.") : null, s =>
        {
            var a = Good(s.Ask("more\t" + n.Id, 180000));
            _pobBehind = Tuple.Create(kind, label, a.Nodes);
            return null;
        });
    }
}
