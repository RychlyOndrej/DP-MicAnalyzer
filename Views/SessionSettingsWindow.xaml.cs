using MicAnalyzer.ViewModels;
using Microsoft.Win32;
using System.Windows;

namespace MicAnalyzer.Views;

public partial class SessionSettingsWindow : Window
{
    private readonly SessionViewModel _vm;
    private readonly Func<Task> _reprocessCallback;

    public SessionSettingsWindow(SessionViewModel vm, Func<Task> reprocessCallback)
    {
        InitializeComponent();
        _vm = vm;
        _reprocessCallback = reprocessCallback;
        DataContext = vm;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private async void ReprocessButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
        await _reprocessCallback();
    }

    private void DisplayOffsetDown_Click(object sender, RoutedEventArgs e)
        => _vm.DisplayOffsetDb = Math.Round(_vm.DisplayOffsetDb - 1.0, 1);

    private void DisplayOffsetUp_Click(object sender, RoutedEventArgs e)
        => _vm.DisplayOffsetDb = Math.Round(_vm.DisplayOffsetDb + 1.0, 1);

    private void LineThicknessDown_Click(object sender, RoutedEventArgs e)
        => _vm.LineThickness = Math.Round(Math.Max(0.5, _vm.LineThickness - 0.5), 1);

    private void LineThicknessUp_Click(object sender, RoutedEventArgs e)
        => _vm.LineThickness = Math.Round(Math.Min(8.0, _vm.LineThickness + 0.5), 1);

    private void BrowseGlobalReference_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select global reference WAV",
            Filter = "WAV files|*.wav|All files|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) == true)
            _vm.GlobalReferencePath = dlg.FileName;
    }

    private void ClearGlobalReference_Click(object sender, RoutedEventArgs e)
        => _vm.GlobalReferencePath = null;
}
