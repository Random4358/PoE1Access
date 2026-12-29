using System;
using System.Numerics;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;

namespace PoE1Access;

// The target tone (asked for 1 Dec 2026). Blips and a name each time the game's target moved, as
// in Poe2Access, were too much for this game: in a pack the target changes several times a
// second, so you never knew what you were hitting. Instead one steady hum follows whatever the
// game is targeting: from its side, rising in pitch as its life falls, with a short falling note
// when it dies. Moving between ordinary monsters of one kind just slides the hum across; the
// blips play only when the target lands on something that matters: a magic, rare or boss enemy,
// a different kind of monster, or the first target after a pause. The mod still chooses nothing:
// the game picks the target, the hum only follows it.
// Off since 29 Dec 2026 (setting TargetHum): the hum was annoying, so the target has the blips
// and its name each time again, until there is a better way.
internal sealed partial class Navigator
{
    public bool TargetTone;
    public bool BossTargetBlip = true;

    // The blips come as the target lands. In a pack that is often; on a boss alone it was once, then
    // nothing for as long as it stayed, so "the targeting sound is not playing for Merveil" (29 Dec
    // 2026). So a boss has a soft blip each second while it is the target, and silence means it is not.
    private const long HeldBlipMs = 1000;
    private long _bossHeldId = -1, _bossHeldFromMs, _bossSeenMs, _bossBlipMs;

    /// <summary>True when the soft blip is due: the target is the boss it was a second ago.</summary>
    private bool BossHeld(long tid, bool boss, long now)
    {
        if (_bossHeldId != -1 && (tid != _bossHeldId || !boss) && (tid != -1 || now - _bossSeenMs > 400))   // it is let go of for a moment now and then
        {
            PluginLog.Write($"Boss target held {(_bossSeenMs - _bossHeldFromMs) / 1000.0:0.0} s");
            _bossHeldId = -1;
        }
        if (tid == -1 || !boss) return false;
        _bossSeenMs = now;
        if (_bossHeldId != tid) { _bossHeldId = tid; _bossHeldFromMs = _bossBlipMs = now; return false; }   // the two blips of landing
        if (now - _bossBlipMs < HeldBlipMs) return false;
        _bossBlipMs = now;
        return true;
    }

    private long _toneId = -1, _toneTouchedMs, _toneHeldMs;
    private Entity _toneEntity;
    private Vector2 _toneG;
    private (string Name, MonsterRarity Rarity) _toneKind;

    /// <summary>Keeps the hum on the game's target; true when the target has just landed on
    /// something that matters (the blips play then).</summary>
    private bool TickTargetTone(Entity targeted, long tid, Vector2 p, long now)
    {
        bool matters = false;
        if (targeted != null)
        {
            var rarity = Try(() => targeted.Rarity, MonsterRarity.White);
            var kind = (NameOf(targeted, null), rarity);
            if (tid != _toneId)
            {
                TargetDied();
                matters = (_toneId == -1 && now - _toneHeldMs > 1500) || kind != _toneKind || rarity != MonsterRarity.White;
                _toneId = tid;
                _toneEntity = targeted;
                _toneKind = kind;
            }
            _toneG = Try(() => targeted.GridPosNum, _toneG);
            _toneHeldMs = now;
            if (TargetTone)
            {
                float life = Try(() => targeted.GetComponent<Life>().HPPercentage, 1f);
                PlayTone(p, rarity, life, now);
            }
        }
        else if (_toneId != -1)
        {
            if (TargetDied()) { _audio.StopLoop(); _toneId = -1; }
            // The game lets go of a target for a moment now and then: the hum holds 400 ms.
            else if (now - _toneHeldMs > 400) { _audio.StopLoop(); _toneId = -1; }
            else if (TargetTone) _toneTouchedMs = now;
        }
        return matters;
    }

    // The enemy the hum was on has died: the falling note from where it stood.
    private bool TargetDied()
    {
        if (_toneId == -1 || _toneEntity == null) return false;
        if (Try(() => _toneEntity.IsAlive, true)) return false;
        _toneEntity = null;
        if (TargetTone)
        {
            Vector2 p = PlayerGrid();
            float pan = SidePan(p, _toneG);
            _audio.Play("targetdown:" + pan, () => Synth.TargetDown(pan), EnemyVolume?.Invoke() ?? 0.7f);
        }
        return true;
    }

    private void PlayTone(Vector2 p, MonsterRarity rarity, float life, long now)
    {
        float pan = SidePan(p, _toneG);
        float ratio = 1f + 0.6f * (1f - Math.Max(0f, Math.Min(1f, life)));
        _audio.SetLoop("target:" + rarity, () => Synth.TargetLoop(rarity), (EnemyVolume?.Invoke() ?? 0.7f) * 0.8f, pan, ratio);
        _toneTouchedMs = now;
    }

    // Left to right across the screen, up to 0.9, as the enemy sounds; centred when beside you.
    private float SidePan(Vector2 p, Vector2 g)
    {
        if ((g - p).Length() < 2.5f) return 0f;
        Vector2 sd = ScreenDir(p, g);
        return (float)Math.Round(Math.Max(-0.9f, Math.Min(0.9f, sd.X * 0.9f)), 1);
    }
}
