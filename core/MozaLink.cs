using System.Diagnostics;
using System.IO.Ports;

namespace MozaBridge.Core;

/// <summary>Request/reply access to MOZA devices through the Universal Hub's serial port.</summary>
public sealed class MozaLink : IDisposable
{
    readonly SerialPort sp;
    readonly MozaFrame.Parser parser = new();
    readonly byte[] rx = new byte[512];

    public string PortName { get; }

    /// <exception cref="UnauthorizedAccessException">The port is held by another program.</exception>
    public MozaLink(string portName)
    {
        PortName = portName;
        sp = new SerialPort(portName, 115200) { DtrEnable = true, RtsEnable = true, ReadTimeout = 20, WriteTimeout = 200 };
        sp.Open();
    }

    /// <summary>
    /// Sends one request and waits for the matching reply. By default a reply matches when its group is
    /// grp|0x80 and its device is the request's device with swapped nibbles. Returns null on timeout.
    /// </summary>
    public MozaFrame.Frame? Request(byte grp, byte dev, byte[] payload, int timeoutMs, Func<MozaFrame.Frame, bool>? match = null)
    {
        byte rg = (byte)(grp | 0x80), rd = MozaFrame.ReplyDevice(dev);
        Func<MozaFrame.Frame, bool> isReply = f => f.Group == rg && f.Device == rd && (match == null || match(f));

        var req = MozaFrame.Build(grp, dev, payload);
        var stream = sp.BaseStream;
        stream.Write(req, 0, req.Length);

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            int n;
            try { n = stream.Read(rx, 0, rx.Length); }
            catch (TimeoutException) { continue; }
            if (n <= 0) continue;
            foreach (var f in parser.Feed(rx, n))
                if (isReply(f)) return f;
        }
        return null;
    }

    /// <summary>Sends a frame without waiting for a reply (live LED data gets none).</summary>
    public void Send(byte grp, byte dev, byte[] payload)
    {
        var req = MozaFrame.Build(grp, dev, payload);
        sp.BaseStream.Write(req, 0, req.Length);
    }

    public void Dispose() => sp.Dispose();
}
