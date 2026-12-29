using System;
using ExileCore.Shared.Nodes;
using static PoE1Access.Loc;

namespace PoE1Access;

/// <summary>The kinds of news the mod says by itself, each with its own speech priority.</summary>
public enum News { StatusBegins, StatusEnds, LifeAndMana, BossLife, EnemyNames, Quest, Places, Bag, Arrivals, Charges, LevelUp }

// Speech priority (as in Poe2Access, after the D2R mod): how each kind of news is delivered.
//   0 waits its turn: said after what is being said.
//   1 cuts in when urgent: cuts in only when it matters now (life under half, a boss at 30 percent
//     or defeated, the enemy you aim at, a rare or unique coming into view), else waits.
//   2 cuts in: stops what is being said.
//   3 cuts in and cannot be cut off: other speech queues behind it while it is said. What you ask for
//     yourself with the controller still cuts in, but not into the vital ones.
// The vital ones, at 3, come before everything: ailments, your life, mana and shield, a boss's life.
// They cut into other lines that cannot be cut off, wait only for each other and for the word that
// leads you over spikes, and what you ask for waits the moment they take.
// "Speech priority" in the mod menu sets each one.
public partial class PoE1AccessCore
{
    private long _holdUntilMs;
    private bool _fromInput;
    private long _vitalUntilMs;    // a vital line is being said until about then

    private static bool Vital(News kind) => kind is News.StatusBegins or News.LifeAndMana or News.BossLife;

    // Your life and a boss's were at 1, "cuts in when urgent", until 29 Dec 2026. A settings file from
    // before still holds that: moved once, and what is chosen in the menu afterwards stands.
    private void VitalFirstOnce()
    {
        const string done = "defaults:vital first";
        if (SeenHas(done)) return;
        bool moved = false;
        foreach (var node in new[] { Settings.SpeechLifeAndMana, Settings.SpeechBossLife })
            if (node.Value == 1) { node.Value = 3; moved = true; }
        SeenAdd(done);
        if (!moved) return;
        PluginLog.Write("Speech priority: life, mana, shield and a boss's life now come first");
        try { _SaveSettings(); } catch (Exception ex) { PluginLog.Write("Settings not saved: " + ex.Message); }
    }

    private RangeNode<int> NewsLevel(News kind) => kind switch
    {
        News.StatusBegins => Settings.SpeechStatusBegins,
        News.StatusEnds => Settings.SpeechStatusEnds,
        News.LifeAndMana => Settings.SpeechLifeAndMana,
        News.BossLife => Settings.SpeechBossLife,
        News.EnemyNames => Settings.SpeechEnemyNames,
        News.Quest => Settings.SpeechQuest,
        News.Places => Settings.SpeechPlaces,
        News.Bag => Settings.SpeechBag,
        News.Arrivals => Settings.SpeechArrivals,
        News.Charges => Settings.SpeechCharges,
        _ => Settings.SpeechLevelUp,
    };

    private static string NewsLevelWords(int v) => v switch
    {
        0 => T("waits its turn", "espera su turno"),
        1 => T("cuts in when urgent", "interrumpe si es urgente"),
        2 => T("cuts in", "interrumpe"),
        _ => T("cuts in and cannot be cut off", "interrumpe y no se puede cortar"),
    };

    /// <summary>How long a line that cannot be cut off is held: about as long as it takes to say.</summary>
    internal static int HoldMs(string text) => Math.Min(4000, Math.Max(1500, (text ?? "").Length * 65));

    /// <summary>Says news of one kind at its chosen priority; `urgent` is when it matters now.</summary>
    private void SayNews(News kind, string text, bool urgent)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        int level = Try(() => NewsLevel(kind).Value, 0);
        if (kind == News.StatusEnds && _nav != null && _nav.InDanger) level = 0;   // Fight.cs
        bool interrupt = level >= 2 || (level == 1 && urgent);
        long now = _clock.ElapsedMilliseconds;
        bool vital = level == 3 && Vital(kind);
        if (vital && now >= _vitalUntilMs && !(_nav != null && now < _spikeWordUntilMs)) _holdUntilMs = 0;
        if (now < _holdUntilMs) interrupt = false;   // a line that cannot be cut off is being said
        Say(text, interrupt);
        // Behind a line already held, its own time comes after that one.
        if (level == 3) _holdUntilMs = Math.Min(now + 6000, (interrupt ? now : Math.Max(now, _holdUntilMs)) + HoldMs(text));
        if (vital) _vitalUntilMs = Math.Min(now + 4000, (interrupt ? now : Math.Max(now, _vitalUntilMs)) + Math.Clamp(text.Length * 45L, 600L, 2000L));
    }

    private long _spikeWordUntilMs;
}
