using System.Globalization;
using System.Text;
using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Transport;

/// <summary>
/// Simulated Megatec/Voltronic USB HID transport used exclusively when launched with
/// <c>--demo</c> (or <c>--dummy</c>) so the UI, charts, power flow, and controls can be
/// verified without a physical UPS attached.
/// </summary>
public sealed class DemoUpsTransport : IUpsTransport
{
    private readonly object _lock = new();
    private readonly List<PacketLogEntry> _recentPackets = [];
    private readonly DateTimeOffset _startedUtc = DateTimeOffset.UtcNow;

    private bool _isConnected;
    private bool _beeperOn = true;
    private bool _shutdownActive;
    private DateTimeOffset? _testEndUtc;
    private int _tick;

    public bool IsConnected => _isConnected;
    public HidDeviceInfo? ConnectedDevice { get; private set; }

    public IReadOnlyList<PacketLogEntry> RecentPackets
    {
        get
        {
            lock (_lock)
            {
                return _recentPackets.ToArray();
            }
        }
    }

    public event Action<PacketLogEntry>? PacketLogged;

    public IReadOnlyList<HidDeviceInfo> EnumerateMatchingDevices(int vendorId, int productId) =>
        [CreateSimulatedDevice(vendorId, productId)];

    public Task<bool> ConnectAsync(int vendorId, int productId, CancellationToken ct = default)
    {
        ConnectedDevice = CreateSimulatedDevice(vendorId, productId);
        _isConnected = true;
        return Task.FromResult(true);
    }

    public void Disconnect()
    {
        _isConnected = false;
    }

    public Task<string> SendCommandAsync(string command, bool expectResponse = true, int timeoutMs = 1500, CancellationToken ct = default)
    {
        var cmd = command.Trim();
        LogPacket("TX", cmd, $"{cmd}\\r", true);

        if (IsControlCommand(cmd))
        {
            HandleControlCommand(cmd);
            return Task.FromResult(string.Empty);
        }

        if (!expectResponse)
            return Task.FromResult(string.Empty);

        var response = BuildResponse(cmd);
        LogPacket("RX", cmd, response, !string.IsNullOrEmpty(response));
        return Task.FromResult(response);
    }

    private static bool IsControlCommand(string cmd)
    {
        var upper = cmd.ToUpperInvariant();
        return upper is "T" or "TL" or "CT" or "Q" or "C" ||
               upper.StartsWith('S') ||
               (upper.StartsWith('T') && int.TryParse(upper[1..], out _));
    }

    private void HandleControlCommand(string cmd)
    {
        var upper = cmd.ToUpperInvariant();
        lock (_lock)
        {
            if (upper == "T")
            {
                _testEndUtc = DateTimeOffset.UtcNow.AddSeconds(10);
            }
            else if (upper == "TL")
            {
                _testEndUtc = DateTimeOffset.UtcNow.AddSeconds(45);
            }
            else if (upper.StartsWith('T') && int.TryParse(upper[1..], out var mins) && mins > 0)
            {
                _testEndUtc = DateTimeOffset.UtcNow.AddMinutes(mins);
            }
            else if (upper == "CT")
            {
                _testEndUtc = null;
            }
            else if (upper == "Q")
            {
                _beeperOn = !_beeperOn;
            }
            else if (upper.StartsWith('S'))
            {
                _shutdownActive = true;
            }
            else if (upper == "C")
            {
                _shutdownActive = false;
            }
        }
    }

    private string BuildResponse(string cmd)
    {
        var upper = cmd.ToUpperInvariant();
        return upper switch
        {
            "QS" or "Q1" => BuildStatusResponse(),
            "F" => "#230.0 005 24.00 50.0",
            "I" => "#PROLINK         PRO1201SFCU V1.00",
            "QMOD" => "(L",
            _ => upper
        };
    }

    private string BuildStatusResponse()
    {
        int tick;
        bool isTesting;
        bool shutdownActive;
        bool beeperOn;

        lock (_lock)
        {
            _tick++;
            tick = _tick;
            isTesting = _testEndUtc.HasValue && DateTimeOffset.UtcNow < _testEndUtc.Value;
            if (_testEndUtc.HasValue && !isTesting)
                _testEndUtc = null;
            shutdownActive = _shutdownActive;
            beeperOn = _beeperOn;
        }

        var elapsed = (DateTimeOffset.UtcNow - _startedUtc).TotalSeconds;

        // Gentle, realistic AC and desktop load variations
        var inputV = 230.4 + Math.Sin(elapsed * 0.14) * 1.8 + Math.Cos(elapsed * 0.05) * 0.6;
        var outputV = isTesting ? 230.0 : inputV;
        var loadPct = (int)Math.Clamp(Math.Round(30 + Math.Sin(elapsed * 0.18) * 6 + Math.Cos(elapsed * 0.07) * 3), 12, 85);
        var freq = 50.0 + Math.Sin(elapsed * 0.09) * 0.1;
        var battV = isTesting
            ? 24.7 - Math.Min(0.4, (tick % 6) * 0.06)
            : 27.15 + Math.Sin(elapsed * 0.06) * 0.05;

        // Status bits: b7=UtilityFail b6=BattLow b5=AVR b4=Fault b3=LineInteractive b2=Test b1=Shutdown b0=Beeper
        var bits = string.Create(8, (isTesting, shutdownActive, beeperOn), (span, state) =>
        {
            span[0] = '0';
            span[1] = '0';
            span[2] = '0';
            span[3] = '0';
            span[4] = '1';
            span[5] = state.isTesting ? '1' : '0';
            span[6] = state.shutdownActive ? '1' : '0';
            span[7] = state.beeperOn ? '1' : '0';
        });

        return string.Format(
            CultureInfo.InvariantCulture,
            "({0:000.0} {1:000.0} {2:000.0} {3:000} {4:00.0} {5:00.0} --.- {6}",
            inputV, 224.0, outputV, loadPct, freq, battV, bits);
    }

    private void LogPacket(string dir, string cmd, string ascii, bool success)
    {
        var hex = BitConverter.ToString(Encoding.ASCII.GetBytes(ascii)).Replace("-", " ");
        var entry = new PacketLogEntry(DateTimeOffset.UtcNow, dir, cmd, ascii, hex, success);
        lock (_lock)
        {
            _recentPackets.Add(entry);
            while (_recentPackets.Count > 150)
                _recentPackets.RemoveAt(0);
        }
        PacketLogged?.Invoke(entry);
    }

    private static HidDeviceInfo CreateSimulatedDevice(int vendorId, int productId) => new(
        DevicePath: @"\\?\hid#vid_0665&pid_5161#demo_simulated_ups",
        VendorId: (ushort)vendorId,
        ProductId: (ushort)productId,
        VersionNumber: 0x0100,
        Manufacturer: "Prolink (Simulated Demo)",
        Product: "PRO1201SFCU",
        UsagePage: 0xFFA0,
        Usage: 0x0001,
        InputReportLength: 9,
        OutputReportLength: 9,
        FeatureReportLength: 0);

    public void Dispose()
    {
        _isConnected = false;
    }
}
