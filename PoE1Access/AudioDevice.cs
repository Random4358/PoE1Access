using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace PoE1Access;

// The mod's sounds follow Windows' playback device (18 Dec 2026, after Poe2Access's
// "Reconnect audio cues after Windows output changes"). XAudio2 opens the default device once;
// when Windows switches to another one (headphones plugged in, a Bluetooth headset connecting,
// a USB headset pulled out) the cues stayed on the old device or went silent until the mod was
// restarted. Once a second the default device is read here (the Windows multimedia device API,
// off the game's thread); when it changes, or XAudio2 reports the device lost, the sound engine
// is rebuilt at the next cue.
internal static class AudioDevice
{
    private static Timer _timer;
    private static volatile string _current;
    private static int _reading;
    private static bool _warned;

    /// <summary>The default playback device's id ("" while unknown).</summary>
    public static string Current => _current ?? "";

    /// <summary>Raised (on a timer thread) when the default playback device changes.</summary>
    public static event Action Changed;

    public static void Start()
    {
        if (_timer != null) return;
        _current = Read();
        _timer = new Timer(_ => Poll(), null, 1000, 1000);
    }

    public static void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private static void Poll()
    {
        if (Interlocked.Exchange(ref _reading, 1) != 0) return;
        try
        {
            string now = Read();
            if (now.Length == 0) return;   // no device for a moment (switching): wait for the new one
            string was = _current;
            _current = now;
            if (!string.IsNullOrEmpty(was) && was != now) Changed?.Invoke();
        }
        catch { }
        finally { Volatile.Write(ref _reading, 0); }
    }

    private static string Read()
    {
        IMMDeviceEnumerator en = null;
        IMMDevice dev = null;
        try
        {
            en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (en.GetDefaultAudioEndpoint(0 /* eRender */, 0 /* eConsole */, out dev) != 0 || dev == null) return "";
            return dev.GetId(out string id) == 0 ? id ?? "" : "";
        }
        catch (Exception ex)
        {
            if (!_warned) { _warned = true; PluginLog.Write("Audio: cannot read Windows' playback device (" + ex.Message + ")"); }
            return "";
        }
        finally
        {
            if (dev != null) Marshal.ReleaseComObject(dev);
            if (en != null) Marshal.ReleaseComObject(en);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }
}
