using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;
using ProlinkUps.Core.Transport;
using Xunit;

namespace ProlinkUps.Core.Tests;

public sealed class AutoShutdownServiceTests
{
    private sealed class FakeTransport : IUpsTransport
    {
        public bool IsConnected => true;
        public HidDeviceInfo? ConnectedDevice => null;
        public IReadOnlyList<PacketLogEntry> RecentPackets => [];
        public event Action<PacketLogEntry>? PacketLogged { add { } remove { } }
        public IReadOnlyList<HidDeviceInfo> EnumerateMatchingDevices(int vendorId, int productId) => [];
        public Task<bool> ConnectAsync(int vendorId, int productId, CancellationToken ct = default) => Task.FromResult(true);
        public void Disconnect() { }
        public Task<string> SendCommandAsync(string command, bool expectResponse = true, int timeoutMs = 1500, CancellationToken ct = default) => Task.FromResult("");
        public void Dispose() { }
    }

    private sealed class FakePowerExecutor : ISystemPowerExecutor
    {
        public int ScriptRuns { get; private set; }
        public List<SystemShutdownAction> ExecutedActions { get; } = [];

        public Task RunPreShutdownScriptAsync(string scriptPath, string arguments, int waitSeconds, CancellationToken ct = default)
        {
            ScriptRuns++;
            return Task.CompletedTask;
        }

        public Task ExecutePowerActionAsync(SystemShutdownAction action, CancellationToken ct = default)
        {
            ExecutedActions.Add(action);
            return Task.CompletedTask;
        }
    }

    private (AutoShutdownService Service, SettingsService Settings, FakePowerExecutor Executor, DateTimeOffset ClockNow, Action<TimeSpan> AdvanceClock, string TempDir) CreateSut()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ProlinkUpsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        var settingsService = new SettingsService(tempDir);
        var db = new HistoryDatabase(Path.Combine(tempDir, "test.db"));
        var monitor = new UpsMonitorService(new FakeTransport(), settingsService, db);
        var executor = new FakePowerExecutor();

        var currentTime = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var service = new AutoShutdownService(monitor, settingsService, executor, () => currentTime);

        return (service, settingsService, executor, currentTime, span => currentTime = currentTime.Add(span), tempDir);
    }

    [Fact]
    public void TriggersOnBatteryTimer_AndCancelsWhenAcRestored()
    {
        var (svc, settingsSvc, _, _, advance, tempDir) = CreateSut();
        try
        {
            var s = settingsSvc.Current.Clone();
            s.AutoShutdownEnabled = true;
            s.ShutdownOnBatteryMinutesEnabled = true;
            s.OnBatteryMinutes = 5;
            s.ShutdownOnBatteryPercentEnabled = false;
            s.ShutdownOnLowBatteryFlag = false;
            s.CountdownWarningSeconds = 30;
            settingsSvc.Save(s);

            var onBattery = new UpsTelemetry { IsUtilityFail = true, BatteryPercent = 80, BatteryVoltage = 24.5 };
            svc.EvaluateTelemetry(onBattery);
            Assert.False(svc.IsCountdownActive);

            advance(TimeSpan.FromMinutes(5));
            svc.EvaluateTelemetry(onBattery);
            Assert.True(svc.IsCountdownActive);

            // AC restored cancels countdown immediately
            svc.EvaluateTelemetry(new UpsTelemetry { IsUtilityFail = false, BatteryPercent = 85, BatteryVoltage = 26.8 });
            Assert.False(svc.IsCountdownActive);
        }
        finally
        {
            svc.Dispose();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void TriggersOnLowBatteryPercent_AndPostponesCleanly()
    {
        var (svc, settingsSvc, _, _, _, tempDir) = CreateSut();
        try
        {
            var s = settingsSvc.Current.Clone();
            s.AutoShutdownEnabled = true;
            s.ShutdownOnBatteryPercentEnabled = true;
            s.BatteryPercentThreshold = 25;
            s.ShutdownOnBatteryMinutesEnabled = false;
            settingsSvc.Save(s);

            svc.EvaluateTelemetry(new UpsTelemetry { IsUtilityFail = true, BatteryPercent = 20, BatteryVoltage = 22.0 });
            Assert.True(svc.IsCountdownActive);

            svc.PostponeCountdown(5);
            Assert.False(svc.IsCountdownActive);

            // Still suppressed while postponed
            svc.EvaluateTelemetry(new UpsTelemetry { IsUtilityFail = true, BatteryPercent = 19, BatteryVoltage = 21.9 });
            Assert.False(svc.IsCountdownActive);
        }
        finally
        {
            svc.Dispose();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task ExecuteShutdownAsync_RunsScriptAndPowerActionWhenNotDryRun()
    {
        var (svc, settingsSvc, executor, _, _, tempDir) = CreateSut();
        try
        {
            var s = settingsSvc.Current.Clone();
            s.PreShutdownScriptPath = "cmd.exe";
            s.ShutdownAction = SystemShutdownAction.Hibernate;
            settingsSvc.Save(s);

            await svc.ExecuteShutdownAsync(SystemShutdownAction.Hibernate, dryRun: true);
            Assert.Equal(0, executor.ScriptRuns);
            Assert.Empty(executor.ExecutedActions);

            await svc.ExecuteShutdownAsync(SystemShutdownAction.Hibernate, dryRun: false);
            Assert.Equal(1, executor.ScriptRuns);
            Assert.Single(executor.ExecutedActions);
            Assert.Equal(SystemShutdownAction.Hibernate, executor.ExecutedActions[0]);
        }
        finally
        {
            svc.Dispose();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
