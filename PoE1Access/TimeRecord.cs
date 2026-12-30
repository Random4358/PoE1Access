using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace PoE1Access;

// The time record (asked for 30 Dec 2026): where the time in each area goes, to find what makes
// playing by ear slower than playing by sight. One line for each visit to an area, in
// PoE1Access_dumps/PoE1Access_times.csv on this computer: it is sent nowhere, holds no character or
// account name, and nothing is spoken. The setting "Keep a time record" turns it off.
internal sealed partial class Navigator
{
    internal enum TimeKind { Menu, Fighting, NewGround, OldGround, Hearing, Standing, Away }

    public bool KeepTimes = true;
    private const int TimeBlock = 6;            // cells
    private const int BackAfterMs = 15000;      // ground you left this long ago is walked over again
    private const int AwayAfterMs = 60000;      // standing this long: you are not playing
    private const int LetterMs = 40;            // a guess at the screen reader's speed
    private readonly long[] _timeMs = new long[Enum.GetValues(typeof(TimeKind)).Length];
    private readonly Dictionary<long, long> _timeVisits = new Dictionary<long, long>();
    private uint _timeArea;
    private string _timeAreaName = "", _timeStarted = "";
    private long _timeTickMs, _timeSavedMs, _timeStillMs, _timeSpeechMs, _timeRowAt = -1, _timeOnBlock = long.MinValue;
    private bool _timeBack;
    private float _timeWalked;
    private int _timeTurns, _timeLetters;

    internal static string TimesPath => Path.Combine(PluginLog.Folder, "PoE1Access_times.csv");
    private const string TimesHeader = "Started,Area,Total seconds,Menus and talk,Fighting,Walking new ground,Walking back over ground,Standing while the mod speaks (estimate),Standing in silence,Away (standing over a minute),Steps walked,Directions told,Letters spoken";

    /// <summary>What was said, for the time you stand and listen (estimated by its length).</summary>
    internal void NoteSpoken(string text, bool interrupt, long now)
    {
        int letters = (text ?? "").Length;
        _timeLetters += letters;
        _timeSpeechMs = (interrupt ? now : Math.Max(now, _timeSpeechMs)) + letters * LetterMs;
    }

    internal static TimeKind KindOfTime(bool menu, bool fighting, bool moving, bool back, bool speaking, long stillMs) =>
        menu ? TimeKind.Menu : fighting ? TimeKind.Fighting : moving ? (back ? TimeKind.OldGround : TimeKind.NewGround)
        : stillMs > AwayAfterMs ? TimeKind.Away : speaking ? TimeKind.Hearing : TimeKind.Standing;

    private void TickTime(long now, Vector2 p, bool menu)
    {
        uint area = Try(() => (uint)_gc.Area.CurrentArea.Hash, 0u);
        if (area == 0) return;
        if (area != _timeArea)
        {
            SaveTimes();
            StartTimes(area, Try(() => _gc.Area.CurrentArea.Name, "") ?? "", now);
            return;
        }
        long took = now - _timeTickMs;
        _timeTickMs = now;
        if (took <= 0 || took > 1000) return;    // a loading screen, or the mod was held up
        CountTime(now, took, p, _velocity.Length(), menu, InDanger);
        if (now - _timeSavedMs > 60000) { _timeSavedMs = now; SaveTimes(); }
    }

    private void StartTimes(uint area, string name, long now)
    {
        Array.Clear(_timeMs, 0, _timeMs.Length);
        _timeVisits.Clear();
        (_timeArea, _timeAreaName) = (area, name);
        _timeStarted = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        _timeTickMs = _timeSavedMs = _timeStillMs = now;
        (_timeRowAt, _timeOnBlock, _timeBack, _timeWalked, _timeTurns, _timeLetters) = (-1, long.MinValue, false, 0f, 0, 0);
    }

    private void CountTime(long now, long took, Vector2 p, float speed, bool menu, bool fighting)
    {
        bool moving = speed > 5f;
        if (moving || menu || fighting) _timeStillMs = now;
        if (moving) _timeWalked += speed * took / 1000f;
        long block = ((long)(p.X / TimeBlock) << 32) | (uint)(p.Y / TimeBlock);
        if (block != _timeOnBlock)
        {
            _timeOnBlock = block;
            _timeBack = _timeVisits.TryGetValue(block, out long last) && now - last > BackAfterMs;
        }
        _timeVisits[block] = now;
        _timeMs[(int)KindOfTime(menu, fighting, moving, _timeBack, now < _timeSpeechMs, now - _timeStillMs)] += took;
    }

    internal string TimesRow()
    {
        string N(double v) => Math.Round(v).ToString(CultureInfo.InvariantCulture);
        string name = "\"" + _timeAreaName.Replace("\"", "\"\"") + "\"";
        return string.Join(",", new[] { _timeStarted, name, N(_timeMs.Sum() / 1000.0) }
            .Concat(_timeMs.Select(ms => N(ms / 1000.0)))
            .Concat(new[] { N(_timeWalked / 3f), N(_timeTurns), N(_timeLetters) }));
    }

    /// <summary>Writes this visit's line, over what was written of it before.</summary>
    internal void SaveTimes()
    {
        if (!KeepTimes || _timeArea == 0 || _timeMs.Sum() < 3000) return;
        try { _timeRowAt = WriteTimes(TimesPath, TimesRow(), _timeRowAt); }
        catch { }   // open in another program: written the next time
    }

    internal static long WriteTimes(string path, string row, long at)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using var f = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        if (f.Length == 0)
        {
            var head = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(TimesHeader + "\r\n")).ToArray();
            f.Write(head, 0, head.Length);
            at = -1;
        }
        if (at < 0 || at > f.Length) at = f.Length;
        f.SetLength(at);
        f.Position = at;
        var bytes = Encoding.UTF8.GetBytes(row + "\r\n");
        f.Write(bytes, 0, bytes.Length);
        return at;
    }
}
