using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace SheetMerge.Revit.Shared
{
    /// <summary>
    /// Dark preview canvas. Draws one white tile per selected sheet using the shared
    /// arrangement maths (Y is flipped: model Y grows upwards, canvas Y downwards).
    /// Numbers on tiles are a screen overlay only — nothing here reaches the DWG.
    /// </summary>
    public class TilePreview : FrameworkElement
    {
        public static readonly DependencyProperty TilesProperty = DependencyProperty.Register(
            "Tiles", typeof(List<PreviewTile>), typeof(TilePreview),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
            "Zoom", typeof(double), typeof(TilePreview),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public List<PreviewTile> Tiles
        {
            get { return (List<PreviewTile>)GetValue(TilesProperty); }
            set { SetValue(TilesProperty, value); }
        }

        public double Zoom
        {
            get { return (double)GetValue(ZoomProperty); }
            set { SetValue(ZoomProperty, value); }
        }

        private string _emptyText = "Select sheets to preview the merged layout";

        public string EmptyText
        {
            get { return _emptyText; }
            set { _emptyText = value; InvalidateVisual(); }
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            List<PreviewTile> tiles = Tiles;
            double width = ActualWidth;
            double height = ActualHeight;
            if (width <= 0 || height <= 0) return;

            if (tiles == null || tiles.Count == 0)
            {
                DrawText(dc, _emptyText, width / 2, height / 2, 13, new SolidColorBrush(Color.FromRgb(0x9A, 0x92, 0xAD)), true);
                return;
            }

            double totalW = 0, totalH = 0;
            for (int i = 0; i < tiles.Count; i++)
            {
                totalW = Math.Max(totalW, tiles[i].X + tiles[i].Width);
                totalH = Math.Max(totalH, tiles[i].Y + tiles[i].Height);
            }
            if (totalW <= 0 || totalH <= 0) return;

            double pad = 16;
            double fit = Math.Min((width - pad * 2) / totalW, (height - pad * 2) / totalH);
            if (fit <= 0 || double.IsNaN(fit) || double.IsInfinity(fit)) return;
            double scale = fit * (Zoom > 0 ? Zoom : 1.0);
            double offsetX = (width - totalW * scale) / 2;
            double offsetY = (height - totalH * scale) / 2;

            Brush tileBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Brush badgeBrush = new SolidColorBrush(Color.FromRgb(0x2C, 0x15, 0x3B));
            Brush mutedBrush = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x8A));
            Pen dashedPen = new Pen(new SolidColorBrush(Color.FromRgb(0xC3, 0xC9, 0xD9)), 1);
            dashedPen.DashStyle = new DashStyle(new DoubleCollection(new double[] { 4, 3 }), 0);
            Pen glyphPen = new Pen(new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xB8)), 1.2);

            for (int i = 0; i < tiles.Count; i++)
            {
                PreviewTile t = tiles[i];
                double x = offsetX + t.X * scale;
                double y = offsetY + (totalH - (t.Y + t.Height)) * scale;
                double w = Math.Max(t.Width * scale, 2);
                double h = Math.Max(t.Height * scale, 2);
                Rect rect = new Rect(x, y, w, h);

                dc.DrawRoundedRectangle(tileBrush, null, rect, 6, 6);

                // Inner dashed "drawing area" + tiny plan glyph (purely decorative, like the mock-up).
                double inset = Math.Max(4, Math.Min(w, h) * 0.10);
                Rect inner = new Rect(x + inset, y + inset + Math.Min(h * 0.16, 14), Math.Max(w - inset * 2, 2), Math.Max(h - inset * 2 - Math.Min(h * 0.16, 14) - Math.Min(h * 0.18, 12), 2));
                dc.DrawRoundedRectangle(null, dashedPen, inner, 4, 4);
                double gx = inner.X + inner.Width / 2;
                double gy = inner.Y + inner.Height / 2;
                double gr = Math.Min(inner.Width, inner.Height) * 0.22;
                if (gr > 3)
                {
                    StreamGeometry glyph = new StreamGeometry();
                    using (StreamGeometryContext ctx = glyph.Open())
                    {
                        ctx.BeginFigure(new Point(gx, gy - gr), true, false);
                        ctx.LineTo(new Point(gx + gr, gy + gr), true, false);
                        ctx.LineTo(new Point(gx - gr, gy + gr), true, false);
                        ctx.LineTo(new Point(gx, gy - gr), true, false);
                    }
                    glyph.Freeze();
                    dc.DrawGeometry(null, glyphPen, glyph);
                }

                // Number badge (top-left) and sheet number (bottom-left) — preview overlay only.
                string badge = (i + 1).ToString("00", CultureInfo.InvariantCulture);
                double badgeW = Math.Max(20, badge.Length * 8 + 8);
                double badgeH = 15;
                Rect badgeRect = new Rect(x + 6, y + 6, badgeW, badgeH);
                dc.DrawRoundedRectangle(badgeBrush, null, badgeRect, 7, 7);
                DrawText(dc, badge, badgeRect.X + badgeRect.Width / 2, badgeRect.Y + badgeRect.Height / 2, 9, Brushes.White, true);

                if (w > 34 && h > 22)
                {
                    DrawText(dc, t.Number ?? string.Empty, x + 8, y + h - 8, 10, new SolidColorBrush(Color.FromRgb(0x33, 0x3A, 0x4A)), false);
                }
            }
        }

        private static void DrawText(DrawingContext dc, string text, double centerX, double baselineY, double fontSize, Brush brush, bool centered)
        {
            if (string.IsNullOrEmpty(text)) return;
            FormattedText formatted = new FormattedText(
                text,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                new Typeface("Inter, Segoe UI"),
                fontSize,
                brush);
            double x = centered ? centerX - formatted.Width / 2 : centerX;
            double y = baselineY - formatted.Height / 2;
            dc.DrawText(formatted, new Point(x, y));
        }
    }
}
