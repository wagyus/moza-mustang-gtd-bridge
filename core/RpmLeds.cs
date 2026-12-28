using System.Diagnostics;

namespace MozaBridge.Core;

/// <summary>One telemetry update, as sent by the SimHub plugin (or the app's test slider).</summary>
public readonly record struct TelemetrySample(
    bool GameRunning,
    double Rpm,
    double MaxRpm,
    /// <summary>SimHub's CarSettings_CurrentDisplayedRPMPercent: 0-100 between the car's minimum shown RPM and max RPM.</summary>
    double RpmPercent,
    /// <summary>SimHub's CarSettings_RedLineDisplayedPercent: where the redline sits on the same 0-100 scale (0 if unknown).</summary>
    double RedlinePercent,
    bool RedlineReached,
    bool PitLimiter,
    string Game);

/// <summary>How the RPM LEDs react to telemetry. All values are safe to change while the bridge runs.</summary>
public sealed class RpmLedSettings
{
    public const int Count = 16;

    /// <summary>Let game telemetry drive the RPM LEDs. When off, they keep the wheel's idle effect.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>One color per LED, left to right. Sent to the wheel as its telemetry palette.</summary>
    public Rgb[] Palette { get; set; }

    public RpmLedSettings() { Palette = SchemePalette(RpmScheme.GreenYellowRed); }

    /// <summary>The RPM percent (SimHub's displayed scale) where the first LED lights.</summary>
    public double StartPercent { get; set; } = 60;

    /// <summary>Flash every LED when SimHub says the redline is reached (the shift point).</summary>
    public bool FlashAtRedline { get; set; } = true;

    /// <summary>Alternate the two halves while the pit limiter is on.</summary>
    public bool PitLimiterPattern { get; set; } = true;

    /// <summary>The order the LEDs light in as RPM climbs.</summary>
    public RpmFill Fill { get; set; } = RpmFill.LeftToRight;

    /// <summary>Which LEDs make up the bar. The physical layout is 3 on the left, 10 across the top, 3 on the right.</summary>
    public RpmArea Area { get; set; } = RpmArea.All;

    // Physical layout: LEDs 0-2 left group, 3-12 top strip, 13-15 right group.
    public const int TopFirst = 3, TopLast = 12;

    /// <summary>The LEDs in the bar, left to right.</summary>
    public int[] BarLeds() => Area == RpmArea.TopStrip
        ? Enumerable.Range(TopFirst, TopLast - TopFirst + 1).ToArray()
        : Enumerable.Range(0, Count).ToArray();

    /// <summary>
    /// For each LED: the step at which it lights (0 = first), or -1 if it isn't part of the bar; plus the number of steps.
    /// LEDs that light together (the pairs in outside-in and inside-out) share a step.
    /// </summary>
    public (int[] Step, int Steps) FillSteps()
    {
        var bar = BarLeds();
        int n = bar.Length, half = (n + 1) / 2;
        var step = Enumerable.Repeat(-1, Count).ToArray();
        int steps = Fill is RpmFill.OutsideIn or RpmFill.InsideOut ? half : n;
        for (int k = 0; k < n; k++)
        {
            int edge = Math.Min(k, n - 1 - k);   // 0 at both ends, rising toward the middle
            step[bar[k]] = Fill switch
            {
                RpmFill.RightToLeft => n - 1 - k,
                RpmFill.OutsideIn => edge,
                RpmFill.InsideOut => half - 1 - edge,
                _ => k,
            };
        }
        return (step, steps);
    }

    /// <summary>A palette that colors the LEDs by when they light, so it follows the fill pattern.</summary>
    public Rgb[] SchemePalette(RpmScheme scheme)
    {
        var (step, steps) = FillSteps();
        var pal = new Rgb[Count];
        for (int i = 0; i < Count; i++)
        {
            double t = step[i] < 0 ? 0 : steps <= 1 ? 1 : step[i] / (double)(steps - 1);   // 0 first .. 1 last
            pal[i] = scheme switch
            {
                RpmScheme.GreenRedBlue => t < 0.45 ? new(0, 255, 0) : t < 0.8 ? new(255, 0, 0) : new(0, 64, 255),
                _ => t < 0.4 ? new(0, 255, 0) : t < 0.7 ? new(255, 208, 0) : new(255, 0, 0),
            };
        }
        return pal;
    }

    public static Rgb[] DefaultPalette() => new RpmLedSettings().Palette;
}

public enum RpmFill { LeftToRight, RightToLeft, OutsideIn, InsideOut }
public enum RpmArea { All, TopStrip }
public enum RpmScheme { GreenYellowRed, GreenRedBlue }

/// <summary>
/// Drives the wheel's 16 RPM LEDs from telemetry. The bridge thread calls <see cref="Service"/> between input
/// polls; telemetry arrives from any thread through <see cref="Update"/>.
/// Wire format (see docs/PROTOCOL.md): palette 3F 17 19 00 [idx R G B] (up to 5 per frame), then live mask 3F 17 1A 00 lo hi.
/// </summary>
public sealed class RpmLeds
{
    const int StaleMs = 1500;         // no telemetry for this long: hand the LEDs back to the wheel's idle effect
    /// <summary>Minimum time between mask frames: 15 ms on the serial port, more when sharing AZOM's connection.</summary>
    public int MinGapMs { get; set; } = 15;
    const int KeepAliveMs = 250;      // resend an unchanged mask so the wheel doesn't fall back to idle

    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly object gate = new();
    TelemetrySample sample;
    long sampleAt = -1;
    double? testPercent;

    bool active, paletteDirty = true;
    int lastMask = -1;
    long lastSentAt = -10_000;

    public RpmLedSettings Settings { get; } = new();

    /// <summary>The mask last sent to the wheel (bit 0 = first LED), or 0 when idle. For the UI preview.</summary>
    public int CurrentMask { get; private set; }

    /// <summary>True while telemetry is driving the LEDs.</summary>
    public bool Active => active;

    /// <summary>The latest telemetry and how old it is, for the UI.</summary>
    public (TelemetrySample Sample, double AgeMs)? Latest
    {
        get { lock (gate) return sampleAt < 0 ? null : (sample, clock.ElapsedMilliseconds - sampleAt); }
    }

    public void Update(TelemetrySample s)
    {
        lock (gate) { sample = s; sampleAt = clock.ElapsedMilliseconds; }
    }

    /// <summary>While set, the LEDs show this RPM percent instead of game data (the app's test slider). Null to stop.</summary>
    public void SetTest(double? percent) { lock (gate) testPercent = percent; }

    /// <summary>Call after changing the palette so it is sent again.</summary>
    public void PaletteChanged() => paletteDirty = true;

    /// <summary>Call when the bridge (re)connects: the wheel may have lost the palette.</summary>
    public void ResetSession() { active = false; paletteDirty = true; lastMask = -1; CurrentMask = 0; }

    public void Service(IMozaLink link)
    {
        long now = clock.ElapsedMilliseconds;
        TelemetrySample s; long at; double? test;
        lock (gate) { s = sample; at = sampleAt; test = testPercent; }

        bool live = test != null || (Settings.Enabled && at >= 0 && now - at < StaleMs && s.GameRunning);
        if (!live)
        {
            if (active)
            {
                link.Send(0x3F, 0x17, [0x1A, 0x00, 0x00, 0x00]);   // clear; the wheel resumes its idle effect later
                active = false; lastMask = -1; CurrentMask = 0;
            }
            return;
        }

        if (!active || paletteDirty)
        {
            SendPalette(link);
            active = true; paletteDirty = false; lastMask = -1;
        }

        int mask = test is { } pct ? Bar(pct) : Compute(s, now);
        if (now - lastSentAt < MinGapMs) return;
        if (mask == lastMask && now - lastSentAt < KeepAliveMs) return;
        link.Send(0x3F, 0x17, [0x1A, 0x00, (byte)(mask & 0xFF), (byte)(mask >> 8)]);
        lastMask = mask; lastSentAt = now; CurrentMask = mask;
    }

    void SendPalette(IMozaLink link)
    {
        var pal = Settings.Palette;
        for (int start = 0; start < RpmLedSettings.Count; start += 5)
        {
            int n = Math.Min(5, RpmLedSettings.Count - start);
            var p = new byte[2 + n * 4];
            p[0] = 0x19; p[1] = 0x00;
            for (int k = 0; k < n; k++)
            {
                int i = start + k;
                var c = i < pal.Length ? pal[i] : default;
                p[2 + k * 4] = (byte)i; p[3 + k * 4] = c.R; p[4 + k * 4] = c.G; p[5 + k * 4] = c.B;
            }
            link.Send(0x3F, 0x17, p);
        }
    }

    int Compute(TelemetrySample s, long now)
    {
        var o = Settings;
        int all = BarMask(int.MaxValue);
        if (o.PitLimiterPattern && s.PitLimiter)
            return (now / 300) % 2 == 0 ? all & 0x00FF : all & 0xFF00;
        if (o.FlashAtRedline && s.RedlineReached)
            return (now / 100) % 2 == 0 ? all : 0;
        double end = s.RedlinePercent > o.StartPercent ? s.RedlinePercent : 100;
        return Bar(s.RpmPercent, end);
    }

    /// <summary>A bar graph that fills in the configured pattern as the percent climbs from StartPercent to end.</summary>
    int Bar(double percent, double end = 100)
    {
        double start = Math.Clamp(Settings.StartPercent, 0, 99);
        if (end <= start) end = 100;
        var (_, steps) = Settings.FillSteps();
        double f = (percent - start) / (end - start);
        int lit = percent <= start ? 0 : (int)Math.Ceiling(Math.Clamp(f, 0, 1) * steps);
        return BarMask(lit);
    }

    /// <summary>The mask with the first <paramref name="litSteps"/> steps of the fill pattern lit.</summary>
    int BarMask(int litSteps)
    {
        var (step, _) = Settings.FillSteps();
        int mask = 0;
        for (int i = 0; i < RpmLedSettings.Count; i++)
            if (step[i] >= 0 && step[i] < litSteps) mask |= 1 << i;
        return mask;
    }
}
