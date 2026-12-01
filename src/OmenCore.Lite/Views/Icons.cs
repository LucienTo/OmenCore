using System.Windows;
using System.Windows.Media;

namespace OmenCore.Lite.Views
{
    /// <summary>
    /// Outline icons drawn on a 20×20 grid, stroked (not filled) to match Segoe Fluent Icons.
    /// Segoe Fluent has no fan or hardware-component icons, so these are drawn here.
    /// Render with a Path: Stretch="None", Width/Height 20, StrokeThickness ≈ 1.3, round caps/joins.
    /// </summary>
    /// <summary>A drawn icon meant to be FILLED (no stroke), e.g. the solid fan. Tiles pick a filled template for it.</summary>
    public sealed class FilledIcon
    {
        public FilledIcon(Geometry data) { Data = data; }
        public Geometry Data { get; }
    }

    public static class Icons
    {
        /// <summary>
        /// Solid fan for tiles and the footer: thin housing ring, three wide curved blades, separate hub
        /// (classic fan-symbol layout, own drawing). Fill only, no stroke.
        /// </summary>
        public static Geometry FanSolid { get; } = Freeze(BuildSolidFan(10, 10, 1.0, ring: true));

        /// <summary>Solid fan with wind lines on the right (Max).</summary>
        public static Geometry FanWindSolid { get; } = Freeze(BuildFanWindSolid());

        public static FilledIcon FanTile { get; } = new(FanSolid);
        public static FilledIcon FanWindTile { get; } = new(FanWindSolid);

        // One blade pointing up from the hub: narrow root, wide rounded tip, concave trailing edge (swept clockwise).
        private const string SolidBlade =
            "M 0.9,-2.5 C 0.7,-4.5 2.3,-6.0 4.4,-6.4 C 3.6,-7.4 1.6,-8.0 -0.8,-7.5 " +
            "C -3.3,-6.9 -4.3,-4.8 -2.9,-3.1 C -2.1,-2.3 -0.8,-2.1 0.9,-2.5 Z";

        private static Geometry BuildSolidFan(double cx, double cy, double scale, bool ring)
        {
            var group = new GeometryGroup { FillRule = FillRule.Nonzero };
            for (int i = 0; i < 3; i++)
            {
                var b = Geometry.Parse(SolidBlade).Clone();
                var t = new TransformGroup();
                t.Children.Add(new RotateTransform(i * 120));
                t.Children.Add(new ScaleTransform(scale, scale));
                t.Children.Add(new TranslateTransform(cx, cy));
                b.Transform = t;
                group.Children.Add(b);
            }
            group.Children.Add(new EllipseGeometry(new Point(cx, cy), 1.7 * scale, 1.7 * scale));
            if (ring)
            {
                // Ring as a filled annulus so the whole icon is one fill.
                group.Children.Add(new CombinedGeometry(GeometryCombineMode.Exclude,
                    new EllipseGeometry(new Point(cx, cy), 9.3 * scale, 9.3 * scale),
                    new EllipseGeometry(new Point(cx, cy), 8.0 * scale, 8.0 * scale)));
            }
            return group;
        }

        private static Geometry BuildFanWindSolid()
        {
            var wind = new GeometryGroup
            {
                Children =
                {
                    Geometry.Parse("M 15.0,6.4 H 17.0 C 18.5,6.4 19.0,5.4 18.6,4.6 C 18.2,3.8 17.1,3.8 16.7,4.5"),
                    Geometry.Parse("M 15.6,10 H 19.2"),
                    Geometry.Parse("M 15.0,13.6 H 17.0 C 18.5,13.6 19.0,14.6 18.6,15.4 C 18.2,16.2 17.1,16.2 16.7,15.5"),
                }
            };
            // Turn the wind strokes into fill so the icon renders with the same filled template.
            var pen = new Pen(Brushes.Black, 1.3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            return new GeometryGroup
            {
                FillRule = FillRule.Nonzero,
                Children = { BuildSolidFan(7.3, 10, 0.75, ring: true), wind.GetWidenedPathGeometry(pen) }
            };
        }
        /// <summary>Fan: housing ring, three swept blades, hub.</summary>
        public static Geometry Fan { get; } = Freeze(BuildFan(10, 10, 1.0, ring: true));

        /// <summary>Fan blowing air: smaller fan on the left, wind lines on the right.</summary>
        public static Geometry FanWind { get; } = Freeze(new GeometryGroup
        {
            Children =
            {
                BuildFan(7.4, 10, 0.78, ring: true),
                Geometry.Parse("M 14.6,6.6 H 16.9 C 18.4,6.6 18.9,5.6 18.5,4.8 C 18.1,4.0 17.0,4.0 16.6,4.7"),
                Geometry.Parse("M 15.2,10 H 19.2"),
                Geometry.Parse("M 14.6,13.4 H 16.9 C 18.4,13.4 18.9,14.4 18.5,15.2 C 18.1,16.0 17.0,16.0 16.6,15.3"),
            }
        });

        /// <summary>CPU: package with die and pins on all four sides.</summary>
        public static Geometry Cpu { get; } = Freeze(Geometry.Parse(
            "M 6,4.5 H 14 A 1.5,1.5 0 0 1 15.5,6 V 14 A 1.5,1.5 0 0 1 14,15.5 H 6 A 1.5,1.5 0 0 1 4.5,14 V 6 A 1.5,1.5 0 0 1 6,4.5 Z " +
            "M 7.8,7.8 H 12.2 V 12.2 H 7.8 Z " +
            "M 7.5,4.5 V 2.2 M 10,4.5 V 2.2 M 12.5,4.5 V 2.2 " +
            "M 7.5,15.5 V 17.8 M 10,15.5 V 17.8 M 12.5,15.5 V 17.8 " +
            "M 4.5,7.5 H 2.2 M 4.5,10 H 2.2 M 4.5,12.5 H 2.2 " +
            "M 15.5,7.5 H 17.8 M 15.5,10 H 17.8 M 15.5,12.5 H 17.8"));

        /// <summary>Graphics card: board with a cooler fan, PCIe contacts underneath, bracket on the left.</summary>
        public static Geometry Gpu { get; } = Freeze(new GeometryGroup
        {
            Children =
            {
                Geometry.Parse("M 1.6,3.8 V 16.4 M 1.6,4.6 H 3.4"),                                  // bracket
                Geometry.Parse("M 4.4,5.2 H 17.4 A 1,1 0 0 1 18.4,6.2 V 13.2 A 1,1 0 0 1 17.4,14.2 H 4.4 Z"), // board
                new EllipseGeometry(new Point(9.4, 9.7), 3.0, 3.0),                                  // cooler fan
                new EllipseGeometry(new Point(9.4, 9.7), 0.8, 0.8),
                Geometry.Parse("M 14.6,7.6 V 11.8 M 16.4,7.6 V 11.8"),                                // heatsink fins
                Geometry.Parse("M 6.4,14.2 V 16.2 H 15.2 V 14.2"),                                    // PCIe edge
            }
        });

        /// <summary>Memory module: long stick with chips, contact pins and the key notch.</summary>
        public static Geometry Ram { get; } = Freeze(Geometry.Parse(
            "M 2.2,5.6 H 17.8 A 0.8,0.8 0 0 1 18.6,6.4 V 13 H 1.4 V 6.4 A 0.8,0.8 0 0 1 2.2,5.6 Z " +
            "M 3.6,7.6 H 6.2 V 10.6 H 3.6 Z M 8.7,7.6 H 11.3 V 10.6 H 8.7 Z M 13.8,7.6 H 16.4 V 10.6 H 13.8 Z " +
            "M 3,13 V 15 M 5,13 V 15 M 7,13 V 15 M 9,13 V 15 M 12,13 V 15 M 14,13 V 15 M 16,13 V 15 M 18,13 V 15"));

        private static Geometry BuildFan(double cx, double cy, double scale, bool ring)
        {
            // One blade pointing up from the hub, swept to the right; rotated to 0°, 120°, 240°.
            var blade = Geometry.Parse("M -0.2,-1.9 C -2.2,-3.2 -2.4,-6.3 -0.2,-7.4 C 1.9,-8.4 3.8,-6.6 2.9,-4.3 C 2.4,-3.0 1.6,-2.1 1.2,-1.4");
            var group = new GeometryGroup();
            for (int i = 0; i < 3; i++)
            {
                var b = blade.Clone();
                var t = new TransformGroup();
                t.Children.Add(new RotateTransform(i * 120));
                t.Children.Add(new ScaleTransform(scale, scale));
                t.Children.Add(new TranslateTransform(cx, cy));
                b.Transform = t;
                group.Children.Add(b);
            }
            group.Children.Add(new EllipseGeometry(new Point(cx, cy), 1.5 * scale, 1.5 * scale));
            if (ring)
            {
                group.Children.Add(new EllipseGeometry(new Point(cx, cy), 9.0 * scale, 9.0 * scale));
            }
            return group;
        }

        private static Geometry Freeze(Geometry g)
        {
            g.Freeze();
            return g;
        }
    }
}
