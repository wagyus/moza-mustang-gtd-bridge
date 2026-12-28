using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MozaBridge.Core;

/// <summary>
/// The app side of the relay through AZOM. When AZOM (a SimHub plugin) owns the hub's serial port to drive the
/// wheel's display, our SimHub plugin borrows AZOM's connection and passes wheel frames to and from us over
/// localhost UDP.
///
/// Packets start with "MZR1" and a type byte:
///   plugin -> app (port 47821)  0x01 status: azomLoaded(1) azomConnected(1) portNameLen(1) portName(UTF-8)
///                               0x02 frame:  group device payload...   (a frame from the wheel)
///   app -> plugin (port 47822)  0x10 frame:  group device payload...   (the plugin builds and sends the full frame)
/// The plugin only forwards frames for the wheel (device 0x17) in groups 0x3F, 0x40 and 0x44.
/// </summary>
public sealed class RelayHub : IDisposable
{
    public const int AppPort = 47821, PluginPort = 47822;
    const int StatusStaleMs = 2500;
    static readonly byte[] Magic = "MZR1"u8.ToArray();

    readonly UdpClient rx;
    readonly UdpClient tx = new();
    readonly Thread thread;
    readonly Stopwatch clock = Stopwatch.StartNew();
    volatile bool stopping;
    long statusAt = -100_000;
    bool loaded, connected;
    string azomPort = "";

    /// <summary>Frames from the wheel; consumed by the active <see cref="RelayLink"/>.</summary>
    internal readonly BlockingCollection<MozaFrame.Frame> Frames = new(new ConcurrentQueue<MozaFrame.Frame>(), 4096);

    /// <exception cref="SocketException">Another copy of the bridge is already listening.</exception>
    public RelayHub()
    {
        rx = new UdpClient(new IPEndPoint(IPAddress.Loopback, AppPort));
        tx.Connect(IPAddress.Loopback, PluginPort);
        thread = new Thread(Run) { IsBackground = true, Name = "AZOM relay" };
        thread.Start();
    }

    bool Fresh => clock.ElapsedMilliseconds - Interlocked.Read(ref statusAt) < StatusStaleMs;

    /// <summary>AZOM is running in SimHub (our plugin found it), so the bridge should leave the serial port to it.</summary>
    public bool AzomLoaded => Fresh && loaded;

    /// <summary>AZOM has the hub open, so frames can go through it.</summary>
    public bool AzomConnected => Fresh && loaded && connected;

    public string AzomPort => azomPort;

    void Run()
    {
        var any = new IPEndPoint(IPAddress.Loopback, 0);
        while (!stopping)
        {
            byte[] d;
            try { d = rx.Receive(ref any); }
            catch (SocketException) { if (stopping) return; continue; }
            catch (ObjectDisposedException) { return; }
            if (d.Length < 5 || !d.AsSpan(0, 4).SequenceEqual(Magic)) continue;

            if (d[4] == 0x01 && d.Length >= 8)
            {
                loaded = d[5] != 0; connected = d[6] != 0;
                int n = Math.Min(d[7], d.Length - 8);
                azomPort = Encoding.UTF8.GetString(d, 8, n);
                Interlocked.Exchange(ref statusAt, clock.ElapsedMilliseconds);
            }
            else if (d[4] == 0x02 && d.Length >= 7)
            {
                var f = new MozaFrame.Frame(d[5], d[6], d.AsSpan(7).ToArray());
                if (!Frames.TryAdd(f)) { Frames.TryTake(out _); Frames.TryAdd(f); }   // keep the newest
            }
        }
    }

    internal void SendFrame(byte grp, byte dev, byte[] payload)
    {
        var p = new byte[7 + payload.Length];
        Magic.CopyTo(p, 0); p[4] = 0x10; p[5] = grp; p[6] = dev;
        payload.CopyTo(p, 7);
        tx.Send(p, p.Length);
    }

    public void Dispose()
    {
        stopping = true;
        rx.Dispose(); tx.Dispose();
        thread.Join(1000);
    }
}

/// <summary>An <see cref="IMozaLink"/> that goes through AZOM's connection, via our SimHub plugin.</summary>
public sealed class RelayLink(RelayHub hub) : IMozaLink
{
    public string PortName => string.IsNullOrEmpty(hub.AzomPort) ? "AZOM (SimHub)" : $"AZOM in SimHub ({hub.AzomPort})";

    public MozaFrame.Frame? Request(byte grp, byte dev, byte[] payload, int timeoutMs, Func<MozaFrame.Frame, bool>? match = null)
    {
        byte rg = (byte)(grp | 0x80), rd = MozaFrame.ReplyDevice(dev);
        hub.SendFrame(grp, dev, payload);
        var sw = Stopwatch.StartNew();
        while (true)
        {
            int left = timeoutMs - (int)sw.ElapsedMilliseconds;
            if (left <= 0 || !hub.Frames.TryTake(out var f, left)) return null;
            if (f.Group == rg && f.Device == rd && (match == null || match(f))) return f;
        }
    }

    public void Send(byte grp, byte dev, byte[] payload) => hub.SendFrame(grp, dev, payload);

    public void Dispose() { while (hub.Frames.TryTake(out _)) { } }
}
