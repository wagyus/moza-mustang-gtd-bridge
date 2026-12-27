namespace MozaBridge.Core;

/// <summary>
/// Reads and writes the wheel settings that are confirmed to work (see docs/PROTOCOL.md).
/// Uses the bridge's connection while it runs; otherwise opens the hub's port briefly.
/// </summary>
public sealed class WheelSettings(BridgeEngine engine, Func<string?> portOverride)
{
    public const byte Wheel = 0x17;

    public enum PaddleMode { Buttons = 1, Combined = 2, Split = 3 }
    public enum LedGroup { Rpm = 0, Buttons = 1 }

    public async Task<PaddleMode?> ReadPaddleModeAsync()
    {
        var f = await RequestAsync(0x40, [0x03, 0x01], f => f.Payload.Length >= 2 && f.Payload[0] == 0x03);
        return f is { } r && r.Payload[1] is >= 1 and <= 3 ? (PaddleMode)r.Payload[1] : null;
    }

    public async Task<bool> WritePaddleModeAsync(PaddleMode mode) =>
        await RequestAsync(0x3F, [0x03, (byte)mode]) != null;

    public async Task<int?> ReadBrightnessAsync(LedGroup group)
    {
        byte g = (byte)group;
        var f = await RequestAsync(0x40, [0x1B, g, 0xFF, 0x01], f => f.Payload.Length >= 4 && f.Payload[0] == 0x1B && f.Payload[1] == g);
        return f?.Payload[3];
    }

    public async Task<bool> WriteBrightnessAsync(LedGroup group, int value) =>
        await RequestAsync(0x3F, [0x1B, (byte)group, 0xFF, (byte)Math.Clamp(value, 0, 100)]) != null;

    async Task<MozaFrame.Frame?> RequestAsync(byte grp, byte[] payload, Func<MozaFrame.Frame, bool>? match = null)
    {
        if (engine.IsConnected)
        {
            try { return await engine.RequestAsync(grp, Wheel, payload, 300, match).WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { return null; }
        }
        if (engine.IsRunning)
            throw new InvalidOperationException("The bridge is running but not connected to the hub yet. Try again once it's connected, or stop the bridge.");

        return await Task.Run(() =>
        {
            string port = portOverride() ?? HubPort.Find() ?? throw new InvalidOperationException("MOZA Universal Hub not found. Is it plugged in?");
            MozaLink link;
            try { link = new MozaLink(port); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException($"{port} is busy. Close Pit House and its services first."); }
            using (link)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    var f = link.Request(grp, Wheel, payload, 300, match);
                    if (f != null) return f;
                }
                return null;
            }
        });
    }
}
