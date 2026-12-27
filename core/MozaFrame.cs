namespace MozaBridge.Core;

/// <summary>MOZA serial framing: 7E len grp dev payload chk, chk = (0x0D + sum of all prior bytes) &amp; 0xFF.</summary>
public static class MozaFrame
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

    /// <summary>Reply device byte: the request's device with its nibbles swapped (0x17 -> 0x71).</summary>
    public static byte ReplyDevice(byte dev) => (byte)(((dev & 0x0F) << 4) | (dev >> 4));

    public sealed class Parser
    {
        readonly List<byte> buf = new(1024);

        public List<Frame> Feed(byte[] data, int count)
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
