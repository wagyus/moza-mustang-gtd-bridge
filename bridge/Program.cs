// MOZA Mustang GTD wheel -> vJoy bridge (console)
// Polls the wheel's input state through the MOZA Universal Hub's serial port and mirrors it onto
// vJoy device 1. Pit House must be closed (it holds the port). The work is done by MozaBridge.Core;
// see core/WheelMapper.cs for the vJoy button layout.
//
// Usage: MozaWheelBridge [COMx] [-v] [--hold-rotaries] [--rotary-steps] [--hub-gamepads]
using MozaBridge.Core;

string? portArg = args.FirstOrDefault(a => a.StartsWith("COM", StringComparison.OrdinalIgnoreCase));
bool verbose = args.Contains("-v");

if (args.Contains("--hub-gamepads"))
{
    foreach (var g in HubGamepads.Query())
        Console.WriteLine($"Universal Hub {g.Number} ({g.Interface}): {g.State}{(g.InstanceIds.Count > 0 ? "\n  " + string.Join("\n  ", g.InstanceIds) : "")}");
    return 0;
}

Console.Title = "MOZA wheel bridge";
Console.WriteLine("MOZA Mustang GTD -> vJoy bridge. Close Pit House while this runs. Ctrl+C to quit.");

using var engine = new BridgeEngine();
engine.Log += Console.WriteLine;
using var quit = new ManualResetEventSlim();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.Set(); };

engine.Start(new BridgeOptions
{
    Port = portArg,
    HoldRotaries = args.Contains("--hold-rotaries"),
    RotarySteps = args.Contains("--rotary-steps"),   // off by default: positions only
});

var lastReport = DateTime.Now;
while (!quit.Wait(200) && engine.IsRunning)
{
    if (verbose && (DateTime.Now - lastReport).TotalSeconds >= 5)
    {
        lastReport = DateTime.Now;
        Console.WriteLine($"  {engine.PollRate:0} polls/s");
    }
}
engine.Stop();
return engine.State == BridgeState.Faulted ? 1 : 0;
