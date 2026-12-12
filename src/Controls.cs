using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace QingMonitor
{
    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(14, 18, 24);
        public static readonly Color Surface = Color.FromArgb(21, 27, 35);
        public static readonly Color Surface2 = Color.FromArgb(28, 35, 44);
        public static readonly Color Border = Color.FromArgb(42, 52, 64);
        public static readonly Color Text = Color.FromArgb(235, 241, 247);
        public static readonly Color Muted = Color.FromArgb(146, 160, 176);
        public static readonly Color Accent = Color.FromArgb(63, 211, 178);
        public static readonly Color Blue = Color.FromArgb(109, 171, 248);
        public static readonly Color Orange = Color.FromArgb(235, 179, 104);
        public static readonly Color Red = Color.FromArgb(242, 119, 130);

        public static Font Font(float size) { return Font(size, FontStyle.Regular); }
        public static Font Font(float size, FontStyle style)
        {
            return new Font("Microsoft YaHei UI", size, style, GraphicsUnit.Point);
        }

        public static Font NumberFont(float size)
        {
            return new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Point);
        }

        public static int Scale(int value, float dpi)
        {
            return (int)Math.Round(value * dpi / 96F);
        }

        public static string Bytes(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0) return "—";
            string[] suffixes = { "B", "KB", "MB", "GB", "TB", "PB" };
            int unit = 0;
            while (value >= 1024 && unit < suffixes.Length - 1) { value /= 1024; unit++; }
            return value.ToString(unit == 0 ? "0" : (value >= 100 ? "0" : "0.0"), CultureInfo.InvariantCulture) + " " + suffixes[unit];
        }

        public static string Rate(double value) { return Bytes(value) + (double.IsNaN(value) || double.IsInfinity(value) || value < 0 ? "" : "/s"); }

        public static string VolumeRate(DiskSample disk, bool write)
        {
            if (disk.RatesWarmingUp) return "采样中";
            return Rate((write ? disk.WriteBytesPerSecond : disk.ReadBytesPerSecond) ?? double.NaN);
        }

        public static string Percent(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) || value < 0 ? "—" : value.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        }

        public static string Duration(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "—";
            TimeSpan duration = TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.MaxValue.TotalSeconds - 1));
            if (duration.TotalDays >= 1) return duration.Days + "天 " + duration.Hours + "小时";
            if (duration.TotalHours >= 1) return duration.Hours + "小时 " + duration.Minutes + "分";
            if (duration.TotalMinutes >= 1) return duration.Minutes + "分 " + duration.Seconds + "秒";
            return duration.Seconds + "秒";
        }

        public static void StyleGrid(DataGridView grid)
        {
            grid.BackgroundColor = Surface;
            grid.BorderStyle = BorderStyle.None;
            grid.EnableHeadersVisualStyles = false;
            grid.GridColor = Color.FromArgb(34, 44, 56);
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.RowHeadersVisible = false;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.ReadOnly = true;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = 40;
            grid.RowTemplate.Height = 38;
            grid.DefaultCellStyle.BackColor = Surface;
            grid.DefaultCellStyle.ForeColor = Text;
            grid.DefaultCellStyle.SelectionBackColor = Surface2;
            grid.DefaultCellStyle.SelectionForeColor = Text;
            grid.DefaultCellStyle.Padding = new Padding(12, 0, 10, 0);
            grid.DefaultCellStyle.NullValue = "—";
            grid.AlternatingRowsDefaultCellStyle.BackColor = Surface;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Surface;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(12, 0, 10, 0);
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Surface;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Muted;
            Font body = Font(9F);
            Font header = Font(8F);
            grid.DefaultCellStyle.Font = body;
            grid.ColumnHeadersDefaultCellStyle.Font = header;
            grid.Disposed += delegate { body.Dispose(); header.Dispose(); };
        }
    }

    internal sealed class TextPaintLayout
    {
        public string Text;
        public Rectangle Bounds;
        public string FontName;
        public float FontSize;
        public FontStyle FontStyle;

        public TextPaintLayout(string text, Rectangle bounds, string fontName, float fontSize, FontStyle fontStyle)
        {
            Text = text ?? "";
            Bounds = bounds;
            FontName = fontName;
            FontSize = fontSize;
            FontStyle = fontStyle;
        }

        public Font CreateFont() { return new Font(FontName, FontSize, FontStyle, GraphicsUnit.Point); }
    }

    internal static class PaintUtil
    {
        internal static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float diameter = Math.Min(Math.Min(bounds.Width, bounds.Height), Math.Max(0, radius * 2));
            if (diameter <= 1) { path.AddRectangle(bounds); return path; }
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static void Prepare(Graphics graphics)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        }

        internal static void Text(Graphics graphics, string value, Font font, Color color, Rectangle bounds, ContentAlignment alignment)
        {
            if (bounds.Width < 1 || bounds.Height < 1) return;
            TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping;
            if (alignment == ContentAlignment.MiddleCenter || alignment == ContentAlignment.TopCenter || alignment == ContentAlignment.BottomCenter) flags |= TextFormatFlags.HorizontalCenter;
            if (alignment == ContentAlignment.MiddleRight || alignment == ContentAlignment.TopRight || alignment == ContentAlignment.BottomRight) flags |= TextFormatFlags.Right;
            if (alignment == ContentAlignment.MiddleLeft || alignment == ContentAlignment.MiddleCenter || alignment == ContentAlignment.MiddleRight) flags |= TextFormatFlags.VerticalCenter;
            if (alignment == ContentAlignment.BottomLeft || alignment == ContentAlignment.BottomCenter || alignment == ContentAlignment.BottomRight) flags |= TextFormatFlags.Bottom;
            TextRenderer.DrawText(graphics, value ?? "", font, bounds, color, flags);
        }

        internal static void Text(Graphics graphics, TextPaintLayout layout, Color color, ContentAlignment alignment)
        {
            using (Font font = layout.CreateFont()) Text(graphics, layout.Text, font, color, layout.Bounds, alignment);
        }

        internal static Size MeasureText(Graphics graphics, string text, Font font)
        {
            Size measured = TextRenderer.MeasureText(graphics, string.IsNullOrEmpty(text) ? "Ag国" : text, font,
                new Size(32767, 32767), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            // A bitmap and a monitor can use different DPI. Reserve the full font line, including CJK descenders.
            measured.Height = Math.Max(measured.Height, (int)Math.Ceiling(font.GetHeight(graphics))) + Math.Max(1, Theme.Scale(2, graphics.DpiY));
            return measured;
        }

        internal static int TextHeight(Graphics graphics, string family, float size, FontStyle style)
        {
            using (Font font = new Font(family, size, style, GraphicsUnit.Point)) return MeasureText(graphics, "Ag国", font).Height;
        }

        internal static float FitFont(Graphics graphics, string text, string family, FontStyle style, float preferred, float minimum, Size available)
        {
            float size = preferred;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                using (Font font = new Font(family, size, style, GraphicsUnit.Point))
                {
                    Size measured = MeasureText(graphics, text, font);
                    if (measured.Width <= available.Width && measured.Height <= available.Height) break;
                    float ratio = Math.Min(available.Width / (float)Math.Max(1, measured.Width), available.Height / (float)Math.Max(1, measured.Height));
                    float next = Math.Max(minimum, size * ratio * .98F);
                    if (next >= size || size <= minimum) break;
                    size = next;
                }
            }
            return size;
        }

        internal static Color ParentBackground(Control control)
        {
            for (Control parent = control.Parent; parent != null; parent = parent.Parent)
                if (!parent.BackColor.IsEmpty && parent.BackColor.A == 255) return parent.BackColor;
            return Theme.Bg;
        }

        internal static double Clamp(double value, double min, double max)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? min : Math.Max(min, Math.Min(max, value));
        }

        internal static bool IsFinite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }

        internal static void Card(Graphics graphics, Rectangle bounds, Color background, Color parentBackground, float radius)
        {
            graphics.Clear(parentBackground);
            if (bounds.Width < 2 || bounds.Height < 2) return;
            using (GraphicsPath shape = RoundedRectangle(new RectangleF(bounds.X + .5F, bounds.Y + .5F, bounds.Width - 1, bounds.Height - 1), radius))
            using (SolidBrush fill = new SolidBrush(background))
            using (Pen border = new Pen(Theme.Border))
            {
                graphics.FillPath(fill, shape);
                graphics.DrawPath(border, shape);
            }
        }
    }

    public class CardPanel : Panel
    {
        public CardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            Padding = new Padding(16);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            PaintUtil.Prepare(e.Graphics);
            PaintUtil.Card(e.Graphics, ClientRectangle, BackColor, PaintUtil.ParentBackground(this), Theme.Scale(11, e.Graphics.DpiX));
        }
    }

    public class MetricCard : Control
    {
        private string title = "指标";
        private string value = "—";
        private string detail = "等待采样";
        private Color accentColor = Theme.Accent;
        private double progress;
        private List<double> history = new List<double>();

        public string Title { get { return title; } set { title = value; Invalidate(); } }
        public string Value { get { return value; } set { this.value = value; Invalidate(); } }
        public string Detail { get { return detail; } set { detail = value; Invalidate(); } }
        public Color AccentColor { get { return accentColor; } set { accentColor = value; Invalidate(); } }
        public double Progress { get { return progress; } set { progress = value; Invalidate(); } }
        public List<double> History { get { return history; } set { history = value ?? new List<double>(); Invalidate(); } }

        public MetricCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            Size = new Size(220, 164);
            MinimumSize = new Size(140, 116);
            Padding = new Padding(16);
        }

        private TextPaintLayout[] BuildLayout(Graphics graphics, out Rectangle chart)
        {
            int left = Math.Max(Theme.Scale(16, graphics.DpiX), Padding.Left);
            int right = Math.Max(Theme.Scale(16, graphics.DpiX), Padding.Right);
            int width = Math.Max(1, Width - left - right);
            int top = Theme.Scale(13, graphics.DpiY);
            int titleHeight = PaintUtil.TextHeight(graphics, "Microsoft YaHei UI", 8.5F, FontStyle.Regular);
            int detailHeight = PaintUtil.TextHeight(graphics, "Microsoft YaHei UI", 7.8F, FontStyle.Regular);
            int valueTop = top + titleHeight + Theme.Scale(3, graphics.DpiY);
            int bottom = Height - Theme.Scale(12, graphics.DpiY);
            int chartHeight = Math.Max(Theme.Scale(8, graphics.DpiY), Math.Min(Theme.Scale(25, graphics.DpiY), Height / 7));
            int gap = Theme.Scale(7, graphics.DpiY);
            int detailTop = bottom - chartHeight - gap - detailHeight;
            int valueHeight = detailTop - valueTop - Theme.Scale(2, graphics.DpiY);
            int preferredValueHeight = PaintUtil.TextHeight(graphics, "Segoe UI Semibold", 24F, FontStyle.Regular);
            if (valueHeight < preferredValueHeight)
            {
                int recovered = Math.Min(Math.Max(0, chartHeight - Theme.Scale(3, graphics.DpiY)), preferredValueHeight - valueHeight);
                chartHeight -= recovered;
                detailTop += recovered;
                valueHeight += recovered;
            }
            Rectangle valueBounds = new Rectangle(left, valueTop, width, Math.Max(1, valueHeight));
            float preferred = Height / (graphics.DpiY / 96F) >= 140 ? 29F : 26F;
            float valueFont = PaintUtil.FitFont(graphics, value, "Segoe UI Semibold", FontStyle.Regular, preferred, 12F, valueBounds.Size);
            chart = new Rectangle(left, bottom - chartHeight, width, Math.Max(1, chartHeight));
            return new[] {
                new TextPaintLayout(title, new Rectangle(left, top, Math.Max(1, width - Theme.Scale(16, graphics.DpiX)), titleHeight), "Microsoft YaHei UI", 8.5F, FontStyle.Regular),
                new TextPaintLayout(value, valueBounds, "Segoe UI Semibold", valueFont, FontStyle.Regular),
                new TextPaintLayout(detail, new Rectangle(left, detailTop, width, detailHeight), "Microsoft YaHei UI", 7.8F, FontStyle.Regular)
            };
        }

        internal TextPaintLayout[] GetTextLayout(Graphics graphics)
        {
            Rectangle chart;
            return BuildLayout(graphics, out chart);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            PaintUtil.Prepare(g);
            PaintUtil.Card(g, ClientRectangle, BackColor, PaintUtil.ParentBackground(this), Theme.Scale(11, g.DpiX));
            Rectangle chart;
            TextPaintLayout[] layout = BuildLayout(g, out chart);
            PaintUtil.Text(g, layout[0], Theme.Muted, ContentAlignment.MiddleLeft);
            PaintUtil.Text(g, layout[1], Theme.Text, ContentAlignment.MiddleLeft);
            PaintUtil.Text(g, layout[2], Theme.Muted, ContentAlignment.MiddleLeft);
            using (SolidBrush dot = new SolidBrush(accentColor))
            {
                float size = Math.Max(4, Theme.Scale(5, g.DpiX));
                g.FillEllipse(dot, chart.Right - size, layout[0].Bounds.Top + (layout[0].Bounds.Height - size) / 2F, size, size);
            }

            List<double> copy = history.ToList();
            if (chart.Height > Theme.Scale(4, g.DpiY) && copy.Count > 1)
            {
                double max = Math.Max(1, copy.Where(PaintUtil.IsFinite).DefaultIfEmpty(1).Max());
                List<PointF> segment = new List<PointF>();
                using (Pen line = new Pen(accentColor, Math.Max(1, 1.5F * g.DpiX / 96F)))
                {
                    line.StartCap = LineCap.Round;
                    line.EndCap = LineCap.Round;
                    for (int i = 0; i < copy.Count; i++)
                    {
                        if (!PaintUtil.IsFinite(copy[i]) || copy[i] < 0)
                        {
                            if (segment.Count > 1) g.DrawLines(line, segment.ToArray());
                            segment.Clear();
                            continue;
                        }
                        float x = chart.Left + chart.Width * (float)i / (copy.Count - 1);
                        float y = chart.Bottom - (float)(PaintUtil.Clamp(copy[i] / max, 0, 1) * (chart.Height - 1));
                        segment.Add(new PointF(x, y));
                    }
                    if (segment.Count > 1) g.DrawLines(line, segment.ToArray());
                }
            }
            else
            {
                RectangleF track = new RectangleF(chart.Left, chart.Bottom - Math.Max(2, Theme.Scale(2, g.DpiY)), chart.Width, Math.Max(2, Theme.Scale(2, g.DpiY)));
                using (SolidBrush trackBrush = new SolidBrush(Theme.Border))
                using (SolidBrush fillBrush = new SolidBrush(accentColor))
                {
                    g.FillRectangle(trackBrush, track);
                    float filled = (float)PaintUtil.Clamp(progress / 100, 0, 1) * track.Width;
                    if (filled > 0) g.FillRectangle(fillBrush, track.X, track.Y, filled, track.Height);
                }
            }
            base.OnPaint(e);
        }
    }

    public class TrendChart : Control
    {
        private string title = "资源趋势";
        private string subtitle = "实时采样";
        private Color lineColor = Theme.Accent;
        private double maximum = 100;
        private string unit = "%";
        private List<double> values = new List<double>();

        public string Title { get { return title; } set { title = value; Invalidate(); } }
        public string Subtitle { get { return subtitle; } set { subtitle = value; Invalidate(); } }
        public Color LineColor { get { return lineColor; } set { lineColor = value; Invalidate(); } }
        public double Maximum { get { return maximum; } set { maximum = value; Invalidate(); } }
        public string Unit { get { return unit; } set { unit = value; Invalidate(); } }
        public List<double> Values { get { return values; } set { values = value ?? new List<double>(); Invalidate(); } }

        public TrendChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            Size = new Size(480, 264);
            MinimumSize = new Size(180, 170);
        }

        public void SetValues(IEnumerable<double> samples)
        {
            values = samples == null ? new List<double>() : samples.ToList();
            Invalidate();
        }

        private string AxisLabel(double number)
        {
            string formatted;
            if (number >= 1000000) formatted = (number / 1000000).ToString("0.#", CultureInfo.InvariantCulture) + "M";
            else if (number >= 1000) formatted = (number / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            else formatted = number.ToString(number < 10 && number > 0 ? "0.#" : "0", CultureInfo.InvariantCulture);
            return formatted + (unit == "%" ? "%" : "");
        }

        private double CurrentScale()
        {
            double observedMax = values.Where(PaintUtil.IsFinite).DefaultIfEmpty(0).Max();
            return Math.Max(1, Math.Max(PaintUtil.IsFinite(maximum) ? maximum : 100, observedMax));
        }

        private TextPaintLayout[] BuildLayout(Graphics graphics, out Rectangle plot)
        {
            int padX = Theme.Scale(18, graphics.DpiX);
            int padY = Theme.Scale(15, graphics.DpiY);
            int titleHeight = PaintUtil.TextHeight(graphics, "Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            int subtitleHeight = PaintUtil.TextHeight(graphics, "Microsoft YaHei UI", 7.8F, FontStyle.Regular);
            int axisHeight = PaintUtil.TextHeight(graphics, "Microsoft YaHei UI", 7.5F, FontStyle.Regular);
            int subtitleTop = padY + titleHeight + Theme.Scale(3, graphics.DpiY);
            double scale = CurrentScale();
            string[] axisLabels = { AxisLabel(scale), AxisLabel(scale / 2), AxisLabel(0) };
            int axisWidth = Theme.Scale(30, graphics.DpiX);
            using (Font axisFont = Theme.Font(7.5F))
                foreach (string label in axisLabels) axisWidth = Math.Max(axisWidth, PaintUtil.MeasureText(graphics, label, axisFont).Width);
            int plotLeft = padX + axisWidth + Theme.Scale(9, graphics.DpiX);
            int plotTop = subtitleTop + subtitleHeight + Theme.Scale(13, graphics.DpiY) + axisHeight / 2;
            int plotBottom = Height - Theme.Scale(13, graphics.DpiY) - axisHeight - Theme.Scale(7, graphics.DpiY);
            plot = new Rectangle(plotLeft, plotTop, Math.Max(1, Width - padX - plotLeft), Math.Max(1, plotBottom - plotTop));
            bool showUnit = !string.IsNullOrEmpty(unit) && unit != "%";
            int unitWidth = showUnit ? Theme.Scale(62, graphics.DpiX) : 0;
            List<TextPaintLayout> result = new List<TextPaintLayout>();
            result.Add(new TextPaintLayout(title, new Rectangle(padX, padY, Math.Max(1, Width - padX * 2), titleHeight), "Microsoft YaHei UI", 9.5F, FontStyle.Bold));
            result.Add(new TextPaintLayout(subtitle, new Rectangle(padX, subtitleTop, Math.Max(1, Width - padX * 2 - unitWidth), subtitleHeight), "Microsoft YaHei UI", 7.8F, FontStyle.Regular));
            for (int step = 0; step <= 2; step++)
            {
                int y = plot.Top + plot.Height * step / 2;
                result.Add(new TextPaintLayout(axisLabels[step], new Rectangle(padX, y - axisHeight / 2, axisWidth, axisHeight), "Microsoft YaHei UI", 7.5F, FontStyle.Regular));
            }
            int endLabelWidth = Math.Min(plot.Width / 2, Theme.Scale(80, graphics.DpiX));
            result.Add(new TextPaintLayout("较早", new Rectangle(plot.Left, plot.Bottom + Theme.Scale(7, graphics.DpiY), endLabelWidth, axisHeight), "Microsoft YaHei UI", 7.5F, FontStyle.Regular));
            result.Add(new TextPaintLayout("现在", new Rectangle(plot.Right - endLabelWidth, plot.Bottom + Theme.Scale(7, graphics.DpiY), endLabelWidth, axisHeight), "Microsoft YaHei UI", 7.5F, FontStyle.Regular));
            if (showUnit) result.Add(new TextPaintLayout(unit, new Rectangle(Width - padX - unitWidth, subtitleTop, unitWidth, subtitleHeight), "Microsoft YaHei UI", 7.5F, FontStyle.Regular));
            return result.ToArray();
        }

        internal TextPaintLayout[] GetTextLayout(Graphics graphics)
        {
            Rectangle plot;
            return BuildLayout(graphics, out plot);
        }

        internal Rectangle GetPlotBounds(Graphics graphics)
        {
            Rectangle plot;
            BuildLayout(graphics, out plot);
            return plot;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            PaintUtil.Prepare(g);
            PaintUtil.Card(g, ClientRectangle, BackColor, PaintUtil.ParentBackground(this), Theme.Scale(11, g.DpiX));
            Rectangle plot;
            TextPaintLayout[] layout = BuildLayout(g, out plot);
            List<double> samples = values.ToList();
            double scale = CurrentScale();
            PaintUtil.Text(g, layout[0], Theme.Text, ContentAlignment.MiddleLeft);
            PaintUtil.Text(g, layout[1], Theme.Muted, ContentAlignment.MiddleLeft);
            using (Pen gridPen = new Pen(Color.FromArgb(37, 47, 59), Math.Max(1, g.DpiY / 96F)))
            {
                for (int step = 0; step <= 2; step++)
                {
                    int y = plot.Top + plot.Height * step / 2;
                    g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                    PaintUtil.Text(g, layout[step + 2], Theme.Muted, ContentAlignment.MiddleRight);
                }
            }
            using (Pen verticalGrid = new Pen(Color.FromArgb(28, 38, 49), Math.Max(1, g.DpiX / 96F)))
            {
                verticalGrid.DashStyle = DashStyle.Dot;
                for (int step = 1; step < 5; step++)
                {
                    float x = plot.Left + plot.Width * step / 5F;
                    g.DrawLine(verticalGrid, x, plot.Top, x, plot.Bottom);
                }
            }
            PaintUtil.Text(g, layout[5], Theme.Muted, ContentAlignment.MiddleLeft);
            PaintUtil.Text(g, layout[6], Theme.Muted, ContentAlignment.MiddleRight);
            if (layout.Length > 7) PaintUtil.Text(g, layout[7], Theme.Muted, ContentAlignment.MiddleRight);
            if (!samples.Any(PaintUtil.IsFinite))
            {
                using (Font subtitleFont = Theme.Font(8F)) PaintUtil.Text(g, "等待采样数据", subtitleFont, Theme.Muted, plot, ContentAlignment.MiddleCenter);
            }
            else
            {
                List<PointF> segment = new List<PointF>();
                for (int i = 0; i < samples.Count; i++)
                {
                    if (!PaintUtil.IsFinite(samples[i]) || samples[i] < 0)
                    {
                        PaintSegment(g, segment, plot);
                        segment.Clear();
                        continue;
                    }
                    float x = samples.Count == 1 ? plot.Right : plot.Left + plot.Width * i / (float)(samples.Count - 1);
                    float y = plot.Bottom - (float)PaintUtil.Clamp(samples[i] / scale, 0, 1) * plot.Height;
                    segment.Add(new PointF(x, y));
                }
                PaintSegment(g, segment, plot);
            }
            base.OnPaint(e);
        }

        private void PaintSegment(Graphics graphics, List<PointF> points, Rectangle plot)
        {
            if (points.Count == 0) return;
            if (points.Count == 1)
            {
                float dotSize = 4F * graphics.DpiX / 96F;
                using (SolidBrush dot = new SolidBrush(lineColor))
                    graphics.FillEllipse(dot, points[0].X - dotSize / 2, points[0].Y - dotSize / 2, dotSize, dotSize);
                return;
            }
            using (GraphicsPath area = new GraphicsPath())
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(14, lineColor)))
            using (Pen line = new Pen(lineColor, 1.8F * graphics.DpiX / 96F))
            {
                area.AddLines(points.ToArray());
                area.AddLine(points[points.Count - 1], new PointF(points[points.Count - 1].X, plot.Bottom));
                area.AddLine(new PointF(points[points.Count - 1].X, plot.Bottom), new PointF(points[0].X, plot.Bottom));
                area.CloseFigure();
                graphics.FillPath(fill, area);
                line.LineJoin = LineJoin.Round;
                line.StartCap = LineCap.Round;
                line.EndCap = LineCap.Round;
                graphics.DrawLines(line, points.ToArray());
            }
        }
    }

    public class RingGauge : Control
    {
        private double value;
        private Color accentColor = Theme.Accent;
        private string centerText = "";
        private string caption = "使用率";
        public double Value { get { return value; } set { this.value = value; Invalidate(); } }
        public Color AccentColor { get { return accentColor; } set { accentColor = value; Invalidate(); } }
        public string CenterText { get { return centerText; } set { centerText = value; Invalidate(); } }
        public string Caption { get { return caption; } set { caption = value; Invalidate(); } }

        public RingGauge()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            ForeColor = Theme.Text;
            Size = new Size(148, 148);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            PaintUtil.Prepare(g);
            float diameter = Math.Max(1, Math.Min(Width, Height) - Theme.Scale(20, g.DpiX));
            float x = (Width - diameter) / 2F;
            float y = (Height - diameter) / 2F;
            float stroke = Math.Max(4F * g.DpiX / 96F, Math.Min(7F * g.DpiX / 96F, diameter / 16));
            RectangleF ring = new RectangleF(x, y, diameter, diameter);
            string text = string.IsNullOrEmpty(centerText) ? Theme.Percent(value) : centerText;
            int textWidth = Math.Max(1, (int)diameter - Theme.Scale(26, g.DpiX));
            int captionHeight = PaintUtil.TextHeight(g, "Microsoft YaHei UI", 8F, FontStyle.Regular);
            float preferred = diameter / (g.DpiX / 96F) < 110 ? 15F : 20F;
            float valueSize = PaintUtil.FitFont(g, text, "Segoe UI Semibold", FontStyle.Regular, preferred, 10F,
                new Size(textWidth, Math.Max(1, (int)diameter - captionHeight - Theme.Scale(32, g.DpiY))));
            using (Pen track = new Pen(Theme.Border, stroke))
            using (Pen fill = new Pen(accentColor, stroke))
            using (Font valueFont = Theme.NumberFont(valueSize))
            using (Font captionFont = Theme.Font(8F))
            {
                g.DrawEllipse(track, ring);
                fill.StartCap = LineCap.Round;
                fill.EndCap = LineCap.Round;
                float sweep = (float)PaintUtil.Clamp(value, 0, 100) * 3.6F;
                if (sweep > 0) g.DrawArc(fill, ring, -90, sweep);
                int valueHeight = PaintUtil.MeasureText(g, text, valueFont).Height;
                int gap = Theme.Scale(3, g.DpiY);
                int textTop = (Height - valueHeight - captionHeight - gap) / 2;
                int textLeft = (Width - textWidth) / 2;
                PaintUtil.Text(g, text, valueFont, Theme.Text, new Rectangle(textLeft, textTop, textWidth, valueHeight), ContentAlignment.MiddleCenter);
                PaintUtil.Text(g, caption, captionFont, Theme.Muted, new Rectangle(textLeft, textTop + valueHeight + gap, textWidth, captionHeight), ContentAlignment.MiddleCenter);
            }
            base.OnPaint(e);
        }
    }

    public class NavButton : Button
    {
        private bool selected;
        private string glyph = "";
        private bool hovered;
        public bool Selected { get { return selected; } set { selected = value; Invalidate(); } }
        public string Glyph { get { return glyph; } set { glyph = value; Invalidate(); } }

        public NavButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = Theme.Bg;
            ForeColor = Theme.Muted;
            Cursor = Cursors.Hand;
            Height = 46;
            Width = 178;
            TextAlign = ContentAlignment.MiddleLeft;
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            PaintUtil.Prepare(g);
            g.Clear(Parent == null ? BackColor : PaintUtil.ParentBackground(this));
            Color textColor = selected ? Theme.Accent : hovered ? Theme.Text : Theme.Muted;
            if (!Enabled) textColor = Color.FromArgb(73, 89, 110);
            if (selected || hovered)
            {
                using (GraphicsPath shape = PaintUtil.RoundedRectangle(new RectangleF(Theme.Scale(4, g.DpiX), Theme.Scale(3, g.DpiY), Math.Max(1, Width - Theme.Scale(8, g.DpiX)), Math.Max(1, Height - Theme.Scale(6, g.DpiY))), Theme.Scale(8, g.DpiX)))
                using (SolidBrush fill = new SolidBrush(selected ? Color.FromArgb(28, 55, 54) : Theme.Surface2))
                    g.FillPath(fill, shape);
            }
            if (selected)
            {
                using (Pen line = new Pen(Theme.Accent, Math.Max(2, Theme.Scale(2, g.DpiX))))
                {
                    line.StartCap = LineCap.Round;
                    line.EndCap = LineCap.Round;
                    g.DrawLine(line, Theme.Scale(5, g.DpiX), Theme.Scale(15, g.DpiY), Theme.Scale(5, g.DpiX), Height - Theme.Scale(15, g.DpiY));
                }
            }
            int glyphWidth = Theme.Scale(18, g.DpiX);
            int glyphHeight = Theme.Scale(18, g.DpiY);
            DrawGlyph(g, new Rectangle(Theme.Scale(19, g.DpiX), (Height - glyphHeight) / 2, glyphWidth, glyphHeight), textColor);
            using (Font font = Theme.Font(9F, selected ? FontStyle.Bold : FontStyle.Regular))
                PaintUtil.Text(g, Text, font, textColor, new Rectangle(Theme.Scale(49, g.DpiX), 0, Math.Max(1, Width - Theme.Scale(61, g.DpiX)), Height), ContentAlignment.MiddleLeft);
            if (Focused && ShowFocusCues)
            {
                using (Pen outline = new Pen(Theme.Border))
                using (GraphicsPath shape = PaintUtil.RoundedRectangle(new RectangleF(Theme.Scale(7, g.DpiX), Theme.Scale(6, g.DpiY), Math.Max(1, Width - Theme.Scale(14, g.DpiX)), Math.Max(1, Height - Theme.Scale(12, g.DpiY))), Theme.Scale(6, g.DpiX)))
                {
                    outline.DashStyle = DashStyle.Dot;
                    g.DrawPath(outline, shape);
                }
            }
        }

        private void DrawGlyph(Graphics graphics, Rectangle box, Color color)
        {
            string key = (glyph ?? "").ToLowerInvariant();
            GraphicsState state = graphics.Save();
            graphics.TranslateTransform(box.Left, box.Top);
            graphics.ScaleTransform(box.Width / 18F, box.Height / 18F);
            int x = 0;
            int y = 0;
            using (Pen pen = new Pen(color, 1.5F))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                if (key == "overview" || key == "dashboard" || key == "home" || key == "概览" || key == "◈" || key == "◫")
                {
                    graphics.DrawRectangle(pen, x + 1, y + 1, 6, 6);
                    graphics.DrawRectangle(pen, x + 11, y + 1, 6, 6);
                    graphics.DrawRectangle(pen, x + 1, y + 11, 6, 6);
                    graphics.DrawRectangle(pen, x + 11, y + 11, 6, 6);
                }
                else if (key == "performance" || key == "monitor" || key == "trend" || key == "性能" || key == "⌁")
                {
                    graphics.DrawLines(pen, new[] { new Point(x, y + 11), new Point(x + 4, y + 11), new Point(x + 7, y + 3), new Point(x + 11, y + 16), new Point(x + 14, y + 8), new Point(x + 18, y + 8) });
                }
                else if (key == "process" || key == "processes" || key == "进程" || key == "☷")
                {
                    for (int row = 0; row < 3; row++)
                    {
                        graphics.DrawRectangle(pen, x, y + row * 6 + 1, 2, 2);
                        graphics.DrawLine(pen, x + 6, y + row * 6 + 2, x + 17, y + row * 6 + 2);
                    }
                }
                else if (key == "disk" || key == "storage" || key == "磁盘" || key == "▤")
                {
                    graphics.DrawRectangle(pen, x + 1, y + 2, 16, 14);
                    graphics.DrawLine(pen, x + 1, y + 11, x + 17, y + 11);
                    graphics.DrawEllipse(pen, x + 12, y + 13, 1.5F, 1.5F);
                }
                else if (key == "network" || key == "网络" || key == "⌘")
                {
                    graphics.DrawRectangle(pen, x + 6, y, 6, 5);
                    graphics.DrawLine(pen, x + 9, y + 5, x + 9, y + 11);
                    graphics.DrawLine(pen, x + 3, y + 11, x + 15, y + 11);
                    graphics.DrawLine(pen, x + 3, y + 11, x + 3, y + 14);
                    graphics.DrawLine(pen, x + 15, y + 11, x + 15, y + 14);
                    graphics.DrawRectangle(pen, x, y + 14, 6, 4);
                    graphics.DrawRectangle(pen, x + 12, y + 14, 6, 4);
                }
                else if (key == "settings" || key == "tools" || key == "管理" || key == "设置" || key == "⚙")
                {
                    graphics.DrawEllipse(pen, x + 3, y + 3, 12, 12);
                    graphics.DrawEllipse(pen, x + 7, y + 7, 4, 4);
                    for (int i = 0; i < 8; i++)
                    {
                        double angle = i * Math.PI / 4;
                        graphics.DrawLine(pen, x + 9 + (float)Math.Cos(angle) * 6, y + 9 + (float)Math.Sin(angle) * 6, x + 9 + (float)Math.Cos(angle) * 9, y + 9 + (float)Math.Sin(angle) * 9);
                    }
                }
                else if (key == "startup" || key == "启动" || key == "↗")
                {
                    graphics.DrawArc(pen, x + 1, y + 1, 16, 16, -45, 270);
                    graphics.DrawLine(pen, x + 9, y + 9, x + 16, y + 2);
                    graphics.DrawLine(pen, x + 10, y + 2, x + 16, y + 2);
                    graphics.DrawLine(pen, x + 16, y + 2, x + 16, y + 8);
                }
                else if (key == "hardware" || key == "system" || key == "硬件" || key == "▣")
                {
                    graphics.DrawRectangle(pen, x + 4, y + 4, 10, 10);
                    graphics.DrawRectangle(pen, x + 7, y + 7, 4, 4);
                    for (int pin = 6; pin <= 12; pin += 3)
                    {
                        graphics.DrawLine(pen, x + pin, y, x + pin, y + 3);
                        graphics.DrawLine(pen, x + pin, y + 15, x + pin, y + 18);
                        graphics.DrawLine(pen, x, y + pin, x + 3, y + pin);
                        graphics.DrawLine(pen, x + 15, y + pin, x + 18, y + pin);
                    }
                }
                else
                {
                    graphics.DrawRectangle(pen, x + 1, y + 2, 16, 11);
                    graphics.DrawLine(pen, x + 9, y + 13, x + 9, y + 17);
                    graphics.DrawLine(pen, x + 5, y + 17, x + 13, y + 17);
                }
            }
            graphics.Restore(state);
        }
    }

    public class Pill : Control
    {
        private string label = "正常";
        private Color pillColor = Theme.Accent;
        public string Label { get { return label; } set { label = value; Invalidate(); } }
        public Color PillColor { get { return pillColor; } set { pillColor = value; Invalidate(); } }

        public Pill()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(83, 26);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            PaintUtil.Prepare(g);
            if (Width < 3 || Height < 3) return;
            Rectangle textBounds = new Rectangle(Theme.Scale(22, g.DpiX), 0, Math.Max(1, Width - Theme.Scale(30, g.DpiX)), Height);
            float fontSize = PaintUtil.FitFont(g, label, "Microsoft YaHei UI", FontStyle.Regular, 8F, 6F, textBounds.Size);
            using (GraphicsPath shape = PaintUtil.RoundedRectangle(new RectangleF(.5F, .5F, Width - 1, Height - 1), Height / 2F))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(26, pillColor)))
            using (Pen border = new Pen(Color.FromArgb(62, pillColor)))
            using (SolidBrush dot = new SolidBrush(pillColor))
            using (Font font = Theme.Font(fontSize))
            {
                g.FillPath(fill, shape);
                g.DrawPath(border, shape);
                int dotSize = Theme.Scale(5, g.DpiX);
                g.FillEllipse(dot, Theme.Scale(10, g.DpiX), (Height - dotSize) / 2F, dotSize, dotSize);
                PaintUtil.Text(g, label, font, pillColor, textBounds, ContentAlignment.MiddleLeft);
            }
            base.OnPaint(e);
        }
    }
}
