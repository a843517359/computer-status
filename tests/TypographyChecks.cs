using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace QingMonitor
{
    public static class TypographyChecks
    {
        private static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private const TextFormatFlags SingleLine = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

        // Prove that validation detects the original fixed-height Chinese title
        // defect even when the label itself fits entirely inside its parent.
        public static void CheckRegressionFixture()
        {
            using (Label label = new Label { Text = "电脑状态总览", Font = Theme.Font(23, FontStyle.Bold), Size = new Size(600, 24) })
            {
                label.CreateControl();
                bool rejected = false;
                try { ValidateLabel(label); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, "Typography validation must reject a 24px-high Chinese page heading.");
                using (Graphics graphics = label.CreateGraphics())
                    label.Size = TextRenderer.MeasureText(graphics, label.Text, label.Font, Size.Empty, SingleLine);
                ValidateLabel(label);
            }
        }

        public static void ValidateKeyLabels(Form form, bool overview)
        {
            List<string> required = new List<string> { "pageHeading", "pageSubtitle", "brandName" };
            if (overview) required.Add("healthStatus");
            foreach (string name in required)
            {
                Label[] labels = Descendants(form).OfType<Label>().Where(x => x.Name == name && x.Visible).ToArray();
                Check(labels.Length == 1, "Expected one visible critical label named " + name + ".");
                ValidateLabel(labels[0]);
                ValidateAncestorClipping(labels[0], form);
            }
            Label heading = Descendants(form).OfType<Label>().Single(x => x.Name == "pageHeading");
            Label subtitle = Descendants(form).OfType<Label>().Single(x => x.Name == "pageSubtitle");
            Rectangle titleBounds = form.RectangleToClient(heading.RectangleToScreen(heading.ClientRectangle));
            Rectangle subtitleBounds = form.RectangleToClient(subtitle.RectangleToScreen(subtitle.ClientRectangle));
            Check(!titleBounds.IntersectsWith(subtitleBounds), "Page heading and subtitle overlap: " + titleBounds + " / " + subtitleBounds);
            if (overview)
            {
                MetricCard[] metrics = Descendants(form).OfType<MetricCard>().Where(x => x.Visible).ToArray();
                Check(metrics.Length == 4, "The actual overview must expose all four metric cards.");
                foreach (MetricCard metric in metrics)
                    using (Graphics graphics = metric.CreateGraphics())
                        ValidatePaintLayout(metric.GetTextLayout(graphics), metric.ClientRectangle, graphics, "MetricCard", (int)Math.Round(graphics.DpiY));
            }
        }

        public static void RenderScaledOverview(Snapshot actual, string output)
        {
            foreach (float scale in new[] { 1F, 1.25F, 1.5F })
            {
                List<Font> ownedFonts = new List<Font>();
                try
                {
                    using (MainForm form = new MainForm(true))
                    {
                        form.Show(); form.WindowState = FormWindowState.Normal;
                        form.ClientSize = new Size(1380, 870);
                        Invoke(form, "ApplySample", actual);
                        Invoke(form, "Navigate", "overview");
                        Settle(form);
                        float hostDpi;
                        using (Graphics graphics = form.CreateGraphics()) hostDpi = graphics.DpiY;
                        // Explicit Scale is relative to a newly shown window at
                        // the host DPI; it never claims to change Windows DPI.
                        if (scale != 1F) ScaleWindow(form, scale, ownedFonts);
                        Settle(form);
                        string name = "typography-overview-scale-" + (scale * 100).ToString("0", CultureInfo.InvariantCulture) + "-host-" + hostDpi.ToString("0", CultureInfo.InvariantCulture) + "dpi";
                        SaveScreenshot(form, Path.Combine(output, name + ".png"));
                        ValidateKeyLabels(form, true);
                        Console.WriteLine("TYPE " + name + " critical labels fit their actual GDI text metrics.");
                        form.CloseForReal();
                    }
                }
                finally { foreach (Font font in ownedFonts) font.Dispose(); }
            }
        }

        public static void ValidatePaintedControls(Snapshot actual, string output)
        {
            foreach (int dpi in new[] { 96, 120, 144 })
            {
                float scale = dpi / 96F;
                using (MetricCard metric = new MetricCard
                {
                    Title = "CPU 使用率", Value = actual.CpuAvailable ? Theme.Percent(actual.CpuPercent) : "—",
                    Detail = actual.ProcessCount + " 个进程 · 实时采样", AccentColor = Theme.Accent,
                    Progress = actual.CpuAvailable ? actual.CpuPercent : 0,
                    Size = new Size((int)(260 * scale), (int)(136 * scale))
                })
                using (TrendChart chart = new TrendChart
                {
                    Title = "CPU 负载趋势", Subtitle = "真实采样 · 最多保留 10 分钟",
                    LineColor = Theme.Accent, Size = new Size((int)(520 * scale), (int)(220 * scale))
                })
                using (Bitmap bitmap = new Bitmap(chart.Width, metric.Height + chart.Height + (int)(12 * scale)))
                {
                    bitmap.SetResolution(dpi, dpi);
                    using (Graphics graphics = Graphics.FromImage(bitmap))
                    {
                        graphics.Clear(Theme.Bg);
                        Check(Math.Abs(graphics.DpiY - dpi) < .1, "Bitmap Graphics must expose the requested paint DPI.");
                        ValidatePaintLayout(metric.GetTextLayout(graphics), metric.ClientRectangle, graphics, "MetricCard", dpi);
                        ValidatePaintLayout(chart.GetTextLayout(graphics), chart.ClientRectangle, graphics, "TrendChart", dpi);
                        // Synthetic layout fixture only: a long throughput value
                        // must fit a narrow 180 logical-pixel card without loss.
                        using (MetricCard narrow = new MetricCard
                        {
                            Title = "网络下载", Value = "999 MB/s", Detail = "上传速率可能使用省略号",
                            Size = new Size((int)(180 * scale), (int)(136 * scale))
                        })
                            ValidatePaintLayout(narrow.GetTextLayout(graphics), narrow.ClientRectangle, graphics, "MetricCard", dpi);
                        chart.Values = new List<double> { actual.CpuAvailable ? actual.CpuPercent : double.NaN };
                        // Paint each control on a separate DPI-aware surface:
                        // its production background painter clears the surface.
                        using (Bitmap metricImage = PaintControl(metric, dpi))
                        using (Bitmap chartImage = PaintControl(chart, dpi))
                        {
                            graphics.DrawImageUnscaled(metricImage, Point.Empty);
                            graphics.DrawImageUnscaled(chartImage, new Point(0, metric.Height + (int)(12 * scale)));
                        }
                    }
                    string target = Path.Combine(output, "typography-painted-controls-" + dpi + "dpi.png");
                    bitmap.Save(target, ImageFormat.Png);
                    Console.WriteLine("SHOT " + Path.GetFileName(target));
                }
            }
        }

        private static void ValidatePaintLayout(TextPaintLayout[] items, Rectangle client, Graphics graphics, string name, int dpi)
        {
            Check(items != null && items.Length >= 3, name + " did not expose its paint text layout.");
            for (int index = 0; index < items.Length; index++)
            {
                TextPaintLayout item = items[index];
                using (Font font = item.CreateFont())
                {
                    Size required = TextRenderer.MeasureText(graphics, item.Text ?? "", font, Size.Empty, SingleLine | TextFormatFlags.NoPadding);
                    required.Height = Math.Max(required.Height, (int)Math.Ceiling(font.GetHeight(graphics)));
                    string context = name + " text[" + index + "] at " + dpi + " DPI (" + item.Text + ")";
                    Check(item.Bounds.Height >= required.Height, context + " clips height: " + item.Bounds.Height + " < " + required.Height);
                    Check(client.Contains(item.Bounds), context + " extends outside the control: " + item.Bounds + " / " + client);
                    // Descriptions can be ellipsized by the production painter;
                    // primary values and chart axis captions must stay complete.
                    if ((name == "MetricCard" && index <= 1) || (name == "TrendChart" && index >= 2))
                        Check(item.Bounds.Width >= required.Width, context + " clips width: " + item.Bounds.Width + " < " + required.Width);
                }
                for (int other = index + 1; other < items.Length; other++)
                    Check(!item.Bounds.IntersectsWith(items[other].Bounds), name + " text rectangles overlap at " + dpi + " DPI: " + index + " / " + other);
            }
        }

        private static Bitmap PaintControl(Control control, int dpi)
        {
            Bitmap bitmap = new Bitmap(control.Width, control.Height);
            bitmap.SetResolution(dpi, dpi);
            try
            {
                using (Graphics graphics = Graphics.FromImage(bitmap))
                    Invoke(control, "OnPaint", new PaintEventArgs(graphics, control.ClientRectangle));
                Check(bitmap.GetPixel(0, 0).ToArgb() == Theme.Bg.ToArgb(), control.GetType().Name + " has a dark/transparent corner instead of the parent background at " + dpi + " DPI.");
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        private static void ValidateLabel(Label label)
        {
            Check(!string.IsNullOrWhiteSpace(label.Text) && !label.Text.Contains("\n"), "Critical label must contain one full line: " + label.Name);
            using (Graphics graphics = label.CreateGraphics())
            {
                Size required = TextRenderer.MeasureText(graphics, label.Text, label.Font, Size.Empty, SingleLine);
                int height = label.ClientSize.Height - label.Padding.Vertical;
                int width = label.ClientSize.Width - label.Padding.Horizontal;
                string context = label.Name + " (" + label.Text + ", " + label.Font.SizeInPoints.ToString("0.#", CultureInfo.InvariantCulture) + "pt, " + graphics.DpiY.ToString("0", CultureInfo.InvariantCulture) + " DPI)";
                Check(height >= required.Height, context + " clips vertically: available " + height + "px, required " + required.Height + "px.");
                Check(width >= required.Width, context + " cannot display the complete line: available " + width + "px, required " + required.Width + "px.");
            }
        }

        private static void ValidateAncestorClipping(Label label, Form form)
        {
            Rectangle bounds = label.RectangleToScreen(label.ClientRectangle);
            for (Control parent = label.Parent; parent != null; parent = parent.Parent)
            {
                Rectangle available = parent.RectangleToScreen(parent.ClientRectangle);
                Check(available.Contains(bounds), label.Name + " is clipped by " + parent.GetType().Name + ": " + bounds + " / " + available);
                if (parent == form) break;
            }
        }

        private static void ScaleWindow(Form form, float factor, List<Font> ownedFonts)
        {
            Control[] controls = new[] { (Control)form }.Concat(Descendants(form)).ToArray();
            Font[] originals = controls.Select(x => x.Font).ToArray();
            foreach (ContainerControl container in controls.OfType<ContainerControl>()) container.AutoScaleMode = AutoScaleMode.None;
            form.SuspendLayout();
            try
            {
                form.Scale(new SizeF(factor, factor));
                for (int index = 0; index < controls.Length; index++)
                {
                    Font original = originals[index];
                    Font scaled = new Font(original.FontFamily, original.Size * factor, original.Style, original.Unit, original.GdiCharSet);
                    ownedFonts.Add(scaled); controls[index].Font = scaled;
                }
            }
            finally { form.ResumeLayout(true); }
        }

        private static IEnumerable<Control> Descendants(Control control)
        {
            foreach (Control child in control.Controls)
            {
                yield return child;
                foreach (Control nested in Descendants(child)) yield return nested;
            }
        }

        private static void Invoke(object target, string method, params object[] args)
        {
            MethodInfo callable = target.GetType().GetMethod(method, PrivateInstance);
            Check(callable != null, "Missing typography integration method: " + method);
            callable.Invoke(target, args);
        }

        private static void Settle(Form form)
        {
            form.PerformLayout(); Application.DoEvents(); form.Refresh(); Application.DoEvents();
        }

        private static void SaveScreenshot(Form form, string target)
        {
            using (Bitmap bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bitmap.Save(target, ImageFormat.Png);
            }
            Check(new FileInfo(target).Length > 2048, "Typography screenshot is unexpectedly empty: " + target);
            Console.WriteLine("SHOT " + Path.GetFileName(target));
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
