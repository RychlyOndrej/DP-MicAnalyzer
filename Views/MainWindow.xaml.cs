using MicAnalyzer.Models;
using MicAnalyzer.ViewModels;
using System.Runtime;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace MicAnalyzer.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
        StateChanged += (_, _) => UpdateMaxRestoreIcon();
    }

    private void UpdateMaxRestoreIcon()
    {
        if (MaxRestoreBtn == null) return;
        MaxRestoreBtn.Content = WindowState == WindowState.Maximized ? "\u2752" : "\u2610";
        MaxRestoreBtn.ToolTip  = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void MaxRestoreButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e)
        => Close();

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        var item = MainTabControl.SelectedItem as TabItem;
        string title = (item?.Header as string) ?? "Chart";

        var dlg = new ExportWindow(title) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result == null) return;

        var settings = dlg.Result;

        try
        {
            var view = FindViewInTabItem(item);
            settings.Metadata = BuildExportMetadata(title, view);

            if (settings.Format == ExportFormat.Excel)
            {
                switch (view)
                {
                    case FrequencyResponseView fr:
                        fr.ExportDataToExcel(settings.FilePath, settings.Metadata);
                        break;
                    case PolarView pv:
                        pv.ExportDataToExcel(settings.FilePath, settings.Metadata);
                        break;
                    case ImpulseResponseView ir:
                        ir.ExportDataToExcel(settings.FilePath, settings.Metadata);
                        break;
                    case PhaseView ph:
                        ph.ExportDataToExcel(settings.FilePath, settings.Metadata);
                        break;
                    case SpectrogramView sg:
                        sg.ExportDataToExcel(settings.FilePath, settings.Metadata);
                        break;
                    default:
                        MessageBox.Show($"Export is not supported for this tab.\n(type: {view?.GetType().Name ?? "null"})",
                            "Export", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                }

                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: true);

                MessageBox.Show($"Data exported to:\n{settings.FilePath}",
                    "Export complete", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            switch (view)
            {
                case FrequencyResponseView fr:
                    fr.ExportChart(settings);
                    break;
                case PolarView pv:
                    pv.ExportChart(settings);
                    break;
                case ImpulseResponseView ir:
                    ir.ExportChart(settings);
                    break;
                case PhaseView ph:
                    ph.ExportChart(settings);
                    break;
                case SpectrogramView sg:
                    sg.ExportChart(settings);
                    break;
                default:
                    MessageBox.Show($"Export is not supported for this tab.\n(type: {view?.GetType().Name ?? "null"})",
                        "Export", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
            }

            MessageBox.Show($"Chart exported to:\n{settings.FilePath}",
                "Export complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Export failed:\n{ex.Message}",
                "Export error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string BuildExportMetadata(string chartTitle, UIElement? view)
    {
        var vm = DataContext as MainViewModel;
        if (vm == null)
            return "MicAnalyzer export";

        var sb = new StringBuilder(2048);
        sb.AppendLine($"App: MicAnalyzer");
        sb.AppendLine($"ExportedUtc: {DateTime.UtcNow:O}");
        sb.AppendLine($"Chart: {chartTitle}");
        sb.AppendLine($"ViewType: {view?.GetType().Name ?? "Unknown"}");
        sb.AppendLine($"AxisScale: {vm.FrequencyAxisScale}");
        sb.AppendLine($"FreqRangeHz: {vm.FreqMin:F3} - {vm.FreqMax:F3}");
        sb.AppendLine($"YAxisMode: {vm.YAxisMode}");
        sb.AppendLine($"SplOffsetDb: {vm.SplOffsetDb:F3}");
        sb.AppendLine($"SmoothingOctaves: {vm.SmoothingOctaves:F5}");

        var sessions = vm.Sessions.Where(s => s.IsVisible && s.IsProcessed).ToList();
        sb.AppendLine($"VisibleProcessedSessions: {sessions.Count}");

        foreach (var s in sessions)
        {
            var m = s.Session;
            sb.AppendLine($"Session: {s.Name}");
            sb.AppendLine($"  Folder: {m.FolderPath}");
            sb.AppendLine($"  Method: {m.Method}");
            sb.AppendLine($"  Window: {m.Window}");
            sb.AppendLine($"  WienerLambda: {m.WienerLambda:G6}");
            sb.AppendLine($"  FarinaF1F2Hz: {m.FarinaF1:G6} - {m.FarinaF2:G6}");
            sb.AppendLine($"  IrWindowAuto: {m.IrWindowAuto}");
            sb.AppendLine($"  IrWindowMs: {m.IrWindowMs:G6}");
            sb.AppendLine($"  LeftWindowMs: {m.LeftWindowMs:G6}");
            sb.AppendLine($"  LeftWindow: {m.LeftWindow}");
            sb.AppendLine($"  KaiserBeta: {m.KaiserBeta:G6}");
            sb.AppendLine($"  TrimAuto: {m.TrimAuto}");
            sb.AppendLine($"  TrimStartEndMs: {m.TrimStartMs:G6} - {m.TrimEndMs:G6}");
            sb.AppendLine($"  DisplayOffsetDb: {s.DisplayOffsetDb:G6}");
            sb.AppendLine($"  GlobalReference: {m.GlobalReferenceFilePath ?? "(none)"}");

            var selectedAngles = s.Angles.Where(a => a.IsSelected).OrderBy(a => a.Angle).ToList();
            sb.AppendLine($"  SelectedAngles: {selectedAngles.Count}");
            foreach (var a in selectedAngles)
            {
                sb.AppendLine($"    Angle: {a.Angle:F1} deg");
                sb.AppendLine($"      Measurement: {a.Model.MeasurementFilePath}");
                sb.AppendLine($"      Reference: {a.Model.ReferenceFilePath ?? m.GlobalReferenceFilePath ?? "(none)"}");
            }
        }

        string text = sb.ToString();
        return text.Length > 32000 ? text[..32000] : text;
    }

    /// <summary>
    /// Finds the first <see cref="UserControl"/> inside the selected <see cref="TabItem"/>.
    /// </summary>
    private static UIElement? FindViewInTabItem(TabItem? item)
    {
        if (item == null) return null;

        if (item.Content is UIElement directView)
            return directView;

        var cp = FindVisualChild<ContentPresenter>(item);
        if (cp?.Content is UIElement cpView)
            return cpView;

        return null;
    }

    private static T? FindVisualChild<T>(System.Windows.DependencyObject parent)
        where T : System.Windows.DependencyObject
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            var result = FindVisualChild<T>(child);
            if (result != null) return result;
        }
        return null;
    }
}
