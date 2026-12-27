using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace MozaBridge.Core;

public enum GamepadState
{
    /// <summary>The hub isn't connected (no device for this interface).</summary>
    NotPresent,
    /// <summary>Windows lists it as a game controller.</summary>
    Active,
    /// <summary>Disabled: hidden from games.</summary>
    Disabled,
    /// <summary>A disable (or enable) is queued and needs a Windows restart.</summary>
    RestartRequired,
    /// <summary>Present but not running for another reason.</summary>
    Inactive,
}

public sealed record HubGamepad(int Number, string Interface, GamepadState State, IReadOnlyList<string> InstanceIds, IReadOnlyList<string> HidInstanceIds, IReadOnlyList<string> DisabledInstanceIds);

/// <summary>
/// The Universal Hub's two HID game-controller interfaces (MI_02 = "Universal Hub 1", MI_03 = "Universal Hub 2").
/// They carry none of the wheel's inputs but show up in games as extra controllers.
/// </summary>
public static class HubGamepads
{
    const string HubId = "VID_346E&PID_0020";
    static readonly (int Number, string Mi)[] Interfaces = [(1, "MI_02"), (2, "MI_03")];

    public static IReadOnlyList<HubGamepad> Query()
    {
        var all = DeviceIds("USB").Concat(DeviceIds("HID"))
            .Where(id => id.Contains(HubId, StringComparison.OrdinalIgnoreCase)).ToList();
        var result = new List<HubGamepad>();
        foreach (var (num, mi) in Interfaces)
        {
            var ids = all.Where(id => id.Contains($"{HubId}&{mi}", StringComparison.OrdinalIgnoreCase)).ToList();
            var hid = ids.Where(id => id.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase)).ToList();
            var disabled = new List<string>();
            bool anyDisabledNow = false, anyPending = false, hidStarted = false;
            foreach (var id in ids)
            {
                var (status, problem, ok) = NodeStatus(id);
                bool flagged = ConfigFlagDisabled(id);
                bool started = ok && (status & DN_STARTED) != 0 && (status & DN_HAS_PROBLEM) == 0;
                if (ok && (status & DN_HAS_PROBLEM) != 0 && problem == CM_PROB_DISABLED) { anyDisabledNow = true; disabled.Add(id); }
                else if (flagged) { anyPending = true; disabled.Add(id); }
                if (ok && ((status & DN_NEED_RESTART) != 0 || ((status & DN_HAS_PROBLEM) != 0 && problem == CM_PROB_NEED_RESTART))) anyPending = true;
                if (hid.Contains(id) && started) hidStarted = true;
            }
            GamepadState st = ids.Count == 0 ? GamepadState.NotPresent
                : anyPending ? GamepadState.RestartRequired
                : anyDisabledNow ? GamepadState.Disabled
                : hidStarted ? GamepadState.Active
                : GamepadState.Inactive;
            result.Add(new HubGamepad(num, mi, st, ids, hid, disabled));
        }
        return result;
    }

    /// <summary>Disables the active hub game controllers with pnputil (one UAC prompt). Returns pnputil's output.</summary>
    public static string Disable(IEnumerable<HubGamepad> pads)
    {
        var targets = pads.Where(p => p.State == GamepadState.Active)
            .SelectMany(p => p.HidInstanceIds.Count > 0 ? p.HidInstanceIds : p.InstanceIds).Distinct().ToList();
        if (targets.Count == 0) return "Nothing to disable.";
        return RunPnputilElevated(targets.Select(id => ("disable", id)));
    }

    /// <summary>Re-enables disabled hub game controllers with pnputil (one UAC prompt). Returns pnputil's output.</summary>
    public static string Enable(IEnumerable<HubGamepad> pads)
    {
        var targets = pads.SelectMany(p => p.DisabledInstanceIds).Distinct().ToList();
        if (targets.Count == 0) return "Nothing to enable.";
        return RunPnputilElevated(targets.Select(id => ("enable", id)));
    }

    static string RunPnputilElevated(IEnumerable<(string Verb, string Id)> ops)
    {
        string outFile = Path.Combine(Path.GetTempPath(), $"moza-pnputil-{Environment.ProcessId}.txt");
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var sb = new StringBuilder();
        sb.AppendLine("$pnp = Join-Path $env:SystemRoot 'System32\\pnputil.exe'");
        sb.AppendLine("$out = @()");
        foreach (var (verb, id) in ops)
        {
            sb.AppendLine($"$out += '> pnputil /{verb}-device {id.Replace("'", "''")}'");
            sb.AppendLine($"$out += (& $pnp '/{verb}-device' {Q(id)} 2>&1 | Out-String).Trim()");
        }
        sb.AppendLine($"$out | Set-Content -Encoding utf8 {Q(outFile)}");
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(sb.ToString()));

        try { File.Delete(outFile); } catch { }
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
        try { return File.Exists(outFile) ? File.ReadAllText(outFile).Trim() : "pnputil gave no output."; }
        finally { try { File.Delete(outFile); } catch { } }
    }

    // ---- Configuration Manager (cfgmgr32) ----
    const int CR_SUCCESS = 0;
    const int CM_GETIDLIST_FILTER_ENUMERATOR = 0x1, CM_GETIDLIST_FILTER_PRESENT = 0x100;
    const int DN_STARTED = 0x8, DN_NEED_RESTART = 0x100, DN_HAS_PROBLEM = 0x400;
    const int CM_PROB_NEED_RESTART = 14, CM_PROB_DISABLED = 22;
    const int CONFIGFLAG_DISABLED = 0x1;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out int len, string? filter, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string? filter, char[] buffer, int len, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out int devInst, string id, int flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_Status(out int status, out int problem, int devInst, int flags);

    static List<string> DeviceIds(string enumerator)
    {
        const int flags = CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT;
        if (CM_Get_Device_ID_List_SizeW(out int len, enumerator, flags) != CR_SUCCESS || len <= 1) return [];
        var buf = new char[len];
        if (CM_Get_Device_ID_ListW(enumerator, buf, len, flags) != CR_SUCCESS) return [];
        return new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    static (int Status, int Problem, bool Ok) NodeStatus(string id)
    {
        if (CM_Locate_DevNodeW(out int dev, id, 0) != CR_SUCCESS) return (0, 0, false);
        return CM_Get_DevNode_Status(out int st, out int prob, dev, 0) == CR_SUCCESS ? (st, prob, true) : (0, 0, false);
    }

    /// <summary>The persisted "disabled" flag. Set while the device still runs means the disable waits for a restart.</summary>
    static bool ConfigFlagDisabled(string id)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{id}");
            return k?.GetValue("ConfigFlags") is int f && (f & CONFIGFLAG_DISABLED) != 0;
        }
        catch { return false; }
    }
}
