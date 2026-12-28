using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using GameReaderCommon;
using SimHub.Plugins;

namespace MozaMustangTelemetry
{
    /// <summary>
    /// Sends RPM, redline and pit limiter data to the MOZA Mustang GTD Bridge app, which drives the wheel's RPM LEDs.
    /// The packet layout is documented in core/TelemetryServer.cs of the bridge repository.
    /// </summary>
    [PluginDescription("Sends RPM and shift data to the MOZA Mustang GTD Bridge app, and relays the wheel's buttons to it while AZOM owns the hub.")]
    [PluginAuthor("moza-mustang-gtd-bridge")]
    [PluginName("MOZA Mustang GTD Bridge telemetry")]
    public class MozaTelemetryPlugin : IPlugin, IDataPlugin
    {
        const string Host = "127.0.0.1";
        const int Port = 47820;
        const int IdleIntervalMs = 500;

        UdpClient udp;
        AzomRelay relay;
        readonly MemoryStream buffer = new MemoryStream(64);
        DateTime lastIdleSent = DateTime.MinValue;

        public PluginManager PluginManager { get; set; }

        public void Init(PluginManager pluginManager)
        {
            udp = new UdpClient();
            udp.Connect(Host, Port);
            SimHub.Logging.Current.Info($"MOZA Mustang telemetry: sending to {Host}:{Port}");
            try { relay = new AzomRelay(); }
            catch (SocketException ex) { SimHub.Logging.Current.Warn("MOZA Mustang relay disabled: " + ex.Message); }
        }

        public void DataUpdate(PluginManager pluginManager, ref GameData data)
        {
            if (udp == null) return;
            var d = data.NewData;
            bool running = data.GameRunning && d != null && !data.GamePaused && !data.GameInMenu;

            if (!running)
            {
                // Tell the bridge now and then that SimHub is alive but no car is being driven.
                if ((DateTime.UtcNow - lastIdleSent).TotalMilliseconds < IdleIntervalMs) return;
                lastIdleSent = DateTime.UtcNow;
                Send(0, 0, 0, 0, 0, data.GameName);
                return;
            }

            byte flags = 1;
            if (d.CarSettings_RPMRedLineReached > 0) flags |= 2;
            if (d.PitLimiterOn != 0) flags |= 4;
            Send(flags, d.Rpms, d.MaxRpm, d.CarSettings_CurrentDisplayedRPMPercent, d.CarSettings_RedLineDisplayedPercent, data.GameName);
        }

        void Send(byte flags, double rpm, double maxRpm, double percent, double redlinePercent, string game)
        {
            try
            {
                buffer.SetLength(0);
                var w = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
                w.Write(new[] { (byte)'M', (byte)'Z', (byte)'T', (byte)'1' });
                w.Write(flags);
                w.Write((float)rpm);
                w.Write((float)maxRpm);
                w.Write((float)percent);
                w.Write((float)redlinePercent);
                var name = Encoding.UTF8.GetBytes(game ?? "");
                int len = Math.Min(name.Length, 64);
                w.Write((byte)len);
                w.Write(name, 0, len);
                w.Flush();
                udp.Send(buffer.GetBuffer(), (int)buffer.Length);
            }
            catch (SocketException)
            {
                // The bridge isn't running: nothing is listening. Keep quiet; this runs every frame.
            }
        }

        public void End(PluginManager pluginManager)
        {
            relay?.Dispose();
            relay = null;
            udp?.Close();
            udp = null;
        }
    }
}
