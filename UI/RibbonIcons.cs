using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CableRoute.UI
{
    /// <summary>Vector-rendered 16/32px icons matching the RevitHarness Ribbon visual palette.</summary>
    public static class RibbonIcons
    {
        private static SolidColorBrush Brush(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }

        private static ImageSource Render(int size, Action<DrawingContext> draw)
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                double scale = size / 32.0;
                dc.PushTransform(new ScaleTransform(scale, scale));
                draw(dc);
                dc.Pop();
            }

            var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            bmp.Freeze();
            return bmp;
        }

        /// <summary>Main cable-tray routing icon: tray ladder + cyan routed cable path.</summary>
        public static ImageSource CableIcon(int size)
        {
            return Render(size, dc =>
            {
                var trayPen = new Pen(Brush("#31576D"), 1.8) { LineJoin = PenLineJoin.Round };
                var cablePen = new Pen(Brush("#1496B7"), 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

                // L-shaped tray body
                dc.DrawGeometry(Brush("#DCEFF5"), trayPen, Geometry.Parse("M4,8 H22 V27 H15 V15 H4 Z"));
                // Tray ladder rungs
                var rungPen = new Pen(Brush("#7EA4B8"), 1.2);
                dc.DrawLine(rungPen, new Point(9, 8.5), new Point(9, 14.5));
                dc.DrawLine(rungPen, new Point(14, 8.5), new Point(14, 14.5));
                dc.DrawLine(rungPen, new Point(15.5, 21), new Point(21.5, 21));

                // Routed cable curve + endpoints
                dc.DrawGeometry(null, cablePen, Geometry.Parse("M5,11.5 H16.5 Q18.5,11.5 18.5,13.5 V26"));
                dc.DrawEllipse(Brush("#E67E22"), new Pen(Brush("#FFFFFF"), 1.0), new Point(5, 11.5), 2.5, 2.5);
                dc.DrawEllipse(Brush("#27AE60"), new Pen(Brush("#FFFFFF"), 1.0), new Point(18.5, 26), 2.5, 2.5);
            });
        }

        /// <summary>Workbench table & measurement icon.</summary>
        public static ImageSource WorkbenchIcon(int size)
        {
            return Render(size, dc =>
            {
                var outline = new Pen(Brush("#31576D"), 1.6);
                dc.DrawRoundedRectangle(Brush("#EDF7FA"), outline, new Rect(3, 4, 26, 24), 2.5, 2.5);
                dc.DrawRectangle(Brush("#CBE5F0"), null, new Rect(4, 5, 24, 6));
                dc.DrawLine(outline, new Point(3, 11), new Point(29, 11));
                var gridPen = new Pen(Brush("#89AEC2"), 1.2);
                dc.DrawLine(gridPen, new Point(11, 11), new Point(11, 28));
                dc.DrawLine(gridPen, new Point(21, 11), new Point(21, 28));
                dc.DrawLine(gridPen, new Point(3, 17), new Point(29, 17));
                dc.DrawLine(gridPen, new Point(3, 22.5), new Point(29, 22.5));
                // Accent bar
                dc.DrawLine(new Pen(Brush("#1496B7"), 2.2), new Point(6, 8), new Point(18, 8));
            });
        }

        /// <summary>Interactive pick start-to-end icon.</summary>
        public static ImageSource PickIcon(int size)
        {
            return Render(size, dc =>
            {
                var pathPen = new Pen(Brush("#1496B7"), 2.4) { DashStyle = DashStyles.Dash, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawGeometry(null, pathPen, Geometry.Parse("M7,24 L7,10 L24,10"));
                dc.DrawEllipse(Brush("#E67E22"), new Pen(Brush("#31576D"), 1.4), new Point(7, 24), 3.6, 3.6);
                dc.DrawEllipse(Brush("#27AE60"), new Pen(Brush("#31576D"), 1.4), new Point(24, 10), 3.6, 3.6);
                // Pointer arrow
                dc.DrawGeometry(Brush("#31576D"), null, Geometry.Parse("M19,17 L28,22 L23.5,23.5 L22,28 Z"));
            });
        }

        /// <summary>Clear highlights & schematic lines icon.</summary>
        public static ImageSource ClearIcon(int size)
        {
            return Render(size, dc =>
            {
                var outline = new Pen(Brush("#31576D"), 1.6);
                dc.DrawGeometry(Brush("#FCEAE8"), outline, Geometry.Parse("M6,20 L17,7 L26,14 L15,27 H8 Z"));
                dc.DrawLine(outline, new Point(12, 13), new Point(21, 20));
                dc.DrawLine(new Pen(Brush("#C0392B"), 2.0), new Point(17, 27), new Point(27, 27));
            });
        }
    }
}
