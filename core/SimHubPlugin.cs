using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace MozaBridge.Core;

/// <summary>Finds SimHub and installs the bridge's telemetry plugin (MozaMustangTelemetry.dll) into it.</summary>
public static class SimHubPlugin
{
    public const string DllName = "MozaMustangTelemetry.dll";

    /// <summary>SimHub's install folder, or null if SimHub isn't installed.</summary>
    public static string? FindSimHub()
    {
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        foreach (var path in new[] { @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var key = root.OpenSubKey(path);
            if (key == null) continue;
            foreach (var name in key.GetSubKeyNames())
            {
                using var app = key.OpenSubKey(name);
                if (app?.GetValue("DisplayName") is string dn && dn.StartsWith("SimHub version", StringComparison.OrdinalIgnoreCase)
                    && app.GetValue("InstallLocation") is string loc && File.Exists(Path.Combine(loc, "SimHubWPF.exe")))
                    return loc;
            }
        }
        const string fallback = @"C:\Program Files (x86)\SimHub\";
        return File.Exists(Path.Combine(fallback, "SimHubWPF.exe")) ? fallback : null;
    }

    /// <summary>The version of the plugin installed in SimHub, or null if it isn't installed.</summary>
    public static Version? InstalledVersion(string simHubPath)
    {
        var dll = Path.Combine(simHubPath, DllName);
        if (!File.Exists(dll)) return null;
        var v = FileVersionInfo.GetVersionInfo(dll);
        return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
    }

    public static bool SimHubRunning() => Process.GetProcessesByName("SimHubWPF").Length > 0;

    /// <summary>
    /// Copies the plugin into SimHub's folder. SimHub usually lives in Program Files, so this asks for
    /// administrator permission once. Returns null on success, otherwise a message.
    /// </summary>
    public static string? Install(byte[] dll, string simHubPath)
    {
        string temp = Path.Combine(Path.GetTempPath(), $"moza-{Environment.ProcessId}-{DllName}");
        string result = Path.Combine(Path.GetTempPath(), $"moza-{Environment.ProcessId}-install.txt");
        File.WriteAllBytes(temp, dll);
        try { File.Delete(result); } catch { }

        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var script = new StringBuilder();
        script.AppendLine("try {");
        script.AppendLine($"  Copy-Item -LiteralPath {Q(temp)} -Destination {Q(Path.Combine(simHubPath, DllName))} -Force -ErrorAction Stop");
        script.AppendLine($"  'OK' | Set-Content -Encoding utf8 {Q(result)}");
        script.AppendLine($"}} catch {{ $_.Exception.Message | Set-Content -Encoding utf8 {Q(result)} }}");
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script.ToString()));
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            });
            p?.WaitForExit(60000);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return "Cancelled (administrator permission was not given).";
        }
        finally { try { File.Delete(temp); } catch { } }

        string text = File.Exists(result) ? File.ReadAllText(result).Trim() : "The copy gave no result.";
        try { File.Delete(result); } catch { }
        if (text == "OK") return null;
        return text.Contains("being used by another process", StringComparison.OrdinalIgnoreCase)
            ? "SimHub has the old plugin loaded. Close SimHub, then install again."
            : text;
    }
}
