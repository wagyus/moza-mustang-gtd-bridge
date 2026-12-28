using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MozaBridge.Core;

/// <summary>
/// Receives telemetry from the SimHub plugin on 127.0.0.1 (UDP) and hands it to <see cref="RpmLeds"/>.
///
/// Packet, little-endian:
///   "MZT1"            4 bytes  magic and version
///   flags             1 byte   bit 0 game running, bit 1 redline reached, bit 2 pit limiter on
///   rpm               float32
///   maxRpm            float32
///   rpmPercent        float32  SimHub CarSettings_CurrentDisplayedRPMPercent (0-100)
///   redlinePercent    float32  SimHub CarSettings_RedLineDisplayedPercent (0-100, 0 if unknown)
///   gameNameLength    1 byte, then that many UTF-8 bytes
/// </summary>
public sealed class TelemetryServer : IDisposable
{
    public const int DefaultPort = 47820;
    static readonly byte[] Magic = "MZT1"u8.ToArray();

    readonly RpmLeds target;
    readonly UdpClient udp;
    readonly Thread thread;
    volatile bool stopping;

    public int Port { get; }
    public long Packets { get; private set; }

    /// <exception cref="SocketException">The port is in use (another copy of the bridge is running).</exception>
    public TelemetryServer(RpmLeds target, int port = DefaultPort)
    {
        this.target = target;
        Port = port;
        udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        thread = new Thread(Run) { IsBackground = true, Name = "Telemetry UDP" };
        thread.Start();
    }

    void Run()
    {
        var any = new IPEndPoint(IPAddress.Loopback, 0);
        while (!stopping)
        {
            byte[] data;
            try { data = udp.Receive(ref any); }
            catch (SocketException) { if (stopping) return; continue; }
            catch (ObjectDisposedException) { return; }
            if (TryParse(data, out var s)) { Packets++; target.Update(s); }
        }
    }

    public static bool TryParse(ReadOnlySpan<byte> d, out TelemetrySample s)
    {
        s = default;
        if (d.Length < 4 + 1 + 16 + 1 || !d[..4].SequenceEqual(Magic)) return false;
        byte flags = d[4];
        int nameLen = d[21];
        string game = d.Length >= 22 + nameLen ? Encoding.UTF8.GetString(d.Slice(22, nameLen)) : "";
        s = new TelemetrySample(
            GameRunning: (flags & 1) != 0, Rpm: BitConverter.ToSingle(d[5..]), MaxRpm: BitConverter.ToSingle(d[9..]),
            RpmPercent: BitConverter.ToSingle(d[13..]), RedlinePercent: BitConverter.ToSingle(d[17..]),
            RedlineReached: (flags & 2) != 0, PitLimiter: (flags & 4) != 0, Game: game);
        return true;
    }

    public void Dispose()
    {
        stopping = true;
        udp.Dispose();
        thread.Join(1000);
    }
}
