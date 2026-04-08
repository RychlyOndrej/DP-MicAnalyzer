using ClosedXML.Excel;
using MicAnalyzer.Helpers;
using MicAnalyzer.Models;
using MicAnalyzer.Services;
using MicAnalyzer.ViewModels;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;

namespace MicAnalyzer.Views;

public partial class PolarView : UserControl
{
    private MainViewModel? _vm;
    private DispatcherDebounce? _debounce;
    private PolarDrawingHost? _host;

    private const double PolarDbTop = 5.0;

    private double _zoom = 1.0;
    private const double MinZoom = 1.0;
    private const double MaxZoom = 6.0;
    private bool _isPanning;
    private Point _panStartMouse;
    private Vector _panStartOffset;
    private Vector _panOffset;

    private const int MaxComparedSessions = 4;
    private const int MaxComparedFrequencies = 20;
    private const double DefaultSessionStrokeWidth = 2.0;
    private const byte InactiveSessionAlpha = 165;

    // Static pens are kept only as dark-theme fallback for export when vm is unavailable.
    // Live rendering always builds pens from PolarGridBrightness / PolarGridThickness.
    private static readonly Pen GridPen    = MakeGridPen(40, 1.0, 50, outer: false, spoke: false);
    private static readonly Pen OuterPen   = MakeGridPen(40, 1.0, 50, outer: true,  spoke: false);
    private static readonly Pen SpokePen   = MakeGridPen(40, 1.0, 50, outer: false, spoke: true);
    private static readonly Brush TextBrush       = new SolidColorBrush(Color.FromRgb(155, 164, 181));
    private static readonly Brush LegendTextBrush = new SolidColorBrush(Color.FromRgb(234, 234, 234));
    private static readonly Typeface LabelTypeface = new("Segoe UI");

    private static readonly DashStyle SessionStyleDashed = CreateDashStyle([8, 4]);
    private static readonly DashStyle SessionStyleDotted = CreateDashStyle([2, 4]);
    private static readonly DashStyle SessionStyleDashDot = CreateDashStyle([8, 3, 2, 3]);

    static PolarView()
    {
        GridPen.Freeze(); OuterPen.Freeze(); SpokePen.Freeze();
        TextBrush.Freeze(); LegendTextBrush.Freeze();
    }

    private static DashStyle CreateDashStyle(double[] dashes)
    {
        var ds = new DashStyle(dashes, 0);
        ds.Freeze();
        return ds;
    }

    private static DashStyle GetSessionComparisonDashStyle(int sessionIndex) => sessionIndex switch
    {
        1 => SessionStyleDashed,
        2 => SessionStyleDotted,
        3 => SessionStyleDashDot,
        _ => DashStyles.Solid,
    };

    private static DashStyle GetMarkerDashStyle(PolarLineStyle lineStyle) => lineStyle switch
    {
        PolarLineStyle.Dashed => SessionStyleDashed,
        PolarLineStyle.Dotted => SessionStyleDotted,
        _                     => DashStyles.Solid,
    };

    private static double GetPolarZeroRotationDeg(PolarZeroPosition pos) => pos switch
    {
        PolarZeroPosition.Right  => 90.0,
        PolarZeroPosition.Bottom => 180.0,
        PolarZeroPosition.Left   => 270.0,
        _                        => 0.0,
    };

    private static double ResolveReadabilityScale(ExportSettings s) =>
        FrequencyResponseView.ResolveReadabilityScale(s);

    private List<SessionViewModel> BuildSessionsToDraw()
    {
        var source = _vm!.Sessions
            .Where(s => s.IsVisible && s.IsProcessed)
            .Take(MaxComparedSessions)
            .ToList();

        if (_vm.PolarOnlySelectedSession)
        {
            var selected = _vm.SelectedSession;
            if (selected != null && selected.IsVisible && selected.IsProcessed)
                return source.Where(s => ReferenceEquals(s, selected)).ToList();
            return [];
        }

        return source;
    }

    private List<SessionViewModel> BuildReferenceSessions() => _vm!
        .Sessions
        .Where(s => s.IsVisible && s.IsProcessed)
        .Take(MaxComparedSessions)
        .ToList();

    private bool IsActiveSession(SessionViewModel session) =>
        ReferenceEquals(_vm?.SelectedSession, session);

    private List<(double hz, Color? markerColor, PolarLineStyle lineStyle, double lineThickness, string label)> BuildFrequenciesToDraw(
        int sessionCount,
        SessionViewModel? targetSession = null,
        bool includeScopedLabel = false)
    {
        var result = new List<(double hz, Color? markerColor, PolarLineStyle lineStyle, double lineThickness, string label)>();

        foreach (var pf in _vm!.PolarFrequencies)
        {
            if (!pf.IsVisible) continue;

            if (targetSession != null && pf.SessionId != null && pf.SessionId != targetSession.Session.Id)
                continue;

            string label = includeScopedLabel && pf.SessionId != null
                ? $"{pf.Hz:F0} Hz · {pf.SessionName}"
                : $"{pf.Hz:F0} Hz";

            result.Add((pf.Hz, pf.Color, pf.LineStyle, pf.LineThickness, label));
        }

        if (sessionCount > 1 && result.Count > MaxComparedFrequencies)
            result = result.Take(MaxComparedFrequencies).ToList();

        return result;
    }

    private static Dictionary<double, double> BuildGlobalPeakRefs(
        IReadOnlyList<SessionViewModel> sessions,
        IReadOnlyList<(double hz, Color? markerColor, PolarLineStyle lineStyle, double lineThickness, string label)> freqs)
    {
        var refs = new Dictionary<double, double>(freqs.Count);

        foreach (var freq in freqs)
        {
            bool hasValue = false;
            double maxSpl = double.MinValue;

            foreach (var session in sessions)
            {
                foreach (var angleVm in session.Angles)
                {
                    if (!angleVm.IsSelected || angleVm.Model.Result == null) continue;
                    angleVm.Model.Result.EnsureLoaded();
                    double spl = angleVm.Model.Result.GetMagnitudeDbAt(freq.hz);
                    if (!hasValue || spl > maxSpl)
                    {
                        maxSpl = spl;
                        hasValue = true;
                    }
                }
            }

            if (hasValue)
                refs[freq.hz] = maxSpl;
        }

        return refs;
    }

    /// <summary>Build a grid pen driven by brightness (0–100) and thickness multiplier.</summary>
    private static Pen MakeGridPen(double brightness, double thickness, double colorValue,
        bool outer, bool spoke)
    {
        byte alpha = (byte)Math.Clamp(brightness * 2.55, 0, 255);
        byte rgb   = (byte)Math.Clamp(colorValue  * 2.55, 0, 255);

        byte a      = alpha;
        byte aSpoke = (byte)Math.Clamp(alpha * 0.75, 0, 255);
        byte aRing  = (byte)Math.Clamp(alpha * 0.65, 0, 255);

        Color c = outer ? Color.FromArgb(a,      rgb, rgb, rgb)
                : spoke ? Color.FromArgb(aSpoke, rgb, rgb, rgb)
                        : Color.FromArgb(aRing,  rgb, rgb, rgb);

        double w = outer ? 1.5 * thickness : 1.0 * thickness;
        var pen = new Pen(new SolidColorBrush(c), w);
        if (!outer && !spoke) pen.DashStyle = new DashStyle([4, 4], 0);
        pen.Freeze();
        return pen;
    }

    /// <summary>Pen factory for white-background export.</summary>
    private static Pen MakeWhiteGridPen(double brightness, double thickness, double colorValue,
        bool outer, bool spoke)
    {
        // On white bg: invert so 0=white (invisible) and 100=black (max contrast)
        byte rgb   = (byte)Math.Clamp((100 - colorValue) * 2.55, 0, 255);
        byte alpha = (byte)Math.Clamp(brightness * 2.55, 0, 255);

        byte a      = alpha;
        byte aSpoke = (byte)Math.Clamp(alpha * 0.75, 0, 255);
        byte aRing  = (byte)Math.Clamp(alpha * 0.65, 0, 255);

        Color c = outer ? Color.FromArgb(a,      rgb, rgb, rgb)
                : spoke ? Color.FromArgb(aSpoke, rgb, rgb, rgb)
                        : Color.FromArgb(aRing,  rgb, rgb, rgb);

        double w = outer ? 1.5 * thickness : 1.0 * thickness;
        var pen = new Pen(new SolidColorBrush(c), w);
        if (!outer && !spoke) pen.DashStyle = new DashStyle([4, 4], 0);
        pen.Freeze();
        return pen;
    }

    public PolarView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void ApplyViewportTransform()
    {
        if (_host == null) return;

        if (_zoom <= MinZoom + 1e-6)
        {
            _zoom = MinZoom;
            _panOffset = default;
            _host.RenderTransform = Transform.Identity;
            return;
        }

        double w = PolarHost.ActualWidth;
        double h = PolarHost.ActualHeight;
        if (w <= 0 || h <= 0) return;

        double minX = Math.Min(0, w - w * _zoom);
        double minY = Math.Min(0, h - h * _zoom);
        _panOffset = new Vector(
            Math.Clamp(_panOffset.X, minX, 0),
            Math.Clamp(_panOffset.Y, minY, 0));

        _host.RenderTransform = new MatrixTransform(_zoom, 0, 0, _zoom, _panOffset.X, _panOffset.Y);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm = DataContext as MainViewModel;
        if (_vm == null) return;

        _host = new PolarDrawingHost();
        PolarHost.Child = _host;
        ApplyViewportTransform();

        _debounce = new DispatcherDebounce(TimeSpan.FromMilliseconds(60), DrawPolar);

        _vm.Sessions.CollectionChanged += (_, args) =>
        {
            if (args.NewItems != null)
                foreach (SessionViewModel s in args.NewItems)
                    WatchSession(s);
            _debounce.Request();
        };
        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainViewModel.SmoothingOctaves)
                                  or nameof(MainViewModel.ShowPolarFill)
                                  or nameof(MainViewModel.PolarGridBrightness)
                                  or nameof(MainViewModel.PolarGridThickness)
                                  or nameof(MainViewModel.PolarGridColor)
                                  or nameof(MainViewModel.PolarGridStepDb)
                                  or nameof(MainViewModel.PolarZeroPosition)
                                  or nameof(MainViewModel.SelectedSession)
                                  or nameof(MainViewModel.PolarOnlySelectedSession)
                                  or nameof(MainViewModel.PolarNormalizeGlobalPeak))
                _debounce.Request();
        };
        _vm.PolarFrequencies.CollectionChanged += (_, e2) =>
        {
            // Watch new items for color/visibility changes
            if (e2.NewItems != null)
                foreach (PolarFrequency pf in e2.NewItems)
                    WatchPolarFrequency(pf);
            _debounce.Request();
        };
        // Watch items already in the collection
        foreach (var pf in _vm.PolarFrequencies)
            WatchPolarFrequency(pf);

        NormalizeCheck.Checked   += (_, _) => _debounce.Request();
        NormalizeCheck.Unchecked += (_, _) => _debounce.Request();
        PolarDbMin.TextChanged   += (_, _) => _debounce.Request();

        foreach (var s in _vm.Sessions)
            WatchSession(s);

        _debounce.Request();
    }

    private void WatchPolarFrequency(PolarFrequency pf)
    {
        pf.PropertyChanged += (_, _) => _debounce!.Request();
    }

    private void WatchSession(SessionViewModel s)
    {
        s.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(SessionViewModel.IsProcessed)
                or nameof(SessionViewModel.IsVisible)
                or nameof(SessionViewModel.PolarRotationDeg)
                or nameof(SessionViewModel.DisplayOffsetDb)
                or nameof(SessionViewModel.ColorIndex))
                _debounce!.Request();
        };

        void WatchAngle(AngleMeasurementViewModel angleVm) =>
            angleVm.PropertyChanged += (_, _) => _debounce!.Request();

        foreach (var a in s.Angles)
            WatchAngle(a);

        s.Angles.CollectionChanged += (_, args) =>
        {
            if (args.NewItems != null)
                foreach (AngleMeasurementViewModel angleVm in args.NewItems)
                    WatchAngle(angleVm);
            _debounce!.Request();
        };
    }

    private void PolarHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyViewportTransform();
        _debounce?.Request();
    }

    // ─── Main draw ───────────────────────────────────────────────────────────

    private void DrawPolar()
    {
        if (_host == null || _vm == null) return;

        double w = PolarHost.ActualWidth;
        double h = PolarHost.ActualHeight;
        if (w < 10 || h < 10) return;

        double cx = w / 2;
        double cy = h / 2;
        double radius = Math.Min(cx, cy) * 0.82;

        bool normalize = NormalizeCheck.IsChecked == true;
        bool showFill = _vm.ShowPolarFill;
        double dbMin = double.TryParse(PolarDbMin.Text,
            System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture,
            out double dm) ? dm : -30.0;
        double dbTop = PolarDbTop;
        dbMin = Math.Clamp(dbMin, -120.0, dbTop - 0.1);
        double zeroAxisRotationDeg = GetPolarZeroRotationDeg(_vm.PolarZeroPosition);

        var sessionsToDraw = BuildSessionsToDraw();
        var referenceSessions = BuildReferenceSessions();
        var renderSessions = sessionsToDraw
            .OrderBy(s => IsActiveSession(s) ? 1 : 0)
            .ToList();

        var legendFrequencies = BuildFrequenciesToDraw(renderSessions.Count, includeScopedLabel: true);
        var frequenciesBySession = renderSessions.ToDictionary(
            s => s,
            s => BuildFrequenciesToDraw(renderSessions.Count, s));

        bool hasAnyMarker = frequenciesBySession.Values.Any(list => list.Count > 0);

        using var dc = _host.Open();
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        if (!hasAnyMarker)
            return;

        bool compareByFrequencyColor = legendFrequencies.Count > 1;
        bool hasActiveSelection = _vm.SelectedSession != null && renderSessions.Any(IsActiveSession);
        bool compareBySessionStyle = false;
        bool normalizeToGlobalPeak = normalize && _vm.PolarNormalizeGlobalPeak;
        var globalPeakRefs = normalizeToGlobalPeak
            ? BuildGlobalPeakRefs(referenceSessions, legendFrequencies)
            : null;

        double bright = _vm.PolarGridBrightness;
        double thick = _vm.PolarGridThickness;
        double color = _vm.PolarGridColor;
        double ringStepDb = Math.Clamp(_vm.PolarGridStepDb, 1.0, 6.0);
        var gridPen = MakeGridPen(bright, thick, color, outer: false, spoke: false);
        var outerPen = MakeGridPen(bright, thick, color, outer: true, spoke: false);
        var spokePen = MakeGridPen(bright, thick, color, outer: false, spoke: true);

        byte labelRgb = (byte)Math.Clamp(color * 2.55, 0, 255);
        byte labelAlpha = (byte)Math.Clamp(Math.Min(bright * 3.0, 100) * 2.55, 0, 255);
        var labelBrush = new SolidColorBrush(Color.FromArgb(labelAlpha, labelRgb, labelRgb, labelRgb));
        labelBrush.Freeze();

        DrawGrid(dc, cx, cy, radius, dbMin, dbTop, ringStepDb, zeroAxisRotationDeg, gridPen, outerPen, spokePen);

        if (showFill)
        {
            foreach (var session in renderSessions)
            {
                var sessionFreqs = frequenciesBySession[session];
                if (sessionFreqs.Count != 1) continue;

                var sessionColor = SessionPalette.GetWpf(session.Session.ColorIndex);
                double hz = sessionFreqs[0].hz;
                double? referenceLevel = normalizeToGlobalPeak && globalPeakRefs != null && globalPeakRefs.TryGetValue(hz, out var refDb)
                    ? refDb
                    : null;

                DrawPolarFill(dc, session, hz, cx, cy, radius,
                    sessionColor, normalize, dbMin, dbTop,
                    rotationDeg: session.PolarRotationDeg,
                    displayOffsetDb: session.DisplayOffsetDb,
                    referenceLevelOverride: referenceLevel,
                    zeroAxisRotationDeg: zeroAxisRotationDeg);
            }
        }

        for (int sessionIndex = 0; sessionIndex < renderSessions.Count; sessionIndex++)
        {
            var session = renderSessions[sessionIndex];
            var sessionFreqs = frequenciesBySession[session];
            var sessionColor = SessionPalette.GetWpf(session.Session.ColorIndex);
            DashStyle? sessionDashStyle = null;
            bool isActiveSession = IsActiveSession(session);

            foreach (var freq in sessionFreqs)
            {
                Color lineColor = compareByFrequencyColor
                    ? (freq.markerColor ?? PolarFrequency.Palette[0])
                    : (freq.markerColor ?? sessionColor);

                if (hasActiveSelection && !isActiveSession)
                    lineColor = Color.FromArgb(InactiveSessionAlpha, lineColor.R, lineColor.G, lineColor.B);

                double? referenceLevel = normalizeToGlobalPeak && globalPeakRefs != null && globalPeakRefs.TryGetValue(freq.hz, out var ref2)
                    ? ref2
                    : null;

                DrawPolarStroke(dc, session, freq.hz, cx, cy, radius,
                    lineColor, normalize, dbMin, dbTop, freq.lineStyle,
                    rotationDeg: session.PolarRotationDeg,
                    displayOffsetDb: session.DisplayOffsetDb,
                    dashStyleOverride: sessionDashStyle,
                    strokeWidth: freq.lineThickness,
                    referenceLevelOverride: referenceLevel,
                    zeroAxisRotationDeg: zeroAxisRotationDeg);
            }
        }

        // ── Pass 3: labels on top of curves ──
        DrawGridLabels(dc, cx, cy, radius, dbMin, dbTop, ringStepDb, zeroAxisRotationDeg, labelBrush);

        DrawLegend(dc, cx, cy, radius, legendFrequencies, renderSessions,
            compareBySessionStyle, compareByFrequencyColor, whiteBackground: false);
    }

    // ─── Grid ────────────────────────────────────────────────────────────────

    private static bool IsMajorRing(double db, double step)
    {
        // Target major interval by user preference:
        // step <= 3 dB -> majors around 5 dB
        // step > 3 dB  -> majors around 10 dB
        double targetDb = step <= 3.0 ? 5.0 : 10.0;
        int majorEveryRings = Math.Max(1, (int)Math.Round(targetDb / step));

        int ringIndex = (int)Math.Round(db / step);
        return ringIndex % majorEveryRings == 0;
    }

    // DrawGrid draws ONLY lines (no labels) – labels are drawn after curves for better readability
    private static void DrawGrid(DrawingContext dc, double cx, double cy, double radius, double dbMin,
        double dbTop, double ringStepDb, double zeroAxisRotationDeg, Pen gridPen, Pen outerPen, Pen spokePen)
    {
        if (dbTop <= dbMin + 1e-9)
            dbTop = dbMin + 1.0;

        double step = Math.Clamp(ringStepDb, 0.5, 12.0);

        Color majorColor = Colors.White;
        if (gridPen.Brush is SolidColorBrush sb)
        {
            var c = sb.Color;
            byte boostedA = (byte)Math.Clamp(c.A * 1.35, 0, 255);
            majorColor = Color.FromArgb(boostedA, c.R, c.G, c.B);
        }

        var majorRingPen = new Pen(new SolidColorBrush(majorColor), gridPen.Thickness * 1.25)
        {
            DashStyle = gridPen.DashStyle
        };
        majorRingPen.Freeze();

        double firstRingDb = Math.Ceiling(dbMin / step) * step;
        for (double db = firstRingDb; db <= dbTop + 1e-9; db += step)
        {
            if (db >= dbTop - 1e-9) continue;

            double frac = (db - dbMin) / (dbTop - dbMin);
            double r = radius * Math.Clamp(frac, 0.0, 1.0);
            var pen = IsMajorRing(db, step) ? majorRingPen : gridPen;
            dc.DrawEllipse(null, pen, new Point(cx, cy), r, r);
        }

        dc.DrawEllipse(null, outerPen, new Point(cx, cy), radius, radius);

        for (int deg = 0; deg < 360; deg += 15)
        {
            double rad = (deg + zeroAxisRotationDeg - 90) * Math.PI / 180.0;
            dc.DrawLine(spokePen,
                new Point(cx, cy),
                new Point(cx + radius * Math.Cos(rad), cy + radius * Math.Sin(rad)));
        }
    }

    // DrawGridLabels draws ONLY the text labels on top of everything else
    private static void DrawGridLabels(DrawingContext dc, double cx, double cy, double radius,
        double dbMin, double dbTop, double ringStepDb, double zeroAxisRotationDeg, Brush labelBrush,
        double textScale = 1.0)
    {
        if (dbTop <= dbMin + 1e-9)
            dbTop = dbMin + 1.0;

        double step = Math.Clamp(ringStepDb, 0.5, 12.0);

        double firstRingDb = Math.Ceiling(dbMin / step) * step;
        for (double db = firstRingDb; db <= dbTop + 1e-9; db += step)
        {
            if (db >= dbTop - 1e-9) continue;
            if (!IsMajorRing(db, step)) continue;

            double frac = (db - dbMin) / (dbTop - dbMin);
            double r = radius * Math.Clamp(frac, 0.0, 1.0);
            var ft = MakeText($"{db:F0} dB", 10 * textScale, labelBrush);
            dc.DrawText(ft, new Point(cx + r + 3, cy - ft.Height / 2));
        }

        for (int deg = 0; deg < 360; deg += 30)
        {
            double rad = (deg + zeroAxisRotationDeg - 90) * Math.PI / 180.0;
            var ft = MakeText($"{deg}°", 10 * textScale, labelBrush);
            double lx = cx + (radius + 14) * Math.Cos(rad);
            double ly = cy + (radius + 14) * Math.Sin(rad);
            dc.DrawText(ft, new Point(lx - ft.Width / 2, ly - ft.Height / 2));
        }
    }

    /// <summary>DrawGrid variant for export – lines only, no labels.</summary>
    private static void DrawGridExport(DrawingContext dc, double cx, double cy, double radius,
        double dbMin, double dbTop, double ringStepDb, double zeroAxisRotationDeg, Pen gridPen, Pen outerPen, Pen spokePen)
    {
        DrawGrid(dc, cx, cy, radius, dbMin, dbTop, ringStepDb, zeroAxisRotationDeg, gridPen, outerPen, spokePen);
    }

    // Maximum angles that fit safely on the stack (360 angles × 16 B = 5 760 B ≪ 1 MB).
    // If a session somehow has more, fall back to a heap-allocated array.
    private const int StackAllocThreshold = 512;

    // ─── Polar geometry builder ───────────────────────────────────────────────

    private static StreamGeometry? BuildPolarGeometry(
        SessionViewModel session, double hz,
        double cx, double cy, double radius,
        bool normalize, double dbMin, double dbTop,
        double rotationDeg, double displayOffsetDb,
        double? referenceLevelOverride = null,
        double zeroAxisRotationDeg = 0)
    {
        var angles = session.Angles
            .Where(a => a.IsSelected && a.Model.Result != null)
            .OrderBy(a => a.Angle)
            .ToList();

        if (angles.Count < 2) return null;

        (double angle, double spl)[]? heapPts = angles.Count > StackAllocThreshold
            ? new (double, double)[angles.Count]
            : null;

        Span<(double angle, double spl)> pts = heapPts != null
            ? heapPts.AsSpan()
            : stackalloc (double, double)[angles.Count];

        for (int i = 0; i < angles.Count; i++)
        {
            var a = angles[i];
            a.Model.Result!.EnsureLoaded();
            double spl = a.Model.Result!.GetMagnitudeDbAt(hz);
            if (!normalize) spl += displayOffsetDb;
            pts[i] = (a.Angle + rotationDeg, spl);
        }

        double refLevel = 0;
        if (normalize)
        {
            if (referenceLevelOverride.HasValue)
            {
                refLevel = referenceLevelOverride.Value;
            }
            else
            {
                double best = double.MaxValue;
                foreach (var (ang, spl) in pts)
                {
                    double d = Math.Abs(ang);
                    if (d < best) { best = d; refLevel = spl; }
                }
            }
        }

        var sg = new StreamGeometry();
        using (var ctx = sg.Open())
        {
            bool first = true;
            foreach (var (deg, spl) in pts)
            {
                double db   = spl - refLevel;
                double frac = Math.Max(0.0, Math.Min(1.0, (db - dbMin) / (dbTop - dbMin)));
                double rad  = (deg + zeroAxisRotationDeg - 90.0) * Math.PI / 180.0;
                double r    = radius * frac;
                var pt = new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));

                if (first) { ctx.BeginFigure(pt, isFilled: true, isClosed: true); first = false; }
                else        ctx.LineTo(pt, isStroked: true, isSmoothJoin: false);
            }
        }
        sg.Freeze();
        return sg;
    }

    // ─── Polar fill (pass 1) ─────────────────────────────────────────────────

    private static void DrawPolarFill(
        DrawingContext dc, SessionViewModel session, double hz,
        double cx, double cy, double radius,
        Color color, bool normalize, double dbMin, double dbTop,
        double rotationDeg = 0, double displayOffsetDb = 0,
        double? referenceLevelOverride = null,
        double zeroAxisRotationDeg = 0)
    {
        var sg = BuildPolarGeometry(session, hz, cx, cy, radius,
            normalize, dbMin, dbTop, rotationDeg, displayOffsetDb, referenceLevelOverride, zeroAxisRotationDeg);
        if (sg == null) return;

        var fill = new SolidColorBrush(Color.FromArgb(30, color.R, color.G, color.B));
        fill.Freeze();
        dc.DrawGeometry(fill, null, sg);
    }

    // ─── Polar stroke (pass 2) ───────────────────────────────────────────────

    private static void DrawPolarStroke(
        DrawingContext dc, SessionViewModel session, double hz,
        double cx, double cy, double radius,
        Color color, bool normalize, double dbMin, double dbTop, PolarLineStyle lineStyle,
        double rotationDeg = 0, double displayOffsetDb = 0,
        DashStyle? dashStyleOverride = null,
        double strokeWidth = DefaultSessionStrokeWidth,
        double? referenceLevelOverride = null,
        double zeroAxisRotationDeg = 0)
    {
        var sg = BuildPolarGeometry(session, hz, cx, cy, radius,
            normalize, dbMin, dbTop, rotationDeg, displayOffsetDb, referenceLevelOverride, zeroAxisRotationDeg);
        if (sg == null) return;

        var stroke = new Pen(new SolidColorBrush(color), strokeWidth);
        stroke.DashStyle = dashStyleOverride ?? lineStyle switch
        {
            PolarLineStyle.Dashed => new DashStyle([8, 4], 0),
            PolarLineStyle.Dotted => new DashStyle([1, 4], 0),
            _                     => DashStyles.Solid,
        };
        stroke.Freeze();
        dc.DrawGeometry(null, stroke, sg);
    }

    // ─── Legend ──────────────────────────────────────────────────────────────

    private void DrawLegend(DrawingContext dc, double cx, double cy, double radius,
        List<(double hz, Color? markerColor, PolarLineStyle lineStyle, double lineThickness, string label)> freqs,
        List<SessionViewModel> sessions,
        bool compareBySessionStyle,
        bool compareByFrequencyColor,
        bool whiteBackground = false,
        double uiScale = 1.0)
    {
        if (sessions.Count == 0 && freqs.Count == 0) return;

        Brush textBrush   = whiteBackground
            ? new SolidColorBrush(Color.FromRgb(20,  20,  40))
            : LegendTextBrush;
        Color bgColor     = whiteBackground
            ? Color.FromArgb(210, 255, 255, 255)
            : Color.FromArgb(180,  10,  10,  30);
        Color borderColor = whiteBackground
            ? Color.FromArgb(180, 100, 100, 140)
            : Color.FromArgb(140,  80,  80, 140);

        double rowH    = 18 * uiScale;
        double padX    = 8 * uiScale;
        double padY    = 6 * uiScale;
        double swatchW = 30 * uiScale;
        double swatchH = 3 * uiScale;
        double gap     = 6 * uiScale;   // swatch → text gap

        // ── measure the widest label ──────────────────────────────────────
        double maxTextW = 0;
        foreach (var s in sessions)
        {
            string sessionLabel = IsActiveSession(s) ? $"▶ {s.Name}" : s.Name;
            var ft = MakeText(sessionLabel, 11 * uiScale, textBrush);
            if (ft.Width > maxTextW) maxTextW = ft.Width;
        }

        foreach (var (_, _, _, _, label) in freqs)
        {
            var ft = MakeText(label, 11 * uiScale, textBrush);
            if (ft.Width > maxTextW) maxTextW = ft.Width;
        }

        int rowCount = sessions.Count + (freqs.Count > 0 ? freqs.Count + 1 : 0);
        double boxW  = padX * 2 + swatchW + gap + maxTextW;
        double boxH  = padY * 2 + rowCount * rowH;

        // ── position: right of the polar circle ──────────────────────────
        double lx = cx + radius + 20;
        double ly = cy - radius;

        // ── background box ────────────────────────────────────────────────
        var bgBrush  = new SolidColorBrush(bgColor);
        var bdPen    = new Pen(new SolidColorBrush(borderColor), 1.0);
        bgBrush.Freeze(); bdPen.Freeze();
        dc.DrawRoundedRectangle(bgBrush, bdPen, new Rect(lx, ly, boxW, boxH), 4, 4);

        double tx = lx + padX;
        double ty = ly + padY;
        int row = 0;

        for (int i = 0; i < sessions.Count; i++)
        {
            var session = sessions[i];
            bool isActive = IsActiveSession(session);
            var c = SessionPalette.GetWpf(session.Session.ColorIndex);
            var swatchColor = compareByFrequencyColor
                ? (whiteBackground ? Color.FromRgb(60, 60, 80) : Color.FromRgb(220, 220, 235))
                : c;

            var swatchPen = new Pen(new SolidColorBrush(swatchColor), isActive ? 3.2 * uiScale : swatchH)
            {
                DashStyle = compareBySessionStyle
                    ? GetSessionComparisonDashStyle(i)
                    : DashStyles.Solid
            };
            swatchPen.Freeze();
            double y = ty + row * rowH + rowH / 2;
            dc.DrawLine(swatchPen, new Point(tx, y), new Point(tx + swatchW, y));

            string sessionLabel = isActive ? $"▶ {session.Name}" : session.Name;
            dc.DrawText(MakeText(sessionLabel, 11 * uiScale, textBrush),
                new Point(tx + swatchW + gap, ty + row * rowH));
            row++;
        }

        if (freqs.Count > 0)
        {
            row++; // blank separator row

            foreach (var (_, markerColor, lineStyle, lineThickness, label) in freqs)
            {
                Color swatchColor = compareByFrequencyColor
                    ? (markerColor ?? PolarFrequency.Palette[0])
                    : (markerColor ?? Color.FromRgb(180, 180, 180));

                var swatchPen = new Pen(new SolidColorBrush(swatchColor), Math.Clamp(lineThickness * uiScale, 1.0, 8.0))
                {
                    DashStyle = GetMarkerDashStyle(lineStyle)
                };
                swatchPen.Freeze();

                double y = ty + row * rowH + rowH / 2;
                dc.DrawLine(swatchPen, new Point(tx, y), new Point(tx + swatchW, y));
                dc.DrawText(MakeText(label, 11 * uiScale, textBrush),
                    new Point(tx + swatchW + gap, ty + row * rowH));
                row++;
            }
        }
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────

    private static FormattedText MakeText(string text, double size, Brush brush) =>
        new(text, System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, LabelTypeface, size, brush,
            VisualTreeHelper.GetDpi(Application.Current.MainWindow).PixelsPerDip);

    private static Color BlendColors(Color a, Color b, double t) =>
        Color.FromRgb(
            (byte)(a.R * (1 - t) + b.R * t),
            (byte)(a.G * (1 - t) + b.G * t),
            (byte)(a.B * (1 - t) + b.B * t));

    /// <summary>Opens the color picker popup for the clicked frequency chip.</summary>
    private void MarkerColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement btn) return;
        if (btn.Tag is not PolarFrequency pf) return;

        // Find the Popup sibling in the same Grid
        if (btn.Parent is not Grid grid) return;
        var popup = grid.Children.OfType<Popup>().FirstOrDefault();
        if (popup == null) return;

        // Store the PolarFrequency as DataContext so color swatches inside can reach it
        popup.DataContext = pf;
        popup.IsOpen = !popup.IsOpen;
    }

    /// <summary>Opens the line settings popup for the clicked frequency chip.</summary>
    private void MarkerLineSettings_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement btn) return;
        if (btn.Tag is not PolarFrequency pf) return;

        if (btn.Parent is not Grid grid) return;
        var popup = grid.Children.OfType<Popup>().FirstOrDefault();
        if (popup == null) return;

        popup.DataContext = pf;
        popup.IsOpen = !popup.IsOpen;
    }

    /// <summary>Sets marker line style from popup button tag and closes the popup.</summary>
    private void MarkerLineStyleSelect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement button) return;
        if (!Enum.TryParse<PolarLineStyle>(button.Tag?.ToString(), out var selectedStyle)) return;

        DependencyObject? current = button;
        while (current != null)
        {
            if (current is Popup popup)
            {
                if (popup.DataContext is PolarFrequency pf)
                {
                    pf.LineStyle = selectedStyle;
                    popup.IsOpen = false;
                }
                return;
            }
            current = LogicalTreeHelper.GetParent(current);
        }
    }

    /// <summary>Applies the selected palette index and closes the popup.</summary>
    private void ColorPickerSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement swatch) return;
        if (!int.TryParse(swatch.Tag?.ToString(), out int idx)) return;

        DependencyObject? current = swatch;
        while (current != null)
        {
            if (current is Popup popup)
            {
                if (popup.DataContext is PolarFrequency pf)
                {
                    pf.ColorIndex = idx;
                    popup.IsOpen  = false;
                }
                return;
            }
            current = LogicalTreeHelper.GetParent(current);
        }
    }

    private void MarkerFreqInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Return && _vm != null)
            _vm.AddPolarFrequencyCommand.Execute(null);
    }

    private void MarkerLineThicknessDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        if (fe.DataContext is not PolarFrequency pf) return;

        pf.LineThickness = Math.Round(Math.Max(0.5, pf.LineThickness - 0.1), 1);
    }

    private void MarkerLineThicknessUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        if (fe.DataContext is not PolarFrequency pf) return;

        pf.LineThickness = Math.Round(Math.Min(6.0, pf.LineThickness + 0.1), 1);
    }

    // ── Export ──────────────────────────────────────────────────────────────
    /// <summary>
    /// Exports currently rendered polar data into an Excel workbook.
    /// </summary>
    public void ExportDataToExcel(string filePath, string metadata)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Output file path is required.", nameof(filePath));
        if (_vm == null)
            throw new InvalidOperationException("View model is not available.");

        var touchedResults = new HashSet<DeconvolutionResult>();

        try
        {
            bool normalize = NormalizeCheck.IsChecked == true;

            var sessionsToDraw = BuildSessionsToDraw();
            var referenceSessions = BuildReferenceSessions();
            var renderSessions = sessionsToDraw
                .OrderBy(s => IsActiveSession(s) ? 1 : 0)
                .ToList();

            var legendFrequencies = BuildFrequenciesToDraw(renderSessions.Count, includeScopedLabel: true);
            var frequenciesBySession = renderSessions.ToDictionary(
                s => s,
                s => BuildFrequenciesToDraw(renderSessions.Count, s));

            bool hasAnyMarker = frequenciesBySession.Values.Any(list => list.Count > 0);
            if (!hasAnyMarker)
                throw new InvalidOperationException("No visible polar markers are available for export.");

            bool normalizeToGlobalPeak = normalize && _vm.PolarNormalizeGlobalPeak;
            var globalPeakRefs = normalizeToGlobalPeak
                ? BuildGlobalPeakRefs(referenceSessions, legendFrequencies)
                : null;

            using var wb = new XLWorkbook();
            FrequencyResponseView.ApplyWorkbookMetadata(wb, metadata);
            var ws = wb.Worksheets.Add("Polar");

            ws.Cell(1, 1).Value = "Session";
            ws.Cell(1, 2).Value = "MarkerHz";
            ws.Cell(1, 3).Value = "MarkerLabel";
            ws.Cell(1, 4).Value = "RawAngleDeg";
            ws.Cell(1, 5).Value = "DisplayedAngleDeg";
            ws.Cell(1, 6).Value = "LevelDb";
            ws.Cell(1, 7).Value = "IsNormalized";

            int row = 2;

            foreach (var session in renderSessions)
            {
                var sessionFreqs = frequenciesBySession[session];

                foreach (var freq in sessionFreqs)
                {
                    var points = session.Angles
                        .Where(a => a.IsSelected && a.Model.Result != null)
                        .OrderBy(a => a.Angle)
                        .Select(a =>
                        {
                            a.Model.Result!.EnsureLoaded();
                            touchedResults.Add(a.Model.Result!);
                            double spl = a.Model.Result.GetMagnitudeDbAt(freq.hz);
                            double rawAngle = a.Angle;
                            double displayedAngle = rawAngle + session.PolarRotationDeg;
                            return (rawAngle, displayedAngle, spl);
                        })
                        .ToList();

                    if (points.Count == 0)
                        continue;

                    double referenceLevel = 0;
                    if (normalize)
                    {
                        if (normalizeToGlobalPeak && globalPeakRefs != null && globalPeakRefs.TryGetValue(freq.hz, out var globalRef))
                        {
                            referenceLevel = globalRef;
                        }
                        else
                        {
                            referenceLevel = points.MinBy(p => Math.Abs(p.displayedAngle)).spl;
                        }
                    }

                    foreach (var point in points)
                    {
                        double level = normalize
                            ? point.spl - referenceLevel
                            : point.spl + session.DisplayOffsetDb;

                        ws.Cell(row, 1).Value = session.Name;
                        ws.Cell(row, 2).Value = freq.hz;
                        ws.Cell(row, 3).Value = freq.label;
                        ws.Cell(row, 4).Value = point.rawAngle;
                        ws.Cell(row, 5).Value = point.displayedAngle;
                        ws.Cell(row, 6).Value = level;
                        ws.Cell(row, 7).Value = normalize;
                        row++;
                    }
                }
            }

            if (row == 2)
                throw new InvalidOperationException("No visible processed polar curves are available for export.");

            ws.Columns(1, 7).AdjustToContents();
            wb.SaveAs(filePath);
        }
        finally
        {
            foreach (var result in touchedResults)
                ResultCache.FreeMemoryIfCached(result);
        }
    }

    public void ExportChart(ExportSettings s)
    {
        if (_vm == null) return;

        const double dpi = 96.0;

        System.Windows.Media.Color bgColor = s.Background switch
        {
            ExportBackground.White       => System.Windows.Media.Colors.White,
            ExportBackground.Transparent => System.Windows.Media.Colors.Transparent,
            _                            => System.Windows.Media.Color.FromRgb(10, 10, 26)
        };

        var exportVisual = new DrawingVisual();
        using (var dc = exportVisual.RenderOpen())
        {
            if (s.Background != ExportBackground.Transparent)
                dc.DrawRectangle(new SolidColorBrush(bgColor), null,
                    new Rect(0, 0, s.Width, s.Height));

            double cx = s.Width / 2.0;
            double cy = s.Height / 2.0;
            double radius = Math.Min(cx, cy) * 0.82;

            bool normalize = NormalizeCheck.IsChecked == true;
            double dbMin = double.TryParse(PolarDbMin.Text,
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture,
                out double dm) ? dm : -30.0;
            double dbTop = PolarDbTop;
            dbMin = Math.Clamp(dbMin, -120.0, dbTop - 0.1);
            double zeroAxisRotationDeg = GetPolarZeroRotationDeg(_vm.PolarZeroPosition);
            double readabilityScale = ResolveReadabilityScale(s);

            double bright = _vm.PolarGridBrightness;
            double thick = _vm.PolarGridThickness;
            double color = _vm.PolarGridColor;
            double ringStepDb = Math.Clamp(_vm.PolarGridStepDb, 1.0, 6.0);

            Pen exportGridPen, exportOuterPen, exportSpokePen;

            if (s.Background == ExportBackground.White)
            {
                exportGridPen = MakeWhiteGridPen(bright, thick, color, outer: false, spoke: false);
                exportOuterPen = MakeWhiteGridPen(bright, thick, color, outer: true, spoke: false);
                exportSpokePen = MakeWhiteGridPen(bright, thick, color, outer: false, spoke: true);
            }
            else
            {
                exportGridPen = MakeGridPen(bright, thick, color, outer: false, spoke: false);
                exportOuterPen = MakeGridPen(bright, thick, color, outer: true, spoke: false);
                exportSpokePen = MakeGridPen(bright, thick, color, outer: false, spoke: true);
            }

            DrawGridExport(dc, cx, cy, radius, dbMin, dbTop, ringStepDb, zeroAxisRotationDeg, exportGridPen, exportOuterPen, exportSpokePen);

            Brush exportLabelBrush;
            if (s.Background == ExportBackground.White)
            {
                byte rgb = (byte)Math.Clamp((100 - color) * 2.55, 0, 255);
                byte alpha = (byte)Math.Clamp(Math.Min(bright * 3.0, 100) * 2.55, 0, 255);
                exportLabelBrush = new SolidColorBrush(Color.FromArgb(alpha, rgb, rgb, rgb));
            }
            else
            {
                byte labelRgb = (byte)Math.Clamp(color * 2.55, 0, 255);
                byte labelAlpha = (byte)Math.Clamp(Math.Min(bright * 3.0, 100) * 2.55, 0, 255);
                exportLabelBrush = new SolidColorBrush(Color.FromArgb(labelAlpha, labelRgb, labelRgb, labelRgb));
            }
            exportLabelBrush.Freeze();

            var sessionsToDraw = BuildSessionsToDraw();
            var referenceSessions = BuildReferenceSessions();
            var renderSessions = sessionsToDraw
                .OrderBy(s1 => IsActiveSession(s1) ? 1 : 0)
                .ToList();

            var legendFrequencies = BuildFrequenciesToDraw(renderSessions.Count, includeScopedLabel: true);
            var frequenciesBySession = renderSessions.ToDictionary(
                s1 => s1,
                s1 => BuildFrequenciesToDraw(renderSessions.Count, s1));

            bool hasAnyMarker = frequenciesBySession.Values.Any(list => list.Count > 0);
            if (!hasAnyMarker)
                goto RenderBitmap;

            bool compareByFrequencyColor = legendFrequencies.Count > 1;
            bool hasActiveSelection = _vm.SelectedSession != null && renderSessions.Any(IsActiveSession);
            bool compareBySessionStyle = false;
            bool normalizeToGlobalPeak = normalize && _vm.PolarNormalizeGlobalPeak;
            var globalPeakRefs = normalizeToGlobalPeak
                ? BuildGlobalPeakRefs(referenceSessions, legendFrequencies)
                : null;

            bool showFill = _vm.ShowPolarFill;
            if (showFill)
            {
                foreach (var session in renderSessions)
                {
                    var sessionFreqs = frequenciesBySession[session];
                    if (sessionFreqs.Count != 1) continue;

                    var sessionColor = SessionPalette.GetWpf(session.Session.ColorIndex);
                    double hz = sessionFreqs[0].hz;
                    double? referenceLevel = normalizeToGlobalPeak && globalPeakRefs != null && globalPeakRefs.TryGetValue(hz, out var refDb)
                        ? refDb
                        : null;
                    DrawPolarFill(dc, session, hz, cx, cy, radius,
                        sessionColor, normalize, dbMin, dbTop,
                        rotationDeg: session.PolarRotationDeg,
                        displayOffsetDb: session.DisplayOffsetDb,
                        referenceLevelOverride: referenceLevel,
                        zeroAxisRotationDeg: zeroAxisRotationDeg);
                }
            }

            for (int sessionIndex = 0; sessionIndex < renderSessions.Count; sessionIndex++)
            {
                var session = renderSessions[sessionIndex];
                var sessionFreqs = frequenciesBySession[session];
                var sessionColor = SessionPalette.GetWpf(session.Session.ColorIndex);
                DashStyle? sessionDashStyle = null;
                bool isActiveSession = IsActiveSession(session);

                foreach (var freq in sessionFreqs)
                {
                    System.Windows.Media.Color lineColor = compareByFrequencyColor
                        ? (freq.markerColor ?? PolarFrequency.Palette[0])
                        : (freq.markerColor ?? sessionColor);

                    if (hasActiveSelection && !isActiveSession)
                        lineColor = Color.FromArgb(InactiveSessionAlpha, lineColor.R, lineColor.G, lineColor.B);

                    double? referenceLevel = normalizeToGlobalPeak && globalPeakRefs != null && globalPeakRefs.TryGetValue(freq.hz, out var ref2)
                        ? ref2
                        : null;

                    DrawPolarStroke(dc, session, freq.hz, cx, cy, radius,
                        lineColor, normalize, dbMin, dbTop, freq.lineStyle,
                        rotationDeg: session.PolarRotationDeg,
                        displayOffsetDb: session.DisplayOffsetDb,
                        dashStyleOverride: sessionDashStyle,
                        strokeWidth: Math.Clamp(freq.lineThickness * readabilityScale, 0.5, 8.0),
                        referenceLevelOverride: referenceLevel,
                        zeroAxisRotationDeg: zeroAxisRotationDeg);
                }
            }

            DrawGridLabels(dc, cx, cy, radius, dbMin, dbTop, ringStepDb, zeroAxisRotationDeg, exportLabelBrush, readabilityScale);

            DrawLegend(dc, cx, cy, radius, legendFrequencies, renderSessions,
                compareBySessionStyle, compareByFrequencyColor,
                whiteBackground: s.Background == ExportBackground.White,
                uiScale: readabilityScale);

            RenderBitmap:;
        }

        var rtb = new RenderTargetBitmap(s.Width, s.Height, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(exportVisual);

        if (s.Format == ExportFormat.Svg)
        {
            var pngEncoder = new PngBitmapEncoder();
            pngEncoder.Frames.Add(BitmapFrame.Create(rtb));
            using var ms = new MemoryStream();
            pngEncoder.Save(ms);
            string base64 = Convert.ToBase64String(ms.ToArray());
            string escaped = System.Security.SecurityElement.Escape(s.Metadata) ?? string.Empty;

            string svg = $"""
<?xml version="1.0" encoding="UTF-8"?>
<svg xmlns="http://www.w3.org/2000/svg" width="{s.Width}" height="{s.Height}" viewBox="0 0 {s.Width} {s.Height}">
  <metadata>{escaped}</metadata>
  <image href="data:image/png;base64,{base64}" x="0" y="0" width="{s.Width}" height="{s.Height}"/>
</svg>
""";
            File.WriteAllText(s.FilePath, svg, System.Text.Encoding.UTF8);
            return;
        }

        BitmapMetadata? metadata = null;
        if (!string.IsNullOrWhiteSpace(s.Metadata))
        {
            if (s.Format == ExportFormat.Jpeg)
            {
                metadata = new BitmapMetadata("jpg")
                {
                    Title = "MicAnalyzer Export",
                    Subject = "Measurement export",
                    Comment = s.Metadata,
                    DateTaken = DateTime.Now.ToString("O")
                };
            }
            else
            {
                metadata = new BitmapMetadata("png");
                metadata.SetQuery("/tEXt/Software", "MicAnalyzer");
                metadata.SetQuery("/tEXt/Comment", s.Metadata);
            }
        }

        BitmapEncoder encoder = s.Format switch
        {
            ExportFormat.Jpeg => new JpegBitmapEncoder { QualityLevel = s.Quality },
            _                 => new PngBitmapEncoder()
        };
        var frame = metadata == null
            ? BitmapFrame.Create(rtb)
            : BitmapFrame.Create(rtb, null, metadata, null);
        encoder.Frames.Add(frame);

        using var fs = File.Open(s.FilePath, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(fs);
    }

    private void PolarHost_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        double factor = e.Delta > 0 ? 1.12 : 1 / 1.12;
        double newZoom = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        if (Math.Abs(newZoom - _zoom) < 1e-6) return;

        Point mouse = e.GetPosition(PolarHost);

        _panOffset = new Vector(
            mouse.X - (newZoom / _zoom) * (mouse.X - _panOffset.X),
            mouse.Y - (newZoom / _zoom) * (mouse.Y - _panOffset.Y));

        _zoom = newZoom;
        ApplyViewportTransform();
        e.Handled = true;
    }

    private void PolarHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_zoom <= MinZoom + 1e-6) return;

        _isPanning = true;
        _panStartMouse = e.GetPosition(PolarHost);
        _panStartOffset = _panOffset;
        PolarHost.CaptureMouse();
        e.Handled = true;
    }

    private void PolarHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;

        Point current = e.GetPosition(PolarHost);
        Vector delta = current - _panStartMouse;
        _panOffset = _panStartOffset + delta;
        ApplyViewportTransform();
    }

    private void PolarHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        PolarHost.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void PolarHost_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _zoom = 1.0;
        _panOffset = default;
        ApplyViewportTransform();
        e.Handled = true;
    }

    private void PolarHost_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        PolarHost.ReleaseMouseCapture();
    }
}
