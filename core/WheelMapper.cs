namespace MozaBridge.Core;

/// <summary>
/// Turns the wheel's raw 26-byte input state (group 0x44 reply) into vJoy buttons and axes.
///
/// vJoy button layout (1-based):
///   1-48    momentary buttons (state bytes 12-17, bit 0 of byte 12 = button 1)
///   49-56   encoder steps, one button per direction counter (short press per step)
///   57-104  rotary switches A-D (state bytes 0-3), 12 positions each (short press on entering)
///   105-112 rotary switches A-D, "step up" / "step down" - only with RotarySteps (off by default)
///   113-120 knob step counters (state bytes 6-9, one nibble per direction), short press per step
///   121-128 unused
/// Axes (wheel paddle mode must be "Split" = 3): RX = left clutch, RY = right clutch, Z = max of both.
/// In Split mode state bytes 21/22 carry the paddles (0-255) instead of encoder counters.
/// </summary>
public sealed class WheelMapper(VjoyOutput vj, bool holdRotaries, bool rotarySteps, Action<string>? log = null)
{
    byte[]? prev;

    public static string Describe(int button) => button switch
    {
        >= 1 and <= 48 => $"Button {button}",
        >= 49 and <= 56 => $"Encoder step {button - 48}",
        >= 57 and <= 104 => $"Rotary {(char)('A' + (button - 57) / 12)}, position {(button - 57) % 12 + 1}",
        >= 105 and <= 112 => $"Rotary {(char)('A' + (button - 105) / 2)} step {((button - 105) % 2 == 0 ? "up" : "down")}",
        >= 113 and <= 120 => $"Knob step {button - 112}",
        _ => $"Button {button}",
    };

    public void Update(byte[] s)
    {
        // 1-48: momentary buttons
        for (int i = 0; i < 48; i++)
            vj.Set(1 + i, (s[12 + i / 8] & (1 << (i % 8))) != 0);

        bool split = (s[19] & 0x02) != 0;
        vj.SplitMode = split;

        if (prev == null)
        {
            prev = (byte[])s.Clone();
            InitRotaries(s);
            if (split) vj.SetClutch(s[21], s[22]);
            log?.Invoke(split
                ? "Paddle mode: Split - clutch on axes RX (left), RY (right), Z (combined)."
                : "Paddle mode is not Split - clutch paddles act as buttons (no clutch axes).");
            return;
        }

        bool wasSplit = (prev[19] & 0x02) != 0;
        if (split) vj.SetClutch(s[21], s[22]);
        else if (wasSplit) vj.ResetClutch();
        if (split != wasSplit)
            log?.Invoke(split ? "Paddle mode changed to Split - clutch axes active." : "Paddle mode changed - clutch axes off.");

        // 49-56: encoder direction counters (nibbles of bytes 20-23; 21/22 skipped in split mode)
        if (split == wasSplit)   // mode just changed: skip one frame
        {
            for (int c = 0; c < 8; c++)
            {
                int b = 20 + c / 2, shift = (c % 2) * 4;
                if (split && (b == 21 || b == 22)) continue;
                int now = (s[b] >> shift) & 0xF, before = (prev[b] >> shift) & 0xF;
                int steps = (now - before + 16) % 16;
                if (steps is > 0 and < 8) vj.Pulse(49 + c, steps);
            }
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

        // 113-120: bytes 6-9 are step counters (one nibble per direction, counting up and wrapping at 16)
        for (int k = 0; k < 8; k++)
        {
            int b = 6 + k / 2, shift = (k % 2) * 4;
            int now = (s[b] >> shift) & 0xF, before = (prev[b] >> shift) & 0xF;
            int steps = (now - before + 16) % 16;
            if (steps is > 0 and < 8) vj.Pulse(113 + k, steps);
        }

        prev = (byte[])s.Clone();
    }

    void InitRotaries(byte[] s)
    {
        if (!holdRotaries) return;
        for (int r = 0; r < 4; r++) if (s[r] is >= 1 and <= 12) vj.Set(57 + r * 12 + (s[r] - 1), true);
    }
}
