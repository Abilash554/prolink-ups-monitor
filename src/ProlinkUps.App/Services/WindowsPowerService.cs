using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using Microsoft.Win32;
using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;

namespace ProlinkUps.App.Services;

public sealed record ViewPowerConflictStatus(
    bool IsConflicting,
    bool IsServiceRunning,
    IReadOnlyList<string> RunningProcesses,
    string Summary);

public interface IHostIntegrationService
{
    bool SetStartWithWindows(bool enabled);
    ViewPowerConflictStatus CheckViewPowerConflict();
    Task<bool> StopViewPowerElevatedAsync();
}

/// <summary>
/// Handles Windows OS power actions, pre-shutdown scripts, Windows Startup registry entries,
/// and detection/stopping of the conflicting ViewPower (upsMonitor) service.
/// </summary>
public sealed class WindowsPowerService : ISystemPowerExecutor, IHostIntegrationService
{
    private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ProlinkUpsMonitor";

    public async Task RunPreShutdownScriptAsync(string scriptPath, string arguments, int waitSeconds, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(scriptPath) || !File.Exists(scriptPath))
            return;

        var ext = Path.GetExtension(scriptPath);
        ProcessStartInfo psi;
        if (string.Equals(ext, ".ps1", StringComparison.OrdinalIgnoreCase))
        {
            var extraArgs = string.IsNullOrWhiteSpace(arguments) ? string.Empty : $" {arguments}";
            psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"{extraArgs}",
                UseShellExecute = false,
                CreateNoWindow = true
            };
        }
        else if (string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase))
        {
            var extraArgs = string.IsNullOrWhiteSpace(arguments) ? string.Empty : $" {arguments}";
            psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{scriptPath}\"{extraArgs}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
        }
        else
        {
            psi = new ProcessStartInfo
            {
                FileName = scriptPath,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = false,
                CreateNoWindow = true
            };
        }

        using var proc = Process.Start(psi);
        if (proc == null)
            return;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 120)));
        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch
            {
            }
            throw;
        }
        catch (OperationCanceledException)
        {
            // Script wait timeout expired — allow shutdown sequence to proceed
        }
    }

    public Task ExecutePowerActionAsync(SystemShutdownAction action, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        switch (action)
        {
            case SystemShutdownAction.Shutdown:
                using (var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "shutdown.exe",
                    Arguments = "/s /t 5 /c \"Prolink UPS Monitor: Auto-shutdown due to power loss.\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                }))
                {
                    if (proc == null)
                        throw new InvalidOperationException("Failed to launch shutdown.exe.");
                }
                break;

            case SystemShutdownAction.Hibernate:
                if (!System.Windows.Forms.Application.SetSuspendState(
                    System.Windows.Forms.PowerState.Hibernate, false, false))
                {
                    throw new InvalidOperationException("Windows refused to enter Hibernate state.");
                }
                break;

            case SystemShutdownAction.Sleep:
                if (!System.Windows.Forms.Application.SetSuspendState(
                    System.Windows.Forms.PowerState.Suspend, false, false))
                {
                    throw new InvalidOperationException("Windows refused to enter Sleep state.");
                }
                break;
        }

        return Task.CompletedTask;
    }

    public bool SetStartWithWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, writable: true);
            if (key == null)
                return false;

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exePath))
                    return false;
                key.SetValue(RunValueName, $"\"{exePath}\" --minimized");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public ViewPowerConflictStatus CheckViewPowerConflict()
    {
        var serviceRunning = false;
        try
        {
            using var sc = new ServiceController("upsMonitor");
            serviceRunning = sc.Status == ServiceControllerStatus.Running ||
                             sc.Status == ServiceControllerStatus.StartPending;
        }
        catch
        {
            // Service not installed
        }

        var procNames = new[] { "upsMonitor", "ViewPower", "upsTray" };
        var activeProcs = new List<string>();
        foreach (var name in procNames)
        {
            try
            {
                if (Process.GetProcessesByName(name).Length > 0)
                    activeProcs.Add(name);
            }
            catch
            {
            }
        }

        var conflict = serviceRunning || activeProcs.Count > 0;
        var summary = !conflict
            ? "No ViewPower conflict detected. Direct USB HID control is clear."
            : $"ViewPower active ({(serviceRunning ? "upsMonitor service" : "")}" +
              $"{(serviceRunning && activeProcs.Count > 0 ? ", " : "")}" +
              $"{string.Join(", ", activeProcs)}). Stop ViewPower to avoid USB HID collisions.";

        return new ViewPowerConflictStatus(conflict, serviceRunning, activeProcs, summary);
    }

    public async Task<bool> StopViewPowerElevatedAsync()
    {
        try
        {
            const string cmd =
                "sc stop upsMonitor & sc config upsMonitor start= demand & " +
                "taskkill /F /IM upsTray.exe /T 2>nul & " +
                "taskkill /F /IM ViewPower.exe /T 2>nul & " +
                "taskkill /F /IM upsMonitor.exe /T 2>nul";

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {cmd}",
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return false;

            await proc.WaitForExitAsync().ConfigureAwait(false);
            await Task.Delay(800).ConfigureAwait(false);
            return !CheckViewPowerConflict().IsConflicting;
        }
        catch
        {
            return false;
        }
    }
}
