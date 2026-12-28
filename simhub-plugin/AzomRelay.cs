using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;

namespace MozaMustangTelemetry
{
    /// <summary>
    /// Lets the MOZA Mustang GTD Bridge app reach the wheel while AZOM (giantorth/AZOM, a SimHub plugin) owns the
    /// hub's serial port. Both plugins run inside SimHub, so this borrows AZOM's open connection: wheel frames go
    /// to the app over localhost UDP, and the app's requests are sent through AZOM's write queue.
    ///
    /// Safety: only frames for the wheel (device 0x17) in groups 0x44 (input state), 0x40 (read setting) and 0x3F
    /// (write setting / LED data) are forwarded to the wheel. Everything else is dropped.
    /// Packet format: see core/RelayLink.cs in the bridge repository.
    /// </summary>
    sealed class AzomRelay : IDisposable
    {
        const int AppPort = 47821, PluginPort = 47822;
        const int MaxFramesPerSecond = 300;
        static readonly byte[] Magic = { (byte)'M', (byte)'Z', (byte)'R', (byte)'1' };

        readonly UdpClient toApp = new UdpClient();
        readonly UdpClient fromApp;
        readonly Thread rxThread;
        readonly Timer timer;
        readonly object gate = new object();
        volatile bool stopping;

        // AZOM objects, found by reflection
        object attached;                       // the MozaSerialConnection we listen to
        EventInfo messageReceived;
        MethodInfo sendMethod, checksumMethod;
        PropertyInfo isConnectedProp, portNameProp;
        Delegate handler;
        bool azomLoaded;

        int sentThisSecond; long secondStart = Environment.TickCount;

        public AzomRelay()
        {
            toApp.Connect(IPAddress.Loopback, AppPort);
            fromApp = new UdpClient(new IPEndPoint(IPAddress.Loopback, PluginPort));
            rxThread = new Thread(ReceiveLoop) { IsBackground = true, Name = "MOZA Mustang relay" };
            rxThread.Start();
            timer = new Timer(_ => Tick(), null, 500, 500);
        }

        // ---- Finding AZOM's connection ----

        void Tick()
        {
            try
            {
                lock (gate)
                {
                    object conn = FindAzomConnection(out azomLoaded);
                    if (!ReferenceEquals(conn, attached)) Attach(conn);
                }
                SendStatus();
            }
            catch (Exception ex) { SimHub.Logging.Current.Warn("MOZA Mustang relay: " + ex.Message); }
        }

        static object FindAzomConnection(out bool loaded)
        {
            loaded = false;
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => a.GetName().Name == "MozaPlugin")
                .Select(a => a.GetType("MozaPlugin.MozaPlugin", false))
                .FirstOrDefault(t => t != null);
            if (type == null) return null;
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic;
            var instance = type.GetProperty("Instance", any | BindingFlags.Static)?.GetValue(null);
            if (instance == null) return null;
            loaded = true;

            // With only a Universal Hub, AZOM's primary connection is the hub lane; with a MOZA base it has a dedicated one.
            object best = null;
            foreach (var name in new[] { "HubConnection", "Connection" })
            {
                var c = type.GetProperty(name, any | BindingFlags.Instance)?.GetValue(instance);
                if (c == null) continue;
                bool connected = c.GetType().GetProperty("IsConnected")?.GetValue(c) is bool b && b;
                if (connected) return c;
                if (best == null) best = c;
            }
            return best;
        }

        void Attach(object conn)
        {
            if (attached != null && handler != null)
            {
                try { messageReceived.RemoveEventHandler(attached, handler); } catch { }
            }
            attached = null; handler = null;
            if (conn == null) return;

            var t = conn.GetType();
            messageReceived = t.GetEvent("MessageReceived");
            sendMethod = t.GetMethod("Send", new[] { typeof(byte[]) });
            isConnectedProp = t.GetProperty("IsConnected");
            portNameProp = t.GetProperty("LastPortName");
            checksumMethod = t.Assembly.GetType("MozaPlugin.Protocol.MozaProtocol")
                ?.GetMethod("CalculateWireChecksum", new[] { typeof(byte[]), typeof(int) });
            if (messageReceived == null || sendMethod == null) return;

            handler = Delegate.CreateDelegate(messageReceived.EventHandlerType, this,
                typeof(AzomRelay).GetMethod(nameof(OnFrame), BindingFlags.NonPublic | BindingFlags.Instance));
            messageReceived.AddEventHandler(conn, handler);
            attached = conn;
            SimHub.Logging.Current.Info("MOZA Mustang relay: attached to AZOM's connection" + (portNameProp?.GetValue(conn) is string p ? " on " + p : ""));
        }

        void SendStatus()
        {
            object conn = attached;
            bool connected = conn != null && isConnectedProp?.GetValue(conn) is bool b && b;
            string port = conn != null ? portNameProp?.GetValue(conn) as string ?? "" : "";
            var name = Encoding.UTF8.GetBytes(port);
            int n = Math.Min(name.Length, 32);
            var p = new byte[8 + n];
            Magic.CopyTo(p, 0); p[4] = 0x01; p[5] = (byte)(azomLoaded ? 1 : 0); p[6] = (byte)(connected ? 1 : 0); p[7] = (byte)n;
            Array.Copy(name, 0, p, 8, n);
            try { toApp.Send(p, p.Length); } catch (SocketException) { }
        }

        // ---- Wheel -> app ----

        // AZOM delivers de-stuffed frames without 7E, length or checksum: [group][device][payload...].
        void OnFrame(byte[] data)
        {
            if (data == null || data.Length < 2 || data[1] != 0x71) return;           // only the wheel's replies
            byte g = data[0];
            if (g != 0xC4 && g != 0xC0 && g != 0xBF) return;                            // input state, setting reads/writes
            var p = new byte[5 + data.Length];
            Magic.CopyTo(p, 0); p[4] = 0x02;
            Array.Copy(data, 0, p, 5, data.Length);
            try { toApp.Send(p, p.Length); } catch (SocketException) { }
        }

        // ---- App -> wheel ----

        void ReceiveLoop()
        {
            var from = new IPEndPoint(IPAddress.Loopback, 0);
            while (!stopping)
            {
                byte[] d;
                try { d = fromApp.Receive(ref from); }
                catch (SocketException) { if (stopping) return; continue; }
                catch (ObjectDisposedException) { return; }
                if (d.Length < 7 || d[0] != 'M' || d[1] != 'Z' || d[2] != 'R' || d[3] != '1' || d[4] != 0x10) continue;

                byte grp = d[5], dev = d[6];
                int len = d.Length - 7;
                if (dev != 0x17 || (grp != 0x44 && grp != 0x40 && grp != 0x3F) || len > 64) continue;   // safety whitelist
                if (!RateOk()) continue;

                object conn; MethodInfo send;
                lock (gate) { conn = attached; send = sendMethod; }
                if (conn == null || send == null) continue;

                var frame = new byte[len + 5];
                frame[0] = 0x7E; frame[1] = (byte)len; frame[2] = grp; frame[3] = dev;
                Array.Copy(d, 7, frame, 4, len);
                frame[frame.Length - 1] = Checksum(frame, frame.Length - 1);
                try { send.Invoke(conn, new object[] { frame }); } catch { }
            }
        }

        bool RateOk()
        {
            long now = Environment.TickCount;
            if (now - secondStart >= 1000) { secondStart = now; sentThisSecond = 0; }
            return ++sentThisSecond <= MaxFramesPerSecond;
        }

        // AZOM's wire checksum: 0x0D + every byte, plus 0x7E again for each body byte that gets stuffed on the wire.
        byte Checksum(byte[] frame, int length)
        {
            if (checksumMethod != null)
            {
                try { return (byte)checksumMethod.Invoke(null, new object[] { frame, length }); } catch { }
            }
            int sum = 0x0D;
            for (int i = 0; i < length; i++) { sum += frame[i]; if (i >= 2 && frame[i] == 0x7E) sum += 0x7E; }
            return (byte)sum;
        }

        public void Dispose()
        {
            stopping = true;
            timer.Dispose();
            lock (gate) Attach(null);
            fromApp.Close(); toApp.Close();
        }
    }
}
