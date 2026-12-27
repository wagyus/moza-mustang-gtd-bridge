using System.Reflection;
using System.Runtime.InteropServices;

namespace MozaWheelBridge;

/// <summary>Minimal P/Invoke wrapper for vJoyInterface.dll (vJoy 2.x).</summary>
static class VJoy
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
}
