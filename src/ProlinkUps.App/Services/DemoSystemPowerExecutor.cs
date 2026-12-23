using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;

namespace ProlinkUps.App.Services;

/// <summary>
/// Safe no-op power executor and host integration used in <c>--demo</c> mode so testing
/// can never execute real scripts, OS power actions, Startup Registry writes, or elevated service stops.
/// </summary>
public sealed class DemoSystemPowerExecutor : ISystemPowerExecutor, IHostIntegrationService
{
    public Task RunPreShutdownScriptAsync(string scriptPath, string arguments, int waitSeconds, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task ExecutePowerActionAsync(SystemShutdownAction action, CancellationToken ct = default)
        => Task.CompletedTask;

    public bool SetStartWithWindows(bool enabled) => true;

    public ViewPowerConflictStatus CheckViewPowerConflict() =>
        new(false, false, [], "Simulated demo mode — ViewPower service checks are disabled.");

    public Task<bool> StopViewPowerElevatedAsync() => Task.FromResult(true);
}
