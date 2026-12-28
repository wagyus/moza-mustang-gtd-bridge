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
    volatile MozaLink? link;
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

    public void Start(BridgeOptions options)
    {
        lock (gate)
        {
            if (thread is { IsAlive: true }) return;
            cts?.Dispose();
            cts = new CancellationTokenSource();
            var token = cts.Token;
            SetState(BridgeState.Starting, "Starting the bridge...");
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
                    string? port = o.Port ?? HubPort.Find();
                    if (port == null)
                    {
                        SetState(BridgeState.WaitingForHub, "Waiting for the MOZA Universal Hub (USB 346E:0020)...");
                        ct.WaitHandle.WaitOne(2000);
                        continue;
                    }
                    try { RunSession(port, o, output, ct); }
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
                    if (!ct.IsCancellationRequested) ct.WaitHandle.WaitOne(2000);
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

    void RunSession(string port, BridgeOptions o, VjoyOutput output, CancellationToken ct)
    {
        using var l = new MozaLink(port);
        link = l;
        var mapper = new WheelMapper(output, o.HoldRotaries, o.RotarySteps, Info);
        RpmLeds.ResetSession();
        SetState(BridgeState.WaitingForWheel, $"Connected to the hub on {port}. Waiting for the wheel...");

        static bool IsState(MozaFrame.Frame f) => f.Payload.Length == 26;
        var sw = Stopwatch.StartNew();
        long polls = 0, ratePolls = 0, rateAt = 0;
        int miss = 0;

        while (!ct.IsCancellationRequested)
        {
            while (requests.TryDequeue(out var r))
            {
                try { r.Tcs.TrySetResult(l.Request(r.Group, r.Device, r.Payload, r.TimeoutMs, r.Match)); }
                catch (Exception ex) { r.Tcs.TrySetException(ex); throw; }
            }

            RpmLeds.Service(l);

            var f = l.Request(0x44, 0x17, [], 30, IsState);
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
                    SetState(BridgeState.WaitingForWheel, $"Connected to the hub on {port}, but the wheel isn't answering. Is it plugged into the hub?");
                }
                output.Tick();
                continue;
            }
            miss = 0;
            if (state != BridgeState.Ready) SetState(BridgeState.Ready, $"Bridging the wheel to vJoy device {o.VjoyId} on {port}.");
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

    public void Dispose() { Stop(); cts?.Dispose(); }
}
