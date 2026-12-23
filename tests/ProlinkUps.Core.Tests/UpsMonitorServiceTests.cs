using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;
using ProlinkUps.Core.Transport;
using Xunit;

namespace ProlinkUps.Core.Tests;

public sealed class UpsMonitorServiceTests
{
    private sealed class ScriptedTransport : IUpsTransport
    {
        public bool Connected { get; set; } = true;
        public List<string> SentCommands { get; } = [];
        public Func<string, bool, string>? Handler { get; set; }

        public bool IsConnected => Connected;
        public HidDeviceInfo? ConnectedDevice => null;
        public IReadOnlyList<PacketLogEntry> RecentPackets => [];
        public event Action<PacketLogEntry>? PacketLogged { add { } remove { } }
        public IReadOnlyList<HidDeviceInfo> EnumerateMatchingDevices(int vendorId, int productId) => [];
        public Task<bool> ConnectAsync(int vendorId, int productId, CancellationToken ct = default)
        {
            Connected = true;
            return Task.FromResult(true);
        }
        public void Disconnect() => Connected = false;
        public Task<string> SendCommandAsync(string command, bool expectResponse = true, int timeoutMs = 1500, CancellationToken ct = default)
        {
            SentCommands.Add(command);
            var resp = Handler?.Invoke(command, expectResponse) ?? string.Empty;
            return Task.FromResult(resp);
        }
        public void Dispose() => Connected = false;
    }

    private static (UpsMonitorService Monitor, SettingsService Settings, HistoryDatabase Db, ScriptedTransport Transport, string TempDir) CreateSut()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ProlinkMonitorTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var settings = new SettingsService(tempDir);
        var db = new HistoryDatabase(Path.Combine(tempDir, "test.db"));
        var transport = new ScriptedTransport();
        var monitor = new UpsMonitorService(transport, settings, db);
        return (monitor, settings, db, transport, tempDir);
    }

    private static void Cleanup(UpsMonitorService monitor, string tempDir)
    {
        monitor.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(tempDir, true); } catch { }
    }

    [Fact]
    public async Task ConsecutiveUnreadableOrEmptyResponses_DisconnectAndClearStaleTelemetry()
    {
        var (monitor, _, _, transport, tempDir) = CreateSut();
        try
        {
            // Initial valid reading
            transport.Handler = (cmd, _) => "(230.0 224.0 230.0 025 50.0 27.2 --.- 00001001";
            var ok = await monitor.PollOnceAsync();
            Assert.NotNull(ok);
            Assert.NotNull(monitor.LatestTelemetry);
            Assert.True(monitor.IsConnected);

            bool? lastConnState = null;
            string? lastConnError = null;
            monitor.ConnectionStateChanged += (conn, err) =>
            {
                lastConnState = conn;
                lastConnError = err;
            };

            // Now UPS returns empty / garbage responses
            transport.Handler = (cmd, _) => "GARBAGE_FRAME";
            for (var i = 0; i < UpsMonitorService.MaxConsecutivePollFailures; i++)
            {
                var res = await monitor.PollOnceAsync();
                Assert.Null(res);
            }

            Assert.False(monitor.IsConnected);
            Assert.False(transport.Connected);
            Assert.Null(monitor.LatestTelemetry);
            Assert.False(lastConnState);
            Assert.Contains("Unrecognized UPS response", lastConnError);
        }
        finally
        {
            Cleanup(monitor, tempDir);
        }
    }

    [Fact]
    public async Task EchoedUnsupportedControlCommands_ThrowNotSupportedAndLogWarning()
    {
        var (monitor, _, db, transport, tempDir) = CreateSut();
        try
        {
            transport.Handler = (cmd, _) => cmd switch
            {
                "TL" => "TL",
                "CT" => "CT",
                _ => "(230.0 224.0 230.0 025 50.0 27.2 --.- 00001001"
            };

            await Assert.ThrowsAsync<NotSupportedException>(() => monitor.StartTestUntilLowAsync());
            await Assert.ThrowsAsync<NotSupportedException>(() => monitor.CancelTestAsync());

            var warnings = db.QueryEvents(EventSeverity.Warning);
            Assert.Contains(warnings, e => e.Title.Contains("Unsupported") && e.Message.Contains("TL"));
            Assert.Contains(warnings, e => e.Title.Contains("Unsupported") && e.Message.Contains("CT"));
        }
        finally
        {
            Cleanup(monitor, tempDir);
        }
    }

    [Fact]
    public async Task StartingBatteryTest_WhileTestAlreadyInProgress_ThrowsInvalidOperation()
    {
        var (monitor, _, _, transport, tempDir) = CreateSut();
        try
        {
            transport.Handler = (_, _) => "(230.0 224.0 230.0 025 50.0 24.5 --.- 00001101";
            await monitor.PollOnceAsync();
            Assert.True(monitor.LatestTelemetry!.IsTestInProgress);

            await Assert.ThrowsAsync<InvalidOperationException>(() => monitor.Start10SecondTestAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => monitor.StartTestUntilLowAsync());
        }
        finally
        {
            Cleanup(monitor, tempDir);
        }
    }

    [Fact]
    public async Task NonCalibrationSettingsSave_DoesNotEmitDuplicateTelemetryUpdate()
    {
        var (monitor, settings, _, transport, tempDir) = CreateSut();
        try
        {
            transport.Handler = (_, _) => "(230.0 224.0 230.0 025 50.0 27.2 --.- 00001001";
            await monitor.PollOnceAsync();

            var updates = 0;
            monitor.TelemetryUpdated += _ => updates++;

            // Changing theme should NOT emit duplicate telemetry
            var s = settings.Current.Clone();
            s.Theme = AppThemeMode.Light;
            settings.Save(s);
            Assert.Equal(0, updates);

            // Changing RatedWatts calibration SHOULD re-enrich and emit once
            var s2 = settings.Current.Clone();
            s2.RatedWatts = 800;
            settings.Save(s2);
            Assert.Equal(1, updates);
            Assert.Equal(200.0, monitor.LatestTelemetry!.EstimatedWatts);
        }
        finally
        {
            Cleanup(monitor, tempDir);
        }
    }

    [Fact]
    public void DisposeIsIdempotent_AndShutdownDelayValidationRejectsInvalidInputs()
    {
        var (monitor, _, _, _, tempDir) = CreateSut();
        try
        {
            Assert.False(UpsMonitorService.TryFormatShutdownMinutes(0, out _, out _));
            Assert.False(UpsMonitorService.TryFormatShutdownMinutes(-2, out _, out _));
            Assert.False(UpsMonitorService.TryFormatShutdownMinutes(15, out _, out _));
            Assert.True(UpsMonitorService.TryFormatShutdownMinutes(0.5, out var tok1, out _));
            Assert.Equal(".5", tok1);
            Assert.True(UpsMonitorService.TryFormatShutdownMinutes(2, out var tok2, out _));
            Assert.Equal("02", tok2);

            monitor.Dispose();
            monitor.Dispose(); // Must not throw ObjectDisposedException
        }
        finally
        {
            Cleanup(monitor, tempDir);
        }
    }
}
