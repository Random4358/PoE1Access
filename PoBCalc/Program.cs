// PoBCalc: runs Path of Building Community's own calculations without its window, for PoE1Access.
// It loads the LuaJIT library from the installed Path of Building (lua51.dll) and runs driver.lua
// there (after Path of Building's HeadlessWrapper.lua), which takes commands on its input and
// answers on its output until the input ends. Nothing touches the game.
//
//   PoBCalc.exe <Path of Building folder> <driver.lua>
using System; using System.IO; using System.IO.Compression; using System.Runtime.InteropServices; using System.Text;
string pob = args[0], driver = args[1];
Directory.SetCurrentDirectory(pob);
// Versions before 30 Dec 2026 left the timeless jewels' unpacked data there, empty.
try { foreach (string f in Directory.GetFiles(Path.Combine(pob, "Data", "TimelessJewelData"), "*.bin")) if (new FileInfo(f).Length == 0) File.Delete(f); } catch { }
NativeLibrary.SetDllImportResolver(typeof(Lua).Assembly, (name, asm, path) => name == "lua51" ? NativeLibrary.Load(Path.Combine(pob, "lua51.dll")) : IntPtr.Zero);
IntPtr L = Lua.luaL_newstate();
Lua.luaL_openlibs(L);
Register("PobRead", Lua.Read);
Register("PobInflate", Lua.Inflate);
Register("PobDeflate", Lua.Deflate);
Register("PobWrite", Lua.Write);
Run("POBCALC_DIR=[==[" + Path.GetDirectoryName(Path.GetFullPath(driver)).Replace("\\", "/") + "]==]", "pre");
Run(File.ReadAllText(driver), "driver");
Lua.lua_close(L);

void Register(string name, Lua.Function f)
{
    Lua.lua_pushcclosure(L, f, 0);
    Lua.lua_setfield(L, Lua.Globals, name);
}

void Run(string code, string name)
{
    byte[] b = Encoding.UTF8.GetBytes(code);
    int r = Lua.luaL_loadbuffer(L, b, (UIntPtr)b.Length, "=" + name);
    if (r == 0) r = Lua.lua_pcall(L, 0, 0, 0);
    if (r != 0)
    {
        IntPtr s = Lua.lua_tolstring(L, -1, out UIntPtr len);
        string msg = s == IntPtr.Zero ? "?" : Marshal.PtrToStringUTF8(s, (int)len);
        Console.Out.Write("@K\terror\t" + msg.Replace("\r", "").Replace("\n", " | ").Replace("\t", " ") + "\n@END\n");
        Console.Out.Flush();
        Environment.Exit(2);
    }
}

static class Lua
{
    public const int Globals = -10002;   // LUA_GLOBALSINDEX
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int Function(IntPtr L);
    // Kept, so the delegates given to Lua are not collected.
    public static readonly Function Read = L => Answer(L, () => File.ReadAllBytes(Encoding.UTF8.GetString(Argument(L))));
    /// <summary>A file the mod asked for by its path (the build as it is now), never one of Path of Building's.</summary>
    public static readonly Function Write = L => Answer(L, () => { File.WriteAllBytes(Encoding.UTF8.GetString(Argument(L)), Argument(L, 2)); return new byte[] { 49 }; });
    /// <summary>Path of Building's own Inflate, which its window program has and Lua alone does not.</summary>
    public static readonly Function Inflate = L => Answer(L, () =>
    {
        using var unpack = new ZLibStream(new MemoryStream(Argument(L)), CompressionMode.Decompress);
        using var to = new MemoryStream();
        unpack.CopyTo(to);
        return to.ToArray();
    });

    /// <summary>The other way round, for a build code of what is open.</summary>
    public static readonly Function Deflate = L => Answer(L, () =>
    {
        using var to = new MemoryStream();
        using (var pack = new ZLibStream(to, CompressionLevel.SmallestSize)) { byte[] b = Argument(L); pack.Write(b, 0, b.Length); }
        return to.ToArray();
    });

    private static byte[] Argument(IntPtr L, int at = 1)
    {
        IntPtr s = lua_tolstring(L, at, out UIntPtr len);
        var b = new byte[(int)len];
        if (s != IntPtr.Zero) Marshal.Copy(s, b, 0, b.Length);
        return b;
    }

    // Nil when it fails: an exception must not pass through Lua.
    private static int Answer(IntPtr L, Func<byte[]> make)
    {
        byte[] b = null;
        try { b = make(); } catch { }
        if (b == null) lua_pushnil(L); else lua_pushlstring(L, b, (UIntPtr)b.Length);
        return 1;
    }

    [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr luaL_newstate();
    [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern void luaL_openlibs(IntPtr L);
    [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern int luaL_loadbuffer(IntPtr L, byte[] buff, UIntPtr sz, string name);
    [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern int lua_pcall(IntPtr L, int nargs, int nresults, int errfunc);
    [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr lua_tolstring(IntPtr L, int idx, out UIntPtr len);
    [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern void lua_pushlstring(IntPtr L, byte[] s, UIntPtr len);
    [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern void lua_pushnil(IntPtr L);
    [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern void lua_pushcclosure(IntPtr L, Function f, int n);
    [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern void lua_setfield(IntPtr L, int idx, string name);
    [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern void lua_close(IntPtr L);
}
