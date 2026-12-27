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

    // ---- Button LED colors: read 40 17 1F 01 FF <led> 00 00 00, write 3F 17 1F 01 FF <led> R G B ----

    /// <summary>The factory button color: a pale cyan that looks white on the wheel.</summary>
    public static readonly Rgb FactoryButtonColor = new(0x56, 0xF7, 0xFC);

    /// <summary>
    /// The Mustang GTD's button LEDs: LED index and the bridge's button number under it, in button order.
    /// LED 12 stores a color but has no visible LED, so it is left out.
    /// </summary>
    public static readonly IReadOnlyList<(int Led, int Button)> ButtonLeds =
    [
        (0, 19), (11, 20), (10, 21), (1, 22), (2, 23), (3, 24),
        (7, 32), (8, 33), (9, 34), (6, 35), (5, 36), (4, 37),
    ];

    /// <summary>Reads the color of each LED index given. A null entry means the wheel didn't answer for it.</summary>
    public Task<Rgb?[]> ReadButtonColorsAsync(IReadOnlyList<int> leds) =>
        BatchAsync(leds.Select(led => ((byte)0x40, ColorPayload(led, default), (Func<MozaFrame.Frame, bool>?)MatchColor(led, null))).ToList(),
            frames => frames.Select(f => f is { } r ? new Rgb(r.Payload[4], r.Payload[5], r.Payload[6]) : (Rgb?)null).ToArray());

    /// <summary>Writes a color per LED index. Returns the LEDs the wheel did not confirm.</summary>
    public Task<int[]> WriteButtonColorsAsync(IReadOnlyList<(int Led, Rgb Color)> colors) =>
        BatchAsync(colors.Select(c => ((byte)0x3F, ColorPayload(c.Led, c.Color), (Func<MozaFrame.Frame, bool>?)MatchColor(c.Led, c.Color))).ToList(),
            frames => colors.Where((_, i) => frames[i] == null).Select(c => c.Led).ToArray());

    static byte[] ColorPayload(int led, Rgb c) => [0x1F, 0x01, 0xFF, (byte)led, c.R, c.G, c.B];

    // The wheel echoes the stored color, so a write is confirmed only when the echo matches.
    static Func<MozaFrame.Frame, bool> MatchColor(int led, Rgb? expect) => f =>
        f.Payload.Length >= 7 && f.Payload[0] == 0x1F && f.Payload[1] == 0x01 && f.Payload[3] == led &&
        (expect is not { } e || (f.Payload[4] == e.R && f.Payload[5] == e.G && f.Payload[6] == e.B));

    // ---- Transport ----

    Task<MozaFrame.Frame?> RequestAsync(byte grp, byte[] payload, Func<MozaFrame.Frame, bool>? match = null) =>
        BatchAsync([(grp, payload, match)], frames => frames[0]);

    /// <summary>
    /// Sends requests in order: through the bridge's connection while it is connected, otherwise over one
    /// short-lived connection to the hub. Each request is tried up to 3 times.
    /// </summary>
    async Task<T> BatchAsync<T>(IReadOnlyList<(byte Grp, byte[] Payload, Func<MozaFrame.Frame, bool>? Match)> requests,
                                Func<MozaFrame.Frame?[], T> result)
    {
        var frames = new MozaFrame.Frame?[requests.Count];
        if (engine.IsConnected)
        {
            for (int i = 0; i < requests.Count; i++)
            {
                var (grp, payload, match) = requests[i];
                for (int attempt = 0; attempt < 3 && frames[i] == null; attempt++)
                {
                    try { frames[i] = await engine.RequestAsync(grp, Wheel, payload, 300, match).WaitAsync(TimeSpan.FromSeconds(3)); }
                    catch (TimeoutException) { }
                }
            }
            return result(frames);
        }
        if (engine.IsRunning)
            throw new InvalidOperationException("The bridge is running but not connected to the hub yet. Try again once it's connected, or stop the bridge.");

        await Task.Run(() =>
        {
            string port = portOverride() ?? HubPort.Find() ?? throw new InvalidOperationException("MOZA Universal Hub not found. Is it plugged in?");
            MozaLink link;
            try { link = new MozaLink(port); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException($"{port} is busy. Close Pit House and its services first."); }
            using (link)
            {
                for (int i = 0; i < requests.Count; i++)
                {
                    var (grp, payload, match) = requests[i];
                    for (int attempt = 0; attempt < 3 && frames[i] == null; attempt++)
                        frames[i] = link.Request(grp, Wheel, payload, 300, match);
                }
            }
        });
        return result(frames);
    }
}

/// <summary>An LED color.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParse(string? text, out Rgb color)
    {
        color = default;
        var s = (text ?? "").Trim().TrimStart('#');
        if (s.Length != 6 || !uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out uint v)) return false;
        color = new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }
}
