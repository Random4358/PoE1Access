using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PoE1Access;

/// <summary>
/// The running game, and the Korean client (Kakao Games), which differs from the others: it runs
/// as PathOfExile_KG.exe, as Kakao's Path of Exile 2 does; it only starts from the Kakao Games
/// website, which hands it the login token; it keeps its files in one Content.ggpk; and its config
/// had no "language=" (new install, 3 Dec 2026). Kakao's Path of Exile 2 denies its memory to
/// programs not run as administrator (Poe2Access, 31 Oct 2026); this one is taken to do the same.
/// Taken from the Path of Exile 2 accessibility mod.
/// </summary>
public static class GameClient
{
    private const string KoreanProcessName = "PathOfExile_KG";
    private const string SteamAppId = "238960";

    /// <summary>The running game (not Path of Exile 2), or null.</summary>
    public static Process Find() =>
        Process.GetProcesses().FirstOrDefault(p => { try { return Is(p); } catch { return false; } });

    private static bool Is(Process p)
    {
        string n = p.ProcessName;
        if (!n.StartsWith("PathOfExile", StringComparison.OrdinalIgnoreCase) ||
            n.StartsWith("PathOfExile2", StringComparison.OrdinalIgnoreCase)) return false;
        return !IsKorean(n) || !IsIn(ImagePath(p.Id), KoreanFolder("POE2"));
    }

    public static bool IsKorean(string processName) =>
        KoreanProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase);

    /// <summary>True if the file is in the folder; false when either is not known.</summary>
    public static bool IsIn(string file, string folder) =>
        !string.IsNullOrEmpty(file) && !string.IsNullOrEmpty(folder) &&
        file.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the Korean client is the one played: the one running, else the one to start.</summary>
    public static bool KoreanInUse()
    {
        Process game = Find();
        return game != null ? IsKorean(game.ProcessName) : StartsKorean();
    }

    /// <summary>Whether the game is the Korean client's to start: it is installed and Steam does not
    /// have the game, so a PC with both still starts Steam's.</summary>
    public static bool StartsKorean() =>
        KoreanFolder("POE") != null && !SteamHasGame(CurrentUser(@"Software\Valve\Steam", "SteamPath"));

    // Written by the Korean client's installer ("POE", "POE2").
    private static string KoreanFolder(string game)
    {
        string path = CurrentUser(@"Software\Kakaogames\" + game, "InstallPath");
        return Directory.Exists(path) ? path : null;
    }

    /// <summary>Whether Steam's own folder or one of its libraries has the game's manifest.</summary>
    public static bool SteamHasGame(string steam)
    {
        if (string.IsNullOrEmpty(steam)) return false;
        var libraries = new[] { steam }.ToList();
        string list = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(list))
            foreach (Match m in Regex.Matches(File.ReadAllText(list), "\"path\"\\s+\"([^\"]*)\""))
                libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        return libraries.Any(l => File.Exists(Path.Combine(l, "steamapps", "appmanifest_" + SteamAppId + ".acf")));
    }

    private static string CurrentUser(string key, string value)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key);
            return k?.GetValue(value) as string;
        }
        catch { return null; }
    }

    /// <summary>The process's .exe, or null. Process.MainModule reads the process's memory for it,
    /// which the Korean client denies.</summary>
    public static string ImagePath(int processId)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (h == IntPtr.Zero) return null;
        try
        {
            var path = new StringBuilder(1024);
            int length = path.Capacity;
            return QueryFullProcessImageName(h, 0, path, ref length) ? path.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Whether Windows denies this program reading the process's memory, as Exile API must.</summary>
    public static bool ReadDenied(int processId)
    {
        IntPtr h = OpenProcess(PROCESS_VM_READ, false, processId);
        if (h == IntPtr.Zero) return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
        CloseHandle(h);
        return false;
    }

    private const uint PROCESS_VM_READ = 0x10, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ERROR_ACCESS_DENIED = 5;
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);
}
