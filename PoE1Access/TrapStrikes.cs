using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;

namespace PoE1Access;

// Trap strikes in the Trials of Ascendancy and the Labyrinth (asked for 18 Dec 2026, after
// Poe2Access's TrialTraps and TrapWatch: the dodge warning from a trap's side as it is about to
// strike, once per strike, when you are within its reach).
//
// Poe2Access knows each PoE2 trial trap's striking state from the game's files ("rumble" and
// "spike" for ground spikes, "fire" for a flame turret, "prime" for a mine). PoE1's trap files
// could not be read here, and its Labyrinth traps differ: the one met so far, the Lower Prison
// trial's LabyrinthCascadeSpikeTrap, has no state machine at all. So a trap's strike is read from
// whatever it carries:
//   - a state machine state whose name speaks of striking turning on (rumble, spike, fire,
//     active, attack, shoot, trigger, prime, charging, armed, burst, slam, swing);
//   - its Transitionable state changing (the traps that switch between resting and striking);
//   - a trap that acts like a monster starting an attack (an Actor using a skill).
// Every trap's state changes are logged ("Trap state: <path> ..."), so the first run through a
// trial shows which field each trap flips as it strikes, to make the catalogue exact.
// Uses the setting "Dodge warning" (DodgeWarnings).
internal sealed partial class Navigator
{
    private static readonly string[] StrikeWords =
        { "rumble", "spike", "fire", "firing", "active", "activate", "attack", "shoot", "trigger", "prime", "charging", "armed", "burst", "slam", "swing", "on" };
    private const float TrapReachCells = 28f;   // a trap this close can hit you (a few steps)

    private readonly Dictionary<long, string> _trapSignature = new Dictionary<long, string>();
    private readonly Dictionary<long, long> _trapWarnedMs = new Dictionary<long, long>();
    private readonly Dictionary<string, int> _trapLogCount = new Dictionary<string, int>();
    private long _nextTrapMs;

    private void TickTrapStrikes(long now, Vector2 p)
    {
        if (!TrialArea || now < _nextTrapMs) return;
        _nextTrapMs = now + 100;
        foreach (Entity e in Entities())
        {
            if (LabObject(e) != LabKind.Trap) continue;
            // Lava is burning ground all the time, not a trap that strikes.
            if ((Try(() => e.Path, "") ?? "").IndexOf("LavaAura", StringComparison.OrdinalIgnoreCase) >= 0) continue;
            long id = Try(() => (long)e.Id, 0L);
            if (id == 0) continue;
            Vector2 g = Try(() => e.GridPosNum, Vector2.Zero);
            if (g == Vector2.Zero) continue;
            float dist = (g - p).Length();

            // What the trap carries now: its states, its Transitionable state, whether it is attacking.
            var states = new List<(string Name, long Value)>();
            try
            {
                var sm = e.GetComponent<StateMachine>();
                if (sm != null && sm.Address != 0) foreach (var s in sm.States) states.Add((s.Name ?? "", s.Value));
            }
            catch { }
            string trans = "";
            try { var tr = e.GetComponent<Transitionable>(); if (tr != null && tr.Address != 0) trans = tr.Flag1 + "/" + tr.Flag2; } catch { }
            bool attacking = false;
            string skill = "";
            try
            {
                var actor = e.GetComponent<Actor>();
                if (actor != null && actor.Address != 0 && (actor.Action & ActionFlags.UsingAbility) != 0)
                {
                    attacking = true;
                    skill = actor.CurrentAction?.Skill?.InternalName ?? "";
                }
            }
            catch { }
            string sig = string.Join(",", states.Select(s => s.Name + "=" + s.Value)) + (trans.Length > 0 ? " trans=" + trans : "") +
                         (attacking ? " attacking " + skill : "");

            bool had = _trapSignature.TryGetValue(id, out string was);
            _trapSignature[id] = sig;
            if (!had || was == sig) continue;

            // Logged, a few times per kind of trap, to learn which field flips as it strikes.
            string path = Try(() => e.Path, "") ?? "";
            int n = _trapLogCount.GetValueOrDefault(path);
            if (n < 40) { _trapLogCount[path] = n + 1; PluginLog.Write("Trap state: " + path + " \"" + was + "\" -> \"" + sig + "\" at " + dist.ToString("0") + " cells"); }

            if (!DodgeWarnings || dist > TrapReachCells) continue;
            if (!IsStriking(was, sig)) continue;
            if (_trapWarnedMs.TryGetValue(id, out long at) && now - at < 1200) continue;
            _trapWarnedMs[id] = now;

            float pan = 0f;
            if (dist >= 2.5f)
            {
                Vector2 sd = ScreenDir(p, g);
                pan = (float)Math.Round(Math.Max(-0.9f, Math.Min(0.9f, sd.X * 0.9f)), 1);
            }
            float gain = 0.55f + 0.45f * (1f - Math.Min(1f, dist / TrapReachCells));
            _audio.PlayPriority("dodge3:" + pan, () => Synth.DodgeWarning(pan), (EnemyVolume?.Invoke() ?? 0.7f) * gain * 1.6f, 250);
            PluginLog.Write("Trap strike warning: " + path + " at " + dist.ToString("0") + " cells");
        }
        if (_trapSignature.Count > 600) { _trapSignature.Clear(); _trapWarnedMs.Clear(); }
    }

    /// <summary>Whether the change from one look to the next is a trap starting to strike.</summary>
    private static bool IsStriking(string was, string now)
    {
        // A trap that acts like a monster has begun an attack.
        if (now.Contains(" attacking") && !was.Contains(" attacking")) return true;
        // Its Transitionable state changed (a trap switching to strike).
        string Trans(string s) { int i = s.IndexOf(" trans=", StringComparison.Ordinal); return i < 0 ? "" : s.Substring(i + 7).Split(' ')[0]; }
        if (Trans(was).Length > 0 && Trans(now) != Trans(was)) return true;
        // A state whose name speaks of striking turned on.
        var before = Parse(was);
        foreach (var (name, value) in Parse(now))
        {
            if (value <= 0 || before.GetValueOrDefault(name) > 0) continue;
            string lower = name.ToLowerInvariant();
            if (StrikeWords.Any(w => lower == w || lower.Contains(w) && w.Length > 2)) return true;
        }
        return false;
    }

    private static Dictionary<string, long> Parse(string sig)
    {
        var d = new Dictionary<string, long>(StringComparer.Ordinal);
        string head = sig.Split(new[] { " trans=", " attacking" }, StringSplitOptions.None)[0];
        foreach (string part in head.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.LastIndexOf('=');
            if (eq > 0 && long.TryParse(part.Substring(eq + 1), out long v)) d[part.Substring(0, eq)] = v;
        }
        return d;
    }
}
