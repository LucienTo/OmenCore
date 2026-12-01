using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OmenCore.Lite.Models;

namespace OmenCore.Lite.Controls
{
    /// <summary>
    /// Interactive Temperature (°C) × System Fan RPM multi-point graph editor.
    /// X-axis: 40°C – 100°C
    /// Y-axis: 0 RPM – the board's real ceiling (LiteConfig.MaxSystemFanRpm)
    /// Supports dragging nodes, double-clicking to add nodes, and right-clicking to delete nodes.
    /// Nodes can't go below LiteConfig.MinSafeRpm for their temperature.
    /// </summary>
    public sealed class FanCurveEditorControl : Control
    {
        public const int MinTempC = 40;
        public const int MaxTempC = 100;
        public const int MinRpm = 0;
        public static int MaxRpm => LiteConfig.MaxSystemFanRpm;

        private static int SafeRpm(int temperatureC, int rpm) =>
            Math.Clamp(Math.Max(rpm, LiteConfig.MinSafeRpm(temperatureC)), MinRpm, MaxRpm);

        private const double LeftMargin = 42;
        private const double RightMargin = 14;
        private const double TopMargin = 14;
        private const double BottomMargin = 24;
        private const double NodeHitRadius = 11.0;
        private const double NodeDrawRadius = 5.5;

        private List<RpmCurvePoint> _points = LiteConfig.CreateDefaultCurve();
        private int _draggingIndex = -1;
        private int _hoveredIndex = -1;

        public event EventHandler<IReadOnlyList<RpmCurvePoint>>? CurveChanged;

        public static readonly DependencyProperty CurrentTemperatureProperty =
            DependencyProperty.Register(
                nameof(CurrentTemperature),
                typeof(double),
                typeof(FanCurveEditorControl),
                new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public double CurrentTemperature
        {
            get => (double)GetValue(CurrentTemperatureProperty);
            set => SetValue(CurrentTemperatureProperty, value);
        }

        public static readonly DependencyProperty CurrentRpmProperty =
            DependencyProperty.Register(
                nameof(CurrentRpm),
                typeof(int),
                typeof(FanCurveEditorControl),
                new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

        public int CurrentRpm
        {
            get => (int)GetValue(CurrentRpmProperty);
            set => SetValue(CurrentRpmProperty, value);
        }

        // Frozen drawing pens and brushes (no per-frame allocation). Rebuilt by ApplyTheme when the
        // Windows theme or accent colour changes; defaults are the dark theme with Windows blue.
        private static Pen GridPen = null!;
        private static Pen AxisPen = null!;
        private static Pen CurvePen = null!;
        private static Pen LiveTempLinePen = null!;
        private static Pen NodeBorderPen = null!;
        private static Brush AreaFillBrush = null!;
        private static Brush NodeBrush = null!;
        private static Brush NodeHoverBrush = null!;
        private static Brush LabelBrush = null!;
        private static Brush TooltipBgBrush = null!;
        private static Brush TooltipTextBrush = null!;
        private static Pen TooltipBorderPen = null!;

        static FanCurveEditorControl() => ApplyTheme(dark: true, Color.FromRgb(0x4C, 0xC2, 0xFF));

        /// <summary>Matches the graph to the Windows theme and accent (called by FluentTheme).</summary>
        public static void ApplyTheme(bool dark, Color accent)
        {
            Color ink = dark ? Colors.White : Colors.Black;
            Color Ink(byte a) => Color.FromArgb(a, ink.R, ink.G, ink.B);

            GridPen = CreateFrozenPen(Ink(28), 1.0);
            AxisPen = CreateFrozenPen(Ink(55), 1.0);
            CurvePen = CreateFrozenPen(accent, 2.5);
            LiveTempLinePen = CreateFrozenPen(Ink(140), 1.2, dash: true);
            NodeBorderPen = CreateFrozenPen(dark ? Color.FromRgb(0x20, 0x20, 0x20) : Colors.White, 1.8);
            AreaFillBrush = CreateAreaGradient(accent);
            NodeBrush = CreateFrozenBrush(accent);
            NodeHoverBrush = CreateFrozenBrush(dark ? Colors.White : Color.FromRgb(0x20, 0x20, 0x20));
            LabelBrush = CreateFrozenBrush(Ink(dark ? (byte)170 : (byte)150));
            TooltipBgBrush = CreateFrozenBrush(dark ? Color.FromArgb(240, 0x2C, 0x2C, 0x2C) : Color.FromArgb(245, 0xF9, 0xF9, 0xF9));
            TooltipTextBrush = CreateFrozenBrush(ink);
            TooltipBorderPen = CreateFrozenPen(Ink(40), 1.0);
        }
        private static readonly Typeface UiTypeface = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);

        public FanCurveEditorControl()
        {
            ClipToBounds = true;
            Focusable = false;
            Cursor = Cursors.Cross;
        }

        public IReadOnlyList<RpmCurvePoint> GetPoints() =>
            _points.OrderBy(p => p.TemperatureC).Select(p => new RpmCurvePoint(p.TemperatureC, p.TargetRpm)).ToList();

        public void SetPoints(IEnumerable<RpmCurvePoint> points)
        {
            var list = points?
                .Select(p =>
                {
                    int temp = Math.Clamp(p.TemperatureC, MinTempC, MaxTempC);
                    return new RpmCurvePoint(temp, SafeRpm(temp, p.TargetRpm));
                })
                .OrderBy(p => p.TemperatureC)
                .ToList();

            if (list == null || list.Count < 2)
            {
                list = LiteConfig.CreateDefaultCurve();
            }

            _points = list;
            InvalidateVisual();
        }

        public static int EvaluateTargetRpm(IReadOnlyList<RpmCurvePoint> points, double tempC)
        {
            if (points == null || points.Count == 0)
                return 2400;

            var sorted = points.OrderBy(p => p.TemperatureC).ToList();
            if (tempC <= sorted[0].TemperatureC)
                return sorted[0].TargetRpm;
            if (tempC >= sorted[^1].TemperatureC)
                return sorted[^1].TargetRpm;

            for (int i = 0; i < sorted.Count - 1; i++)
            {
                var p1 = sorted[i];
                var p2 = sorted[i + 1];
                if (tempC >= p1.TemperatureC && tempC <= p2.TemperatureC)
                {
                    double span = p2.TemperatureC - p1.TemperatureC;
                    if (span < 0.1) return p2.TargetRpm;
                    double t = (tempC - p1.TemperatureC) / span;
                    return (int)Math.Round(p1.TargetRpm + t * (p2.TargetRpm - p1.TargetRpm));
                }
            }

            return sorted[^1].TargetRpm;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            var pos = e.GetPosition(this);
            var plot = GetPlotRect();

            if (e.ClickCount == 2 && plot.Contains(pos) && _points.Count < 8)
            {
                int temp = ScreenToTemp(pos.X, plot);
                int rpm = SafeRpm(temp, RoundRpm(ScreenToRpm(pos.Y, plot)));

                // Avoid duplicate temperature points within 3°C
                if (!_points.Any(p => Math.Abs(p.TemperatureC - temp) < 3))
                {
                    _points.Add(new RpmCurvePoint(temp, rpm));
                    _points = _points.OrderBy(p => p.TemperatureC).ToList();
                    InvalidateVisual();
                    CurveChanged?.Invoke(this, GetPoints());
                }
                e.Handled = true;
                return;
            }

            int hitIndex = FindNodeAt(pos, plot);
            if (hitIndex >= 0)
            {
                _draggingIndex = hitIndex;
                _hoveredIndex = hitIndex;
                CaptureMouse();
                InvalidateVisual();
                e.Handled = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var pos = e.GetPosition(this);
            var plot = GetPlotRect();

            if (_draggingIndex >= 0 && _draggingIndex < _points.Count)
            {
                int minT = _draggingIndex == 0 ? MinTempC : _points[_draggingIndex - 1].TemperatureC + 2;
                int maxT = _draggingIndex == _points.Count - 1 ? MaxTempC : _points[_draggingIndex + 1].TemperatureC - 2;

                int newTemp = Math.Clamp(ScreenToTemp(pos.X, plot), minT, maxT);
                int newRpm = SafeRpm(newTemp, RoundRpm(ScreenToRpm(pos.Y, plot)));

                _points[_draggingIndex].TemperatureC = newTemp;
                _points[_draggingIndex].TargetRpm = newRpm;
                InvalidateVisual();
                return;
            }

            int hit = FindNodeAt(pos, plot);
            if (hit != _hoveredIndex)
            {
                _hoveredIndex = hit;
                Cursor = hit >= 0 ? Cursors.SizeAll : Cursors.Cross;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_draggingIndex >= 0)
            {
                _draggingIndex = -1;
                ReleaseMouseCapture();
                InvalidateVisual();
                CurveChanged?.Invoke(this, GetPoints());
                e.Handled = true;
            }
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonDown(e);
            if (_points.Count <= 2) return;

            var pos = e.GetPosition(this);
            var plot = GetPlotRect();
            int hit = FindNodeAt(pos, plot);
            if (hit >= 0)
            {
                _points.RemoveAt(hit);
                _hoveredIndex = -1;
                InvalidateVisual();
                CurveChanged?.Invoke(this, GetPoints());
                e.Handled = true;
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_draggingIndex < 0 && _hoveredIndex >= 0)
            {
                _hoveredIndex = -1;
                InvalidateVisual();
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            var plot = GetPlotRect();
            if (plot.Width <= 10 || plot.Height <= 10) return;

            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            // 1. Draw Horizontal RPM Grid Lines (quarters of the board's real ceiling)
            int[] rpmSteps = { 0, MaxRpm / 4, MaxRpm / 2, MaxRpm * 3 / 4, MaxRpm };
            foreach (int rpm in rpmSteps)
            {
                double y = RpmToScreen(rpm, plot);
                dc.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));

                string label = rpm == 0 ? "0" : (rpm / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "k";
                var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiTypeface, 10.0, LabelBrush, dpi);
                dc.DrawText(ft, new Point(plot.Left - ft.Width - 6, y - ft.Height / 2));
            }

            // 2. Draw Vertical Temp Grid Lines (40, 55, 70, 85, 100)
            int[] tempSteps = { 40, 55, 70, 85, 100 };
            foreach (int temp in tempSteps)
            {
                double x = TempToScreen(temp, plot);
                dc.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));

                var ft = new FormattedText($"{temp}°C", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiTypeface, 10.0, LabelBrush, dpi);
                dc.DrawText(ft, new Point(x - ft.Width / 2, plot.Bottom + 4));
            }

            // Plot border
            dc.DrawRectangle(null, AxisPen, plot);

            if (_points.Count == 0) return;

            var sorted = _points.OrderBy(p => p.TemperatureC).ToList();
            var screenPts = sorted.Select(p => new Point(TempToScreen(p.TemperatureC, plot), RpmToScreen(p.TargetRpm, plot))).ToList();

            // 3. Draw shaded area under the curve
            var areaGeom = new StreamGeometry();
            using (var ctx = areaGeom.Open())
            {
                ctx.BeginFigure(new Point(plot.Left, plot.Bottom), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(plot.Left, screenPts[0].Y), isStroked: false, isSmoothJoin: false);
                foreach (var pt in screenPts)
                {
                    ctx.LineTo(pt, isStroked: false, isSmoothJoin: false);
                }
                ctx.LineTo(new Point(plot.Right, screenPts[^1].Y), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(plot.Right, plot.Bottom), isStroked: false, isSmoothJoin: false);
            }
            areaGeom.Freeze();
            dc.DrawGeometry(AreaFillBrush, null, areaGeom);

            // 4. Draw continuous curve line across full 40-100°C span
            var lineGeom = new StreamGeometry();
            using (var ctx = lineGeom.Open())
            {
                ctx.BeginFigure(new Point(plot.Left, screenPts[0].Y), isFilled: false, isClosed: false);
                foreach (var pt in screenPts)
                {
                    ctx.LineTo(pt, isStroked: true, isSmoothJoin: true);
                }
                ctx.LineTo(new Point(plot.Right, screenPts[^1].Y), isStroked: true, isSmoothJoin: true);
            }
            lineGeom.Freeze();
            dc.DrawGeometry(null, CurvePen, lineGeom);

            // 5. Draw live temperature crosshair if within range
            if (CurrentTemperature >= MinTempC && CurrentTemperature <= MaxTempC)
            {
                double liveX = TempToScreen(CurrentTemperature, plot);
                int targetRpmAtTemp = EvaluateTargetRpm(sorted, CurrentTemperature);
                double liveY = RpmToScreen(targetRpmAtTemp, plot);

                dc.DrawLine(LiveTempLinePen, new Point(liveX, plot.Top), new Point(liveX, plot.Bottom));
                dc.DrawEllipse(NodeHoverBrush, null, new Point(liveX, liveY), 4.0, 4.0);
            }

            // 6. Draw draggable nodes
            for (int i = 0; i < screenPts.Count; i++)
            {
                bool active = i == _draggingIndex || i == _hoveredIndex;
                var brush = active ? NodeHoverBrush : NodeBrush;
                double radius = active ? NodeDrawRadius + 1.5 : NodeDrawRadius;
                dc.DrawEllipse(brush, NodeBorderPen, screenPts[i], radius, radius);
            }

            // 7. Draw active node tooltip when dragging or hovering
            int activeIdx = _draggingIndex >= 0 ? _draggingIndex : _hoveredIndex;
            if (activeIdx >= 0 && activeIdx < sorted.Count)
            {
                var pt = sorted[activeIdx];
                var sPt = screenPts[activeIdx];
                string tip = $"{pt.TemperatureC}°C  →  {pt.TargetRpm} RPM";
                var ft = new FormattedText(tip, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiTypeface, 11.0, TooltipTextBrush, dpi);

                double boxW = ft.Width + 12;
                double boxH = ft.Height + 6;
                double boxX = Math.Clamp(sPt.X - boxW / 2, plot.Left + 2, plot.Right - boxW - 2);
                double boxY = sPt.Y - boxH - 10;
                if (boxY < plot.Top + 2) boxY = sPt.Y + 10;

                var rect = new Rect(boxX, boxY, boxW, boxH);
                dc.DrawRoundedRectangle(TooltipBgBrush, TooltipBorderPen, rect, 4, 4);
                dc.DrawText(ft, new Point(boxX + 6, boxY + 3));
            }
        }

        private Rect GetPlotRect()
        {
            double w = Math.Max(0, ActualWidth - LeftMargin - RightMargin);
            double h = Math.Max(0, ActualHeight - TopMargin - BottomMargin);
            return new Rect(LeftMargin, TopMargin, w, h);
        }

        private static double TempToScreen(double tempC, Rect plot) =>
            plot.Left + (Math.Clamp(tempC, MinTempC, MaxTempC) - MinTempC) / (MaxTempC - MinTempC) * plot.Width;

        private static double RpmToScreen(double rpm, Rect plot) =>
            plot.Bottom - (Math.Clamp(rpm, MinRpm, MaxRpm) - MinRpm) / (MaxRpm - MinRpm) * plot.Height;

        private static int ScreenToTemp(double x, Rect plot)
        {
            if (plot.Width <= 0) return MinTempC;
            double ratio = Math.Clamp((x - plot.Left) / plot.Width, 0.0, 1.0);
            return (int)Math.Round(MinTempC + ratio * (MaxTempC - MinTempC));
        }

        private static int ScreenToRpm(double y, Rect plot)
        {
            if (plot.Height <= 0) return MinRpm;
            double ratio = Math.Clamp((plot.Bottom - y) / plot.Height, 0.0, 1.0);
            return (int)Math.Round(MinRpm + ratio * (MaxRpm - MinRpm));
        }

        private static int RoundRpm(int rpm) => (int)Math.Round(rpm / 100.0) * 100;

        private int FindNodeAt(Point pos, Rect plot)
        {
            for (int i = 0; i < _points.Count; i++)
            {
                var nPt = new Point(TempToScreen(_points[i].TemperatureC, plot), RpmToScreen(_points[i].TargetRpm, plot));
                if ((pos - nPt).Length <= NodeHitRadius)
                {
                    return i;
                }
            }
            return -1;
        }

        private static Pen CreateFrozenPen(Color color, double thickness, bool dash = false)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var pen = new Pen(brush, thickness);
            if (dash)
            {
                pen.DashStyle = new DashStyle(new double[] { 3, 3 }, 0);
            }
            pen.Freeze();
            return pen;
        }

        private static Brush CreateFrozenBrush(Color color)
        {
            var b = new SolidColorBrush(color);
            b.Freeze();
            return b;
        }

        private static Brush CreateAreaGradient(Color accent)
        {
            var grad = new LinearGradientBrush(
                Color.FromArgb(85, accent.R, accent.G, accent.B),
                Color.FromArgb(8, accent.R, accent.G, accent.B),
                new Point(0, 0),
                new Point(0, 1));
            grad.Freeze();
            return grad;
        }
    }
}
