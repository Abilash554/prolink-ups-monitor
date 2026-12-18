using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ProlinkUps.App.ViewModels;

namespace ProlinkUps.App.Views;

public partial class AutoShutdownPage : Page
{
    private readonly AutoShutdownViewModel _vm;

    public AutoShutdownPage(AutoShutdownViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
    }

    private void BrowseScript_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Scripts & Executables (*.bat;*.cmd;*.ps1;*.exe)|*.bat;*.cmd;*.ps1;*.exe|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
            _vm.PreShutdownScriptPath = dlg.FileName;
    }
}
