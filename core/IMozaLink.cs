namespace MozaBridge.Core;

/// <summary>A way to exchange MOZA frames with the wheel: the hub's serial port, or the relay through AZOM in SimHub.</summary>
public interface IMozaLink : IDisposable
{
    /// <summary>A short description for the log and the UI, such as "COM5" or "AZOM (SimHub)".</summary>
    string PortName { get; }

    /// <summary>Sends one request and waits for the matching reply (group|0x80 from the swapped device). Null on timeout.</summary>
    MozaFrame.Frame? Request(byte grp, byte dev, byte[] payload, int timeoutMs, Func<MozaFrame.Frame, bool>? match = null);

    /// <summary>Sends a frame without waiting for a reply.</summary>
    void Send(byte grp, byte dev, byte[] payload);
}
