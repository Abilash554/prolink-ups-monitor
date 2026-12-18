using System.Windows.Controls;
using ProlinkUps.App.ViewModels;

namespace ProlinkUps.App.Views;

public partial class SettingsPage : Page
{
    public SettingsPage(SettingsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
