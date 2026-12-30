using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;
using static PoE1Access.Loc;
using BaseComp = ExileCore.PoEMemory.Components.Base;
using GemComp = ExileCore.PoEMemory.Components.SkillGem;
using ModsComp = ExileCore.PoEMemory.Components.Mods;
using QualityComp = ExileCore.PoEMemory.Components.Quality;
using SocketsComp = ExileCore.PoEMemory.Components.Sockets;

namespace PoE1Access;

// Path of Building's own numbers, said: the followed build's (from its build code) or your
// character's (described to Path of Building from the game: class, level, passives, worn gear
// with its modifiers, and socketed gems). Path of Building Community must be installed; its
// calculations run without its window in app\pobcalc\PoBCalc.exe (PoBSession.cs), while you play.
// Its pages, with every option, are in PoBPages.cs. Your character's numbers are close, not exact:
// jewels, the bandits and the pantheon are not read; the last two, charges and all else about the
// moment are set on the Configuration page.
public partial class PoE1AccessCore
{
    private volatile string _pobSay;
    private volatile bool _pobRunning;
    private Dictionary<string, string> _pobBuildResult;
    private string _pobBuildResultOf;
    private string _buildXml;

    // Where Path of Building Community is installed: where its installer recorded it in the
    // registry (its uninstall entry), else the usual folders. Not found inside Exile API on
    // 28 Nov 2026 although installed in AppData\Roaming, so every place is tried and, when none
    // holds it, each is written to the log.
    private static string PoBFolder()
    {
        var tried = new List<string>();
        string folderOnly = null;
        foreach (string d in PoBFolderCandidates())
        {
            if (string.IsNullOrWhiteSpace(d) || tried.Any(t => t.StartsWith(d + " ", StringComparison.Ordinal))) continue;
            // Each check is written down: inside Exile API the files were not seen on 28 Nov 2026
            // although they were there, so what each check gave is kept for the log.
            string what;
            try
            {
                bool dir = Directory.Exists(d);
                bool launch = File.Exists(Path.Combine(d, "Launch.lua"));
                bool lua = File.Exists(Path.Combine(d, "lua51.dll"));
                int files = -1;
                string listErr = "";
                if (dir) { try { files = Directory.GetFiles(d).Length; } catch (Exception ex) { listErr = " list error: " + ex.Message; } }
                what = $"folder={dir} Launch.lua={launch} lua51.dll={lua} files={files}{listErr}";
                if (launch && lua) return d;
                // The folder is there, and Path of Building's own files list in it: worth trying,
                // the helper reports what goes wrong.
                if (dir && folderOnly == null && (files > 0 || listErr.Length > 0)) folderOnly = d;
            }
            catch (Exception ex) { what = "error: " + ex.Message; }
            tried.Add(d + " (" + what + ")");
        }
        PluginLog.Write("Path of Building checks: " + string.Join(" | ", tried) + (folderOnly != null ? "; trying " + folderOnly : ""));
        if (folderOnly == null) LogWhatThisProcessSees();
        return folderOnly;
    }

    // What this process can see of the user's folders, to learn why an installed Path of Building
    // is not found from inside Exile API (28 Nov 2026: its folder "does not exist" there).
    private static bool _sightLogged;
    private static void LogWhatThisProcessSees()
    {
        if (_sightLogged) return;
        _sightLogged = true;
        var parts = new List<string>();
        void Add(string name, Func<string> f) { try { parts.Add(name + "=" + f()); } catch (Exception ex) { parts.Add(name + " error " + ex.GetType().Name + ": " + ex.Message); } }
        string appData = "";
        try { appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); } catch { }
        Add("user", () => Environment.UserDomainName + "\\" + Environment.UserName);
        Add("admin", () => new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator).ToString());
        Add("process", () => Environment.ProcessPath ?? "?");
        Add("appdata", () => appData + " exists " + Directory.Exists(appData));
        Add("profile", () => { string pr = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); return pr + " exists " + Directory.Exists(pr); });
        Add("appdata folders", () => string.Join(", ", Directory.GetDirectories(appData).Select(Path.GetFileName).Take(60)));
        Add("downloads", () => Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")).ToString());
        PluginLog.Write("Path of Building: what this process sees: " + string.Join(" | ", parts));
    }

    private static IEnumerable<string> PoBFolderCandidates()
    {
        foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            string loc = null;
            try
            {
                using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Path of Building Community");
                loc = (key?.GetValue("InstallLocation") as string)?.Trim().Trim('"');
                if (string.IsNullOrEmpty(loc)) loc = Path.GetDirectoryName((key?.GetValue("UninstallString") as string)?.Trim().Trim('"') ?? "");
            }
            catch { }
            if (!string.IsNullOrEmpty(loc)) yield return loc;
        }
        string Safe(Func<string> f) { try { return f() ?? ""; } catch { return ""; } }
        string appData = Safe(() => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        string envAppData = Safe(() => Environment.GetEnvironmentVariable("APPDATA"));
        string profile = Safe(() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (appData.Length > 0) yield return Path.Combine(appData, "Path of Building Community");
        if (envAppData.Length > 0) yield return Path.Combine(envAppData, "Path of Building Community");
        if (profile.Length > 0) yield return Path.Combine(profile, "AppData", "Roaming", "Path of Building Community");
        string local = Safe(() => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        if (local.Length > 0) yield return Path.Combine(local, "Programs", "Path of Building Community");
        string pf = Safe(() => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        if (pf.Length > 0) yield return Path.Combine(pf, "Path of Building Community");
    }

    /// <summary>The followed build with the tree and skill set followed, not only the ones it was
    /// saved on, and which skill it is about: its author's pick on the set it was saved on, else the
    /// one the set is named after.</summary>
    private string FollowedBuildXml()
    {
        if (_build == null || _buildXml == null) return null;
        string xml = _buildXml;
        bool saved = _buildSkillSet == _build.ActiveSkillSet;
        try
        {
            var doc = XDocument.Parse(_buildXml);
            var tree = doc.Root?.Element("Tree");
            int spec = FollowedSpec();
            if (tree != null && spec >= 0) tree.SetAttributeValue("activeSpec", spec + 1);
            var skills = doc.Root?.Element("Skills");
            var sets = skills?.Elements("SkillSet").ToList();
            if (sets != null && _buildSkillSet < sets.Count) skills.SetAttributeValue("activeSkillSet", (string)sets[_buildSkillSet].Attribute("id") ?? "1");
            xml = doc.ToString();
        }
        catch { }
        return xml + (saved ? "\n<!--keepskill-->" : SkillHints());
    }

    /// <summary>The followed skill set's skills that it, or the tree, is named after ("Lvl 12-32
    /// (Static Strike)"), for Path of Building's helper to calculate one of them.</summary>
    private string SkillHints()
    {
        var names = Try(HintedSkills, null);
        return names == null || names.Count == 0 ? "" : "\n<!--hints:" + string.Join("|", names) + "-->";
    }

    private List<string> HintedSkills()
    {
        if (_build == null || _buildSkillSet >= _build.SkillSets.Count) return new List<string>();
        int spec = FollowedSpec();
        return SkillsNamed(_build.SkillSets[_buildSkillSet].Title + " " + (spec >= 0 && spec < _build.Specs.Count ? _build.Specs[spec].Title : ""),
                           _build.SkillSets[_buildSkillSet].Groups.Where(g => g.Enabled).SelectMany(g => g.Gems).Where(g => g.Enabled && !g.Support).Select(g => g.Name));
    }

    private static List<string> SkillsNamed(string title, IEnumerable<string> skills) =>
        skills.Where(n => n.Length > 2 && title.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0).Distinct().OrderByDescending(n => n.Length).ToList();

    private void CalculateBuildWithPoB()
    {
        if (_build == null || _buildXml == null) { Say(NoBuildText(), true); return; }
        RunPoB(PoBXml("build"), "build", T($"The build, {SpecName(FollowedSpec())}", $"La build, {SpecName(FollowedSpec())}"));
    }

    private void CalculateCharacterWithPoB()
    {
        string xml = Try(CharacterXml, null);
        if (xml == null) { Say(T("Enter the game with your character first.", "Entra antes en el juego con tu personaje."), true); return; }
        // Which enemy, so the numbers are heard with what they are against.
        string against = T($"against {EnemyShortWords()} of {EnemyLevelWords(Settings.PoBEnemyLevel.Value)}",
                           $"contra {EnemyShortWords()} de {EnemyLevelWords(Settings.PoBEnemyLevel.Value)}");
        RunPoB(xml, "character", T($"Your character, {against}", $"Tu personaje, {against}"));
    }

    private void RunPoB(string xml, string kind, string who)
    {
        var choices = PoBChoices(kind).ToList();
        string mark = BuildMark();
        var game = _gameNumbers;
        AskPoB(T("Calculating with Path of Building.", "Calculando con Path of Building."), s =>
        {
            var a = OpenInPoB(s, xml, kind, choices);
            TakePoB(kind, a, false);
            PluginLog.Write("Path of Building " + kind + ": " + string.Join(", ", a.Numbers.Select(kv => kv.Key + "=" + kv.Value)));
            string text = PoBWords(a.Numbers, who), off = kind == "character" && AsYouAre(choices) ? NotAsInGame(a.Numbers, game) : "";
            if (off.Length > 0) { text = off + ". " + text; PluginLog.Write("Path of Building: " + off); }
            if (kind == "build") { _pobBuildResult = a.Numbers; _pobBuildResultOf = mark; }
            else if (_pobBuildResult != null && _pobBuildResultOf == mark) text += " " + PoBCompare(a.Numbers, _pobBuildResult);
            return text;
        });
    }

    /// <summary>Said from the tick once Path of Building has finished.</summary>
    private void PollPoB()
    {
        PollPoBPages(_clock.ElapsedMilliseconds);
        var refused = _pobRefused;
        if (refused != null) { _pobRefused = null; _pobChoices[refused.Item1] = refused.Item2; SavePoBChoices(refused.Item1); }
        string t = _pobSay;
        if (t == null) return;
        _pobSay = null;
        bool waits = _pobSayWaits;
        _pobSayWaits = false;
        Say(t, !waits);
    }

    private static double Num(Dictionary<string, string> r, string k) =>
        r.TryGetValue(k, out string v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;

    private static string Whole(double d) => Math.Round(d).ToString("N0", CultureInfo.CurrentCulture);

    private static string Signed(double d) => d < 0 ? T($"minus {Whole(-d)}", $"menos {Whole(-d)}") : Whole(d);

    private static double Dps(Dictionary<string, string> r)
    {
        // The damage of the skill that is named; of everything together, TotalDps.
        return r.ContainsKey("SkillDPS") ? Num(r, "SkillDPS") : Num(r, "CombinedDPS");
    }

    /// <summary>Full DPS, the damage of the skills the player ticked for it, or the main skill's alone
    /// when none is. Nothing is ticked by the mod (asked for 30 Dec 2026).</summary>
    private static double TotalDps(Dictionary<string, string> r)
    {
        double full = Num(r, "FullDPS");
        return full > 0 ? full : Dps(r);
    }

    /// <summary>Full DPS first, then the skill's share when others add to it.</summary>
    private static string DamageWords(Dictionary<string, string> r)
    {
        string skill = r.TryGetValue("MainSkill", out string s) ? s : "";
        if (skill.Length == 0) return "";
        double all = TotalDps(r), dps = Dps(r), time = Num(r, "OverTime");
        string text = Math.Abs(all - dps) > dps * 0.01
            ? T($"Full DPS, the skills you ticked: {Whole(all)}. {skill} alone: {Whole(dps)}", $"Full DPS, las habilidades que marcaste: {Whole(all)}. Solo {skill}: {Whole(dps)}")
            : T($"{skill}: {Whole(dps)} damage per second", $"{skill}: {Whole(dps)} de daño por segundo");
        return time >= 1 ? text + ", " + T($"{Whole(time)} of it over time", $"{Whole(time)} de ello con el tiempo") : text;
    }

    private static string PoBWords(Dictionary<string, string> r, string who)
    {
        var parts = new List<string>();
        string head = who;
        if (r.TryGetValue("Ascendancy", out string asc)) head += ", " + asc;
        parts.Add(T($"Path of Building. {head}", $"Path of Building. {head}"));
        string damage = DamageWords(r);
        if (damage.Length > 0) parts.Add(damage);
        string panel = PanelWords(r);
        if (panel.Length > 0) parts.Add(panel);
        parts.Add(T($"Life {Whole(Num(r, "Life"))}, energy shield {Whole(Num(r, "EnergyShield"))}, mana {Whole(Num(r, "Mana"))}",
                    $"Vida {Whole(Num(r, "Life"))}, escudo de energía {Whole(Num(r, "EnergyShield"))}, maná {Whole(Num(r, "Mana"))}"));
        parts.Add(T($"Resistances: fire {Signed(Num(r, "FireResist"))}, cold {Signed(Num(r, "ColdResist"))}, lightning {Signed(Num(r, "LightningResist"))}, chaos {Signed(Num(r, "ChaosResist"))}",
                    $"Resistencias: fuego {Signed(Num(r, "FireResist"))}, frío {Signed(Num(r, "ColdResist"))}, rayo {Signed(Num(r, "LightningResist"))}, caos {Signed(Num(r, "ChaosResist"))}"));
        parts.Add(T($"Armour {Whole(Num(r, "Armour"))}, evasion {Whole(Num(r, "Evasion"))}", $"Armadura {Whole(Num(r, "Armour"))}, evasión {Whole(Num(r, "Evasion"))}"));
        double block = Num(r, "BlockChance"), spellBlock = Num(r, "SpellBlockChance");
        if (block > 0 || spellBlock > 0) parts.Add(T($"Block {Whole(block)} percent, spell block {Whole(spellBlock)}", $"Bloqueo {Whole(block)} por ciento, bloqueo de hechizos {Whole(spellBlock)}"));
        parts.Add(T($"Effective health {Whole(Num(r, "TotalEHP"))}. Biggest hit you survive: physical {Whole(Num(r, "PhysicalMaximumHitTaken"))}, fire {Whole(Num(r, "FireMaximumHitTaken"))}, cold {Whole(Num(r, "ColdMaximumHitTaken"))}, lightning {Whole(Num(r, "LightningMaximumHitTaken"))}, chaos {Whole(Num(r, "ChaosMaximumHitTaken"))}",
                    $"Vida efectiva {Whole(Num(r, "TotalEHP"))}. Mayor golpe que aguantas: físico {Whole(Num(r, "PhysicalMaximumHitTaken"))}, fuego {Whole(Num(r, "FireMaximumHitTaken"))}, frío {Whole(Num(r, "ColdMaximumHitTaken"))}, rayo {Whole(Num(r, "LightningMaximumHitTaken"))}, caos {Whole(Num(r, "ChaosMaximumHitTaken"))}"));
        parts.Add(T($"Strength {Whole(Num(r, "Str"))}, dexterity {Whole(Num(r, "Dex"))}, intelligence {Whole(Num(r, "Int"))}", $"Fuerza {Whole(Num(r, "Str"))}, destreza {Whole(Num(r, "Dex"))}, inteligencia {Whole(Num(r, "Int"))}"));
        foreach (var (have, need, en, es) in new[] { ("Str", "ReqStr", "strength", "fuerza"), ("Dex", "ReqDex", "dexterity", "destreza"), ("Int", "ReqInt", "intelligence", "inteligencia") })
            if (Num(r, need) > Num(r, have)) parts.Add(T($"Not enough {en}: {Whole(Num(r, need))} needed", $"Falta {es}: se necesitan {Whole(Num(r, need))}"));
        return JoinSpeech(parts);
    }

    private static string PoBCompare(Dictionary<string, string> you, Dictionary<string, string> build) =>
        T($"The build has {Whole(TotalDps(build))} damage per second, life {Whole(Num(build, "Life"))}, energy shield {Whole(Num(build, "EnergyShield"))}, effective health {Whole(Num(build, "TotalEHP"))}.",
          $"La build tiene {Whole(TotalDps(build))} de daño por segundo, vida {Whole(Num(build, "Life"))}, escudo de energía {Whole(Num(build, "EnergyShield"))}, vida efectiva {Whole(Num(build, "TotalEHP"))}.");

    // ---- Your character, as a Path of Building file ----

    private static readonly Dictionary<string, string> PoBSlotOf = new Dictionary<string, string>
    {
        ["Main hand"] = "Weapon 1", ["Off hand"] = "Weapon 2", ["Helmet"] = "Helmet", ["Body armour"] = "Body Armour",
        ["Gloves"] = "Gloves", ["Boots"] = "Boots", ["Belt"] = "Belt", ["Amulet"] = "Amulet", ["Ring 1"] = "Ring 1",
        ["Ring 2"] = "Ring 2", ["Swap main hand"] = "Weapon 1 Swap", ["Swap off hand"] = "Weapon 2 Swap",
    };

    /// <summary>A gem as Path of Building names it ("Elemental Focus", without " Support").</summary>
    private sealed class PoBGem
    {
        public string Name = "";
        public int Level = 1, Quality;
        public bool Support;
        public PoBGem Copy() => new PoBGem { Name = Name, Level = Level, Quality = Quality, Support = Support };
    }

    /// <summary>Your character as Path of Building needs it, to change one thing and turn into a
    /// file (BuildCraft.cs): class, level, passives, items by Path of Building's slot, skill groups.</summary>
    private sealed class CharModel
    {
        public int Level, ClassId, MainGroup = 1, Penalty, EnemyLevel;
        public HashSet<ushort> Nodes = new HashSet<ushort>();
        public Dictionary<ushort, ushort> Masteries = new Dictionary<ushort, ushort>();   // node to bonus
        public Dictionary<string, string> Items = new Dictionary<string, string>();
        public List<(string Slot, List<PoBGem> Gems)> Groups = new List<(string, List<PoBGem>)>();

        public CharModel Copy() => new CharModel
        {
            Level = Level, ClassId = ClassId, MainGroup = MainGroup, Penalty = Penalty, EnemyLevel = EnemyLevel,
            Nodes = new HashSet<ushort>(Nodes), Masteries = Masteries, Items = new Dictionary<string, string>(Items),
            Groups = Groups.Select(g => (g.Slot, g.Gems.Select(x => x.Copy()).ToList())).ToList(),
        };
    }

    // Skills for getting about: never taken by itself for the one whose damage is wanted.
    private static readonly HashSet<string> MovingSkills = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Leap Slam", "Dash", "Flame Dash", "Frostblink", "Whirling Blades", "Shield Charge", "Charged Dash", "Blink Arrow", "Phase Run",
        "Withering Step", "Bodyswap", "Lightning Warp", "Smoke Mine", "Steelskin", "Molten Shell", "Immortal Call",
    };

    /// <summary>The group (1 on) of the skill calculated: your choice in the menu, else what Path of
    /// Building last calculated, else the followed build's skill, else the biggest group whose skill
    /// is not for getting about.</summary>
    private static int MainGroupOf(List<(string Slot, List<PoBGem> Gems)> groups, string chosen, string last, List<string> hints)
    {
        foreach (string key in new[] { chosen, last }.Concat(hints))
        {
            if (string.IsNullOrEmpty(key)) continue;
            int hash = key.IndexOf('#'), nth = hash > 0 && int.TryParse(key.Substring(hash + 1), out int n) ? n : 1;
            string name = hash > 0 ? key.Substring(0, hash) : key;
            var with = Enumerable.Range(1, groups.Count).Where(i => groups[i - 1].Gems.Any(g => !g.Support && g.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
            if (with.Count > 0) return with[Math.Min(nth, with.Count) - 1];
        }
        return Enumerable.Range(1, groups.Count).Where(i => groups[i - 1].Gems.Any(g => !g.Support))
            .OrderBy(i => groups[i - 1].Gems.Where(g => !g.Support).All(g => MovingSkills.Contains(g.Name))).ThenByDescending(i => groups[i - 1].Gems.Count).FirstOrDefault();
    }

    private string ChosenMainSkill() => PoBChoices("character").Where(c => c.Key == "main").Select(c => c.Value).LastOrDefault();

    private string CharacterXml()
    {
        var m = CharacterModel();
        return m == null ? null : ModelXml(m) + SkillHints() + RealNumbers();
    }

    // What the game itself says of your character, as Path of Building names it. The figures were wrong
    // with nothing said (30 Dec 2026: no item's modifiers got there, life 367 for 566).
    private Dictionary<string, int> _gameNumbers = new Dictionary<string, int>();

    /// <summary>For the driver, which adds the life and mana Path of Building cannot know of; read on
    /// the tick, and kept to say what else is not the same (NotAsInGame).</summary>
    private string RealNumbers()
    {
        var n = new Dictionary<string, int>();
        var life = GetComp<ExileCore.PoEMemory.Components.Life>(GameController.Player);
        void Put(string key, int value) { if (value != 0) n[key] = value; }
        Put("Life", Try(() => life.MaxHP, 0));
        Put("Mana", Try(() => life.MaxMana, 0));
        var stats = Try(() => GetComp<ExileCore.PoEMemory.Components.Stats>(GameController.Player)?.StatDictionary, null);
        foreach (var (key, stat) in new[] { ("Str", GameStat.Strength), ("Dex", GameStat.Dexterity), ("Int", GameStat.Intelligence),
                                            ("FireResist", GameStat.FireDamageResistancePct), ("ColdResist", GameStat.ColdDamageResistancePct),
                                            ("LightningResist", GameStat.LightningDamageResistancePct), ("ChaosResist", GameStat.ChaosDamageResistancePct) })
            if (stats != null && Try(() => stats.TryGetValue(stat, out int _), false)) n[key] = Try(() => stats[stat], 0);
        _gameNumbers = n;
        return "<!--real:" + string.Join("|", n.Select(kv => kv.Key + "=" + kv.Value)) + "-->";
    }

    // Charges, buffs or flasks turned on in its pages change your numbers on purpose.
    private static bool AsYouAre(List<KeyValuePair<string, string>> choices) =>
        !choices.Any(c => new[] { "cfg:", "flask:", "mods:", "modon:", "party:" }.Any(k => c.Key.StartsWith(k, StringComparison.Ordinal)));

    /// <summary>What Path of Building has otherwise than the game, or "": then its damage is off too.</summary>
    private static string NotAsInGame(Dictionary<string, string> r, Dictionary<string, int> game)
    {
        var off = new List<string>();
        foreach (var (key, en, es) in new[] { ("Life", "life", "vida"), ("Mana", "mana", "maná"), ("Str", "strength", "fuerza"), ("Dex", "dexterity", "destreza"), ("Int", "intelligence", "inteligencia"),
                                              ("FireResist", "fire resistance", "resistencia al fuego"), ("ColdResist", "cold resistance", "resistencia al frío"),
                                              ("LightningResist", "lightning resistance", "resistencia al rayo"), ("ChaosResist", "chaos resistance", "resistencia al caos") })
        {
            if (!r.ContainsKey(key) || !game.TryGetValue(key, out int real)) continue;
            double has = Num(r, key);
            // Above the most you can have, the game may count on.
            if (key.EndsWith("Resist", StringComparison.Ordinal) && has >= 75 && real >= has) continue;
            if (Math.Abs(has - real) > Math.Max(2, Math.Abs(real) * 0.02)) off.Add(T($"{en} {Whole(real)}, not {Whole(has)}", $"{es} {Whole(real)}, no {Whole(has)}"));
        }
        return off.Count == 0 ? "" : T("Careful, the game says otherwise: ", "Cuidado, el juego dice otra cosa: ") + string.Join("; ", off);
    }

    /// <summary>The hits in the game's skill panel, when that is another number, or "".</summary>
    private static string PanelWords(Dictionary<string, string> r)
    {
        double panel = Num(r, "PanelDPS"), dps = Dps(r);
        return panel <= 0 || Math.Abs(panel - dps) <= dps * 0.01 ? "" : T($"{Whole(panel)} as the game's skill panel counts, without the enemy's armour", $"{Whole(panel)} como cuenta el panel de habilidades del juego, sin la armadura del enemigo");
    }

    private CharModel CharacterModel()
    {
        ServerData server = GetServerData();
        var player = GameController.Player;
        if (server == null || player == null) return null;
        var m = new CharModel();
        m.Level = Try(() => GetComp<ExileCore.PoEMemory.Components.Player>(player)?.Level ?? 0, 0);
        if (m.Level <= 0) return null;
        string path = Try(() => player.Path, "") ?? "";
        m.ClassId = Math.Max(0, Array.FindIndex(Classes, c => path.StartsWith(c.Id, StringComparison.OrdinalIgnoreCase)));
        m.Nodes = AllocatedPassives();
        m.Masteries = Try(() => MasteriesTaken(_clock.ElapsedMilliseconds), new Dictionary<ushort, ushort>());

        foreach (var (slot, label) in EquipmentSlots)
            foreach (var s in Slots(server, slot))
            {
                Entity item = s.Item;
                string pobSlot = slot == InventorySlotE.Flask1 ? "Flask " + (s.PosX + 1) : PoBSlotOf.TryGetValue(label, out string ps) ? ps : null;
                if (pobSlot == null || item == null) continue;
                string text = Try(() => ItemPoBText(item), null);
                if (text == null) continue;
                m.Items[pobSlot] = text;
                foreach (var gems in Try(() => LinkedGems(item), new List<List<PoBGem>>()))
                    m.Groups.Add((pobSlot, gems));
            }
        m.MainGroup = Math.Max(1, MainGroupOf(m.Groups, ChosenMainSkill(), _pobMainKey, Try(HintedSkills, new List<string>())));

        // Where you are in the campaign, which Path of Building cannot know: it takes the
        // resistance penalty of the end of the campaign (-60) and level 84 enemies by default,
        // which gave -60 resistances and a 6% chance to hit on a level 2 character (28 Nov 2026).
        // The penalty: none in Acts 1 to 5, -30 in Acts 6 to 10, -60 after; enemies of the area's level.
        var area = Try(() => GameController.Area.CurrentArea, null);
        int act = Try(() => area?.Area?.Act ?? 0, 0);
        string areaId = Try(() => area?.Area?.Id, "") ?? "";
        m.EnemyLevel = Try(() => area?.RealLevel ?? 0, 0);
        bool endgame = act >= 11 || areaId.StartsWith("Map", StringComparison.OrdinalIgnoreCase);
        m.Penalty = endgame ? -60 : act >= 6 ? -30 : 0;
        return m;
    }

    /// <summary>An item's gems, one list per group of linked sockets, skill gems first.</summary>
    private List<List<PoBGem>> LinkedGems(Entity item)
    {
        var result = new List<List<PoBGem>>();
        var sockets = GetComp<SocketsComp>(item);
        var groups = Try(() => sockets?.SocketGroup, null);
        if (groups == null) return result;
        var gemAt = new Dictionary<int, PoBGem>();
        var socketed = Try(() => sockets.SocketedGems, null);
        if (socketed != null)
            foreach (var g in socketed)
            {
                Entity gem = Try(() => g.GemEntity, null);
                string name = gem == null ? "" : CleanText(Try(() => GetComp<BaseComp>(gem)?.Name, "") ?? "");
                if (name.Length == 0) continue;
                bool support = name.EndsWith(" Support", StringComparison.OrdinalIgnoreCase);
                if (support) name = name.Substring(0, name.Length - 8);
                gemAt[Try(() => g.SocketIndex, -1)] = new PoBGem
                {
                    Name = name, Support = support,
                    Level = Try(() => GetComp<GemComp>(gem)?.Level ?? 1, 1),
                    Quality = Try(() => GetComp<QualityComp>(gem)?.ItemQuality ?? 0, 0),
                };
            }
        int index = 0;
        foreach (string linked in groups)
        {
            if (string.IsNullOrEmpty(linked)) continue;
            var gems = new List<PoBGem>();
            for (int k = 0; k < linked.Length; k++, index++) if (gemAt.TryGetValue(index, out var gm)) gems.Add(gm);
            if (gems.Count > 0) result.Add(gems.OrderBy(x => x.Support).ToList());
        }
        return result;
    }

    // "Is the enemy a Boss?", Path of Building's own answers, each with what it means.
    private static string EnemyBossWords(int v) => v switch
    {
        1 => T("Standard Boss: a story or map boss, such as Hillock or Brutus. As Path of Building has it: 40% more elemental resistance and 25% more chaos resistance, and it hits harder than other monsters. It counts as rare or unique too",
               "Jefe estándar: un jefe de la historia o de un mapa, como Hillock o Brutus. Según Path of Building: 40% más de resistencia elemental y 25% más de resistencia al caos, y golpea más fuerte que otros monstruos. También cuenta como raro o único"),
        2 => T("Guardian/Pinnacle Boss: an Atlas guardian or an endgame boss, such as the Shaper. 50% more elemental resistance and 30% more chaos resistance, much more armour and evasion, harder hits, and its hits penetrate your resistances",
               "Jefe guardián o de cumbre: un guardián del Atlas o un jefe final, como el Creador. 50% más de resistencia elemental y 30% más al caos, mucha más armadura y evasión, golpes más fuertes, y sus golpes penetran tus resistencias"),
        3 => T("Uber Pinnacle Boss: the uber versions of the endgame bosses. As a Pinnacle Boss, and it also takes 70% less damage and hits harder still",
               "Jefe de cumbre uber: las versiones uber de los jefes finales. Como un jefe de cumbre, y además recibe 70% menos daño y golpea aún más fuerte"),
        _ => T("No: not a boss", "No: no es un jefe"),
    };

    // How the enemy is named before your character's numbers: "against a Standard Boss".
    private string EnemyShortWords()
    {
        int boss = Settings.PoBEnemyBoss.Value;
        if (boss == 1) return T("a Standard Boss", "un jefe estándar");
        if (boss == 2) return T("a Guardian or Pinnacle Boss", "un jefe guardián o de cumbre");
        if (boss == 3) return T("an Uber Pinnacle Boss", "un jefe de cumbre uber");
        return Settings.PoBEnemyRareOrUnique.Value ? T("a rare or unique enemy", "un enemigo raro o único") : T("an enemy that is not a boss", "un enemigo que no es jefe");
    }

    private static string EnemyLevelWords(int v) => v <= 0 ? T("the area's level", "el nivel del área") : T($"level {v}", $"nivel {v}");

    /// <summary>A character model as a Path of Building file.</summary>
    private string ModelXml(CharModel m)
    {
        var config = new StringBuilder("<Config activeConfigSet=\"1\"><ConfigSet id=\"1\" title=\"Default\">");
        config.Append("<Input name=\"resistancePenalty\" number=\"").Append(m.Penalty).Append("\"/>");
        // The enemy, as chosen in the Build crafting menu: by default an ordinary monster of the
        // area's level. Path of Building's own default is a Guardian or Pinnacle boss, level 84
        // whatever your level, which gave a level 2 character a 6% chance to hit and 3 damage per
        // second where the game's skill said 28 (28 Nov 2026).
        int enemyLevel = Settings.PoBEnemyLevel.Value > 0 ? Settings.PoBEnemyLevel.Value : m.EnemyLevel;
        if (enemyLevel > 0) config.Append("<Input name=\"enemyLevel\" number=\"").Append(enemyLevel).Append("\"/>");
        // As Path of Building asks: a boss or not, and rare or unique (a boss counts as one itself).
        string boss = Settings.PoBEnemyBoss.Value switch { 1 => "Boss", 2 => "Pinnacle", 3 => "Uber", _ => "None" };
        config.Append("<Input name=\"enemyIsBoss\" string=\"").Append(boss).Append("\"/>");
        if (Settings.PoBEnemyRareOrUnique.Value) config.Append("<Input name=\"conditionEnemyRareOrUnique\" boolean=\"true\"/>");
        config.Append("</ConfigSet></Config>\n");

        var items = new StringBuilder();
        var slots = new StringBuilder();
        int itemId = 0;
        foreach (var kv in m.Items)
        {
            itemId++;
            items.Append("<Item id=\"").Append(itemId).Append("\">").Append(SecurityElement.Escape(kv.Value)).Append("</Item>\n");
            slots.Append("<Slot name=\"").Append(kv.Key).Append("\" itemId=\"").Append(itemId).Append("\"/>\n");
        }
        var skills = new StringBuilder();
        foreach (var (slot, gems) in m.Groups)
        {
            skills.Append("<Skill slot=\"").Append(slot).Append("\" enabled=\"true\" mainActiveSkill=\"1\">");
            foreach (var gm in gems)
                skills.Append("<Gem nameSpec=\"").Append(SecurityElement.Escape(gm.Name)).Append("\" level=\"").Append(gm.Level)
                      .Append("\" quality=\"").Append(gm.Quality).Append("\" enabled=\"true\"/>");
            skills.Append("</Skill>\n");
        }
        string nodes = string.Join(",", m.Nodes.Select(i => i.ToString(CultureInfo.InvariantCulture)));
        string masteries = string.Join(",", m.Masteries.Where(x => m.Nodes.Contains(x.Key)).Select(x => $"{{{x.Key},{x.Value}}}"));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<PathOfBuilding>\n" + config +
               $"<Build level=\"{m.Level}\" className=\"{Classes[m.ClassId].English}\" ascendClassName=\"None\" mainSocketGroup=\"{m.MainGroup}\" targetVersion=\"3_0\" bandit=\"None\"/>\n" +
               $"<Tree activeSpec=\"1\"><Spec treeVersion=\"LATEST\" classId=\"{m.ClassId}\" ascendClassId=\"0\" nodes=\"{nodes}\" masteryEffects=\"{masteries}\"/></Tree>\n" +
               $"<Skills activeSkillSet=\"1\"><SkillSet id=\"1\">\n{skills}</SkillSet></Skills>\n" +
               $"<Items activeItemSet=\"1\">\n{items}<ItemSet id=\"1\">\n{slots}</ItemSet></Items>\n</PathOfBuilding>\n";
    }

    /// <summary>An item's modifiers as the game words them: implicits and enchantments, and the others.
    /// ExileApi's ready lists can be empty; then each modifier's own words, as when an item is read.</summary>
    private (List<string> Implicit, List<string> Other) ItemModLines(Entity item)
    {
        var mods = GetComp<ModsComp>(item);
        if (mods == null) return (new List<string>(), new List<string>());
        bool known = Try(() => mods.Identified, true);
        List<string> Ready(params Func<List<string>>[] lists) => lists.SelectMany(l => Try(l, null) ?? new List<string>()).SelectMany(OneByOne).Distinct().ToList();
        var imp = Ready(() => mods.EnchantedStats, () => mods.HumanImpStats);
        var exp = Ready(() => mods.FracturedStats, () => mods.HumanCraftedStats, () => mods.HumanStats);
        var raw = Try(() => mods.ItemMods, null) ?? new List<ItemMod>();
        if (imp.Count + exp.Count == 0 && raw.Count > 0)
        {
            var first = new HashSet<long>();
            foreach (var list in new Func<List<ItemMod>>[] { () => mods.ImplicitMods, () => mods.EnchantedMods })
                foreach (var m in Try(list, null) ?? new List<ItemMod>()) first.Add(m.Address);
            foreach (var m in raw) (first.Contains(m.Address) ? imp : exp).AddRange(OneByOne(Try(() => m.Translation, "")));
        }
        return (imp, known ? exp : new List<string>());
    }

    private static IEnumerable<string> OneByOne(string words) => (words ?? "").Split('\n').Select(CleanText).Where(l => l.Length > 0);

    // An item as the game copies it, which Path of Building reads: rarity, name, base, item level,
    // quality, sockets, implicits and the other modifiers.
    private string ItemPoBText(Entity item)
    {
        var mods = GetComp<ModsComp>(item);
        string baseName = CleanText(Try(() => GetComp<BaseComp>(item)?.Name, "") ?? "");
        if (baseName.Length == 0) return null;
        var rarity = mods != null ? Try(() => mods.ItemRarity, ItemRarity.Normal) : ItemRarity.Normal;
        var sb = new StringBuilder();
        sb.Append("Rarity: ").Append(rarity switch { ItemRarity.Magic => "MAGIC", ItemRarity.Rare => "RARE", ItemRarity.Unique => "UNIQUE", _ => "NORMAL" }).Append('\n');
        string unique = mods != null ? CleanText(Try(() => mods.UniqueName, "") ?? "") : "";
        if ((rarity == ItemRarity.Rare || rarity == ItemRarity.Unique) && unique.Length > 0) sb.Append(unique).Append('\n');
        sb.Append(baseName).Append('\n');
        int ilvl = mods != null ? Try(() => mods.ItemLevel, 0) : 0;
        if (ilvl > 0) sb.Append("Item Level: ").Append(ilvl).Append('\n');
        int quality = Try(() => GetComp<QualityComp>(item)?.ItemQuality ?? 0, 0);
        if (quality > 0) sb.Append("Quality: +").Append(quality).Append("%\n");
        var groups = Try(() => GetComp<SocketsComp>(item)?.SocketGroup, null);
        if (groups != null && groups.Count > 0)
            sb.Append("Sockets: ").Append(string.Join(" ", groups.Where(g => !string.IsNullOrEmpty(g)).Select(g => string.Join("-", g.ToCharArray())))).Append('\n');
        // As the piece rolled them: Path of Building takes a base's best otherwise.
        var (armour, evasion, shield) = ItemDefences(item);
        if (armour > 0) sb.Append("Armour: ").Append(armour).Append('\n');
        if (evasion > 0) sb.Append("Evasion Rating: ").Append(evasion).Append('\n');
        if (shield > 0) sb.Append("Energy Shield: ").Append(shield).Append('\n');
        var (imp, exp) = ItemModLines(item);
        sb.Append("Implicits: ").Append(imp.Count).Append('\n');
        foreach (string l in imp.Concat(exp)) sb.Append(l).Append('\n');
        if (Try(() => GetComp<BaseComp>(item)?.isCorrupted ?? false, false)) sb.Append("Corrupted\n");
        return sb.ToString();
    }
}
