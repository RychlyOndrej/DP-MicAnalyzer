using System.Windows;
using System.Windows.Media;

namespace MicAnalyzer.Views;

/// <summary>
/// Lightweight FrameworkElement that hosts a single DrawingVisual.
/// All polar rendering goes into one retained drawing, avoiding hundreds of
/// Path/Ellipse/TextBlock objects in the WPF visual tree.
/// </summary>
internal sealed class PolarDrawingHost : FrameworkElement
{
    private readonly DrawingVisual _visual = new();

    public PolarDrawingHost()
    {
        AddVisualChild(_visual);
        AddLogicalChild(_visual);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _visual;

    /// <summary>Open a DrawingContext to repaint the entire polar diagram.</summary>
    public DrawingContext Open() => _visual.RenderOpen();
}
