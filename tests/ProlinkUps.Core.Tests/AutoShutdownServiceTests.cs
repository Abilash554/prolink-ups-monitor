using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;
using ProlinkUps.Core.Transport;
using Xunit;

namespace ProlinkUps.Core.Tests;

public sealed class AutoShutdownServiceTests
{
    private sealed class FakeTransport : IUpsTransport
    {
        public List<string> SentCommands { get; } = [];
        public bool IsConnected => true;
        public HidDeviceInfo? ConnectedDevice => null;
        public IReadOnlyList<PacketLogEntry> RecentPackets => [];
        public event Action<PacketLogEntry>? PacketLogged { add { } remove { } }
        public IReadOnlyList<HidDeviceInfo> EnumerateMatchingDevices(int vendorId, int productId) => [];
        public Task<bool> ConnectAsync(int vendorId, int productId, CancellationToken ct = default) => Task.FromResult(true);
        public void Disconnect() { }
        public Task<string> SendCommandAsync(string command, bool expectResponse = true, int timeoutMs = 1500, CancellationToken ct = default)
        {
            SentCommands.Add(command);
            return Task.FromResult("");
        }
        public void Dispose() { }
    }

    private sealed class FakePowerExecutor : ISystemPowerExecutor
    {
        public int ScriptRuns { get; private set; }
        public bool ScriptWasCancelled { get; private set; }
        public Func<CancellationToken, Task>? OnRunScript { get; set; }
        public Func<SystemShutdownAction, CancellationToken, Task>? OnExecutePower { get; set; }
        public List<SystemShutdownAction> ExecutedActions { get; } = [];

        public async Task RunPreShutdownScriptAsync(string scriptPath, string arguments, int waitSeconds, CancellationToken ct = default)
        {
            ScriptRuns++;
            if (OnRunScript != null)
            {
                try
                {
                    await OnRunScript(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    ScriptWasCancelled = true;
                    throw;
                }
            }
        }

        public async Task ExecutePowerActionAsync(SystemShutdownAction action, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (OnExecutePower != null)
                await OnExecutePower(action, ct);
            ExecutedActions.Add(action);
        }
    }

    private (AutoShutdownService Service, UpsMonitorService Monitor, SettingsService Settings, HistoryDatabase Db, FakeTransport Transport, FakePowerExecutor Executor, Action<TimeSpan> AdvanceClock, string TempDir) CreateSut()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ProlinkUpsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        var settingsService = new SettingsService(tempDir);
        var db = new HistoryDatabase(Path.Combine(tempDir, "test.db"));
        var transport = new FakeTransport();
        var monitor = new UpsMonitorService(transport, settingsService, db);
        var executor = new FakePowerExecutor();

        var currentTime = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var service = new AutoShutdownService(monitor, settingsService, executor, () => currentTime);

        return (service, monitor, settingsService, db, transport, executor, span => currentTime = currentTime.Add(span), tempDir);
    }

    private static void Cleanup(AutoShutdownService svc, UpsMonitorService monitor, string tempDir)
    {
        svc.Dispose();
        monitor.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(tempDir, true); } catch { }
    }

    [Fact]
    public void TriggersOnBatteryTimer_AndCancelsWhenAcRestored()
    {
        var (svc, monitor, settingsSvc, _, _, _, advance, tempDir) = CreateSut();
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
            Cleanup(svc, monitor, tempDir);
        }
    }

    [Fact]
    public void TriggersOnLowBatteryPercent_AndPostponesCleanly()
    {
        var (svc, monitor, settingsSvc, _, _, _, _, tempDir) = CreateSut();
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
            Cleanup(svc, monitor, tempDir);
        }
    }

    [Fact]
    public async Task ExecuteShutdownAsync_RunsScriptAndPowerActionWhenNotDryRun()
    {
        var (svc, monitor, settingsSvc, _, _, executor, _, tempDir) = CreateSut();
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
            Cleanup(svc, monitor, tempDir);
        }
    }

    [Fact]
    public async Task AcRestoredDuringPreShutdownScript_AbortsShutdownAndSkipsUpsAndOsPowerAction()
    {
        var (svc, monitor, settingsSvc, _, transport, executor, _, tempDir) = CreateSut();
        try
        {
            var s = settingsSvc.Current.Clone();
            s.AutoShutdownEnabled = true;
            s.PreShutdownScriptPath = "backup.ps1";
            s.PreShutdownScriptWaitSeconds = 30;
            s.AlsoShutdownUps = true;
            s.UpsShutdownDelayMinutes = 2;
            s.ShutdownAction = SystemShutdownAction.Shutdown;
            settingsSvc.Save(s);

            var scriptStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            executor.OnRunScript = async ct =>
            {
                scriptStarted.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
            };

            string? cancelReason = null;
            svc.CountdownCancelled += r => cancelReason = r;

            var execTask = svc.ExecuteShutdownAsync(SystemShutdownAction.Shutdown, dryRun: false);
            await scriptStarted.Task;
            Assert.True(svc.IsExecutingShutdown);

            // AC returns while the pre-shutdown script is running
            svc.EvaluateTelemetry(new UpsTelemetry { IsUtilityFail = false, InputVoltage = 230.0, BatteryVoltage = 26.8 });

            await execTask;

            Assert.True(executor.ScriptWasCancelled);
            Assert.Empty(executor.ExecutedActions);
            Assert.DoesNotContain(transport.SentCommands, c => c.StartsWith("S", StringComparison.OrdinalIgnoreCase));
            Assert.False(svc.IsExecutingShutdown);
            Assert.NotNull(cancelReason);
            Assert.Contains("AC utility power restored", cancelReason);
        }
        finally
        {
            Cleanup(svc, monitor, tempDir);
        }
    }

    [Fact]
    public void ActiveDryRunCountdown_IsPreemptedByRealAutoShutdown()
    {
        var (svc, monitor, settingsSvc, _, _, _, _, tempDir) = CreateSut();
        try
        {
            var s = settingsSvc.Current.Clone();
            s.AutoShutdownEnabled = true;
            s.ShutdownOnLowBatteryFlag = true;
            s.CountdownWarningSeconds = 45;
            settingsSvc.Save(s);

            svc.StartDryRunCountdown(30);
            Assert.True(svc.IsCountdownActive);
            Assert.True(svc.IsDryRun);

            // Real low-battery outage arrives during dry-run
            svc.EvaluateTelemetry(new UpsTelemetry
            {
                IsUtilityFail = true,
                IsBatteryLow = true,
                InputVoltage = 0,
                BatteryVoltage = 21.2,
                BatteryPercent = 12
            });

            Assert.True(svc.IsCountdownActive);
            Assert.False(svc.IsDryRun);
            Assert.Contains("Low Battery", svc.CountdownReason);
        }
        finally
        {
            Cleanup(svc, monitor, tempDir);
        }
    }

    [Fact]
    public void PostponingDryRun_DoesNotSuppressRealAutoShutdown()
    {
        var (svc, monitor, settingsSvc, _, _, _, _, tempDir) = CreateSut();
        try
        {
            var s = settingsSvc.Current.Clone();
            s.AutoShutdownEnabled = true;
            s.ShutdownOnLowBatteryFlag = true;
            settingsSvc.Save(s);

            svc.StartDryRunCountdown(30);
            svc.PostponeCountdown(5);
            Assert.False(svc.IsCountdownActive);

            svc.EvaluateTelemetry(new UpsTelemetry
            {
                IsUtilityFail = true,
                IsBatteryLow = true,
                InputVoltage = 0,
                BatteryVoltage = 21.2
            });

            Assert.True(svc.IsCountdownActive);
            Assert.False(svc.IsDryRun);
        }
        finally
        {
            Cleanup(svc, monitor, tempDir);
        }
    }

    [Fact]
    public void SelfTestWithHealthyAcInput_DoesNotTriggerFalseAutoShutdown()
    {
        var (svc, monitor, settingsSvc, _, _, _, _, tempDir) = CreateSut();
        try
        {
            var s = settingsSvc.Current.Clone();
            s.AutoShutdownEnabled = true;
            s.ShutdownOnLowBatteryFlag = true;
            s.ShutdownOnBatteryPercentEnabled = true;
            s.BatteryPercentThreshold = 25;
            settingsSvc.Save(s);

            // Firmware sets UtilityFail + TestInProgress while AC mains is still 230V
            svc.EvaluateTelemetry(new UpsTelemetry
            {
                IsUtilityFail = true,
                IsTestInProgress = true,
                IsBatteryLow = true,
                InputVoltage = 230.0,
                BatteryVoltage = 21.5,
                BatteryPercent = 15
            });

            Assert.False(svc.IsCountdownActive);

            // Real AC drop during self-test (InputVoltage = 0V) DOES trigger
            svc.EvaluateTelemetry(new UpsTelemetry
            {
                IsUtilityFail = true,
                IsTestInProgress = true,
                IsBatteryLow = true,
                InputVoltage = 0.0,
                BatteryVoltage = 21.5,
                BatteryPercent = 15
            });

            Assert.True(svc.IsCountdownActive);
        }
        finally
        {
            Cleanup(svc, monitor, tempDir);
        }
    }

    [Fact]
    public async Task ExecutePowerActionFailure_LogsCriticalEventAndResetsState()
    {
        var (svc, monitor, settingsSvc, db, _, executor, _, tempDir) = CreateSut();
        try
        {
            executor.OnExecutePower = (_, _) => throw new InvalidOperationException("Hibernate disabled by OS.");

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc.ExecuteShutdownAsync(SystemShutdownAction.Hibernate, dryRun: false));

            Assert.False(svc.IsExecutingShutdown);
            var events = db.QueryEvents(EventSeverity.Critical);
            Assert.Contains(events, e => e.Title.Contains("Hibernate Failed"));
        }
        finally
        {
            Cleanup(svc, monitor, tempDir);
        }
    }
}
