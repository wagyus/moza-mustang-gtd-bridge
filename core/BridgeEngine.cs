using System.Collections.Concurrent;
using System.Diagnostics;

namespace MozaBridge.Core;

public enum BridgeState { Stopped, Starting, WaitingForHub, PortBusy, WaitingForWheel, Ready, Faulted }

public sealed record BridgeOptions
{
    /// <summary>COM port of the Universal Hub, or null to find it by USB ID.</summary>
    public string? Port { get; init; }
    public uint VjoyId { get; init; } = 1;
    public bool HoldRotaries { get; init; }
    public bool RotarySteps { get; init; }
    public int PulseMs { get; init; } = 80;
    public int PulseGapMs { get; init; } = 40;
}

/// <summary>
/// Runs the wheel -> vJoy bridge on a background thread: polls the wheel's input state (group 0x44,
/// device 0x17) through the hub's serial port and mirrors it onto a vJoy device. Reconnects on its own.
/// Other requests (wheel settings) can be queued while it runs, since it owns the serial port.
/// </summary>
public sealed class BridgeEngine : IDisposable
{
    sealed record PendingRequest(byte Group, byte Device, byte[] Payload, int TimeoutMs,
        Func<MozaFrame.Frame, bool>? Match, TaskCompletionSource<MozaFrame.Frame?> Tcs);

    readonly object gate = new();
    readonly ConcurrentQueue<PendingRequest> requests = new();
    Thread? thread;
    CancellationTokenSource? cts;
    volatile IMozaLink? link;
    RelayHub? relay;
    volatile BridgeState state = BridgeState.Stopped;
    volatile string stateDetail = "";

    /// <summary>Raised on the bridge thread with a timestamped log line.</summary>
    public event Action<string>? Log;
    /// <summary>Raised on the bridge thread when the state or its detail text changes.</summary>
    public event Action<BridgeState, string>? StateChanged;

    public BridgeState State => state;
    public string StateDetail => stateDetail;
    public VjoyOutput? Output { get; private set; }
    public string? ConnectedPort => link?.PortName;
    public double PollRate { get; private set; }
    public bool IsRunning { get { lock (gate) return thread is { IsAlive: true }; } }
    public bool IsConnected => link != null;

    /// <summary>Drives the RPM LEDs from telemetry while the bridge is connected.</summary>
    public RpmLeds RpmLeds { get; } = new();

    /// <summary>The relay through AZOM in SimHub, or null if its UDP port couldn't be opened.</summary>
    public RelayHub? Relay => relay;
    public bool ThroughAzom => link is RelayLink;

    public void Start(BridgeOptions options)
    {
        lock (gate)
        {
            if (thread is { IsAlive: true }) return;
            cts?.Dispose();
            cts = new CancellationTokenSource();
            var token = cts.Token;
            SetState(BridgeState.Starting, "Starting the bridge...");
            if (relay == null)
            {
                try { relay = new RelayHub(); }
                catch (System.Net.Sockets.SocketException) { Info($"AZOM relay unavailable: UDP port {RelayHub.AppPort} is in use (is another copy of the bridge running?)."); }
            }
            thread = new Thread(() => Run(options, token)) { IsBackground = true, Name = "MOZA bridge", Priority = ThreadPriority.AboveNormal };
            thread.Start();
        }
    }

    public void Stop()
    {
        Thread? t;
        lock (gate) { t = thread; cts?.Cancel(); }
        t?.Join(5000);
    }

    /// <summary>Queues a request on the bridge's open connection. Fails if the bridge isn't connected to the hub.</summary>
    public Task<MozaFrame.Frame?> RequestAsync(byte grp, byte dev, byte[] payload, int timeoutMs = 300, Func<MozaFrame.Frame, bool>? match = null)
    {
        if (link == null) throw new InvalidOperationException("The bridge is running but not connected to the hub yet.");
        var r = new PendingRequest(grp, dev, payload, timeoutMs, match, new(TaskCreationOptions.RunContinuationsAsynchronously));
        requests.Enqueue(r);
        return r.Tcs.Task;
    }

    void Run(BridgeOptions o, CancellationToken ct)
    {
        bool faulted = false;
        try
        {
            string? err = VJoy.TryAcquire(o.VjoyId);
            if (err != null) { faulted = true; SetState(BridgeState.Faulted, err); return; }

            int buttons = VJoy.GetVJDButtonNumber(o.VjoyId);
            Info($"vJoy device {o.VjoyId} acquired ({buttons} buttons).");
            if (buttons < VjoyOutput.MaxButtons) Info($"Warning: configure vJoy device {o.VjoyId} with 128 buttons to expose every control.");
            VJoy.ResetVJD(o.VjoyId);
            var output = new VjoyOutput(o.VjoyId, buttons, o.PulseMs, o.PulseGapMs);
            Output = output;

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    // AZOM (in SimHub) drives the wheel's display and needs the hub's port; go through it instead.
                    if (relay?.AzomLoaded == true)
                    {
                        if (!relay.AzomConnected)
                        {
                            SetState(BridgeState.WaitingForHub, "AZOM is running in SimHub; waiting for it to connect to the hub...");
                            ct.WaitHandle.WaitOne(1000);
                            continue;
                        }
                        try { RunSession(new RelayLink(relay), relayed: true, o, output, ct); }
                        finally
                        {
                            link = null;
                            PollRate = 0;
                            while (requests.TryDequeue(out var r)) r.Tcs.TrySetResult(null);
                        }
                        output.ReleaseAll();
                        if (!ct.IsCancellationRequested) ct.WaitHandle.WaitOne(500);
                        continue;
                    }

                    string? port = o.Port ?? HubPort.Find();
                    if (port == null)
                    {
                        SetState(BridgeState.WaitingForHub, "Waiting for the MOZA Universal Hub (USB 346E:0020)...");
                        ct.WaitHandle.WaitOne(2000);
                        continue;
                    }
                    try { RunSession(new MozaLink(port), relayed: false, o, output, ct); }
                    catch (UnauthorizedAccessException)
                    {
                        SetState(BridgeState.PortBusy, $"{port} is busy. Close Pit House and its services (or another bridge); retrying...");
                    }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or ArgumentException)
                    {
                        SetState(BridgeState.WaitingForHub, $"Connection lost ({ex.Message}). Reconnecting...");
                    }
                    finally
                    {
                        link = null;
                        PollRate = 0;
                        while (requests.TryDequeue(out var r)) r.Tcs.TrySetResult(null);
                    }
                    output.ReleaseAll();
                    if (!ct.IsCancellationRequested) ct.WaitHandle.WaitOne(relay?.AzomLoaded == true ? 100 : 2000);
                }
            }
            finally
            {
                output.ReleaseAll();
                VJoy.RelinquishVJD(o.VjoyId);
                Info($"vJoy device {o.VjoyId} released.");
            }
        }
        catch (Exception ex)
        {
            faulted = true;
            SetState(BridgeState.Faulted, "Unexpected error: " + ex.Message);
            Info(ex.ToString());
        }
        finally
        {
            if (!faulted) SetState(BridgeState.Stopped, "Bridge stopped.");
        }
    }

    void RunSession(IMozaLink l, bool relayed, BridgeOptions o, VjoyOutput output, CancellationToken ct)
    {
        using var _ = l;
        string where = l.PortName;
        link = l;
        var mapper = new WheelMapper(output, o.HoldRotaries, o.RotarySteps, Info);
        RpmLeds.ResetSession();
        RpmLeds.MinGapMs = relayed ? 33 : 15;
        SetState(BridgeState.WaitingForWheel, relayed
            ? $"Connected to the hub through {where}. Waiting for the wheel..."
            : $"Connected to the hub on {where}. Waiting for the wheel...");

        static bool IsState(MozaFrame.Frame f) => f.Payload.Length == 26;
        var sw = Stopwatch.StartNew();
        long polls = 0, ratePolls = 0, rateAt = 0, lastPollAt = -1000;
        int miss = 0;
        // Through AZOM, share its write queue politely: about 100 polls a second.
        int minGapMs = relayed ? 10 : 0, timeoutMs = relayed ? 60 : 30;

        while (!ct.IsCancellationRequested)
        {
            if (relayed && relay?.AzomConnected != true)
            {
                SetState(BridgeState.WaitingForHub, "AZOM stopped or lost the hub. Reconnecting...");
                return;
            }
            if (!relayed && relay?.AzomLoaded == true)
            {
                Info($"AZOM is running in SimHub: handing {where} over to it and going through AZOM instead.");
                return;
            }

            while (requests.TryDequeue(out var r))
            {
                try { r.Tcs.TrySetResult(l.Request(r.Group, r.Device, r.Payload, r.TimeoutMs, r.Match)); }
                catch (Exception ex) { r.Tcs.TrySetException(ex); throw; }
            }

            RpmLeds.Service(l);

            long wait = lastPollAt + minGapMs - sw.ElapsedMilliseconds;
            if (wait > 0) { ct.WaitHandle.WaitOne((int)wait); output.Tick(); continue; }
            lastPollAt = sw.ElapsedMilliseconds;

            var f = l.Request(0x44, 0x17, [], timeoutMs, IsState);
            polls++;
            if (sw.ElapsedMilliseconds - rateAt >= 1000)
            {
                PollRate = (polls - ratePolls) * 1000.0 / (sw.ElapsedMilliseconds - rateAt);
                ratePolls = polls; rateAt = sw.ElapsedMilliseconds;
            }

            if (f is null)
            {
                if (++miss == 100)
                {
                    output.ReleaseAll();
                    SetState(BridgeState.WaitingForWheel, $"Connected to the hub through {where}, but the wheel isn't answering. Is it plugged into the hub?");
                }
                output.Tick();
                continue;
            }
            miss = 0;
            if (state != BridgeState.Ready) SetState(BridgeState.Ready, $"Bridging the wheel to vJoy device {o.VjoyId} through {where}.");
            mapper.Update(f.Value.Payload);
            output.Tick();
        }
    }

    void SetState(BridgeState s, string detail)
    {
        lock (gate)
        {
            if (s == state && detail == stateDetail) return;
            state = s; stateDetail = detail;
        }
        Info(detail);
        StateChanged?.Invoke(s, detail);
    }

    void Info(string msg) => Log?.Invoke($"[{DateTime.Now:HH:mm:ss}] {msg}");

    public void Dispose() { Stop(); cts?.Dispose(); relay?.Dispose(); }
}
