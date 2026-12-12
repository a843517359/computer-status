using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace QingMonitor
{
    public sealed class MetricDetailRow
    {
        public string Name, Primary, Secondary;
        internal string Volume;
    }

    public sealed class MetricDetailsContent
    {
        public string Key, Title, Summary, Status, Note, PrimaryHeading, SecondaryHeading;
        public List<MetricDetailRow> Rows = new List<MetricDetailRow>();
        internal bool IsVolumeTable { get { return Key == "diskRead" || Key == "diskWrite"; } }
    }

    /// <summary>Ranks only genuine per-process network samples, independently by direction.</summary>
    public static class NetworkRanking
    {
        public static List<ProcessNetworkSample> Select(Snapshot snapshot, bool upload, int count)
        {
            var result = new List<ProcessNetworkSample>();
            if (snapshot == null || !snapshot.ProcessNetworkAvailable || !snapshot.ProcessNetworkWarmedUp || snapshot.ProcessNetworks == null) return result;
            foreach (ProcessNetworkSample item in snapshot.ProcessNetworks)
            {
                if (item == null || item.Id <= 0 || String.IsNullOrWhiteSpace(item.Name)) continue;
                double primary = upload ? item.SendBytes : item.ReceiveBytes;
                if (!PaintUtil.IsFinite(primary) || primary <= 0) continue;
                result.Add(item);
            }
            result.Sort(delegate(ProcessNetworkSample left, ProcessNetworkSample right)
            {
                int order = (upload ? right.SendBytes : right.ReceiveBytes).CompareTo(upload ? left.SendBytes : left.ReceiveBytes);
                if (order == 0) order = Secondary(right, upload).CompareTo(Secondary(left, upload));
                return order == 0 ? left.Id.CompareTo(right.Id) : order;
            });
            int limit = Math.Max(1, Math.Min(5, count));
            if (result.Count > limit) result.RemoveRange(limit, result.Count - limit);
            return result;
        }

        private static double Secondary(ProcessNetworkSample sample, bool upload)
        {
            double value = upload ? sample.ReceiveBytes : sample.SendBytes;
            return PaintUtil.IsFinite(value) && value >= 0 ? value : -1;
        }
    }

    /// <summary>Deterministic hover timing shared by the real pointer timer and regression tests.</summary>
    public sealed class MetricHoverState
    {
        private string candidate;
        private long candidateSince;
        private long? outsideSince;
        public string VisibleKey { get; private set; }

        public string Update(string metricKey, bool pointerInDetails, bool enabled, bool pointerPressed, long nowMilliseconds)
        {
            if (!enabled || pointerPressed) { Reset(); return null; }
            if (pointerInDetails && VisibleKey != null)
            {
                candidate = VisibleKey; candidateSince = nowMilliseconds; outsideSince = null;
                return VisibleKey;
            }
            if (!String.IsNullOrEmpty(metricKey))
            {
                outsideSince = null;
                if (candidate != metricKey)
                {
                    candidate = metricKey; candidateSince = nowMilliseconds;
                    if (VisibleKey != metricKey) VisibleKey = null;
                }
                if (VisibleKey == metricKey || nowMilliseconds - candidateSince >= 350) VisibleKey = metricKey;
            }
            else
            {
                candidate = null;
                if (VisibleKey != null)
                {
                    if (!outsideSince.HasValue) outsideSince = nowMilliseconds;
                    if (nowMilliseconds - outsideSince.Value >= 250) { VisibleKey = null; outsideSince = null; }
                }
            }
            return VisibleKey;
        }

        public void Reset() { candidate = null; VisibleKey = null; candidateSince = 0; outsideSince = null; }
    }

    public static class MetricDetails
    {
        public static MetricDetailsContent Build(string key, Snapshot snapshot, Settings settings, bool paused)
        {
            var result = new MetricDetailsContent
            {
                Key = key, Title = OverlayMetrics.Label(key) + "详情",
                Summary = OverlayMetrics.Value(key, snapshot, settings),
                Status = paused ? "采样已暂停 · 以下为最后一次数据" : "",
                Note = "与主悬浮窗共用采样，鼠标离开后自动收起。"
            };
            if (key == "cpuTemp" || key == "gpuTemp")
            {
                bool gpu = key == "gpuTemp";
                TemperatureState state = TemperatureStatus.Resolve(gpu, snapshot, settings, result.Summary);
                if (state != TemperatureState.Available)
                {
                    result.Summary = TemperatureStatus.Caption(state);
                    AddStatus(result, TemperatureStatus.Explain(state, gpu, settings) + " 右键悬浮窗可打开“温度支持”。");
                    if (state == TemperatureState.Disabled || state == TemperatureState.Waiting)
                    {
                        result.Note = paused ? "继续监测后会刷新温度。" : "取得有效读数后会自动更新。";
                        return result;
                    }
                }
            }
            if (snapshot == null) { result.Status = "正在等待首次采样…"; return result; }
            switch (key)
            {
                case "download": case "upload":
                    bool upload = key == "upload";
                    result.Title = upload ? "网络上传 · 程序排行" : "网络下载 · 程序排行";
                    result.Summary = "总下载 " + OverlayMetrics.Value("download", snapshot, settings) + "   ·   总上传 " + OverlayMetrics.Value("upload", snapshot, settings);
                    result.PrimaryHeading = upload ? "上传" : "下载"; result.SecondaryHeading = upload ? "下载" : "上传";
                    result.Note = "按采样间隔统计 TCP / UDP 流量；进程统计与网卡总速率口径可能不同。";
                    if (!snapshot.ProcessNetworkAvailable)
                        AddStatus(result, snapshot.ProcessNetworkStatus ?? "按程序的网络流量暂不可用；请以管理员模式运行青衡。");
                    else if (!snapshot.ProcessNetworkWarmedUp) AddStatus(result, "正在建立程序网络速率基线，请等待下一次采样。" );
                    else
                    {
                        foreach (ProcessNetworkSample process in NetworkRanking.Select(snapshot, upload, 5))
                            result.Rows.Add(new MetricDetailRow { Name = ProcessName(process.Name, process.Id), Primary = Theme.Rate(upload ? process.SendBytes : process.ReceiveBytes), Secondary = Theme.Rate(upload ? process.ReceiveBytes : process.SendBytes) });
                        if (result.Rows.Count == 0) AddStatus(result, upload ? "当前采样没有可归属的上传流量。" : "当前采样没有可归属的下载流量。" );
                        if (!String.IsNullOrWhiteSpace(snapshot.ProcessNetworkStatus)) AddStatus(result, snapshot.ProcessNetworkStatus);
                    }
                    break;
                case "cpu": case "memory": case "memoryUsed": case "processes":
                    bool memory = key == "memory" || key == "memoryUsed";
                    result.Title = memory ? "内存占用 · 程序排行" : key == "processes" ? "当前进程 · CPU 排行" : "CPU 占用 · 程序排行";
                    result.PrimaryHeading = memory ? "内存" : "CPU"; result.SecondaryHeading = memory ? "CPU" : "内存";
                    bool grouped = settings != null && settings.OverlayGroupApplications;
                    if (grouped) result.Title = memory ? "内存占用 · 应用合计" : "CPU 占用 · 应用合计";
                    foreach (ProcessSample process in ProcessRanking.Select(snapshot, memory ? "memory" : "cpu", 5, grouped))
                    {
                        string cpu = ProcessRanking.CpuText(process), ram = ProcessRanking.MemoryText(process);
                        string label = grouped ? process.Name + "  ·  " + process.GroupSize + " 个进程" : ProcessName(process.Name, process.Id);
                        result.Rows.Add(new MetricDetailRow { Name = label, Primary = memory ? ram : cpu, Secondary = memory ? cpu : ram });
                    }
                    if (result.Rows.Count == 0) AddStatus(result, "等待有效进程样本；CPU 速率需先建立采样基线。" );
                    result.Note = memory ? "内存为进程工作集；共享页面可能在多个进程中重复计入。" : "CPU 使用率按整台电脑的逻辑处理器数量归一化。";
                    if (grouped) result.Note = "按进程名合计，≥ 表示仅读到部分进程。共享内存可能重复计入。";
                    break;
                case "cpuTemp": case "gpuTemp":
                    bool gpu = key == "gpuTemp";
                    result.Title = gpu ? "GPU 温度 · 传感器" : "CPU 温度 · 传感器";
                    var candidates = gpu ? GpuSelection.Sensors(snapshot, settings) : snapshot.Sensors ?? new List<SensorSample>();
                    foreach (SensorSample sensor in candidates.Where(x => SensorClassification.IsTemperature(x, gpu)).OrderByDescending(x => x.Value).Take(5))
                        result.Rows.Add(new MetricDetailRow { Name = sensor.Name, Primary = sensor.Value.ToString("0.#", CultureInfo.InvariantCulture) + " °C", Secondary = HardwareName(sensor.Hardware) });
                    result.Note = gpu ? "主指标优先 GPU 核心；热点、显存与供电温度在此分别显示。" : "主指标优先封装 / Tctl；以下为同一采样中的实际温度传感器。";
                    if (gpu && GpuSelection.IsPinned(settings)) result.Note = GpuSelection.Model(settings) + "\n" + result.Note;
                    break;
                case "gpu":
                    bool pinned = GpuSelection.IsPinned(settings);
                    SensorSample load = GpuSelection.SelectedLoad(snapshot, settings);
                    result.Title = pinned ? "GPU · 所选显卡" : "GPU · 全部显卡";
                    foreach (SensorSample sensor in GpuSelection.Sensors(snapshot, settings)
                        .Where(x => PaintUtil.IsFinite(x.Value) && (x.Type == "Load" || x.Type == "Temperature" || x.Type == "Power"))
                        .OrderBy(x => x == load ? 0 : x.Type == "Temperature" ? 1 : x.Type == "Load" ? 2 : 3).Take(5))
                        result.Rows.Add(new MetricDetailRow { Name = sensor.Name, Primary = sensor.Value.ToString("0.#", CultureInfo.InvariantCulture) + " " + sensor.Unit, Secondary = HardwareName(sensor.Hardware) });
                    if (pinned)
                    {
                        result.Note = GpuSelection.Model(settings) + "\n固定显卡优先显示本卡核心负载，缺失时取本卡 D3D 引擎峰值。";
                        if (load == null) AddStatus(result, settings.EnableSensors ? "暂未取得所选显卡的负载，请等待硬件采样或检查显卡选择。" : "请在“设置与记录”开启内置硬件温度采集。");
                    }
                    else
                    {
                        if (result.Rows.Count == 0) AddStatus(result, "暂无可用的 GPU 硬件传感器。主指标使用系统 GPU 引擎计数器。");
                        result.Note = "显示全部显卡中最忙的引擎。可在悬浮窗设置中选择一张显卡，查看它的负载和温度。";
                    }
                    break;
                case "diskRead": case "diskWrite":
                    BuildVolumeRates(result, snapshot, settings);
                    break;
                case "freeDisk":
                    result.Title = "本地磁盘 · 剩余空间";
                    result.PrimaryHeading = "可用"; result.SecondaryHeading = "已用";
                    string selected = settings == null ? "" : settings.OverlayDrive;
                    foreach (DiskSample disk in (snapshot.Disks ?? new List<DiskSample>()).Where(x => x != null && x.Total > 0).OrderBy(x => String.Equals(x.Name, selected, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(x => x.Name).Take(5))
                        result.Rows.Add(new MetricDetailRow { Name = disk.Name + (String.IsNullOrWhiteSpace(disk.Label) ? "" : "  " + disk.Label), Primary = Theme.Bytes(disk.Free), Secondary = Theme.Percent(disk.UsedPercent) });
                    if (result.Rows.Count == 0) AddStatus(result, "暂无可用的本地卷空间数据。" );
                    result.Note = "悬停在“磁盘读取”或“磁盘写入”可查看各盘速率。";
                    break;
                case "uptime":
                    result.Title = "电脑 · 运行概况";
                    SystemDetails system = snapshot.System ?? new SystemDetails();
                    result.Rows.Add(new MetricDetailRow { Name = "设备名称", Primary = system.MachineName ?? "—" });
                    result.Rows.Add(new MetricDetailRow { Name = "开机时间", Primary = system.BootTime ?? "—" });
                    result.Rows.Add(new MetricDetailRow { Name = "运行进程", Primary = snapshot.ProcessCount + " 个" });
                    result.Rows.Add(new MetricDetailRow { Name = "物理内存", Primary = snapshot.MemoryReadingAvailable ? Theme.Bytes(snapshot.MemoryTotal) : "—" });
                    result.Note = "开机时长由 Windows 运行时间提供。";
                    break;
                default: AddStatus(result, "该指标尚无额外详情。" ); break;
            }
            return result;
        }

        private static void BuildVolumeRates(MetricDetailsContent result, Snapshot snapshot, Settings settings)
        {
            bool write = result.Key == "diskWrite";
            result.Title = "磁盘读写 · 本地卷";
            result.Summary = "整机读取 " + OverlayMetrics.Value("diskRead", snapshot, settings)
                + "   ·   写入 " + OverlayMetrics.Value("diskWrite", snapshot, settings);
            result.PrimaryHeading = write ? "读取" : "读取 ↓";
            result.SecondaryHeading = write ? "写入 ↓" : "写入";
            result.Note = "";
            var disks = (snapshot.Disks ?? new List<DiskSample>()).Where(d => d != null)
                .OrderByDescending(d => write ? d.WriteBytesPerSecond : d.ReadBytesPerSecond)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase);
            foreach (DiskSample disk in disks)
                result.Rows.Add(new MetricDetailRow {
                    Volume = disk.Name, Name = disk.Name + (String.IsNullOrWhiteSpace(disk.Label) ? "" : "  " + disk.Label),
                    Primary = Theme.VolumeRate(disk, false), Secondary = Theme.VolumeRate(disk, true)
                });
            if (result.Rows.Count == 0) AddStatus(result, "暂无可用的本地卷。");
            else if (result.Rows.Any(r => r.Primary == "—" || r.Secondary == "—"))
                AddStatus(result, "— 表示系统暂未返回该项速率。");
        }

        public static Point Place(Rectangle anchor, Size popup, Rectangle workingArea, int gap)
        {
            gap = Math.Max(0, gap);
            int x = anchor.Right + gap;
            if ((long)x + popup.Width > workingArea.Right) x = anchor.Left - gap - popup.Width;
            int y = anchor.Top - Math.Max(0, popup.Height / 5);
            x = Math.Max(workingArea.Left, Math.Min(x, workingArea.Right - Math.Max(0, popup.Width)));
            y = Math.Max(workingArea.Top, Math.Min(y, workingArea.Bottom - Math.Max(0, popup.Height)));
            return new Point(x, y);
        }

        private static string ProcessName(string name, int pid) { return name + "  ·  PID " + pid; }
        private static void AddStatus(MetricDetailsContent content, string message)
        {
            if (!String.IsNullOrWhiteSpace(message)) content.Status = String.IsNullOrWhiteSpace(content.Status) ? message : content.Status + "\n" + message;
        }
        private static string HardwareName(string hardware)
        {
            string name = hardware ?? "";
            int end = name.LastIndexOf(']');
            return end >= 0 && end + 1 < name.Length ? name.Substring(end + 1).Trim() : name;
        }
    }

    public sealed class MetricDetailsWindow : Form
    {
        private MetricDetailsContent content = new MetricDetailsContent();
        private readonly Font headingFont, bodyFont, smallFont;
        private float scale = 1F;
        private int inset, headingHeight, summaryHeight, statusHeight, rowHeight, noteHeight;
        private int firstRow, visibleRows;
        internal event Action<string> VolumeClicked;
        private string pressedVolume;

        public MetricDetailsWindow(int fontSize)
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Surface; ForeColor = Theme.Text; Opacity = .96;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            int size = Math.Max(9, Math.Min(12, fontSize));
            headingFont = Theme.Font(size + 1, FontStyle.Bold); bodyFont = Theme.Font(size);
            smallFont = Theme.Font(Math.Max(8, size - 1));
            Text = "青衡 · 指标详情";
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams value = base.CreateParams; value.ExStyle |= 0x00000080 | 0x08000000; return value; }
        }

        public void SetContent(MetricDetailsContent value, Rectangle workingArea)
        {
            if (!Visible || value == null || content.Key != value.Key) firstRow = 0;
            content = value ?? new MetricDetailsContent();
            using (Graphics graphics = CreateGraphics())
            {
                scale = Math.Max(.75F, graphics.DpiX / 96F); inset = Pixel(18);
                int width = Math.Min(Pixel(410), Math.Max(160, workingArea.Width - Pixel(16)));
                int inner = Math.Max(1, width - inset * 2);
                headingHeight = Math.Max(Pixel(24), MeasureLine(graphics, headingFont) + Pixel(2));
                summaryHeight = Math.Max(Pixel(24), MeasureLine(graphics, smallFont) + Pixel(5));
                statusHeight = String.IsNullOrWhiteSpace(content.Status) ? 0 : MeasureWrap(graphics, content.Status, smallFont, inner) + Pixel(10);
                int maxHeight = Math.Max(120, workingArea.Height - Pixel(16));
                int height = inset * 2 + headingHeight + summaryHeight + Pixel(10) + statusHeight;
                if (content.IsVolumeTable)
                {
                    rowHeight = Math.Max(Pixel(29), MeasureLine(graphics, bodyFont) + Pixel(8));
                    visibleRows = content.Rows.Count;
                    if (visibleRows > 0) height += rowHeight * 2; // Heading and click/scroll hint.
                    if (height + visibleRows * rowHeight > maxHeight && visibleRows > 1)
                    {
                        visibleRows = Math.Max(1, (maxHeight - height) / rowHeight);
                    }
                    firstRow = Math.Min(firstRow, content.Rows.Count - visibleRows);
                    height += visibleRows * rowHeight;
                }
                else
                {
                    rowHeight = MeasureLine(graphics, bodyFont) + MeasureLine(graphics, smallFont) + Pixel(12);
                    noteHeight = MeasureWrap(graphics, content.Note ?? "", smallFont, inner) + Pixel(7);
                    height += rowHeight * content.Rows.Count + Pixel(8) + noteHeight;
                }
                ClientSize = new Size(width, Math.Min(height, maxHeight));
            }
            using (GraphicsPath path = PaintUtil.RoundedRectangle(new RectangleF(0, 0, Width, Height), Pixel(12)))
            {
                Region previous = Region; Region = new Region(path); if (previous != null) previous.Dispose();
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; PaintUtil.Prepare(g); g.Clear(Theme.Surface);
            using (GraphicsPath path = PaintUtil.RoundedRectangle(new RectangleF(.5F, .5F, Width - 1, Height - 1), Pixel(12)))
            using (Pen border = new Pen(Theme.Border)) g.DrawPath(border, path);
            int inner = Math.Max(1, Width - inset * 2), y = inset;
            PaintUtil.Text(g, content.Title, headingFont, Theme.Text, new Rectangle(inset, y, inner, headingHeight), ContentAlignment.MiddleLeft); y += headingHeight;
            PaintUtil.Text(g, content.Summary, smallFont, Theme.Accent, new Rectangle(inset, y, inner, summaryHeight), ContentAlignment.MiddleLeft); y += summaryHeight + Pixel(6);
            using (Pen separator = new Pen(Theme.Border)) g.DrawLine(separator, inset, y, Width - inset, y); y += Pixel(4);
            if (statusHeight > 0)
            {
                DrawWrap(g, content.Status, smallFont, Theme.Muted, new Rectangle(inset, y + Pixel(5), inner, statusHeight - Pixel(10)));
                y += statusHeight;
            }
            if (content.IsVolumeTable)
            {
                DrawVolumeTable(g, inner, y);
                base.OnPaint(e);
                return;
            }
            foreach (MetricDetailRow row in content.Rows)
            {
                int line = MeasureLine(g, bodyFont);
                PaintUtil.Text(g, row.Name, bodyFont, Theme.Text, new Rectangle(inset, y + Pixel(4), inner, line), ContentAlignment.MiddleLeft);
                int secondY = y + Pixel(6) + line;
                string primary = Prefix(content.PrimaryHeading, row.Primary);
                string secondary = Prefix(content.SecondaryHeading, row.Secondary);
                if (String.IsNullOrEmpty(secondary))
                    PaintUtil.Text(g, primary, smallFont, Theme.Accent, new Rectangle(inset, secondY, inner, rowHeight - line - Pixel(8)), ContentAlignment.MiddleLeft);
                else
                {
                    int half = inner / 2;
                    PaintUtil.Text(g, primary, smallFont, Theme.Accent, new Rectangle(inset, secondY, half, rowHeight - line - Pixel(8)), ContentAlignment.MiddleLeft);
                    PaintUtil.Text(g, secondary, smallFont, Theme.Muted, new Rectangle(inset + half, secondY, inner - half, rowHeight - line - Pixel(8)), ContentAlignment.MiddleRight);
                }
                y += rowHeight;
            }
            y += Pixel(8);
            DrawWrap(g, content.Note, smallFont, Theme.Muted, new Rectangle(inset, y, inner, Math.Max(1, Height - inset - y)));
            base.OnPaint(e);
        }

        private void DrawVolumeTable(Graphics g, int inner, int y)
        {
            if (visibleRows == 0) return;
            bool write = content.Key == "diskWrite";
            int rateWidth = inner * 30 / 100;
            int nameWidth = inner - 2 * rateWidth;
            int gap = Pixel(6);
            using (Pen line = new Pen(Theme.Border))
            {
                for (int i = -1; i < visibleRows; i++, y += rowHeight)
                {
                    bool header = i < 0;
                    MetricDetailRow row = header ? null : content.Rows[firstRow + i];
                    Font font = header ? smallFont : bodyFont;
                    if (!header) g.DrawLine(line, inset, y, Width - inset, y);
                    PaintUtil.Text(g, header ? "盘符 / 卷标" : row.Name, font, header ? Theme.Muted : Theme.Text,
                        new Rectangle(inset, y, nameWidth - gap, rowHeight), ContentAlignment.MiddleLeft);
                    string readRate = header ? content.PrimaryHeading : row.Primary;
                    string writeRate = header ? content.SecondaryHeading : row.Secondary;
                    PaintUtil.Text(g, readRate, font, RateColor(readRate, !write, header),
                        new Rectangle(inset + nameWidth, y, rateWidth, rowHeight), ContentAlignment.MiddleRight);
                    PaintUtil.Text(g, writeRate, font, RateColor(writeRate, write, header),
                        new Rectangle(inset + nameWidth + rateWidth + gap, y, rateWidth - gap, rowHeight), ContentAlignment.MiddleRight);
                }
            }
            string hint = visibleRows < content.Rows.Count ?
                (firstRow + 1) + "–" + (firstRow + visibleRows) + " / " + content.Rows.Count + "  ·  滚轮翻页  ·  点击查看程序" :
                "点击盘符查看读写程序和磁盘响应时间";
            PaintUtil.Text(g, hint, smallFont, Theme.Muted, new Rectangle(inset, y, inner, rowHeight), ContentAlignment.MiddleLeft);
        }

        internal string VolumeAt(Point point)
        {
            int top = inset + headingHeight + summaryHeight + Pixel(10) + statusHeight + rowHeight;
            if (!content.IsVolumeTable || point.X < inset || point.X >= Width - inset || point.Y < top || rowHeight <= 0) return null;
            int index = (point.Y - top) / rowHeight;
            return index < visibleRows ? content.Rows[firstRow + index].Volume : null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = VolumeAt(e.Location) == null ? Cursors.Default : Cursors.Hand;
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            pressedVolume = e.Button == MouseButtons.Left ? VolumeAt(e.Location) : null;
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            string drive = pressedVolume;
            pressedVolume = null;
            if (drive != null && e.Button == MouseButtons.Left && drive == VolumeAt(e.Location) && VolumeClicked != null)
                VolumeClicked(drive);
        }

        private static Color RateColor(string text, bool sorted, bool header)
        {
            if (text == "—" || text == "0 B/s" || text == "采样中") return Theme.Muted;
            return sorted ? Theme.Accent : header ? Theme.Muted : Theme.Text;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (content.IsVolumeTable && visibleRows < content.Rows.Count)
            {
                firstRow = Math.Max(0, Math.Min(content.Rows.Count - visibleRows, firstRow - Math.Sign(e.Delta) * 3));
                Invalidate();
            }
            base.OnMouseWheel(e);
        }

        private static string Prefix(string label, string value) { return String.IsNullOrEmpty(value) ? "" : String.IsNullOrEmpty(label) ? value : label + " " + value; }
        private int Pixel(int value) { return Math.Max(1, (int)Math.Round(value * scale)); }
        private static int MeasureLine(Graphics graphics, Font font) { return Math.Max(TextRenderer.MeasureText(graphics, "状态 Ag", font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height, (int)Math.Ceiling(font.GetHeight(graphics))); }
        private static int MeasureWrap(Graphics graphics, string text, Font font, int width) { return String.IsNullOrEmpty(text) ? 0 : TextRenderer.MeasureText(graphics, text, font, new Size(width, Int32.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height; }
        private static void DrawWrap(Graphics graphics, string text, Font font, Color color, Rectangle bounds) { TextRenderer.DrawText(graphics, text ?? "", font, bounds, color, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.NoPrefix); }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { headingFont.Dispose(); bodyFont.Dispose(); smallFont.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
