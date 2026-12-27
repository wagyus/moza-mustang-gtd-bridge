// MOZA Mustang GTD wheel -> vJoy bridge
// Polls the wheel's input state (group 0x44, device 0x17) through the MOZA Universal Hub's
// serial port and mirrors it onto vJoy device 1. Pit House must be closed (it holds the port).
//
// vJoy button layout (1-based):
//   1-48    momentary buttons (state bytes 12-17, bit 0 of byte 12 = button 1)
//   49-56   encoder steps, one button per direction counter (short press per step)
//   57-104  rotary switches A-D (state bytes 0-3), 12 positions each (short press on entering)
//   105-112 rotary switches A-D, "step up" / "step down" - only with --rotary-steps (off by default)
//   113-120 knob step counters (state bytes 6-9, one nibble per direction), short press per step
//   121-128 unused
// Axes (wheel paddle mode must be "Split" = 3): RX = left clutch, RY = right clutch, Z = max of both.
// In Split mode state bytes 21/22 carry the paddles (0-255) instead of encoder counters.
using System.Diagnostics;
using System.IO.Ports;
using Microsoft.Win32;
using MozaWheelBridge;

const uint VjoyId = 1;
const int PulseMs = 80;      // length of a generated press
const int PulseGapMs = 40;   // gap between queued presses on the same button

string? portArg = args.FirstOrDefault(a => a.StartsWith("COM", StringComparison.OrdinalIgnoreCase));
bool verbose = args.Contains("-v");
bool holdRotaries = args.Contains("--hold-rotaries");
bool rotarySteps = args.Contains("--rotary-steps");   // off by default: positions only

Console.Title = "MOZA wheel bridge";
Console.WriteLine("MOZA Mustang GTD -> vJoy bridge. Close Pit House while this runs. Ctrl+C to quit.");

if (!VJoy.vJoyEnabled()) { Fail("vJoy driver is not enabled or not installed."); return 1; }
var st = VJoy.GetStatus(VjoyId);
if (st is VJoy.Status.Missing or VJoy.Status.Unknown) { Fail($"vJoy device {VjoyId} is not configured (status {st})."); return 1; }
if (st == VJoy.Status.Busy) { Fail($"vJoy device {VjoyId} is in use by another program."); return 1; }
if (!VJoy.AcquireVJD(VjoyId)) { Fail("Could not acquire vJoy device 1."); return 1; }
int vjButtons = VJoy.GetVJDButtonNumber(VjoyId);
Console.WriteLine($"vJoy device {VjoyId} acquired ({vjButtons} buttons).");
if (vjButtons < 128) Console.WriteLine("  Warning: configure vJoy device 1 with 128 buttons to expose every control.");
VJoy.ResetVJD(VjoyId);

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

var vj = new VjoyState(VjoyId, vjButtons, PulseMs, PulseGapMs);
try
{
    while (!cts.IsCancellationRequested)
    {
        string? port = portArg ?? FindHubPort();
        if (port == null) { Status("Waiting for the MOZA Universal Hub (USB 346E:0020)..."); Thread.Sleep(2000); continue; }
        try { RunSession(port, vj, cts.Token); }
        catch (UnauthorizedAccessException) { Status($"{port} is busy - close Pit House / MOZA services. Retrying..."); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException) { Status($"Connection lost ({ex.Message}). Reconnecting..."); }
        vj.ReleaseAll();
        if (!cts.IsCancellationRequested) Thread.Sleep(2000);
    }
}
finally
{
    vj.ReleaseAll();
    VJoy.RelinquishVJD(VjoyId);
    Console.WriteLine("\nStopped; vJoy device released.");
}
return 0;

void RunSession(string portName, VjoyState vj, CancellationToken ct)
{
    using var sp = new SerialPort(portName, 115200) { DtrEnable = true, RtsEnable = true, ReadTimeout = 50, WriteTimeout = 200 };
    sp.Open();
    var stream = sp.BaseStream;
    byte[] req = MozaFrame.Build(0x44, 0x17, []);
    var parser = new MozaFrame.Parser();
    var mapper = new WheelMapper(vj, holdRotaries, rotarySteps);
    byte[] rx = new byte[512];
    var sw = Stopwatch.StartNew(); long polls = 0, misses = 0, lastReport = 0; int consecutiveMiss = 0;
    Status($"Connected on {portName}. Bridging wheel inputs to vJoy...");

    while (!ct.IsCancellationRequested)
    {
        stream.Write(req, 0, req.Length);
        polls++;
        byte[]? state = null;
        var deadline = sw.ElapsedMilliseconds + 30;
        while (state == null && sw.ElapsedMilliseconds < deadline)
        {
            int n;
            try { n = stream.Read(rx, 0, rx.Length); } catch (TimeoutException) { break; }
            foreach (var fr in parser.Feed(rx, n))
                if (fr.Group == 0xC4 && fr.Device == 0x71 && fr.Payload.Length == 26) state = fr.Payload;
        }
        if (state == null)
        {
            misses++;
            if (++consecutiveMiss == 100) Status("Wheel not answering (is it connected to the hub?)...");
            vj.Tick();
            continue;
        }
        if (consecutiveMiss >= 100) Status($"Wheel answering again on {portName}.");
        consecutiveMiss = 0;
        mapper.Update(state);
        vj.Tick();
        if (verbose && sw.ElapsedMilliseconds - lastReport > 5000)
        {
            lastReport = sw.ElapsedMilliseconds;
            Console.WriteLine($"  {polls * 1000 / Math.Max(1, sw.ElapsedMilliseconds)} polls/s, {misses} missed");
        }
    }
}

static string? FindHubPort()
{
    // USB\VID_346E&PID_0020&MI_00\<instance>\Device Parameters\PortName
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

static void Status(string msg) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {msg}");
static void Fail(string msg) { Console.ForegroundColor = ConsoleColor.Red; Console.WriteLine(msg); Console.ResetColor(); }

/// <summary>Turns raw 0x44 state into vJoy buttons.</summary>
sealed class WheelMapper(VjoyState vj, bool holdRotaries, bool rotarySteps)
{
    byte[]? prev;

    public void Update(byte[] s)
    {
        // 1-48: momentary buttons
        for (int i = 0; i < 48; i++)
            vj.Set(1 + i, (s[12 + i / 8] & (1 << (i % 8))) != 0);

        if (prev == null)
        {
            prev = (byte[])s.Clone(); InitRotaries(s); KnobButtons(s, null);
            if ((s[19] & 0x02) != 0) vj.SetClutch(s[21], s[22]);
            Console.WriteLine((s[19] & 0x02) != 0
                ? "  Paddle mode: Split - clutch on axes RX (left), RY (right), Z (combined)."
                : "  Paddle mode is not Split - clutch paddles act as buttons (no clutch axes).");
            return;
        }

        // Paddle mode "Split" (byte 19 bit 1 set): bytes 21/22 are the analog clutch paddles (0-255)
        bool split = (s[19] & 0x02) != 0;
        if (split) vj.SetClutch(s[21], s[22]);

        // 49-56: encoder direction counters (nibbles of bytes 20-23; 21/22 skipped in split mode)
        for (int c = 0; c < 8; c++)
        {
            int b = 20 + c / 2, shift = (c % 2) * 4;
            if (split && (b == 21 || b == 22)) continue;
            if ((prev[19] & 0x02) != (s[19] & 0x02)) break;   // mode just changed: skip one frame
            int now = (s[b] >> shift) & 0xF, before = (prev[b] >> shift) & 0xF;
            int steps = (now - before + 16) % 16;
            if (steps is > 0 and < 8) vj.Pulse(49 + c, steps);
        }

        // 57-112: rotary switches A-D (bytes 0-3, positions 1-12)
        for (int r = 0; r < 4; r++)
        {
            int now = s[r], before = prev[r];
            if (now == before || now < 1 || now > 12) continue;
            int pos = 57 + r * 12 + (now - 1);
            if (holdRotaries) { if (before is >= 1 and <= 12) vj.Set(57 + r * 12 + (before - 1), false); vj.Set(pos, true); }
            else vj.Pulse(pos, 1);
            if (rotarySteps && before is >= 1 and <= 12)
            {
                int d = (now - before + 12) % 12;
                if (d is > 0 and < 6) vj.Pulse(105 + r * 2, d);           // step up
                else if (d > 6) vj.Pulse(106 + r * 2, 12 - d);            // step down
            }
        }

        KnobButtons(s, prev);
        prev = (byte[])s.Clone();
    }

    void InitRotaries(byte[] s)
    {
        if (!holdRotaries) return;
        for (int r = 0; r < 4; r++) if (s[r] is >= 1 and <= 12) vj.Set(57 + r * 12 + (s[r] - 1), true);
    }

    // 113-120: bytes 6-9 are step counters (one nibble per direction, counting up and wrapping at 16),
    // like the encoder counters in bytes 20-22. One short press per step.
    void KnobButtons(byte[] s, byte[]? p)
    {
        if (p == null) return;
        for (int k = 0; k < 8; k++)
        {
            int b = 6 + k / 2, shift = (k % 2) * 4;
            int now = (s[b] >> shift) & 0xF, before = (p[b] >> shift) & 0xF;
            int steps = (now - before + 16) % 16;
            if (steps is > 0 and < 8) vj.Pulse(113 + k, steps);
        }
    }
}

/// <summary>Tracks vJoy button state; only sends changes. Supports timed pulses.</summary>
sealed class VjoyState(uint id, int buttonCount, int pulseMs, int gapMs)
{
    readonly bool[] held = new bool[129];      // logical state from the wheel
    readonly bool[] sent = new bool[129];      // what vJoy currently shows
    readonly int[] pending = new int[129];     // queued pulses
    readonly long[] pulseUntil = new long[129];
    readonly long[] gapUntil = new long[129];
    readonly Stopwatch clock = Stopwatch.StartNew();

    int lastL = -1, lastR = -1;
    public void SetClutch(int left, int right)
    {
        if (left == lastL && right == lastR) return;
        lastL = left; lastR = right;
        static int Scale(int v) => VJoy.AxisMin + v * (VJoy.AxisMax - VJoy.AxisMin) / 255;
        VJoy.SetAxis(Scale(left), id, VJoy.AxisRX);
        VJoy.SetAxis(Scale(right), id, VJoy.AxisRY);
        VJoy.SetAxis(Scale(Math.Max(left, right)), id, VJoy.AxisZ);
    }
    public void ResetClutch() { lastL = lastR = -1; SetClutch(0, 0); }

    public void Set(int btn, bool down) { if (btn <= buttonCount) held[btn] = down; }
    public void Pulse(int btn, int count) { if (btn <= buttonCount) pending[btn] = Math.Min(pending[btn] + count, 8); }

    public void Tick()
    {
        long now = clock.ElapsedMilliseconds;
        for (int b = 1; b <= Math.Min(128, buttonCount); b++)
        {
            bool pulsing = now < pulseUntil[b];
            if (!pulsing && pending[b] > 0 && now >= gapUntil[b])
            {
                pending[b]--; pulseUntil[b] = now + pulseMs; gapUntil[b] = now + pulseMs + gapMs; pulsing = true;
            }
            bool want = held[b] || pulsing;
            if (want != sent[b]) { VJoy.SetBtn(want, id, (byte)b); sent[b] = want; }
        }
    }

    public void ReleaseAll()
    {
        Array.Clear(held); Array.Clear(pending); Array.Clear(pulseUntil); Array.Clear(gapUntil);
        ResetClutch();
        for (int b = 1; b <= Math.Min(128, buttonCount); b++) if (sent[b]) { VJoy.SetBtn(false, id, (byte)b); sent[b] = false; }
    }
}

/// <summary>MOZA serial framing: 7E len grp dev payload chk, chk = (sum + 0x0D) &amp; 0xFF.</summary>
static class MozaFrame
{
    public readonly record struct Frame(byte Group, byte Device, byte[] Payload);

    public static byte[] Build(byte grp, byte dev, byte[] payload)
    {
        var f = new byte[payload.Length + 5];
        f[0] = 0x7E; f[1] = (byte)payload.Length; f[2] = grp; f[3] = dev;
        payload.CopyTo(f, 4);
        int sum = 0x0D; for (int i = 0; i < f.Length - 1; i++) sum += f[i];
        f[^1] = (byte)sum;
        return f;
    }

    public sealed class Parser
    {
        readonly List<byte> buf = new(1024);
        public IEnumerable<Frame> Feed(byte[] data, int count)
        {
            for (int i = 0; i < count; i++) buf.Add(data[i]);
            var frames = new List<Frame>();
            while (buf.Count >= 2)
            {
                if (buf[0] != 0x7E) { buf.RemoveAt(0); continue; }
                int len = buf[1] + 5;
                if (buf.Count < len) break;
                int sum = 0x0D; for (int i = 0; i < len - 1; i++) sum += buf[i];
                if ((byte)sum != buf[len - 1]) { buf.RemoveAt(0); continue; }
                frames.Add(new Frame(buf[2], buf[3], buf.GetRange(4, len - 5).ToArray()));
                buf.RemoveRange(0, len);
            }
            if (buf.Count > 4096) buf.Clear();
            return frames;
        }
    }
}
