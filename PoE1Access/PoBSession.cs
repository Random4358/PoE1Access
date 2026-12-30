using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace PoE1Access;

/// <summary>Path of Building's calculations (app\pobcalc\PoBCalc.exe), kept open: starting them
/// takes ten seconds, a question to one that is open about half a second. One question at a time,
/// never from the game's tick. Its lines are described at the top of PoBCalc\driver.lua.</summary>
internal sealed class PoBSession : IDisposable
{
    /// <summary>One line of a page: menu, info, more, check, number, integer, list or paste.</summary>
    public sealed class Node
    {
        public int Depth;
        public string Id = "", Kind = "", Label = "", Value = "", Tip = "";
        public List<(string Value, string Words)> Choices = new List<(string, string)>();
    }

    public sealed class Answer
    {
        public Dictionary<string, string> Numbers = new Dictionary<string, string>();
        public List<Node> Nodes = new List<Node>();
        public string Error => Numbers.TryGetValue("error", out string e) ? e : null;
    }

    private readonly Process _process;
    private readonly StringBuilder _lastErrors = new StringBuilder();
    public DateTime LastUse { get; private set; } = DateTime.UtcNow;

    public PoBSession(string exe, string pobFolder, string driver)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add(pobFolder);
        psi.ArgumentList.Add(driver);
        _process = Process.Start(psi);
        _process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (_lastErrors) if (_lastErrors.Length < 300) _lastErrors.Append(e.Data).Append(' '); };
        _process.BeginErrorReadLine();
        var start = Read("READY", 90000);
        if (start.Error != null) { Dispose(); throw new Exception(start.Error); }
    }

    public bool Alive { get { try { return !_process.HasExited; } catch { return false; } } }

    public Answer Ask(string command, int timeoutMs = 90000)
    {
        LastUse = DateTime.UtcNow;
        _process.StandardInput.Write(command + "\n");
        _process.StandardInput.Flush();
        var a = Read("END", timeoutMs);
        LastUse = DateTime.UtcNow;
        return a;
    }

    private Answer Read(string until, int timeoutMs)
    {
        var lines = new List<string>();
        bool late = false;
        // Reading waits for a line: one that never comes is ended with the program.
        using var watch = new Timer(_ => { late = true; try { _process.Kill(); } catch { } }, null, timeoutMs, Timeout.Infinite);
        while (true)
        {
            string line = _process.StandardOutput.ReadLine();
            if (line == null)
            {
                string more;
                lock (_lastErrors) more = _lastErrors.ToString().Trim();
                var ended = Parse(lines);
                if (ended.Error != null) return ended;
                throw new Exception(late ? "it took too long" : "it ended" + (more.Length > 0 ? ": " + more : ""));
            }
            if (!line.StartsWith("@", StringComparison.Ordinal)) continue;   // Path of Building's own
            if (line == "@" + until) return Parse(lines);
            lines.Add(line);
        }
    }

    public static Answer Parse(IEnumerable<string> lines)
    {
        var a = new Answer();
        foreach (string line in lines)
        {
            string[] p = line.Split('\t');
            if (p[0] == "@K" && p.Length >= 3) a.Numbers[p[1]] = p[2];
            else if (p[0] == "@W") PluginLog.Write("Path of Building page: " + string.Join(" ", p.Skip(1)));
            else if (p[0] == "@N" && p.Length >= 8 && int.TryParse(p[1], out int depth))
                a.Nodes.Add(new Node
                {
                    Depth = depth, Id = p[2], Kind = p[3], Label = p[4], Value = p[5], Tip = p[6],
                    Choices = p[7].Length == 0 ? new List<(string, string)>() : p[7].Split('|').Select(c =>
                    {
                        int eq = c.IndexOf('=');
                        return eq < 0 ? (c, c) : (c.Substring(0, eq), c.Substring(eq + 1));
                    }).ToList(),
                });
        }
        return a;
    }

    public void Dispose()
    {
        // It ends by itself when its input does.
        try { _process.StandardInput.Close(); if (!_process.WaitForExit(1500)) _process.Kill(); } catch { }
        try { _process.Dispose(); } catch { }
    }
}
