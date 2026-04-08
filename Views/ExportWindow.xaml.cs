using MicAnalyzer.Models;
using Microsoft.Win32;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace MicAnalyzer.Views;

public partial class ExportWindow : Window
{
    public ExportSettings? Result { get; private set; }

    private static string _lastDir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    private bool _isSyncingReadabilityScale;
    private bool _manualReadabilityOverride;

    public ExportWindow(string chartTitle)
    {
        InitializeComponent();
        DataContext = new { ChartTitle = chartTitle };
        SyncReadabilityScaleBox(resetManualOverride: true);
    }

    private static double ResolveReadabilityScale(ExportReadability mode, int width, int height)
    {
        return mode switch
        {
            ExportReadability.Compact => 0.80,
            ExportReadability.Normal  => 1.50,
            ExportReadability.Large   => 3.00,
            _ => Math.Max(width, height) switch
            {
                <= 1366 => 1.00,
                <= 1920 => 1.45,
                <= 2560 => 2.15,
                <= 3840 => 3.25,
                _       => 4.00,
            }
        };
    }

    private static bool TryParseScale(string text, out double scale)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out scale))
            return true;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out scale);
    }

    private static int ParseDimension(string? text, int fallback)
    {
        if (int.TryParse(text, out int value) && value > 0)
            return value;
        return fallback;
    }

    private void SyncReadabilityScaleBox(bool resetManualOverride)
    {
        if (ReadabilityScaleBox == null || ReadabilityCombo == null)
            return;

        if (resetManualOverride)
            _manualReadabilityOverride = false;

        if (_manualReadabilityOverride)
            return;

        if (!Enum.TryParse<ExportReadability>(SelectedTag(ReadabilityCombo), out var mode))
            mode = ExportReadability.Auto;

        int w = ParseDimension(WidthBox?.Text, 1920);
        int h = ParseDimension(HeightBox?.Text, 1080);
        double scale = ResolveReadabilityScale(mode, w, h);

        _isSyncingReadabilityScale = true;
        ReadabilityScaleBox.Text = scale.ToString("0.00", CultureInfo.InvariantCulture);
        _isSyncingReadabilityScale = false;
    }

    private void ReadabilityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SyncReadabilityScaleBox(resetManualOverride: true);
    }

    private void ReadabilityInputs_TextChanged(object sender, TextChangedEventArgs e)
    {
        SyncReadabilityScaleBox(resetManualOverride: false);
    }

    private void ReadabilityScaleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingReadabilityScale)
            return;

        _manualReadabilityOverride = true;
    }

    private void FormatCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (QualityPanel == null || BgCombo == null) return;

        string fmt = SelectedTag(FormatCombo);
        bool isJpeg = fmt == "Jpeg";
        bool isExcel = fmt == "Excel";

        QualityPanel.Visibility = isJpeg ? Visibility.Visible : Visibility.Collapsed;

        // Transparent only makes sense for PNG/SVG, not JPEG
        var transparentItem = BgCombo.Items[2] as ComboBoxItem;
        if (transparentItem != null)
            transparentItem.IsEnabled = !isJpeg;
        if (isJpeg && BgCombo.SelectedIndex == 2)
            BgCombo.SelectedIndex = 0;

        ResolutionLabel.IsEnabled = !isExcel;
        ResolutionPanel.IsEnabled = !isExcel;
        PresetPanel.IsEnabled = !isExcel;
        BackgroundLabel.IsEnabled = !isExcel;
        BgCombo.IsEnabled = !isExcel;
        ReadabilityLabel.IsEnabled = !isExcel;
        ReadabilityCombo.IsEnabled = !isExcel;
        ReadabilityScaleBox.IsEnabled = !isExcel;

        UpdatePathExtension();
    }

    private void QualitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (QualityLabel != null)
            QualityLabel.Text = ((int)QualitySlider.Value).ToString();
    }

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        var tag = ((Button)sender).Tag?.ToString() ?? "1920x1080";
        var parts = tag.Split('x');
        if (parts.Length == 2)
        {
            WidthBox.Text  = parts[0];
            HeightBox.Text = parts[1];
        }
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        string fmt = SelectedTag(FormatCombo);
        string ext = fmt switch { "Jpeg" => "jpg", "Svg" => "svg", "Excel" => "xlsx", _ => "png" };
        string filter = fmt switch
        {
            "Jpeg" => "JPEG Image|*.jpg;*.jpeg",
            "Svg" => "SVG Image|*.svg",
            "Excel" => "Excel Workbook|*.xlsx",
            _ => "PNG Image|*.png"
        };

        var dlg = new SaveFileDialog
        {
            Title            = "Export chart",
            Filter           = filter + "|All files|*.*",
            DefaultExt       = ext,
            InitialDirectory = _lastDir,
            FileName         = $"chart_{DateTime.Now:yyyyMMdd_HHmmss}.{ext}"
        };

        if (dlg.ShowDialog(this) == true)
        {
            PathBox.Text = dlg.FileName;
            _lastDir     = System.IO.Path.GetDirectoryName(dlg.FileName) ?? _lastDir;
        }
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(PathBox.Text) || PathBox.Text == "(choose file...)")
        {
            BrowseButton_Click(sender, e);
            if (string.IsNullOrWhiteSpace(PathBox.Text) || PathBox.Text == "(choose file...)")
                return;
        }

        string formatTag = SelectedTag(FormatCombo);
        bool isExcel = formatTag == "Excel";

        int w = 1920;
        int h = 1080;
        double? readabilityOverride = null;

        if (!isExcel)
        {
            if (!int.TryParse(WidthBox.Text, out w) || w < 100 || w > 16000)
            {
                MessageBox.Show("Invalid width. Enter a value between 100 and 16000.",
                    "Export", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!int.TryParse(HeightBox.Text, out h) || h < 100 || h > 16000)
            {
                MessageBox.Show("Invalid height. Enter a value between 100 and 16000.",
                    "Export", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!TryParseScale(ReadabilityScaleBox.Text, out var scale) || scale < 0.50 || scale > 8.00)
            {
                MessageBox.Show("Invalid readability scale. Enter a value between 0.50 and 8.00.",
                    "Export", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!Enum.TryParse<ExportReadability>(SelectedTag(ReadabilityCombo), out var mode))
                mode = ExportReadability.Auto;

            double defaultScale = ResolveReadabilityScale(mode, w, h);
            if (_manualReadabilityOverride && Math.Abs(scale - defaultScale) > 1e-6)
                readabilityOverride = scale;
        }

        Result = new ExportSettings
        {
            Format                   = Enum.Parse<ExportFormat>(formatTag),
            Background               = Enum.Parse<ExportBackground>(SelectedTag(BgCombo)),
            Readability              = Enum.Parse<ExportReadability>(SelectedTag(ReadabilityCombo)),
            ReadabilityScaleOverride = readabilityOverride,
            Width                    = w,
            Height                   = h,
            Quality                  = (int)QualitySlider.Value,
            FilePath                 = PathBox.Text
        };

        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

    private static string SelectedTag(ComboBox cb) =>
        (cb.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;

    private void UpdatePathExtension()
    {
        string path = PathBox.Text;
        if (string.IsNullOrWhiteSpace(path) || path == "(choose file...)") return;
        string ext = SelectedTag(FormatCombo) switch
        {
            "Jpeg" => ".jpg",
            "Svg" => ".svg",
            "Excel" => ".xlsx",
            _ => ".png"
        };
        PathBox.Text = System.IO.Path.ChangeExtension(path, ext);
    }
}
