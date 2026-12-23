using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProlinkUps.App.Services;
using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;
using ProlinkUps.Core.Transport;

namespace ProlinkUps.App.ViewModels;

public sealed partial class DiagnosticsViewModel : ObservableObject
{
    private readonly IUpsTransport _transport;
    private readonly UpsMonitorService _monitor;
    private readonly UpsCommandProber _prober;
    private readonly IHostIntegrationService _powerService;
    private readonly SettingsService _settings;

    [ObservableProperty] private string _hidStatusText = "Checking USB HID...";
    [ObservableProperty] private string _hidDetailsText = string.Empty;
    [ObservableProperty] private string _viewPowerStatusText = string.Empty;
    [ObservableProperty] private bool _hasViewPowerConflict;
    [ObservableProperty] private bool _isProbing;
    [ObservableProperty] private string _rawCommandInput = "QS";
    [ObservableProperty] private bool _expectReply = true;
    [ObservableProperty] private string _rawCommandOutput = string.Empty;

    // Live Firmware Status Bits (moved from Dashboard to keep Dashboard clean)
    [ObservableProperty] private string _rawStatusBits = "--------";
    [ObservableProperty] private string _decodedFlagsSummary = "Waiting for UPS telemetry...";
    [ObservableProperty] private double _lastFaultVoltage;

    public ObservableCollection<ProbeResult> ProbeResults { get; } = [];
    public ObservableCollection<PacketLogEntry> PacketLogs { get; } = [];

    public DiagnosticsViewModel(
        IUpsTransport transport,
        UpsMonitorService monitor,
        UpsCommandProber prober,
        IHostIntegrationService powerService,
        SettingsService settings)
    {
        _transport = transport;
        _monitor = monitor;
        _prober = prober;
        _powerService = powerService;
        _settings = settings;

        _transport.PacketLogged += OnPacketLogged;
        _monitor.ConnectionStateChanged += (_, _) => Dispatch(RefreshStatus);
        _monitor.TelemetryUpdated += OnTelemetryUpdated;

        if (_monitor.LatestTelemetry != null)
            ApplyFirmwareFlags(_monitor.LatestTelemetry);

        foreach (var p in _transport.RecentPackets.Reverse())
            PacketLogs.Add(p);

        RefreshStatus();
    }

    private void OnTelemetryUpdated(UpsTelemetry t) => Dispatch(() => ApplyFirmwareFlags(t));

    private void ApplyFirmwareFlags(UpsTelemetry t)
    {
        RawStatusBits = t.RawStatusBits;
        LastFaultVoltage = t.FaultVoltage;
        DecodedFlagsSummary =
            $"UtilityFail={t.IsUtilityFail}  |  BatteryLow={t.IsBatteryLow}  |  AVR={t.IsAvrActive}  |  " +
            $"Fault={t.IsUpsFault}  |  LineInteractive={t.IsLineInteractive}  |  " +
            $"Test={t.IsTestInProgress}  |  Shutdown={t.IsShutdownActive}  |  Beeper={t.IsBeeperOn}";
    }

    [RelayCommand]
    public void RefreshStatus()
    {
        var s = _settings.Current;
        var devices = _transport.EnumerateMatchingDevices(s.VendorId, s.ProductId);

        if (_transport.IsConnected && _transport.ConnectedDevice is { } dev)
        {
            HidStatusText = $"Connected ({dev.Manufacturer} {dev.Product})";
            HidDetailsText =
                $"VID: 0x{dev.VendorId:X4} | PID: 0x{dev.ProductId:X4} | Ver: 0x{dev.VersionNumber:X4} | " +
                $"UsagePage: 0x{dev.UsagePage:X4} | Usage: 0x{dev.Usage:X4} | " +
                $"Reports: In={dev.InputReportLength}B Out={dev.OutputReportLength}B Feat={dev.FeatureReportLength}B\n" +
                $"Path: {dev.DevicePath}";
        }
        else if (devices.Count > 0)
        {
            var d0 = devices[0];
            HidStatusText = "Device detected on USB, waiting to open handle...";
            HidDetailsText = $"VID: 0x{d0.VendorId:X4} | PID: 0x{d0.ProductId:X4} | Path: {d0.DevicePath}";
        }
        else
        {
            HidStatusText = $"No HID device found for VID_{s.VendorId:X4}&PID_{s.ProductId:X4}";
            HidDetailsText = "Check the USB cable or verify VendorId/ProductId in settings.json.";
        }

        var conflict = _powerService.CheckViewPowerConflict();
        HasViewPowerConflict = conflict.IsConflicting;
        ViewPowerStatusText = conflict.Summary;
    }

    [RelayCommand]
    private async Task ReconnectAsync()
    {
        await _monitor.ForceReconnectAsync();
        RefreshStatus();
    }

    [RelayCommand]
    private async Task StopViewPowerAsync()
    {
        var stopped = await _powerService.StopViewPowerElevatedAsync();
        await _monitor.ForceReconnectAsync();
        RefreshStatus();
        if (!stopped && HasViewPowerConflict)
        {
            ViewPowerStatusText = "Could not stop ViewPower (UAC cancelled or service still running). Stop 'upsMonitor' manually in Windows Services.";
        }
    }

    [RelayCommand]
    private async Task ProbeAllCommandsAsync()
    {
        if (IsProbing) return;
        IsProbing = true;
        ProbeResults.Clear();

        try
        {
            var results = await _prober.ProbeAllAsync();
            foreach (var r in results)
                ProbeResults.Add(r);
        }
        catch (Exception ex)
        {
            RawCommandOutput = $"Probe error: {ex.Message}";
        }
        finally
        {
            IsProbing = false;
        }
    }

    [RelayCommand]
    private async Task SendRawCommandAsync()
    {
        var cmd = RawCommandInput.Trim();
        if (string.IsNullOrEmpty(cmd))
            return;

        try
        {
            var reply = await _monitor.SendRawCommandAsync(cmd, ExpectReply);
            if (!ExpectReply)
            {
                RawCommandOutput = $"Sent '{cmd}' (no reply expected).";
            }
            else if (string.IsNullOrEmpty(reply))
            {
                RawCommandOutput = $"Sent '{cmd}' -> <no response / timeout>";
            }
            else
            {
                var hex = BitConverter.ToString(Encoding.ASCII.GetBytes(reply)).Replace("-", " ");
                RawCommandOutput = $"ASCII: {reply}\nHEX:   {hex}";
            }
        }
        catch (Exception ex)
        {
            RawCommandOutput = $"Error: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ClearPacketLogs() => PacketLogs.Clear();

    private void OnPacketLogged(PacketLogEntry entry)
    {
        Dispatch(() =>
        {
            PacketLogs.Insert(0, entry);
            while (PacketLogs.Count > 150)
                PacketLogs.RemoveAt(PacketLogs.Count - 1);
        });
    }

    private static void Dispatch(Action action)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess())
            action();
        else
            d.BeginInvoke(action);
    }
}
