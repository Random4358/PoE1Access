using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PoE1AccessLauncher;

/// <summary>
/// The .NET 10 Desktop Runtime that Exile API, the pre-game reader and the Path of Building helper
/// run on. Their .exe files look for it in one folder only: the one DOTNET_ROOT_X64 or DOTNET_ROOT
/// names, else the registered one, else Program Files\dotnet. With DOTNET_ROOT set to a folder
/// without version 10 (Scoop's dotnet-sdk sets it to its own, which held only 11.0.0 on 3 Dec 2026)
/// each stopped at "You must install or update .NET", with 10.0.15 installed in Program Files.
/// The launcher looks in all of them and names the folder that has version 10 in its own
/// environment, which the programs it starts get.
/// </summary>
internal static class DotNetRuntime
{
    private const string RootVariable = "DOTNET_ROOT_X64";   // looked at before DOTNET_ROOT

    /// <summary>The first folder with the .NET 10 Desktop Runtime, or null.</summary>
    public static string Find(IEnumerable<string> roots) => roots.FirstOrDefault(HasDesktop10);

    /// <summary>The folders .NET may be in, in the order its own programs look.</summary>
    public static IEnumerable<string> Roots()
    {
        yield return Environment.GetEnvironmentVariable(RootVariable);
        yield return Environment.GetEnvironmentVariable("DOTNET_ROOT");
        yield return Registered();
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
    }

    /// <summary>Makes the programs started from here use the .NET in this folder.</summary>
    public static void Use(string root) => Environment.SetEnvironmentVariable(RootVariable, root);

    // The runtime itself, its desktop part, and the library that starts them.
    private static bool HasDesktop10(string root) =>
        !string.IsNullOrWhiteSpace(root) &&
        Directory.Exists(Path.Combine(root, "host", "fxr")) &&
        HasVersion10(Path.Combine(root, "shared", "Microsoft.NETCore.App")) &&
        HasVersion10(Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App"));

    private static bool HasVersion10(string shared) =>
        Directory.Exists(shared) && Directory.GetDirectories(shared).Any(d => Path.GetFileName(d).StartsWith("10."));

    // The .NET installer writes it in the registry's 32-bit half, for every architecture.
    private static string Registered()
    {
        try
        {
            using var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32);
            using var key = hklm.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64");
            return key?.GetValue("InstallLocation") as string;
        }
        catch { return null; }
    }
}
