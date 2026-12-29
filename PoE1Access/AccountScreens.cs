using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ExileCore.PoEMemory;
using static PoE1Access.Loc;

namespace PoE1Access;

// The windows a new player meets before the login and character screens (asked for 29 Dec 2026):
// the terms of use, creating an account, linking an existing one, and unlocking an account.
// They could not be opened when this was written (the account has long been past them), so nothing
// here depends on where a window lies: it is known by the game's own words for it, found in the
// game's ClientStrings table on that day, in the client's language, wherever they are shown.
// NOT TESTED IN THE GAME YET. The first time a window opens, its layout is written to the log
// (never what is typed into it).
//
//   - As a window opens: its title, its explanation, and its buttons.
//   - The terms' document comes from the web as one long text. Other readers skip a text above
//     2000 characters, so it is read here, in parts: tap L3 for the next, double tap for the
//     previous. Moving to a button keeps your place.
//   - A box to type in is said by its label as you land on it. What is typed into the password box
//     is neither spoken nor logged: the box is known by its "Type password here..." hint and its
//     label, from the moment the window opens (UiText.Secret).
public partial class PoE1AccessCore
{
    private sealed class AccountWindow
    {
        public string Key;
        public GameWord Title;
        public GameWord[] About, Buttons, Fields;
        public GameWord[] All => new[] { Title }.Concat(About).Concat(Buttons).Concat(Fields).ToArray();
    }

    private static readonly GameWord PasswordHint = new("Type password here...", "CreateSteamAccountWindowPasswordTextboxEmptyString");
    private static readonly GameWord PasswordLabel = new("Password", "CreateSteamAccountWindowPasswordLabel", "LoginScreenPasswordLabel");

    private static readonly AccountWindow[] AccountWindows =
    {
        new()
        {
            Key = "terms", Title = new("Terms of use", "TermsOfUseWindowTitle"),
            About = new GameWord[] { new("You must agree to the Terms of Use, Privacy Notice and Cookies Notice before you can play Path of Exile. Please read them carefully.", "TermsOfUseWindowDescription") },
            Buttons = new GameWord[] { new("I Agree", "TermsOfUseWindowIAgree"), new("I Disagree", "TermsOfUseWindowIDisagree"), new("Decide later", "TermsOfUseWindowDecideLater") },
            Fields = new GameWord[0],
        },
        new()
        {
            Key = "create", Title = new("Create New Account", "CreateSteamAccountWindowTitleLabel"),
            About = new GameWord[] { new("In order to log in with Steam you must first create a Steam Path of Exile account. Alternatively you can log in by linking an existing Path of Exile account with Steam.", "CreateSteamAccountWindowMessage") },
            Buttons = new GameWord[] { new("Create", "CreateSteamAccountWindowCreateButton"), new("Link Existing Account", "CreateSteamAccountWindowLinkExistingAccount"), new("Link", "CreateSteamAccountWindowLinkButton") },
            Fields = new GameWord[]
            {
                new("Account name", "CreateSteamAccountWindowAccountNameLabel"), new("Type desired account name here...", "CreateSteamAccountWindowAccountNameTextboxEmptyString"),
                new("Type email address here...", "CreateSteamAccountWindowEmailAddressTextboxEmptyString"), PasswordHint,
            },
        },
        new()
        {
            Key = "account", Title = new("Account", "LoginLinkAccountPromptWindowTitle"),
            About = new GameWord[]
            {
                new("In order to log in you must first create a Path of Exile account.", "LoginLinkAccountPromptWindowCreateAccountDescription"),
                new("In order to log in with Steam you must first create a Steam Path of Exile account.", "LoginLinkAccountPromptWindowCreateAccountDescriptionSteam"),
                new("In order to log in with Epic you must first create a Epic Path of Exile account.", "LoginLinkAccountPromptWindowCreateAccountDescriptionEpic"),
                new("In order to log in with Kakao you must first create a Kakao Path of Exile account.", "LoginLinkAccountPromptWindowCreateAccountDescriptionKakao"),
                new("Log in by linking an existing Path of Exile account.", "LoginLinkAccountPromptWindowLinkAccountDescription"),
                new("Log in by linking an existing Path of Exile account with Steam.", "LoginLinkAccountPromptWindowLinkAccountDescriptionSteam"),
                new("Log in by linking an existing Path of Exile account with Epic.", "LoginLinkAccountPromptWindowLinkAccountDescriptionEpic"),
                new("Log in by linking an existing Path of Exile account with Kakao.", "LoginLinkAccountPromptWindowLinkAccountDescriptionKakao"),
            },
            Buttons = new GameWord[] { new("Create Account", "LoginLinkAccountPromptWindowCreateAccountHeader"), new("Link Account", "LoginLinkAccountPromptWindowLinkAccountHeader"), new("Finished", "LoginLinkAccountPromptWindowLinkAccountCompleteButton") },
            Fields = new GameWord[0],
        },
        new()
        {
            Key = "unlock", Title = new("Unlock", "UnlockWindowUnlockButton"),
            About = new GameWord[] { new("Your account has been locked because it was accessed from another location. An unlock code has been sent to your email address. Make sure to check your spam folder if you can't find it.", "UnlockWindowMessage") },
            Buttons = new GameWord[] { new("Resend Email", "UnlockWindowResendEmailButton") },
            Fields = new GameWord[] { new("Enter Unlock Code...", "UnlockWindowCodeTextboxEmptyText") },
        },
    };

    private long _nextAccountPollMs, _accountSinceMs, _accountMissingMs;
    private string _accountOpen = "";
    private List<string> _accountParts = new List<string>();   // the document, in parts
    private int _accountAt;
    private bool _accountNoTextSaid;
    private readonly HashSet<string> _accountLogged = new HashSet<string>();

    private void PollAccountScreens(long now)
    {
        if (now < _nextAccountPollMs) return;
        _nextAccountPollMs = now + 400;
        Element root = UiRoot();
        // The one above it too: some screens keep their windows beside their root (ScreenMessages.cs).
        Element above = root == null ? null : UiText.ParentOf(Mem, root);
        if (above != null && above.Address != 0) root = above;
        ReadAccountScreens(root, now);
    }

    private void ReadAccountScreens(Element root, long now)
    {
        var shown = root == null || root.Address == 0 ? new List<(Element E, string Path, string Text)>() : ShownTexts(root);

        AccountWindow win = null;
        foreach (var w in AccountWindows)
            if (shown.Any(x => w.About.Any(a => SaysWord(x.Text, a)))) { win = w; break; }

        if (win == null)
        {
            // Gone for a second: a window being redrawn is not a window closed.
            if (_accountOpen.Length > 0 && now - _accountMissingMs > 1000)
            {
                PluginLog.Write("Account window closed: " + _accountOpen);
                _accountOpen = "";
                _accountParts = new List<string>();
                UiText.Secret.Clear();
            }
            return;
        }
        _accountMissingMs = now;
        MarkPassword(shown);

        // The part of the screen that holds the window's own words.
        var own = shown.Where(x => win.All.Any(a => SaysWord(x.Text, a))).ToList();
        string home = CommonPath(own.Select(x => x.Path).ToList());
        var inside = shown.Where(x => x.Path == home || x.Path.StartsWith(home + "/")).ToList();

        if (_accountOpen != win.Key)
        {
            _accountOpen = win.Key;
            _accountSinceMs = now;
            _accountParts = new List<string>();
            _accountAt = 0;
            _accountNoTextSaid = false;
            string Shown(GameWord g) => own.Select(x => x.Text).FirstOrDefault(t => SaysWord(t, g));
            var say = new List<string>();
            string title = Shown(win.Title);
            if (title != null && win.Key != "unlock") say.Add(title);
            say.AddRange(win.About.Select(Shown).Where(t => t != null).Distinct());
            var buttons = win.Buttons.Select(Shown).Where(t => t != null).Distinct().ToList();
            if (buttons.Count > 0) say.Add(T($"Buttons: {string.Join(", ", buttons)}", $"Botones: {string.Join(", ", buttons)}"));
            PluginLog.Write("Account window open: " + win.Key + " at " + home + ": " + string.Join(" | ", say));
            LogAccountWindow(win, inside);
            Say(JoinSpeech(say), true);
        }

        if (win.Key == "terms") PollDocument(now, win, inside);

        // Moving to a button empties the shared lines (TooltipCatcher.cs): the document returns,
        // at the part it was on, unless the button has a tooltip of its own.
        if (_accountParts.Count > 0)
        {
            if (ReferenceEquals(_menuTipLines, _accountParts)) _accountAt = _menuTipIndex;
            else if (_menuTipLines.Count == 0) { _menuTipLines = _accountParts; _menuTipIndex = _accountAt; }
        }
    }

    // The document: everything in the window that is not one of its own words. It is fetched from
    // the web, so it can arrive after the window, or grow.
    private void PollDocument(long now, AccountWindow win, List<(Element E, string Path, string Text)> inside)
    {
        var raw = inside.Where(x => !win.All.Any(a => SaysWord(CleanText(x.Text), a)))
            .OrderBy(x => x.Path, PathOrder.Instance).Select(x => x.Text).ToList();
        var parts = DocumentParts(raw);
        int size = parts.Sum(p => p.Length);
        if (size < 200)
        {
            if (!_accountNoTextSaid && _accountParts.Count == 0 && now - _accountSinceMs > 8000)
            {
                _accountNoTextSaid = true;
                PluginLog.Write("Terms of use: no document text found, " + size + " characters");
                Say(T("The mod can not read the document's text here. It is on the Path of Exile website, under Terms of Use.",
                      "El mod no puede leer aquí el texto del documento. Está en el sitio web de Path of Exile, en Términos de uso."), false);
            }
            return;
        }
        int had = _accountParts.Sum(p => p.Length);
        if (size == had && parts.Count == _accountParts.Count) return;
        bool first = _accountParts.Count == 0;
        bool listed = first || ReferenceEquals(_menuTipLines, _accountParts) || _menuTipLines.Count == 0;
        if (first) _accountAt = -1;   // the first tap reads the first part
        _accountParts = parts;
        if (listed) { _menuTipLines = parts; _menuTipIndex = _accountAt; }
        PluginLog.Write("Terms of use: " + parts.Count + " parts, " + size + " characters");
        if (first)
            Say(T($"The document has {parts.Count} parts. Tap L3 for the next, double tap for the previous.",
                  $"El documento tiene {parts.Count} partes. Pulsa L3 para la siguiente, dos veces para la anterior."), false);
    }

    /// <summary>A document's texts as parts to listen to one at a time: its paragraphs, short ones
    /// (a heading) joined to the next, long ones cut at a sentence's end.</summary>
    internal static List<string> DocumentParts(List<string> texts)
    {
        const int Short = 80, Long = 600;
        var parts = new List<string>();
        string held = "";
        foreach (string text in texts)
            foreach (string line in text.Replace("\r", "\n").Split('\n'))
            {
                string p = CleanText(line);
                if (p.Length == 0) continue;
                if (held.Length > 0) p = held + (char.IsLetterOrDigit(held[held.Length - 1]) ? ". " : " ") + p;
                held = "";
                if (p.Length < Short) { held = p; continue; }
                while (p.Length > Long)
                {
                    int cut = -1;
                    foreach (string stop in new[] { ". ", "; ", "。", ", ", " " })
                    {
                        cut = p.LastIndexOf(stop, Long, StringComparison.Ordinal);
                        if (cut >= Short) { cut += stop.Length; break; }
                        cut = -1;
                    }
                    if (cut < 0) cut = Long;
                    parts.Add(p.Substring(0, cut).Trim());
                    p = p.Substring(cut).Trim();
                }
                if (p.Length > 0) parts.Add(p);
            }
        if (held.Length > 0) parts.Add(held);
        return parts;
    }

    // Every shown text on the screen, long ones whole, in the order it is laid out.
    private List<(Element E, string Path, string Text)> ShownTexts(Element root)
    {
        var mem = Mem;
        var found = new List<(Element, string, string)>();
        var stack = new Stack<(Element E, string Path)>();
        stack.Push((root, "root"));
        int visited = 0;
        while (stack.Count > 0 && visited++ < 5000)
        {
            var (e, path) = stack.Pop();
            if (e == null || e.Address == 0 || path != "root" && !Try(() => UiText.VisibleLocal(mem, e), false)) continue;
            string t = UiText.LongText(mem, e);
            if (t.Length > 0) found.Add((e, path, t));
            var kids = Try<IList<Element>>(() => e.Children, null);
            if (kids == null || kids.Count > 3000) continue;
            for (int i = kids.Count - 1; i >= 0; i--) stack.Push((kids[i], path + "/" + i));
        }
        return found;
    }

    // The game's word, whatever its line breaks, tags or controller prompts.
    private bool SaysWord(string text, GameWord word)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 600) return false;
        static string Plain(string s) => new string(CleanText(s).Where(char.IsLetterOrDigit).ToArray());
        string t = Plain(text);
        return t.Length > 0 && WordsFor(word).Any(w => Plain(w).Equals(t, StringComparison.OrdinalIgnoreCase));
    }

    private static string CommonPath(List<string> paths)
    {
        if (paths.Count == 0) return "root";
        var common = paths[0].Split('/').ToList();
        foreach (string p in paths.Skip(1))
        {
            var s = p.Split('/');
            int n = 0;
            while (n < common.Count && n < s.Length && common[n] == s[n]) n++;
            common = common.Take(n).ToList();
        }
        // The words of one element alone: the window is what holds it.
        if (paths.Count == 1 && common.Count > 2) common.RemoveAt(common.Count - 1);
        return common.Count == 0 ? "root" : string.Join("/", common);
    }

    // The password box, found while it is empty by its hint, and by its label. The box is what
    // holds the hint, as long as that holds no other of the window's words.
    private void MarkPassword(List<(Element E, string Path, string Text)> shown)
    {
        var mem = Mem;
        foreach (var x in shown.Where(x => SaysWord(x.Text, PasswordHint)))
        {
            UiText.Secret.Add(x.E.Address);
            string up = x.Path.Substring(0, Math.Max(4, x.Path.LastIndexOf('/')));
            bool alone = !shown.Any(o => o.E.Address != x.E.Address && o.Path.StartsWith(up + "/") && !SaysWord(o.Text, PasswordLabel));
            Element box = alone ? UiText.ParentOf(mem, x.E) : null;
            if (box != null && box.Address != 0) UiText.Secret.Add(box.Address);
        }
        // The label's neighbours, in case the hint is drawn some other way or the box is filled in.
        foreach (var x in shown.Where(x => SaysWord(x.Text, PasswordLabel)))
        {
            Element row = UiText.ParentOf(mem, x.E);
            var kids = row == null ? null : Try<IList<Element>>(() => row.Children, null);
            if (kids == null || kids.Count > 40) continue;
            int at = kids.ToList().FindIndex(k => k.Address == x.E.Address);
            if (at >= 0 && at + 1 < kids.Count) UiText.Secret.Add(kids[at + 1].Address);
        }
    }

    // The window's layout, once each: its own words as they are, anything else only by its length.
    private void LogAccountWindow(AccountWindow win, List<(Element E, string Path, string Text)> inside)
    {
        if (!_accountLogged.Add(win.Key)) return;
        var sb = new StringBuilder("Account window layout (" + win.Key + "):");
        foreach (var x in inside.Take(80))
            sb.Append(" [" + x.Path + " " + UiText.Name(Mem, x.E) + "] " +
                      (win.All.Any(a => SaysWord(x.Text, a)) ? "\"" + CleanText(x.Text) + "\"" : x.Text.Length + " characters") + ";");
        PluginLog.Write(sb.ToString());
    }
}
