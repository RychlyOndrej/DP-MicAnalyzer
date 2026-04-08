using MicAnalyzer.ViewModels;
using System.Windows;

namespace MicAnalyzer.Views;

public partial class ScanPreviewWindow : Window
{
    public ScanPreviewWindow(ScanPreviewViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e) => Close();
    private void CancelButton_Click(object sender, RoutedEventArgs e)  => Close();
}
