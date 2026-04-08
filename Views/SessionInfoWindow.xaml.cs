using MicAnalyzer.ViewModels;
using System.Windows;

namespace MicAnalyzer.Views;

public partial class SessionInfoWindow : Window
{
    public SessionInfoWindow(SessionViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
