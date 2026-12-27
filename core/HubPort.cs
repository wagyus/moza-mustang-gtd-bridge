using System.IO.Ports;
using Microsoft.Win32;

namespace MozaBridge.Core;

public static class HubPort
{
    /// <summary>Finds the COM port of a connected MOZA Universal Hub (USB 346E:0020, interface MI_00).</summary>
    public static string? Find()
    {
        // HKLM\SYSTEM\CurrentControlSet\Enum\USB\VID_346E&PID_0020&MI_00\<instance>\Device Parameters\PortName
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB\VID_346E&PID_0020&MI_00");
        if (key == null) return null;
        var present = new HashSet<string>(SerialPort.GetPortNames(), StringComparer.OrdinalIgnoreCase);
        foreach (var inst in key.GetSubKeyNames())
        {
            using var dp = key.OpenSubKey($@"{inst}\Device Parameters");
            if (dp?.GetValue("PortName") is string p && present.Contains(p)) return p;
        }
        return null;
    }

    public static string[] ListPorts() =>
        SerialPort.GetPortNames().Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => int.TryParse(p.AsSpan(3), out int n) ? n : int.MaxValue).ToArray();
}
