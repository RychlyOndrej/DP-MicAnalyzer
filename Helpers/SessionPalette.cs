using System.Windows.Media;
using MicAnalyzer.Models;

namespace MicAnalyzer.Helpers;

/// <summary>
/// Single source of truth for the 16 session colors.
/// Must stay in sync with Session0Brush–Session15Brush in Dark.xaml
/// and IndexToColorConverter in ValueConverters.cs.
/// </summary>
public static class SessionPalette
{
    // WPF colors (System.Windows.Media.Color) – used by PolarView
    public static readonly Color[] Wpf =
    [
        Color.FromRgb( 76, 201, 240),  //  0  Cyan
        Color.FromRgb(247,  37, 133),  //  1  Pink
        Color.FromRgb(127, 224, 160),  //  2  Green
        Color.FromRgb(255, 179,  71),  //  3  Orange
        Color.FromRgb(189, 151, 244),  //  4  Violet
        Color.FromRgb(255, 107, 107),  //  5  Coral
        Color.FromRgb( 67, 229, 160),  //  6  Mint
        Color.FromRgb(255, 215,   0),  //  7  Gold
        Color.FromRgb(126, 184, 247),  //  8  Sky Blue
        Color.FromRgb(255, 159, 212),  //  9  Rose
        Color.FromRgb(168, 255, 120),  // 10  Lime
        Color.FromRgb(255, 160, 122),  // 11  Salmon
        Color.FromRgb( 64, 224, 208),  // 12  Turquoise
        Color.FromRgb(221, 160, 221),  // 13  Plum
        Color.FromRgb(240, 230, 140),  // 14  Khaki
        Color.FromRgb(135, 206, 235),  // 15  Light Blue
    ];

    // ScottPlot colors – used by FrequencyResponseView, ImpulseResponseView, PhaseView
    public static readonly ScottPlot.Color[] ScottPlot =
    [
        new( 76, 201, 240),  //  0  Cyan
        new(247,  37, 133),  //  1  Pink
        new(127, 224, 160),  //  2  Green
        new(255, 179,  71),  //  3  Orange
        new(189, 151, 244),  //  4  Violet
        new(255, 107, 107),  //  5  Coral
        new( 67, 229, 160),  //  6  Mint
        new(255, 215,   0),  //  7  Gold
        new(126, 184, 247),  //  8  Sky Blue
        new(255, 159, 212),  //  9  Rose
        new(168, 255, 120),  // 10  Lime
        new(255, 160, 122),  // 11  Salmon
        new( 64, 224, 208),  // 12  Turquoise
        new(221, 160, 221),  // 13  Plum
        new(240, 230, 140),  // 14  Khaki
        new(135, 206, 235),  // 15  Light Blue
    ];

    /// <summary>Returns the WPF color for the given session ColorIndex (wraps if out of range).</summary>
    public static Color GetWpf(int colorIndex) => Wpf[colorIndex % Wpf.Length];

    /// <summary>Returns the ScottPlot color for the given session ColorIndex (wraps if out of range).</summary>
    public static ScottPlot.Color GetScottPlot(int colorIndex) => ScottPlot[colorIndex % ScottPlot.Length];

    /// <summary>Converts <see cref="SessionLinePattern"/> to the ScottPlot equivalent.</summary>
    public static global::ScottPlot.LinePattern ToScottPlot(SessionLinePattern pattern) => pattern switch
    {
        SessionLinePattern.Dashed        => global::ScottPlot.LinePattern.Dashed,
        SessionLinePattern.DenselyDashed => global::ScottPlot.LinePattern.DenselyDashed,
        SessionLinePattern.Dotted        => global::ScottPlot.LinePattern.Dotted,
        _                                => global::ScottPlot.LinePattern.Solid,
    };
}
