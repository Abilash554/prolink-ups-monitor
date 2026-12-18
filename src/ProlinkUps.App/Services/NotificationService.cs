using Microsoft.Toolkit.Uwp.Notifications;
using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;

namespace ProlinkUps.App.Services;

/// <summary>
/// Displays Windows 11 native toast notifications for critical UPS transitions,
/// automatically falling back to system tray balloon tips if toast activation fails.
/// </summary>
public sealed class NotificationService
{
    private readonly SettingsService _settingsService;
    private readonly TrayIconService _trayIconService;

    public NotificationService(SettingsService settingsService, TrayIconService trayIconService)
    {
        _settingsService = settingsService;
        _trayIconService = trayIconService;
    }

    public void NotifyEvent(UpsEvent evt)
    {
        var settings = _settingsService.Current;
        if (!settings.EnableToastNotifications)
            return;

        if (!settings.NotifyOnAvr && evt.Title.Contains("AVR", StringComparison.OrdinalIgnoreCase))
            return;

        if (evt.Category == EventCategory.Control)
            return;

        Show(evt.Title, evt.Message, evt.Severity != EventSeverity.Info);
    }

    public void Show(string title, string message, bool isWarning = false)
    {
        try
        {
            new ToastContentBuilder()
                .AddText(title)
                .AddText(message)
                .Show();
        }
        catch
        {
            _trayIconService.ShowBalloon(title, message, isWarning);
        }
    }
}
