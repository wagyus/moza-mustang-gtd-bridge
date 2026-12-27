using System.Diagnostics;

namespace MozaBridge.Core;

/// <summary>
/// Tracks vJoy button and axis state, only sends changes, and supports timed pulses.
/// Read-only accessors are safe to call from another thread (for example a UI) while the bridge runs.
/// </summary>
public sealed class VjoyOutput
{
    public const int MaxButtons = 128;

    readonly uint id;
    readonly int pulseMs, gapMs;
    readonly bool[] held = new bool[MaxButtons + 1];      // logical state from the wheel
    readonly bool[] sent = new bool[MaxButtons + 1];      // what vJoy currently shows
    readonly int[] pending = new int[MaxButtons + 1];     // queued pulses
    readonly int[] presses = new int[MaxButtons + 1];     // rising edges sent to vJoy, for UIs
    readonly long[] pulseUntil = new long[MaxButtons + 1];
    readonly long[] gapUntil = new long[MaxButtons + 1];
    readonly Stopwatch clock = Stopwatch.StartNew();

    int lastL = -1, lastR = -1;
    volatile int clutchL, clutchR;
    volatile bool split;

    public VjoyOutput(uint id, int buttonCount, int pulseMs, int gapMs)
    {
        this.id = id; ButtonCount = Math.Min(buttonCount, MaxButtons); this.pulseMs = pulseMs; this.gapMs = gapMs;
    }

    public uint DeviceId => id;
    public int ButtonCount { get; }

    /// <summary>Left / right clutch, raw 0-255 (only meaningful in Split paddle mode).</summary>
    public int ClutchLeft => clutchL;
    public int ClutchRight => clutchR;
    public bool SplitMode { get => split; internal set => split = value; }

    /// <summary>True while vJoy shows the button pressed (1-based).</summary>
    public bool IsDown(int button) => button is >= 1 and <= MaxButtons && Volatile.Read(ref sent[button]);

    /// <summary>Number of presses vJoy has shown for this button since the bridge started (1-based).</summary>
    public int PressCount(int button) => button is >= 1 and <= MaxButtons ? Volatile.Read(ref presses[button]) : 0;

    public void SetClutch(int left, int right)
    {
        clutchL = left; clutchR = right;
        if (left == lastL && right == lastR) return;
        lastL = left; lastR = right;
        static int Scale(int v) => VJoy.AxisMin + v * (VJoy.AxisMax - VJoy.AxisMin) / 255;
        VJoy.SetAxis(Scale(left), id, VJoy.AxisRX);
        VJoy.SetAxis(Scale(right), id, VJoy.AxisRY);
        VJoy.SetAxis(Scale(Math.Max(left, right)), id, VJoy.AxisZ);
    }

    public void ResetClutch() { lastL = lastR = -1; SetClutch(0, 0); }

    public void Set(int btn, bool down) { if (btn >= 1 && btn <= ButtonCount) held[btn] = down; }
    public void Pulse(int btn, int count) { if (btn >= 1 && btn <= ButtonCount) pending[btn] = Math.Min(pending[btn] + count, 8); }

    public void Tick()
    {
        long now = clock.ElapsedMilliseconds;
        for (int b = 1; b <= ButtonCount; b++)
        {
            bool pulsing = now < pulseUntil[b];
            if (!pulsing && pending[b] > 0 && now >= gapUntil[b])
            {
                pending[b]--; pulseUntil[b] = now + pulseMs; gapUntil[b] = now + pulseMs + gapMs; pulsing = true;
            }
            bool want = held[b] || pulsing;
            if (want != sent[b])
            {
                VJoy.SetBtn(want, id, (byte)b);
                Volatile.Write(ref sent[b], want);
                if (want) Interlocked.Increment(ref presses[b]);
            }
        }
    }

    public void ReleaseAll()
    {
        Array.Clear(held); Array.Clear(pending); Array.Clear(pulseUntil); Array.Clear(gapUntil);
        ResetClutch();
        for (int b = 1; b <= ButtonCount; b++)
            if (sent[b]) { VJoy.SetBtn(false, id, (byte)b); Volatile.Write(ref sent[b], false); }
    }
}
