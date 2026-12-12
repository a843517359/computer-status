using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace QingMonitor
{
    public static class OverlayMetrics
    {
        public static readonly string[] Keys = { "cpu", "memory", "memoryUsed", "gpu", "download", "upload", "diskRead", "diskWrite", "cpuTemp", "gpuTemp", "uptime", "processes", "freeDisk" };

        public static string Label(string key)
        {
            switch (key)
            {
                case "cpu": return "CPU 使用率";
                case "memory": return "内存使用率";
                case "memoryUsed": return "已用内存";
                case "gpu": return "GPU 引擎峰值";
                case "download": return "网络下载";
                case "upload": return "网络上传";
                case "diskRead": return "磁盘读取";
                case "diskWrite": return "磁盘写入";
                case "cpuTemp": return "CPU 温度";
                case "gpuTemp": return "GPU 温度";
                case "uptime": return "开机时长";
                case "processes": return "进程数量";
                case "freeDisk": return "磁盘剩余";
                default: return "未知指标";
            }
        }

        public static string Value(string key, Snapshot s, Settings settings)
        {
            if (s == null) return "—";
            switch (key)
            {
                case "cpu": return s.CpuWarmingUp ? "采样中" : s.CpuAvailable ? Theme.Percent(s.CpuPercent) : "—";
                case "memory": return s.MemoryReadingAvailable ? Theme.Percent(s.MemoryPercent) : "—";
                case "memoryUsed": return s.MemoryReadingAvailable ? Theme.Bytes(s.MemoryUsed) : "—";
                case "gpu":
                    if (!GpuSelection.IsPinned(settings)) return s.GpuPercent.HasValue ? Theme.Percent(s.GpuPercent.Value) : "—";
                    SensorSample load = GpuSelection.SelectedLoad(s, settings);
                    return load == null ? "—" : Theme.Percent(load.Value);
                case "download": return s.NetworkReceiveAvailable ? Theme.Rate(s.NetworkReceiveBytes) : "—";
                case "upload": return s.NetworkSendAvailable ? Theme.Rate(s.NetworkSendBytes) : "—";
                case "diskRead": return s.DiskReadAvailable ? Theme.Rate(s.DiskReadBytes) : "—";
                case "diskWrite": return s.DiskWriteAvailable ? Theme.Rate(s.DiskWriteBytes) : "—";
                case "cpuTemp": return Temperature(s, false);
                case "gpuTemp": return Temperature(s, true, settings);
                case "uptime": return s.System == null ? "—" : Theme.Duration(s.System.UptimeSeconds);
                case "processes": return s.ProcessCount > 0 ? s.ProcessCount.ToString(CultureInfo.InvariantCulture) : "—";
                case "freeDisk":
                    if (settings == null || string.IsNullOrWhiteSpace(settings.OverlayDrive) || s.Disks == null) return "—";
                    string drive = settings.OverlayDrive.TrimEnd('\\', '/');
                    DiskSample disk = s.Disks.FirstOrDefault(x => x != null && x.Name != null && string.Equals(x.Name.TrimEnd('\\', '/'), drive, StringComparison.OrdinalIgnoreCase));
                    return disk != null && disk.Total > 0 ? Theme.Bytes(disk.Free) : "—";
                default: return "—";
            }
        }

        private static string Temperature(Snapshot s, bool gpu, Settings settings = null)
        {
            if (s.Sensors == null) return "—";
            double maximum = double.NaN;
            int bestPriority = -1;
            bool hotSpot = false;
            foreach (SensorSample sensor in s.Sensors)
            {
                if (gpu && GpuSelection.IsPinned(settings) && (!settings.EnableSensors || !GpuSelection.Matches(sensor, settings))) continue;
                if (!SensorClassification.IsTemperature(sensor, gpu)) continue;
                string name = (sensor.Name ?? "").ToLowerInvariant();
                bool isHotSpot = name.Contains("hot spot") || name.Contains("hotspot") || name.Contains("junction");
                int priority;
                if (gpu)
                {
                    if (name.Contains("memory") || name.Contains("vram") || name.Contains("vr ") || name.Contains("vrm")) continue;
                    priority = isHotSpot ? 1 : name.Contains("core") ? 4 : 2;
                }
                else priority = name.Contains("tctl") || name.Contains("package") ? 4 : name.Contains("tdie") ? 3 : 1;
                if (priority < bestPriority) continue;
                if (priority > bestPriority || double.IsNaN(maximum)) { maximum = sensor.Value; bestPriority = priority; hotSpot = isHotSpot; }
                else maximum = Math.Max(maximum, sensor.Value);
            }
            return double.IsNaN(maximum) ? "—" : (gpu && hotSpot ? "热点 " : "") + maximum.ToString("0.#", CultureInfo.InvariantCulture) + " °C";
        }
    }

    public sealed class FloatingWindow : Form
    {
        readonly Settings settings;
        readonly ContextMenuStrip menu;
        readonly ToolStripMenuItem topMostItem, lockedItem, autoSizeItem;
        string[] items = new string[0];
        Snapshot snapshot;
        List<ProcessSample> topProcesses = new List<ProcessSample>();
        bool paused, dragging, hidePressed, pointerDown, disposing, resizing;
        int resizeEdges;
        Rectangle resizeOrigin;
        Size readableMinimum;
        readonly System.Windows.Forms.Timer hoverTimer = new System.Windows.Forms.Timer { Interval = 50 };
        readonly MetricHoverState hoverState = new MetricHoverState();
        MetricDetailsWindow detailsWindow;
        string detailKey;
        Point dragStart, dragOrigin;
        Font bodyFont, valueFont, titleFont, smallFont;
        float scale = 1;
        int rowHeight, headerHeight, footerHeight, inset, labelColumnWidth;
        int processHeaderHeight, processRowHeight, contentHeight, viewportHeight, contentOffset;

        public event EventHandler OpenMainRequested;
        internal event EventHandler ReplayRequested;
        internal event Action<string, bool?> DiskActivityRequested;
        public event EventHandler ConfigureRequested;
        public event EventHandler TemperatureSupportRequested;
        public event EventHandler HideRequested;
        public event EventHandler PreferencesChanged;

        public FloatingWindow(Settings preferences)
        {
            settings = preferences ?? new Settings();
            Text = "青衡 · 桌面悬浮窗";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            menu = new ContextMenuStrip { BackColor = Theme.Surface2, ForeColor = Theme.Text };
            menu.Items.Add("打开主界面", null, delegate { Raise(OpenMainRequested); });
            menu.Items.Add("卡顿回溯…", null, delegate { Raise(ReplayRequested); });
            menu.Items.Add("磁盘程序排行…", null, delegate { ShowDiskActivity(null); });
            menu.Items.Add("配置展示…", null, delegate { Raise(ConfigureRequested); });
            var grouping = new ToolStripMenuItem("排行按同名应用合并");
            grouping.Click += delegate { settings.OverlayGroupApplications = !settings.OverlayGroupApplications; ApplySettings(); Raise(PreferencesChanged); };
            menu.Opening += delegate { grouping.Checked = settings.OverlayGroupApplications; };
            menu.Items.Add(grouping);
            menu.Items.Add("温度支持…", null, delegate { Raise(TemperatureSupportRequested); });
            menu.Items.Add(new ToolStripSeparator());
            topMostItem = new ToolStripMenuItem("始终置顶");
            topMostItem.Click += delegate { settings.OverlayTopMost = !settings.OverlayTopMost; ApplySettings(); Raise(PreferencesChanged); };
            menu.Items.Add(topMostItem);
            lockedItem = new ToolStripMenuItem("锁定悬浮窗");
            lockedItem.Click += delegate { settings.OverlayLocked = !settings.OverlayLocked; ApplySettings(); Raise(PreferencesChanged); };
            menu.Items.Add(lockedItem);
            autoSizeItem = new ToolStripMenuItem("恢复自动尺寸");
            autoSizeItem.Click += delegate { RestoreAutomaticSize(); };
            menu.Items.Add(autoSizeItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("隐藏悬浮窗", null, delegate { RequestHide(); });
            ContextMenuStrip = menu;
            menu.Opening += delegate { ResetHover(); };
            hoverTimer.Tick += delegate { TickHover(MousePosition, HoverMilliseconds()); };
            ApplySettings();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams result = base.CreateParams;
                result.ExStyle |= 0x00000080 | 0x08000000; // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                return result;
            }
        }

        public void ApplySettings()
        {
            if (IsDisposed || disposing) return;
            resizing = false; pointerDown = false; dragging = false; Capture = false;
            ResetHover();
            if (detailsWindow != null) { detailsWindow.Dispose(); detailsWindow = null; }
            using (Graphics graphics = CreateGraphics()) scale = Math.Max(0.75F, graphics.DpiX / 96F);
            int fontSize = Math.Max(9, Math.Min(14, settings.OverlayFontSize));
            DisposeFonts();
            bodyFont = Theme.Font(fontSize);
            valueFont = Theme.Font(fontSize, FontStyle.Bold);
            titleFont = Theme.Font(fontSize + 1, FontStyle.Bold);
            smallFont = Theme.Font(Math.Max(8, fontSize - 2));
            items = (settings.OverlayItems ?? new string[0]).Where(x => OverlayMetrics.Keys.Contains(x)).Distinct().ToArray();
            if (items.Length == 0 && !settings.OverlayShowTopProcesses) items = new[] { "cpu" };
            inset = Pixel(12);
            using (Graphics graphics = CreateGraphics())
            {
                int bodyLine = PaintUtil.MeasureText(graphics, "状态 Ag", valueFont).Height;
                int smallLine = PaintUtil.MeasureText(graphics, "状态 Ag", smallFont).Height;
                rowHeight = Math.Max(Pixel(23), bodyLine + Pixel(4));
                headerHeight = Math.Max(Pixel(32), PaintUtil.MeasureText(graphics, "青衡", titleFont).Height + Pixel(9));
                footerHeight = Math.Max(Pixel(24), smallLine + Pixel(5));
                processHeaderHeight = Math.Max(Pixel(26), smallLine + Pixel(7));
                processRowHeight = bodyLine + smallLine + Pixel(5);
                int labelWidth = items.Length == 0 ? 0 : items.Max(x => PaintUtil.MeasureText(graphics, MetricLabel(x), bodyFont).Width);
                labelColumnWidth = labelWidth;
                int valueWidth = new[] { "1023 MB/s", "热点 105.5 °C", "999天 23小时" }.Max(x => PaintUtil.MeasureText(graphics, x, valueFont).Width);
                readableMinimum = new Size(Math.Max(Pixel(200), inset * 2 + labelWidth + valueWidth + Pixel(8)), Math.Max(Pixel(80), headerHeight + footerHeight + rowHeight));
            }
            topProcesses = settings.OverlayShowTopProcesses ? ProcessRanking.Select(snapshot, settings.OverlayProcessSort, settings.OverlayProcessCount, settings.OverlayGroupApplications) : new List<ProcessSample>();
            UpdateContentHeight();
            ApplyWindowSize();
            Opacity = Math.Max(40, Math.Min(100, settings.OverlayOpacity)) / 100.0;
            TopMost = settings.OverlayTopMost;
            topMostItem.Checked = settings.OverlayTopMost;
            lockedItem.Checked = settings.OverlayLocked;
            autoSizeItem.Enabled = !settings.OverlayLocked;
            Cursor = Cursors.Default;
            UpdateShape();
            Point desired;
            if (settings.OverlayX == int.MinValue || settings.OverlayY == int.MinValue)
            {
                Rectangle area = Screen.PrimaryScreen == null ? Screen.FromPoint(Point.Empty).WorkingArea : Screen.PrimaryScreen.WorkingArea;
                desired = new Point(area.Right - Width - Pixel(22), area.Top + Pixel(80));
            }
            else desired = new Point(settings.OverlayX, settings.OverlayY);
            Location = ConstrainLocation(desired, Size, Screen.AllScreens.Select(x => x.WorkingArea));
            ArmHoverAtPointer();
            Invalidate();
        }

        internal void ApplySnapshotSettings(Snapshot sample, bool isPaused)
        {
            snapshot = sample;
            paused = isPaused;
            ApplySettings();
        }

        public void UpdateSnapshot(Snapshot sample, bool isPaused)
        {
            snapshot = sample;
            topProcesses = settings.OverlayShowTopProcesses ? ProcessRanking.Select(sample, settings.OverlayProcessSort, settings.OverlayProcessCount, settings.OverlayGroupApplications) : new List<ProcessSample>();
            int previousHeight = contentHeight;
            UpdateContentHeight();
            if (previousHeight != contentHeight && !pointerDown)
            {
                ApplyWindowSize();
                Location = ConstrainLocation(Location, Size, Screen.AllScreens.Select(x => x.WorkingArea));
            }
            paused = isPaused;
            if (DetailsVisible && detailKey != null) RefreshDetails(detailKey);
            Invalidate();
        }

        string MetricLabel(string key)
        {
            if (key == "freeDisk") return (settings.OverlayDrive ?? "").TrimEnd('\\') + " 剩余";
            if (key == "gpu" && GpuSelection.IsPinned(settings)) return "GPU 占用";
            return OverlayMetrics.Label(key);
        }
        void UpdateContentHeight()
        {
            contentHeight = rowHeight * items.Length + (settings.OverlayShowTopProcesses ? processHeaderHeight + processRowHeight * Math.Max(1, topProcesses.Count) : 0);
        }
        void ApplyWindowSize()
        {
            Point anchor = settings.OverlayX == int.MinValue || settings.OverlayY == int.MinValue ? Screen.PrimaryScreen.WorkingArea.Location : new Point(settings.OverlayX, settings.OverlayY);
            Rectangle work = Screen.FromPoint(anchor).WorkingArea;
            int fullHeight = headerHeight + contentHeight + footerHeight;
            Size minimum = new Size(Math.Min(readableMinimum.Width, work.Width), Math.Min(readableMinimum.Height, work.Height));
            Size maximum = new Size(Math.Max(minimum.Width, Math.Min(Pixel(900), work.Width)), Math.Max(minimum.Height, Math.Min(fullHeight, work.Height)));
            // Clear previous constraints first when the monitor or font changes.
            MinimumSize = Size.Empty; MaximumSize = Size.Empty;
            MaximumSize = maximum; MinimumSize = minimum;
            int width = settings.OverlayWidth > 0 ? Pixel(settings.OverlayWidth) : Pixel(settings.OverlayShowTopProcesses ? 245 : 220);
            int height = settings.OverlayHeight > 0 ? Pixel(settings.OverlayHeight) : fullHeight;
            ClientSize = new Size(Math.Max(minimum.Width, Math.Min(maximum.Width, width)), Math.Max(minimum.Height, Math.Min(maximum.Height, height)));
            UpdateViewport();
        }
        void UpdateViewport()
        {
            viewportHeight = Math.Max(1, Height - headerHeight - footerHeight);
            contentOffset = Math.Max(0, Math.Min(contentOffset, Math.Max(0, contentHeight - viewportHeight)));
        }
        internal void RestoreAutomaticSize()
        {
            if (settings.OverlayLocked) return;
            settings.OverlayWidth = settings.OverlayHeight = 0;
            ApplySettings(); Raise(PreferencesChanged);
        }

        // Edge flags: left=1, right=2, top=4, bottom=8. Resizing is handled
        // in the client area to preserve the overlay's no-activation behavior.
        internal int ResizeEdgeAt(Point point)
        {
            if (settings.OverlayLocked || !ClientRectangle.Contains(point)) return 0;
            int grip = Pixel(7), edges = 0;
            if (point.X < grip) edges |= 1; else if (point.X >= Width - grip) edges |= 2;
            if (point.Y < grip) edges |= 4; else if (point.Y >= Height - grip) edges |= 8;
            return edges;
        }
        internal static Rectangle ResizeRectangle(Rectangle origin, Point delta, int edges, Size minimum, Size maximum, Rectangle work)
        {
            int left = origin.Left, top = origin.Top, right = origin.Right, bottom = origin.Bottom;
            int minWidth = Math.Min(minimum.Width, work.Width), minHeight = Math.Min(minimum.Height, work.Height);
            int maxWidth = Math.Min(maximum.Width, work.Width), maxHeight = Math.Min(maximum.Height, work.Height);
            if ((edges & 1) != 0) left = Math.Max(work.Left, Math.Min(right - minWidth, Math.Max(right - maxWidth, origin.Left + delta.X)));
            if ((edges & 2) != 0) right = Math.Min(work.Right, Math.Max(left + minWidth, Math.Min(left + maxWidth, origin.Right + delta.X)));
            if ((edges & 4) != 0) top = Math.Max(work.Top, Math.Min(bottom - minHeight, Math.Max(bottom - maxHeight, origin.Top + delta.Y)));
            if ((edges & 8) != 0) bottom = Math.Min(work.Bottom, Math.Max(top + minHeight, Math.Min(top + maxHeight, origin.Bottom + delta.Y)));
            return Rectangle.FromLTRB(left, top, right, bottom);
        }
        static Cursor ResizeCursor(int edges)
        {
            if (edges == 5 || edges == 10) return Cursors.SizeNWSE;
            if (edges == 6 || edges == 9) return Cursors.SizeNESW;
            return (edges & 3) != 0 ? Cursors.SizeWE : Cursors.SizeNS;
        }
        internal bool BeginResize(Point clientPoint, Point screenPoint)
        {
            int edges = ResizeEdgeAt(clientPoint);
            if (edges == 0) return false;
            ResetHover(); resizing = true; pointerDown = true; dragging = false;
            resizeEdges = edges; resizeOrigin = Bounds; dragStart = screenPoint; Capture = true;
            Cursor = ResizeCursor(edges); return true;
        }
        internal void ContinueResize(Point screenPoint)
        {
            if (!resizing || settings.OverlayLocked) return;
            Rectangle work = Screen.FromRectangle(resizeOrigin).WorkingArea;
            Bounds = ResizeRectangle(resizeOrigin, new Point(screenPoint.X - dragStart.X, screenPoint.Y - dragStart.Y), resizeEdges, MinimumSize, MaximumSize, work);
        }
        internal void FinishResize()
        {
            if (!resizing) return;
            bool changed = Bounds != resizeOrigin; int edges = resizeEdges;
            resizing = false; pointerDown = false; resizeEdges = 0; Capture = false; Cursor = Cursors.Default;
            if (!changed) return;
            if ((edges & 3) != 0) settings.OverlayWidth = (int)Math.Round(Width / scale);
            if ((edges & 12) != 0) settings.OverlayHeight = (int)Math.Round(Height / scale);
            SavePosition();
        }

        internal bool DetailsVisible { get { return detailsWindow != null && !detailsWindow.IsDisposed && detailsWindow.Visible; } }
        internal string DetailKey { get { return detailKey; } }
        internal MetricDetailsWindow DetailWindow { get { return detailsWindow; } }

        internal string MetricAt(Point point)
        {
            if (point.X < 0 || point.X >= Width || point.Y < headerHeight || point.Y >= headerHeight + viewportHeight || ResizeEdgeAt(point) != 0) return null;
            int index = (point.Y - headerHeight + contentOffset) / Math.Max(1, rowHeight);
            return index >= 0 && index < items.Length ? items[index] : null;
        }

        internal void TickHover(Point screenPoint, long nowMilliseconds)
        {
            if (IsDisposed || disposing) return;
            bool enabled = Visible && !settings.OverlayLocked && !dragging && !resizing && !menu.Visible;
            Point client = PointToClient(screenPoint);
            string candidate = enabled && Bounds.Contains(screenPoint) && ResizeEdgeAt(client) == 0 ? MetricAt(client) : null;
            bool insideDetails = DetailsVisible && detailsWindow.Bounds.Contains(screenPoint);
            string visible = hoverState.Update(candidate, insideDetails, enabled, pointerDown, nowMilliseconds);
            if (visible == null)
            {
                if (candidate == null) hoverTimer.Stop();
                if (detailsWindow != null && !detailsWindow.IsDisposed) detailsWindow.Hide();
                if (detailKey != null) Invalidate();
                detailKey = null;
                return;
            }
            if (!DetailsVisible || detailKey != visible)
            {
                detailKey = visible;
                Invalidate();
                RefreshDetails(visible);
                if (detailKey == visible && detailsWindow != null && !detailsWindow.Visible) detailsWindow.Show(this);
            }
        }

        private void ShowDiskActivity(string drive)
        {
            bool? write = drive == null ? (bool?)null : detailKey == "diskWrite";
            ResetHover();
            var handler = DiskActivityRequested;
            if (handler != null) handler(drive, write);
        }

        private void RefreshDetails(string key)
        {
            if (!Visible || settings.OverlayLocked || dragging || resizing || !items.Contains(key)) { ResetHover(); return; }
            if (detailsWindow == null || detailsWindow.IsDisposed)
            {
                detailsWindow = new MetricDetailsWindow(settings.OverlayFontSize);
                detailsWindow.VolumeClicked += ShowDiskActivity;
            }
            Rectangle work = Screen.FromControl(this).WorkingArea;
            detailsWindow.TopMost = TopMost;
            detailsWindow.SetContent(MetricDetails.Build(key, snapshot, settings, paused), work);
            int index = Array.IndexOf(items, key);
            Rectangle row = new Rectangle(0, headerHeight + index * rowHeight - contentOffset, Width, rowHeight);
            row.Intersect(new Rectangle(0, headerHeight, Width, viewportHeight));
            if (row.Height <= 0) { ResetHover(); return; }
            detailsWindow.Location = MetricDetails.Place(RectangleToScreen(row), detailsWindow.Size, work, Pixel(10));
        }

        private void ResetHover()
        {
            if (hoverTimer != null) hoverTimer.Stop();
            if (detailKey != null && !IsDisposed && !disposing) Invalidate();
            hoverState.Reset(); detailKey = null;
            if (detailsWindow != null && !detailsWindow.IsDisposed) detailsWindow.Hide();
        }

        void ArmHoverAtPointer()
        {
            if (Visible && !disposing && !settings.OverlayLocked && !pointerDown && MetricAt(PointToClient(MousePosition)) != null)
                hoverTimer.Start();
        }

        private static long HoverMilliseconds() { return (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency)); }

        public static Point ConstrainLocation(Point desired, Size size, IEnumerable<Rectangle> workingAreas)
        {
            Rectangle[] areas = (workingAreas ?? Enumerable.Empty<Rectangle>()).Where(x => x.Width > 0 && x.Height > 0).ToArray();
            if (areas.Length == 0) return Point.Empty;
            Rectangle best = areas[0];
            double bestDistance = double.MaxValue;
            foreach (Rectangle area in areas)
            {
                int x = Math.Max(area.Left, Math.Min(desired.X, area.Left + Math.Max(0, area.Width - Math.Max(0, size.Width))));
                int y = Math.Max(area.Top, Math.Min(desired.Y, area.Top + Math.Max(0, area.Height - Math.Max(0, size.Height))));
                double dx = (double)x - desired.X, dy = (double)y - desired.Y;
                double distance = dx * dx + dy * dy;
                if (distance < bestDistance) { bestDistance = distance; best = area; }
            }
            return new Point(Math.Max(best.Left, Math.Min(desired.X, best.Left + Math.Max(0, best.Width - Math.Max(0, size.Width)))),
                Math.Max(best.Top, Math.Min(desired.Y, best.Top + Math.Max(0, best.Height - Math.Max(0, size.Height)))));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            PaintUtil.Prepare(g);
            g.Clear(Theme.Surface);
            using (GraphicsPath path = PaintUtil.RoundedRectangle(new RectangleF(.5F, .5F, Width - 1, Height - 1), Pixel(12)))
            using (Pen border = new Pen(Theme.Border))
            using (Pen separator = new Pen(Theme.Border))
            using (SolidBrush dot = new SolidBrush(paused ? Theme.Orange : Theme.Accent))
            {
                g.DrawPath(border, path);
                g.FillEllipse(dot, inset, (headerHeight - Pixel(6)) / 2, Pixel(6), Pixel(6));
                PaintUtil.Text(g, "青衡", titleFont, Theme.Text, new Rectangle(inset + Pixel(13), 0, Pixel(55), headerHeight), ContentAlignment.MiddleLeft);
                string time = paused ? "已暂停" : snapshot == null ? "等待采样" : snapshot.Time.ToString("HH:mm:ss");
                PaintUtil.Text(g, time, smallFont, paused ? Theme.Orange : Theme.Muted, new Rectangle(Width - Pixel(114), 0, Pixel(76), headerHeight), ContentAlignment.MiddleRight);
                Rectangle hide = HideBounds;
                PaintUtil.Text(g, "×", titleFont, Theme.Muted, hide, ContentAlignment.MiddleCenter);
                g.DrawLine(separator, inset, headerHeight - Pixel(1), Width - inset, headerHeight - Pixel(1));
                GraphicsState state = g.Save();
                g.SetClip(new Rectangle(0, headerHeight, Width, viewportHeight));
                g.TranslateTransform(0, -contentOffset);
                int valueLeft = inset + labelColumnWidth + Pixel(8);
                for (int i = 0; i < items.Length; i++)
                {
                    int y = headerHeight + i * rowHeight;
                    if (items[i] == detailKey)
                        using (SolidBrush hover = new SolidBrush(Theme.Surface2))
                            g.FillRectangle(hover, inset - Pixel(5), y + Pixel(2), Width - inset * 2 + Pixel(10), rowHeight - Pixel(4));
                    PaintUtil.Text(g, MetricLabel(items[i]), bodyFont, Theme.Muted, new Rectangle(inset, y, labelColumnWidth, rowHeight), ContentAlignment.MiddleLeft);
                    string value = items[i] == "cpuTemp" || items[i] == "gpuTemp"
                        ? TemperatureStatus.Display(items[i], snapshot, settings)
                        : OverlayMetrics.Value(items[i], snapshot, settings);
                    Rectangle valueBounds = new Rectangle(valueLeft, y, Width - valueLeft - inset, rowHeight);
                    Size required = PaintUtil.MeasureText(g, value, valueFont);
                    float fitted = required.Width <= valueBounds.Width && required.Height <= valueBounds.Height ? valueFont.Size : PaintUtil.FitFont(g, value, valueFont.FontFamily.Name, valueFont.Style, valueFont.Size, 8, valueBounds.Size);
                    if (fitted < valueFont.Size - .05F)
                        using (Font font = new Font(valueFont.FontFamily, fitted, valueFont.Style)) PaintUtil.Text(g, value, font, MetricColor(items[i]), valueBounds, ContentAlignment.MiddleRight);
                    else PaintUtil.Text(g, value, valueFont, MetricColor(items[i]), valueBounds, ContentAlignment.MiddleRight);
                }
                if (settings.OverlayShowTopProcesses)
                {
                    int y = headerHeight + items.Length * rowHeight;
                    g.DrawLine(separator, inset, y + Pixel(3), Width - inset, y + Pixel(3));
                    PaintUtil.Text(g, (settings.OverlayGroupApplications ? "应用合计" : "高占用程序") + "  ·  " + (settings.OverlayProcessSort == "memory" ? "内存优先" : "CPU 优先"), smallFont, Theme.Muted, new Rectangle(inset, y + Pixel(4), Width - inset * 2, processHeaderHeight - Pixel(4)), ContentAlignment.MiddleLeft);
                    y += processHeaderHeight;
                    if (topProcesses.Count == 0)
                        PaintUtil.Text(g, snapshot == null || snapshot.CpuWarmingUp ? "等待进程采样…" : "暂无有效进程样本", bodyFont, Theme.Muted, new Rectangle(inset, y, Width - inset * 2, processRowHeight), ContentAlignment.MiddleLeft);
                    for (int i = 0; i < topProcesses.Count; i++)
                    {
                        ProcessSample process = topProcesses[i];
                        int top = y + i * processRowHeight;
                        int line = (int)Math.Ceiling(bodyFont.GetHeight(g)) + Pixel(3);
                        string suffix = process.GroupSize > 0 ? process.GroupSize + " 个进程" : process.Id.ToString();
                        PaintUtil.Text(g, (i + 1) + ". " + process.Name + "  ·  " + suffix, bodyFont, Theme.Text, new Rectangle(inset, top, Width - inset * 2, line), ContentAlignment.MiddleLeft);
                        string cpu = ProcessRanking.CpuText(process);
                        string memory = ProcessRanking.MemoryText(process);
                        PaintUtil.Text(g, "CPU " + cpu + "   ·   内存 " + memory, smallFont, Theme.Accent, new Rectangle(inset + Pixel(10), top + line, Width - inset * 2 - Pixel(10), processRowHeight - line), ContentAlignment.MiddleLeft);
                    }
                }
                g.Restore(state);
                if (contentHeight > viewportHeight)
                {
                    float scrollHeight = Math.Max(Pixel(18), viewportHeight * viewportHeight / (float)contentHeight);
                    float scrollTop = headerHeight + (viewportHeight - scrollHeight) * contentOffset / Math.Max(1f, contentHeight - viewportHeight);
                    using (var scroll = new SolidBrush(Theme.Muted)) g.FillRectangle(scroll, Width - Pixel(5), scrollTop, Pixel(2), scrollHeight);
                }
                PaintUtil.Text(g, settings.OverlayLocked ? "已锁定 · 右键解锁" : contentHeight > viewportHeight ? "滚轮更多 · 拖边缩放" : "悬停详情 · 拖边缩放", smallFont, Theme.Muted,
                    new Rectangle(inset, Height - footerHeight, Width - inset * 2 - Pixel(12), footerHeight), ContentAlignment.MiddleLeft);
                if (!settings.OverlayLocked)
                    using (Pen grip = new Pen(Theme.Muted))
                        for (int n = 0; n < 2; n++) g.DrawLine(grip, Width - Pixel(7 + n * 4), Height - Pixel(5), Width - Pixel(5), Height - Pixel(7 + n * 4));
            }
            base.OnPaint(e);
        }

        private Color MetricColor(string key)
        {
            if (key == "download" || key == "diskRead") return Theme.Blue;
            if (key == "upload" || key == "diskWrite") return Theme.Orange;
            if (key == "cpuTemp" || key == "gpuTemp") return Theme.Orange;
            return Theme.Accent;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            pointerDown = true;
            ResetHover();
            hidePressed = HideBounds.Contains(e.Location);
            if (hidePressed || settings.OverlayLocked || e.Clicks > 1) return;
            if (BeginResize(e.Location, MousePosition)) return;
            dragStart = MousePosition;
            dragOrigin = Location;
            Capture = true;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ResetHover();
            if (contentHeight <= viewportHeight) { ArmHoverAtPointer(); return; }
            contentOffset = Math.Max(0, Math.Min(contentHeight - viewportHeight, contentOffset - e.Delta / 120 * rowHeight * 2));
            ArmHoverAtPointer();
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point cursor = MousePosition;
            if (resizing) { ContinueResize(cursor); return; }
            if (pointerDown && Capture && !settings.OverlayLocked && !hidePressed)
            {
                if (!dragging)
                {
                    Size threshold = SystemInformation.DragSize;
                    Rectangle deadZone = new Rectangle(dragStart.X - threshold.Width / 2, dragStart.Y - threshold.Height / 2, threshold.Width, threshold.Height);
                    if (deadZone.Contains(cursor)) return;
                    dragging = true; ResetHover();
                }
                Cursor = Cursors.SizeAll;
                Location = ConstrainLocation(new Point(dragOrigin.X + cursor.X - dragStart.X, dragOrigin.Y + cursor.Y - dragStart.Y), Size, Screen.AllScreens.Select(x => x.WorkingArea));
                return;
            }
            int edges = ResizeEdgeAt(e.Location);
            Cursor = edges != 0 ? ResizeCursor(edges) : HideBounds.Contains(e.Location) ? Cursors.Hand : !settings.OverlayLocked && MetricAt(e.Location) == null ? Cursors.SizeAll : Cursors.Default;
            TickHover(cursor, HoverMilliseconds());
            ArmHoverAtPointer();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (resizing) { FinishResize(); return; }
            bool moved = dragging && Location != dragOrigin;
            dragging = false; pointerDown = false;
            Capture = false;
            if (moved) SavePosition();
            if (hidePressed && HideBounds.Contains(e.Location)) RequestHide();
            hidePressed = false;
            ArmHoverAtPointer();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) { if (resizing) FinishResize(); pointerDown = false; dragging = false; }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (hoverTimer == null || settings == null || disposing) return;
            if (!Visible)
            {
                pointerDown = false; dragging = false; resizing = false; resizeEdges = 0; Capture = false; Cursor = Cursors.Default;
                hoverTimer.Stop(); ResetHover();
            }
            else ArmHoverAtPointer();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && !HideBounds.Contains(e.Location) && ResizeEdgeAt(e.Location) == 0) Raise(OpenMainRequested);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            ResetHover();
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; RequestHide(); }
            base.OnFormClosing(e);
        }

        protected override void WndProc(ref Message m)
        {
            int message = m.Msg;
            base.WndProc(ref m);
            if ((message == 0x007E || message == 0x001A) && IsHandleCreated && !IsDisposed)
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed) return;
                    ResetHover();
                    ApplyWindowSize();
                    Point visible = ConstrainLocation(Location, Size, Screen.AllScreens.Select(x => x.WorkingArea));
                    if (visible != Location) { Location = visible; SavePosition(); }
                });
            if (message == 0x02E0 && IsHandleCreated && !IsDisposed) ApplySettings();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (headerHeight <= 0 || disposing) return;
            UpdateViewport(); ResetHover(); UpdateShape(); Invalidate();
        }

        private int Pixel(int value) { return Math.Max(1, (int)Math.Round(value * scale)); }
        private Rectangle HideBounds { get { return new Rectangle(Width - Pixel(32), Math.Max(Pixel(3), (headerHeight - Pixel(24)) / 2), Pixel(24), Pixel(24)); } }
        private void UpdateShape()
        {
            using (GraphicsPath shape = PaintUtil.RoundedRectangle(new RectangleF(0, 0, Width, Height), Pixel(12)))
            {
                Region old = Region;
                Region = new Region(shape);
                if (old != null) old.Dispose();
            }
        }
        private void SavePosition()
        {
            settings.OverlayX = Left;
            settings.OverlayY = Top;
            Raise(PreferencesChanged);
        }
        private void RequestHide() { ResetHover(); Hide(); Raise(HideRequested); }
        private void Raise(EventHandler handler) { if (handler != null) handler(this, EventArgs.Empty); }
        private void DisposeFonts()
        {
            if (bodyFont != null) bodyFont.Dispose();
            if (valueFont != null) valueFont.Dispose();
            if (titleFont != null) titleFont.Dispose();
            if (smallFont != null) smallFont.Dispose();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                this.disposing = true;
                resizing = false; dragging = false; pointerDown = false; Capture = false;
                hoverTimer.Stop(); hoverTimer.Dispose();
                if (detailsWindow != null) { detailsWindow.Dispose(); detailsWindow = null; }
                menu.Dispose(); DisposeFonts();
            }
            base.Dispose(disposing);
        }
    }
}
