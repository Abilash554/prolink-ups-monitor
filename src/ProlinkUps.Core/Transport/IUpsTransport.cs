using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Transport;

/// <summary>
/// Abstraction over USB HID communication with a Megatec/Voltronic UPS.
/// </summary>
public interface IUpsTransport : IDisposable
{
    bool IsConnected { get; }
    HidDeviceInfo? ConnectedDevice { get; }
    IReadOnlyList<PacketLogEntry> RecentPackets { get; }

    event Action<PacketLogEntry>? PacketLogged;

    IReadOnlyList<HidDeviceInfo> EnumerateMatchingDevices(int vendorId, int productId);
    Task<bool> ConnectAsync(int vendorId, int productId, CancellationToken ct = default);
    void Disconnect();
    Task<string> SendCommandAsync(string command, bool expectResponse = true, int timeoutMs = 1500, CancellationToken ct = default);
}
