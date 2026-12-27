using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace MozaBridge.Core;

/// <summary>Programs that hold the hub's serial port (or the vJoy device) and stop the bridge from connecting.</summary>
public static class ConflictingApps
{
    public sealed record App(string ProcessName, string FriendlyName, int Pid);

    static readonly (string Process, string Friendly)[] Known =
    [
        ("MOZA Pit House V2", "Pit House"),
        ("MOZA Pit House", "Pit House"),
        ("pithouse-backend", "Pit House backend"),
        ("MOZADeviceService", "MOZA Device Service"),
        ("MOZA Game Service", "MOZA Game Service"),
        ("MozaWheelBridge", "Wheel Bridge (console)"),
    ];

    public static List<App> Find()
    {
        int self = Environment.ProcessId;
        var list = new List<App>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == self) continue;
                foreach (var (name, friendly) in Known)
                    if (string.Equals(p.ProcessName, name, StringComparison.OrdinalIgnoreCase)) { list.Add(new App(p.ProcessName, friendly, p.Id)); break; }
            }
        }
        return list;
    }

    /// <summary>Closes the given programs. Ones that refuse (services running as admin) are retried with one UAC prompt.</summary>
    public static string Close(IEnumerable<App> apps)
    {
        var log = new StringBuilder();
        var denied = new List<App>();
        foreach (var a in apps)
        {
            try
            {
                using var p = Process.GetProcessById(a.Pid);
                p.Kill(entireProcessTree: true);
                p.WaitForExit(3000);
                log.AppendLine($"Closed {a.FriendlyName} ({a.ProcessName}, PID {a.Pid}).");
            }
            catch (ArgumentException) { /* already gone */ }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { denied.Add(a); }
        }
        if (denied.Count > 0)
        {
            string ids = string.Join(",", denied.Select(d => d.Pid));
            try
            {
                using var p = Process.Start(new ProcessStartInfo("powershell.exe",
                    $"-NoProfile -NonInteractive -Command \"Stop-Process -Id {ids} -Force -ErrorAction SilentlyContinue\"")
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                p?.WaitForExit(15000);
                foreach (var d in denied)
                {
                    bool gone;
                    try { using var still = Process.GetProcessById(d.Pid); gone = still.HasExited; }
                    catch (ArgumentException) { gone = true; }
                    log.AppendLine(gone ? $"Closed {d.FriendlyName} ({d.ProcessName}, PID {d.Pid}) as administrator."
                                        : $"Could not close {d.FriendlyName} ({d.ProcessName}, PID {d.Pid}).");
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                log.AppendLine("Some programs need administrator permission to close, and it was not given: " +
                               string.Join(", ", denied.Select(d => d.FriendlyName)));
            }
        }
        return log.ToString().TrimEnd();
    }
}
