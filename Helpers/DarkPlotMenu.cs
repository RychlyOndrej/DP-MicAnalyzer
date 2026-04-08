using ScottPlot;
using ScottPlot.WPF;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;

namespace MicAnalyzer.Helpers;

/// <summary>
/// Applies dark theme styling to every ScottPlot right-click menu.
/// Call <see cref="Apply"/> once per <see cref="WpfPlot"/> instance after loading.
/// </summary>
public static class DarkPlotMenu
{
    // ?? Dark palette ??????????????????????????????????????????????????????
    private static readonly SolidColorBrush BgBrush    = Frozen(WpfColor.FromRgb(0x1E, 0x1E, 0x3A));
    private static readonly SolidColorBrush FgBrush    = Frozen(WpfColor.FromRgb(0xEA, 0xEA, 0xEA));
    private static readonly SolidColorBrush BorderB    = Frozen(WpfColor.FromRgb(0x2A, 0x2A, 0x4A));
    private static readonly SolidColorBrush HoverBrush = Frozen(WpfColor.FromRgb(0xE9, 0x45, 0x60));
    private static readonly SolidColorBrush SepBrush   = Frozen(WpfColor.FromRgb(0x2A, 0x2A, 0x4A));

    private static SolidColorBrush Frozen(WpfColor c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>
    /// Replaces the <paramref name="plot"/>'s right-click menu with a dark-styled version
    /// that wraps the default ScottPlot menu items.
    /// </summary>
    public static void Apply(WpfPlot plot)
    {
        // Build a thin IPlotMenu wrapper that re-styles whatever ContextMenu
        // the inner WpfPlotMenu produces.
        plot.Menu = new DarkMenuImpl(plot);
    }

    // ?????????????????????????????????????????????????????????????????????
    private sealed class DarkMenuImpl : IPlotMenu
    {
        private readonly WpfPlot _plot;
        private readonly WpfPlotMenu _inner;

        public DarkMenuImpl(WpfPlot plot)
        {
            _plot  = plot;
            _inner = new WpfPlotMenu(plot);
        }

        // Delegate item list to inner menu
        public List<ContextMenuItem> ContextMenuItems
        {
            get => _inner.ContextMenuItems;
            set => _inner.ContextMenuItems = value;
        }

        public void Reset()       => _inner.Reset();
        public void Clear()       => _inner.Clear();
        public void AddSeparator() => _inner.AddSeparator();

        public void Add(string label, Action<Plot> action) =>
            _inner.Add(label, action);

        public void ShowContextMenu(Pixel position)
        {
            var cm = _inner.GetContextMenu(_plot.Plot);
            ApplyDarkStyle(cm);
            cm.IsOpen = true;
        }
    }

    // ?? Styling ???????????????????????????????????????????????????????????

    private static void ApplyDarkStyle(ContextMenu cm)
    {
        cm.Background       = BgBrush;
        cm.BorderBrush      = BorderB;
        cm.BorderThickness  = new Thickness(1);
        cm.FontFamily       = new FontFamily("Segoe UI");
        cm.FontSize         = 12;

        // Override the ContextMenu template to remove the default white icon-gutter column
        cm.Template = BuildContextMenuTemplate();

        var itemStyle = BuildMenuItemStyle();

        foreach (var obj in cm.Items)
        {
            if (obj is MenuItem mi)
            {
                mi.Foreground = FgBrush;
                mi.Background = Brushes.Transparent;
                mi.Style      = itemStyle;
            }
            else if (obj is Separator sep)
            {
                sep.Background = SepBrush;
                sep.Margin     = new Thickness(4, 2, 4, 2);
            }
        }
    }

    private static ControlTemplate BuildContextMenuTemplate()
    {
        // Minimal ContextMenu template: just a dark border wrapping an ItemsPresenter.
        // This eliminates the system default template that adds the white icon gutter.
        var template = new ControlTemplate(typeof(ContextMenu));

        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, BgBrush);
        border.SetValue(Border.BorderBrushProperty, BorderB);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.PaddingProperty, new Thickness(0, 2, 0, 2));

        var items = new FrameworkElementFactory(typeof(ItemsPresenter));
        items.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);
        border.AppendChild(items);

        template.VisualTree = border;
        return template;
    }

    private static Style BuildMenuItemStyle()
    {
        var style    = new Style(typeof(MenuItem));
        var template = new ControlTemplate(typeof(MenuItem));

        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "border";
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.PaddingProperty, new Thickness(12, 6, 12, 6));

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty,
            System.Windows.HorizontalAlignment.Left);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty,
            System.Windows.VerticalAlignment.Center);
        border.AppendChild(content);
        template.VisualTree = border;

        var hover = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, HoverBrush, "border"));
        template.Triggers.Add(hover);

        style.Setters.Add(new Setter(MenuItem.TemplateProperty, template));
        style.Setters.Add(new Setter(MenuItem.ForegroundProperty, FgBrush));
        style.Setters.Add(new Setter(MenuItem.FontFamilyProperty, new FontFamily("Segoe UI")));
        style.Setters.Add(new Setter(MenuItem.FontSizeProperty, 12.0));
        style.Setters.Add(new Setter(MenuItem.CursorProperty, System.Windows.Input.Cursors.Hand));

        return style;
    }
}
