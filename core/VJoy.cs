using System.Runtime.InteropServices;

namespace MozaBridge.Core;

/// <summary>Minimal P/Invoke wrapper for vJoyInterface.dll (vJoy 2.x).</summary>
public static class VJoy
{
    const string Dll = "vJoyInterface";

    public enum Status { Own = 0, Free = 1, Busy = 2, Missing = 3, Unknown = 4 }

    // HID usages for SetAxis
    public const uint AxisX = 0x30, AxisY = 0x31, AxisZ = 0x32, AxisRX = 0x33, AxisRY = 0x34, AxisRZ = 0x35, Slider0 = 0x36, Slider1 = 0x37;
    public const int AxisMin = 1, AxisMax = 0x8000;

    static VJoy()
    {
        NativeLibrary.SetDllImportResolver(typeof(VJoy).Assembly, (name, asm, path) =>
        {
            if (name != Dll) return IntPtr.Zero;
            foreach (var p in new[] { @"C:\Program Files\vJoy\x64\vJoyInterface.dll", Path.Combine(AppContext.BaseDirectory, "vJoyInterface.dll") })
                if (File.Exists(p) && NativeLibrary.TryLoad(p, out var h)) return h;
            return IntPtr.Zero;
        });
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern bool vJoyEnabled();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int GetVJDStatus(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern bool AcquireVJD(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void RelinquishVJD(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern bool ResetVJD(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern bool SetBtn(bool value, uint id, byte button);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern bool SetAxis(int value, uint id, uint axis);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int GetVJDButtonNumber(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern bool GetVJDAxisExist(uint id, uint axis);

    public static Status GetStatus(uint id) => (Status)GetVJDStatus(id);

    /// <summary>Checks the driver and device, then acquires it. Returns null on success, otherwise a readable reason.</summary>
    public static string? TryAcquire(uint id)
    {
        try
        {
            if (!vJoyEnabled()) return "vJoy is not installed or its driver is disabled.";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return "vJoy is not installed (vJoyInterface.dll not found). Install vJoy 2.2 or newer.";
        }
        switch (GetStatus(id))
        {
            case Status.Missing:
            case Status.Unknown:
                return $"vJoy device {id} is not configured. Open \"Configure vJoy\", enable device {id} with 128 buttons and axes RX, RY, Z.";
            case Status.Busy:
                return $"vJoy device {id} is in use by another program (is another bridge running?).";
        }
        return AcquireVJD(id) ? null : $"Could not acquire vJoy device {id}.";
    }
}
