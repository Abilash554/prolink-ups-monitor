using System.Windows.Controls;
using ProlinkUps.App.ViewModels;

namespace ProlinkUps.App.Views;

public partial class DiagnosticsPage : Page
{
    public DiagnosticsPage(DiagnosticsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
