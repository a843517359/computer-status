using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace QingMonitor
{
    public sealed class MainForm : Form
    {
        readonly Settings settings = Settings.Load();
        readonly TelemetryCollector collector = new TelemetryCollector();
        readonly HealthEngine health = new HealthEngine();
        readonly HistoryStore history = new HistoryStore();
        readonly ReplayRecorder replay = new ReplayRecorder();
        readonly DiskHealthService diskHealth = new DiskHealthService();
        readonly NetworkQualityService quality = new NetworkQualityService();
        readonly HashSet<string> expandedApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ReplayDialog replayDialog;
        DiskActivityDialog activityDialog;
        readonly List<Snapshot> samples = new List<Snapshot>();
        readonly Dictionary<string, Panel> pages = new Dictionary<string, Panel>();
        readonly Dictionary<string, NavButton> nav = new Dictionary<string, NavButton>();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly bool preview;
        Panel content;
        Label heading, subtitle, sampleTime, footer, sideStatus, healthLabel, healthDetail;
        MetricCard cpuCard, memoryCard, netCard, diskCard;
        TrendChart cpuChart, memoryChart, networkChart;
        DataGridView topGrid, processGrid, diskGrid, networkGrid, startupGrid, sensorGrid, eventGrid, coreGrid;
        TextBox search;
        ComboBox processSort;
        Label processCount, diskSummary, networkSummary, systemInfo, sensorHint;
        readonly Label[] summaryNames = new Label[5];
        readonly Label[] summaryValues = new Label[5];
        readonly ToolTip detailTip = new ToolTip();
        TextBox capabilityInfo;
        Button pauseButton, endButton;
        CheckBox autoStartCheck;
        CheckBox groupApps;
        CheckBox overlayEnabledCheck, sensorCheck;
        SensorSupportDialog supportDialog;
        Task pendingHistory;
        int samplingGeneration;
        bool rebaselineCpu;
        FloatingWindow overlay;
        ToolStripMenuItem overlayMenu;
        Snapshot current;
        bool busy, paused, quitting, updatingAutoStart, syncingOverlay;
        string page = "overview";

        public MainForm(bool previewMode)
        {
            preview = previewMode;
            if (!preview && settings.KeepHistory && settings.SaveReplays) replay.Load(AppPaths.Data);
            diskHealth.Alert += delegate(string message) {
                if (preview || quitting || IsDisposed) return;
                if (settings.Notifications) tray.ShowBalloonTip(6000, "青衡 · 硬盘健康变化", message, ToolTipIcon.Warning);
                footer.Text = message;
            };
            SuspendLayout();
            Text = Program.WindowTitle;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = Theme.Font(9F);
            BackColor = Theme.Bg; ForeColor = Theme.Text;
            ClientSize = new Size(1380, 870); MinimumSize = new Size(1100, 760);
            StartPosition = FormStartPosition.CenterScreen;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            BuildShell(); BuildOverview(); BuildProcesses(); BuildStorage(); BuildNetwork(); BuildSystem(); BuildSettings();
            ResumeLayout(true);
            CreateOverlay();
            Navigate("overview");
            tray.Icon = Icon; tray.Text = "青衡 · 正在采样";
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开青衡", null, delegate { Restore(); });
            menu.Items.Add("卡顿回溯…", null, delegate { OpenReplay(); });
            overlayMenu = new ToolStripMenuItem("显示桌面悬浮窗");
            overlayMenu.Checked = settings.OverlayEnabled;
            overlayMenu.Click += delegate { settings.OverlayEnabled = !settings.OverlayEnabled; SaveSettings(); SyncOverlay(); };
            menu.Items.Add(overlayMenu);
            menu.Items.Add("悬浮窗设置…", null, delegate { OpenOverlaySettings(); });
            menu.Items.Add("暂停 / 继续监测", null, delegate { TogglePause(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出青衡", null, delegate { CloseForReal(); });
            tray.ContextMenuStrip = menu; tray.DoubleClick += delegate { Restore(); }; tray.Visible = !preview;
            timer.Interval = settings.IntervalSeconds * 1000;
            timer.Tick += async delegate { if (!paused) await CollectAsync(); };
            Shown += async delegate
            {
                // Keep the minimum in physical pixels after WinForms has applied
                // its initial DPI scale, including on smaller laptop displays.
                MinimumSize = new Size(1100, 760);
                if (!preview)
                {
                    Rectangle work = Screen.FromControl(this).WorkingArea;
                    ClientSize = new Size(Math.Min(1380, work.Width - (Width - ClientSize.Width)), Math.Min(870, work.Height - (Height - ClientSize.Height)));
                    CenterToScreen();
                }
                if (preview) return;
                if (Environment.GetCommandLineArgs().Contains("--tray")) Hide();
                SyncOverlay();
                await CollectAsync(); if (!paused && !quitting && !IsDisposed) timer.Start();
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (!quitting && !preview && e.CloseReason == CloseReason.UserClosing && settings.CloseToTray)
                { e.Cancel = true; Hide(); tray.ShowBalloonTip(1800, "青衡仍在监测", "双击托盘图标打开；右键菜单可退出。", ToolTipIcon.Info); return; }
                quitting = true; timer.Stop(); tray.Visible = false;
                FlushHistory();
            };
            FormClosed += delegate { timer.Dispose(); tray.Dispose(); detailTip.Dispose(); if (overlay != null) overlay.Dispose(); if (!busy) collector.Dispose(); };
            Disposed += delegate { diskHealth.Dispose(); quality.Dispose(); };
        }

        void BuildShell()
        {
            var sidebar = new Panel { Dock = DockStyle.Left, Width = 196, BackColor = Theme.Surface };
            var brand = TextLabel("青衡", 18, Theme.Text, true); brand.Name = "brandName"; brand.AutoSize = true; brand.Location = new Point(25, 25); sidebar.Controls.Add(brand);
            var brandSub = TextLabel("本地电脑监测", 8.5f, Theme.Muted, false); brandSub.AutoSize = true; brandSub.Location = new Point(27, 66); sidebar.Controls.Add(brandSub);
            string[] keys = { "overview", "processes", "storage", "network", "system", "settings" };
            string[] names = { "总览", "进程管理", "磁盘与存储", "网络状态", "系统与传感器", "设置与记录" };
            string[] glyphs = { "overview", "processes", "storage", "network", "system", "settings" };
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                var button = new NavButton { Text = names[i], Glyph = glyphs[i] };
                button.SetBounds(12, 124 + i * 53, 172, 45); button.Click += delegate { Navigate(key); }; sidebar.Controls.Add(button); nav[key] = button;
            }
            var sideBottom = new Panel { Dock = DockStyle.Bottom, Height = 114, Padding = new Padding(24, 8, 12, 18) };
            sideStatus = TextLabel("●  正在连接系统", 9, Theme.Accent, false); sideStatus.Dock = DockStyle.Top; sideStatus.Height = 28; sideBottom.Controls.Add(sideStatus);
            var local = TextLabel("本机采集 · 本地存储\n" + Program.VersionLabel + " 便携版", 8, Theme.Muted, false); local.Dock = DockStyle.Bottom; local.Height = 44; sideBottom.Controls.Add(local); sidebar.Controls.Add(sideBottom);
            Controls.Add(sidebar);
            var main = new Panel { Dock = DockStyle.Fill, Padding = new Padding(28, 0, 28, 0), BackColor = Theme.Bg }; Controls.Add(main); main.BringToFront();
            var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = 112, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 22, 0, 18), BackColor = Theme.Bg };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 326));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var titles = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty, Padding = Padding.Empty };
            titles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            titles.RowStyles.Add(new RowStyle(SizeType.AutoSize)); titles.RowStyles.Add(new RowStyle(SizeType.AutoSize)); titles.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            heading = TextLabel("电脑状态总览", 19, Theme.Text, true); heading.Name = "pageHeading"; heading.Dock = DockStyle.Fill; heading.AutoSize = true; heading.Margin = new Padding(0, 0, 0, 5); heading.AutoEllipsis = false; heading.TextAlign = ContentAlignment.MiddleLeft; titles.Controls.Add(heading, 0, 0);
            subtitle = TextLabel("实时了解负载，及时发现异常", 8.5f, Theme.Muted, false); subtitle.Name = "pageSubtitle"; subtitle.Dock = DockStyle.Fill; subtitle.AutoSize = true; subtitle.Margin = Padding.Empty; subtitle.AutoEllipsis = false; subtitle.TextAlign = ContentAlignment.MiddleLeft; titles.Controls.Add(subtitle, 0, 1);
            header.Controls.Add(titles, 0, 0);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 11, 0, 0), Margin = Padding.Empty, WrapContents = false };
            var export = ActionButton("导出报告", false); export.Click += delegate { ExportReport(); }; actions.Controls.Add(export);
            pauseButton = ActionButton("暂停监测", false); pauseButton.Click += delegate { TogglePause(); }; actions.Controls.Add(pauseButton);
            var refresh = ActionButton("立即刷新", true); refresh.Click += async delegate { await CollectAsync(); }; actions.Controls.Add(refresh); header.Controls.Add(actions, 1, 0);
            main.Controls.Add(header);
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 42 };
            footer = TextLabel("正在采样…", 8, Theme.Muted, false); footer.Dock = DockStyle.Fill; footer.TextAlign = ContentAlignment.MiddleLeft;
            sampleTime = TextLabel("", 8, Theme.Muted, false); sampleTime.Dock = DockStyle.Right; sampleTime.Width = 144; sampleTime.TextAlign = ContentAlignment.MiddleRight;
            bottom.Controls.Add(footer); bottom.Controls.Add(sampleTime); main.Controls.Add(bottom);
            content = new Panel { Dock = DockStyle.Fill }; main.Controls.Add(content); content.BringToFront();
        }

        static Label TextLabel(string text, float size, Color color, bool bold)
        { return new Label { Text = text, Font = Theme.Font(size, bold ? FontStyle.Bold : FontStyle.Regular), ForeColor = color, BackColor = Color.Transparent, AutoEllipsis = true, UseCompatibleTextRendering = false }; }
        static Button ActionButton(string text, bool accent)
        {
            var b = new Button { Text = text, Width = 100, Height = 36, Margin = new Padding(8, 0, 0, 0), FlatStyle = FlatStyle.Flat, BackColor = accent ? Theme.Accent : Theme.Surface, ForeColor = accent ? Theme.Bg : Theme.Text, Cursor = Cursors.Hand, Font = Theme.Font(8.5F), UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderSize = accent ? 0 : 1; b.FlatAppearance.BorderColor = Theme.Border; b.FlatAppearance.MouseOverBackColor = accent ? Color.FromArgb(90, 224, 192) : Theme.Surface2; return b;
        }
        Panel NewPage(string key)
        { var p = new Panel { Dock = DockStyle.Fill, Visible = false, BackColor = Theme.Bg }; content.Controls.Add(p); pages[key] = p; return p; }
        static TableLayoutPanel Table(int columns)
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty, BackColor = Theme.Bg };
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < columns; i++) t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns)); return t;
        }
        void MakeScrollable(Panel pagePanel, TableLayoutPanel layout, int minimumHeight)
        {
            pagePanel.AutoScroll = true;
            layout.Dock = DockStyle.Top; layout.Height = minimumHeight;
            layout.MinimumSize = new Size(0, minimumHeight);
            Shown += delegate
            {
                bool fitting = false;
                Action fit = delegate
                {
                    if (fitting) return;
                    fitting = true;
                    try
                    {
                        layout.Height = Math.Max(pagePanel.ClientSize.Height, layout.MinimumSize.Height);
                        pagePanel.PerformLayout();
                    }
                    finally { fitting = false; }
                };
                pagePanel.ClientSizeChanged += delegate { fit(); };
                fit();
            };
        }
        static CardPanel Card(string title, Control body)
        {
            var card = new CardPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(20, 16, 20, 16) };
            var label = TextLabel(title, 9.5F, Theme.Text, true); label.Dock = DockStyle.Top; label.Height = Math.Max(32, label.PreferredHeight + 8); label.TextAlign = ContentAlignment.TopLeft;
            body.Dock = DockStyle.Fill; card.Controls.Add(body); card.Controls.Add(label); body.BringToFront(); return card;
        }
        static DataGridView Grid(params string[] columns)
        {
            var g = new DataGridView { Dock = DockStyle.Fill }; Theme.StyleGrid(g);
            foreach (string col in columns) g.Columns.Add(col, col);
            foreach (DataGridViewColumn col in g.Columns) { col.SortMode = DataGridViewColumnSortMode.NotSortable; col.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; }
            g.RowTemplate.Height = 33; return g;
        }
        void BuildOverview()
        {
            var p = NewPage("overview");
            var layout = Table(1); layout.RowCount = 7; layout.RowStyles.Clear(); MakeScrollable(p, layout, 540);
            foreach (int h in new[] { 40, 10, 128, 10, 174, 10 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); p.Controls.Add(layout);
            var status = new CardPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(18, 0, 18, 0) };
            healthLabel = TextLabel("●  正在建立监测", 8.5F, Theme.Accent, false); healthLabel.Name = "healthStatus"; healthLabel.Dock = DockStyle.Left; healthLabel.Width = 300; healthLabel.TextAlign = ContentAlignment.MiddleLeft;
            healthDetail = TextLabel("首次采样后展示实时数据", 8, Theme.Muted, false); healthDetail.Dock = DockStyle.Fill; healthDetail.TextAlign = ContentAlignment.MiddleRight;
            var replayButton = ActionButton("卡顿回溯", false); replayButton.Name = "openReplay";
            replayButton.Width = 96; replayButton.Dock = DockStyle.Right; replayButton.Click += delegate { OpenReplay(); };
            status.Controls.Add(healthDetail); status.Controls.Add(healthLabel); status.Controls.Add(replayButton); layout.Controls.Add(status, 0, 0);
            var cards = Table(4); cpuCard = MakeMetric("CPU 使用率", Theme.Accent); memoryCard = MakeMetric("内存占用", Theme.Blue); netCard = MakeMetric("网络下载", Theme.Orange); diskCard = MakeMetric("磁盘活动", Color.FromArgb(180, 147, 255));
            MetricCard[] all = { cpuCard, memoryCard, netCard, diskCard };
            for (int i = 0; i < 4; i++) { all[i].Margin = new Padding(i == 0 ? 0 : 6, 0, i == 3 ? 0 : 6, 0); cards.Controls.Add(all[i], i, 0); } layout.Controls.Add(cards, 0, 2);
            var charts = Table(2);
            cpuChart = new TrendChart { Dock = DockStyle.Fill, Title = "CPU 负载趋势", Subtitle = "等待采样", LineColor = Theme.Accent, Margin = new Padding(0, 0, 6, 0) };
            memoryChart = new TrendChart { Dock = DockStyle.Fill, Title = "内存占用趋势", Subtitle = "等待采样", LineColor = Theme.Blue, Margin = new Padding(6, 0, 0, 0) };
            charts.Controls.Add(cpuChart, 0, 0); charts.Controls.Add(memoryChart, 1, 0); layout.Controls.Add(charts, 0, 4);
            var lower = Table(2); lower.ColumnStyles.Clear(); lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60)); lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            topGrid = Grid("进程名称", "PID", "CPU", "内存"); topGrid.ColumnHeadersHeight = 28; topGrid.RowTemplate.Height = 28;
            topGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            int[] numericWidths = { 76, 82, 102 };
            for (int i = 1; i < 4; i++)
            {
                topGrid.Columns[i].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
                topGrid.Columns[i].Width = numericWidths[i - 1];
            }
            topGrid.Columns[0].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            topGrid.Columns[0].FillWeight = 100;
            var topCard = Card("高占用程序 · CPU 优先", topGrid); topCard.Margin = new Padding(0, 0, 7, 0); lower.Controls.Add(topCard, 0, 0);
            var summary = Table(2); summary.BackColor = Theme.Surface; summary.RowCount = 5; summary.RowStyles.Clear(); summary.ColumnStyles.Clear();
            summary.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76)); summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int row = 0; row < 5; row++)
            {
                summary.RowStyles.Add(new RowStyle(SizeType.Percent, 20));
                summaryNames[row] = TextLabel(row < 3 ? "本地磁盘" : row == 3 ? "硬件温度" : "GPU 引擎", 8.5F, Theme.Muted, false);
                summaryValues[row] = TextLabel("—", 8.5F, Theme.Text, false);
                summaryNames[row].Dock = DockStyle.Fill; summaryValues[row].Dock = DockStyle.Fill;
                summaryNames[row].TextAlign = ContentAlignment.MiddleLeft; summaryValues[row].TextAlign = ContentAlignment.MiddleRight;
                summaryNames[row].Margin = Padding.Empty; summaryValues[row].Margin = Padding.Empty;
                summary.Controls.Add(summaryNames[row], 0, row); summary.Controls.Add(summaryValues[row], 1, row);
            }
            var quick = Card("设备速览", summary); quick.Margin = new Padding(7, 0, 0, 0); lower.Controls.Add(quick, 1, 0); layout.Controls.Add(lower, 0, 6);
        }
        static MetricCard MakeMetric(string title, Color color)
        { return new MetricCard { Dock = DockStyle.Fill, Title = title, Value = "—", Detail = "等待系统采样", AccentColor = color, History = new List<double>() }; }

        void BuildProcesses()
        {
            var p = NewPage("processes");
            var toolbar = new Panel { Dock = DockStyle.Top, Height = 57 };
            search = new TextBox { Location = new Point(0, 7), Width = 158, Font = Theme.Font(11), BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle }; search.TextChanged += delegate { RefreshProcessGrid(); }; toolbar.Controls.Add(search);
            var hint = TextLabel("搜索名称 / PID", 8, Theme.Muted, false); hint.SetBounds(0, 37, 160, 18); toolbar.Controls.Add(hint);
            processSort = new ComboBox { Location = new Point(168, 6), Width = 112, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Surface2, ForeColor = Theme.Text };
            processSort.Items.AddRange(new[] { "按 CPU 排序", "按内存排序", "按名称排序" }); processSort.SelectedIndex = 0; processSort.SelectedIndexChanged += delegate { RefreshProcessGrid(); }; toolbar.Controls.Add(processSort);
            groupApps = new CheckBox { Text = "合并同名应用", Name = "groupApps", Checked = settings.GroupApplications, ForeColor = Theme.Text, AutoSize = true, Location = new Point(292, 9) };
            groupApps.CheckedChanged += delegate {
                settings.GroupApplications = groupApps.Checked; expandedApps.Clear();
                processGrid.Rows.Clear(); topGrid.Rows.Clear(); RefreshProcessGrid(); if (!preview) SaveSettings();
            };
            toolbar.Controls.Add(groupApps);
            endButton = ActionButton("结束所选进程", false); endButton.Width = 108; endButton.ForeColor = Theme.Red; endButton.Dock = DockStyle.Right; endButton.Click += delegate { EndSelectedProcess(); }; toolbar.Controls.Add(endButton);
            endButton.Enabled = false;
            endButton.Paint += delegate(object sender, PaintEventArgs e) {
                if (endButton.Enabled) return;
                var box = Rectangle.Inflate(endButton.ClientRectangle, -2, -2);
                using (var brush = new SolidBrush(endButton.BackColor)) e.Graphics.FillRectangle(brush, box);
                PaintUtil.Text(e.Graphics, endButton.Text, endButton.Font, Theme.Muted, box, ContentAlignment.MiddleCenter);
            };
            var native = ActionButton("任务管理器", false); native.Dock = DockStyle.Right; native.Width = 94; native.Click += delegate { Open("taskmgr.exe"); }; toolbar.Controls.Add(native); p.Controls.Add(toolbar);
            processCount = TextLabel("CPU 按整台电脑归一化；结束进程前会再次确认。", 9, Theme.Muted, false); processCount.Dock = DockStyle.Bottom; processCount.Height = 34; p.Controls.Add(processCount);
            processGrid = Grid("进程名称", "PID", "CPU 使用率", "内存", "线程", "启动时间");
            int[] processWeights = { 186, 79, 96, 110, 70, 158 };
            for (int i = 0; i < processWeights.Length; i++) processGrid.Columns[i].FillWeight = processWeights[i];
            processGrid.DefaultCellStyle.Padding = processGrid.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
            processGrid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs e) {
                if (e.RowIndex >= 0) ToggleApp(processGrid.Rows[e.RowIndex].Tag as ProcessSample);
            };
            processGrid.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode == Keys.Enter && processGrid.CurrentRow != null && ToggleApp(processGrid.CurrentRow.Tag as ProcessSample))
                    e.SuppressKeyPress = true;
            };
            processGrid.SelectionChanged += delegate {
                var row = processGrid.SelectedRows.Count == 0 ? null : processGrid.SelectedRows[0].Tag as ProcessSample;
                endButton.Enabled = row != null && row.GroupSize == 0;
            };
            var card = Card("正在运行的进程", processGrid); p.Controls.Add(card); card.BringToFront();
        }
        void BuildStorage()
        {
            var p = NewPage("storage");
            p.AutoScroll = true;
            var layout = Table(1); layout.Dock = DockStyle.Top; layout.RowCount = 4; layout.RowStyles.Clear();
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 96)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 12));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52)); p.Controls.Add(layout);
            diskSummary = TextLabel("正在读取磁盘…", 10, Theme.Text, false); diskSummary.Name = "diskSummary"; diskSummary.Dock = DockStyle.Fill; diskSummary.Margin = Padding.Empty; diskSummary.AutoEllipsis = false; layout.Controls.Add(diskSummary, 0, 0);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Height = 52, Margin = Padding.Empty, Padding = new Padding(0, 10, 0, 0) };
            var activity = ActionButton("读写程序", true); activity.Name = "diskActivity";
            activity.Click += delegate {
                var disk = diskGrid.SelectedRows.Count == 0 ? null : diskGrid.SelectedRows[0].Tag as DiskSample;
                OpenDiskActivity(disk == null ? null : disk.Name);
            };
            actions.Controls.Add(activity);
            var trends = ActionButton("健康趋势", false); trends.Name = "diskHealth";
            trends.Click += delegate { using (var dialog = new DiskHealthDialog(diskHealth)) dialog.ShowDialog(this); };
            actions.Controls.Add(trends);
            var diskCheck = ActionButton("硬盘检查", false); diskCheck.Name = "openDiskCheck"; diskCheck.Click += delegate { using (var dialog = new SmartDiskDialog()) dialog.ShowDialog(this); }; actions.Controls.Add(diskCheck);
            var storage = ActionButton("存储设置", false); storage.Click += delegate { Open("ms-settings:storagesense"); }; actions.Controls.Add(storage);
            var res = ActionButton("资源监视器", false); res.Width = 120; res.Click += delegate { Open("resmon.exe"); }; actions.Controls.Add(res);
            var openDrive = ActionButton("打开所选磁盘", false); openDrive.Width = 140; openDrive.Click += delegate { if (diskGrid.SelectedRows.Count > 0) { var d = diskGrid.SelectedRows[0].Tag as DiskSample; if (d != null) Open(d.Name); } }; actions.Controls.Add(openDrive); layout.Controls.Add(actions, 0, 3);
            foreach (Control button in actions.Controls)
            {
                button.Width = button == openDrive ? 102 : button == res ? 93 : 84;
                button.Margin = new Padding(0, 0, 6, 0);
            }
            diskGrid = Grid("盘符", "卷标", "读取速率", "写入速率", "文件系统", "总容量", "剩余空间", "使用率");
            diskGrid.DefaultCellStyle.Padding = diskGrid.ColumnHeadersDefaultCellStyle.Padding = new Padding(5, 0, 5, 0);
            diskGrid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
            int[] weights = { 62, 138, 110, 110, 92, 84, 96, 76 };
            int rateWidth = TextRenderer.MeasureText("1024 MB/s", diskGrid.DefaultCellStyle.Font, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + 14;
            for (int i = 0; i < weights.Length; i++)
            {
                DataGridViewColumn column = diskGrid.Columns[i];
                column.FillWeight = weights[i];
                if (i == 2 || i == 3) column.MinimumWidth = rateWidth;
                if (i == 2 || i == 3 || i >= 5)
                    column.DefaultCellStyle.Alignment = column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            }
            var card = Card("本地卷 · 实时读写与空间   /   双击查看文件", diskGrid); card.MinimumSize = new Size(0, 240); diskGrid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0) { var d = diskGrid.Rows[e.RowIndex].Tag as DiskSample; if (d != null) Open(d.Name); } }; layout.Controls.Add(card, 0, 2);
            bool fitting = false;
            Action fit = delegate
            {
                if (fitting || diskSummary.ClientSize.Width <= 0) return;
                fitting = true;
                layout.SuspendLayout();
                try
                {
                    // Measure wrapped GDI label text at the actual available width.
                    // Keep the volume table readable and scroll the page for many disks.
                    int textHeight = diskSummary.GetPreferredSize(new Size(diskSummary.ClientSize.Width, 0)).Height;
                    layout.RowStyles[0].Height = Math.Max(diskSummary.Font.Height, textHeight);
                    int minimumHeight = (int)Math.Ceiling(layout.RowStyles[0].Height + layout.RowStyles[1].Height + layout.RowStyles[3].Height) + card.MinimumSize.Height;
                    layout.MinimumSize = new Size(0, minimumHeight);
                    layout.Height = Math.Max(p.ClientSize.Height, minimumHeight);
                }
                finally { layout.ResumeLayout(true); fitting = false; }
            };
            bool fitPending = false;
            Action queueFit = delegate
            {
                if (fitPending || !IsHandleCreated || IsDisposed || Disposing) return;
                fitPending = true;
                // Run after the current layout pass; a scrollbar width change
                // can then queue one more measurement without re-entering it.
                BeginInvoke((MethodInvoker)delegate { fitPending = false; if (!IsDisposed && !Disposing) fit(); });
            };
            diskSummary.TextChanged += delegate { queueFit(); }; diskSummary.SizeChanged += delegate { queueFit(); }; diskSummary.FontChanged += delegate { queueFit(); };
            p.ClientSizeChanged += delegate { queueFit(); }; p.VisibleChanged += delegate { queueFit(); }; Shown += delegate { queueFit(); };
        }
        void BuildNetwork()
        {
            var p = NewPage("network");
            var layout = Table(1); layout.RowCount = 4; layout.RowStyles.Clear(); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 235)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 14)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); p.Controls.Add(layout);
            var networkHeader = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            networkSummary = TextLabel("正在读取网络接口…", 9, Theme.Text, false); networkSummary.Dock = DockStyle.Fill;
            networkSummary.TextAlign = ContentAlignment.MiddleLeft;
            detailTip.SetToolTip(networkSummary, "实时网速汇总所有活动接口，虚拟网卡可能重复计量。今日流量只累计监测期间所选网卡的增量。");
            var qualityButton = ActionButton("网络质量", true); qualityButton.Name = "networkQuality"; qualityButton.Dock = DockStyle.Right;
            qualityButton.Click += delegate { using (var dialog = new NetworkQualityDialog(quality)) dialog.ShowDialog(this); };
            networkHeader.Controls.Add(networkSummary); networkHeader.Controls.Add(qualityButton); layout.Controls.Add(networkHeader, 0, 0);
            networkChart = new TrendChart { Dock = DockStyle.Fill, Title = "下载速率趋势", Subtitle = "不含回环接口；各网卡速率汇总", LineColor = Theme.Orange, Unit = "MiB/s", Maximum = 1 }; layout.Controls.Add(networkChart, 0, 1);
            networkGrid = Grid("网卡", "状态", "IP 地址", "下载速率", "上传速率", "已接收", "链路速度");
            networkGrid.DefaultCellStyle.Padding = networkGrid.ColumnHeadersDefaultCellStyle.Padding = new Padding(3, 0, 3, 0);
            int[] networkWeights = { 123, 70, 129, 97, 97, 83, 104 };
            for (int i = 0; i < networkWeights.Length; i++) networkGrid.Columns[i].FillWeight = networkWeights[i];
            layout.Controls.Add(Card("网络接口   /   累计量由 Windows 接口计数器提供，可能包含虚拟网卡", networkGrid), 0, 3);
        }
        void BuildSystem()
        {
            var p = NewPage("system");
            var tabs = new TabControl { Dock = DockStyle.Fill, Font = Theme.Font(10) };
            var information = new TabPage("设备信息") { BackColor = Theme.Bg, Padding = new Padding(15) };
            var informationPage = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg }; information.Controls.Add(informationPage);
            var informationLayout = Table(1); informationLayout.RowCount = 3; informationLayout.RowStyles.Clear();
            informationLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 306)); informationLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 14)); informationLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            MakeScrollable(informationPage, informationLayout, 570); informationPage.Controls.Add(informationLayout);
            systemInfo = TextLabel("正在读取设备…", 10.5f, Theme.Text, false); systemInfo.Dock = DockStyle.Top; systemInfo.Height = 306;
            systemInfo.Dock = DockStyle.Fill; systemInfo.Margin = Padding.Empty;
            coreGrid = Grid("逻辑处理器", "使用率"); var coreCard = Card("每核负载", coreGrid); informationLayout.Controls.Add(systemInfo, 0, 0); informationLayout.Controls.Add(coreCard, 0, 2); tabs.TabPages.Add(information);
            var sensors = new TabPage("硬件传感器") { BackColor = Theme.Bg, Padding = new Padding(15) };
            sensorHint = TextLabel("", 10, Theme.Muted, false); sensorHint.Dock = DockStyle.Top; sensorHint.Height = 78;
            sensorGrid = Grid("硬件", "传感器", "类型", "读数", "来源", "读取时间");
            sensorGrid.Columns[0].FillWeight = 165; sensorGrid.Columns[1].FillWeight = 120; sensorGrid.Columns[2].FillWeight = 82;
            sensors.Controls.Add(Card("硬件传感器", sensorGrid)); sensors.Controls.Add(sensorHint); sensors.Controls[0].BringToFront(); tabs.TabPages.Add(sensors);
            var startups = new TabPage("启动项") { BackColor = Theme.Bg, Padding = new Padding(15) };
            var toolbar = new Panel { Dock = DockStyle.Top, Height = 54 }; var button = ActionButton("管理启动应用", true); button.Width = 145; button.Click += delegate { Open("ms-settings:startupapps"); }; toolbar.Controls.Add(button);
            var hint = TextLabel("只读清单；通过 Windows 设置管理。", 9, Theme.Muted, false); hint.SetBounds(165, 7, Math.Max(1, toolbar.ClientSize.Width - 180), 25); hint.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; toolbar.Controls.Add(hint);
            startupGrid = Grid("名称", "命令 / 路径", "来源"); startupGrid.Columns[1].FillWeight = 240; var startupCard = Card("启动项快照   /   每 60 秒刷新", startupGrid); startups.Controls.Add(startupCard); startups.Controls.Add(toolbar); startupCard.BringToFront(); tabs.TabPages.Add(startups);
            var capabilities = new TabPage("采集能力") { BackColor = Theme.Bg, Padding = new Padding(15) };
            capabilityInfo = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.Surface, ForeColor = Theme.Muted, BorderStyle = BorderStyle.None, Font = Theme.Font(10) };
            capabilities.Controls.Add(capabilityInfo); tabs.TabPages.Add(capabilities); p.Controls.Add(tabs);
        }
        void BuildSettings()
        {
            var p = NewPage("settings");
            var layout = Table(1); layout.RowCount = 3; layout.RowStyles.Clear();
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 382)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 14)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            MakeScrollable(p, layout, 630); p.Controls.Add(layout);
            var panel = Table(2); panel.MinimumSize = new Size(0, 382); layout.Controls.Add(panel, 0, 0);
            var left = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(19), Margin = new Padding(0, 0, 6, 0) };
            var title = TextLabel("采集与提醒", 12, Theme.Text, true); title.SetBounds(19, 15, Math.Max(1, left.ClientSize.Width - 38), 30); title.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; left.Controls.Add(title);
            var intervalLabel = TextLabel("采样间隔", 10, Theme.Muted, false); intervalLabel.SetBounds(19, 58, 130, 24); left.Controls.Add(intervalLabel);
            var interval = new ComboBox { Location = new Point(164, 55), Width = 125, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
            interval.Items.AddRange(new object[] { "2 秒", "5 秒", "10 秒" }); interval.SelectedIndex = settings.IntervalSeconds == 2 ? 0 : settings.IntervalSeconds == 5 ? 1 : 2;
            interval.SelectedIndexChanged += delegate { settings.IntervalSeconds = new[] { 2, 5, 10 }[interval.SelectedIndex]; timer.Interval = settings.IntervalSeconds * 1000; SaveSettings(); }; left.Controls.Add(interval);
            AddThreshold(left, "CPU 告警阈值", 96, settings.CpuThreshold, delegate(int v) { settings.CpuThreshold = v; });
            AddThreshold(left, "内存告警阈值", 134, settings.MemoryThreshold, delegate(int v) { settings.MemoryThreshold = v; });
            AddThreshold(left, "磁盘占用阈值", 172, settings.DiskThreshold, delegate(int v) { settings.DiskThreshold = v; });
            AddCheck(left, "托盘提醒（负载持续 10 秒）", 213, settings.Notifications, delegate(bool v) { settings.Notifications = v; });
            AddCheck(left, "保存分钟统计与告警，保留 7 天", 250, settings.KeepHistory, delegate(bool v)
            {
                settings.KeepHistory = v;
                if (!v) { settings.SaveReplays = false; FlushHistory(); }
            });
            var viewHistory = ActionButton("查看监测历史", false);
            viewHistory.SetBounds(20, 300, 155, 34);
            viewHistory.Click += delegate { using (var dialog = new HistoryDialog(AppPaths.Data)) dialog.ShowDialog(this); };
            left.Controls.Add(viewHistory);
            panel.Controls.Add(left, 0, 0);
            var right = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(19), Margin = new Padding(6, 0, 0, 0) };
            var rt = TextLabel("运行与扩展", 12, Theme.Text, true); rt.SetBounds(19, 15, Math.Max(1, right.ClientSize.Width - 38), 30); rt.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; right.Controls.Add(rt);
            AddCheck(right, "关闭窗口后在托盘监测", 57, settings.CloseToTray, delegate(bool v) { settings.CloseToTray = v; });
            bool auto = false; try { auto = AutoStart.Enabled; } catch (Exception ex) { AppPaths.Log(ex); }
            autoStartCheck = AddCheck(right, "登录 Windows 时启动", 95, auto, delegate(bool v)
            {
                if (updatingAutoStart) return;
                try { AutoStart.Set(v); }
                catch (Exception ex)
                {
                    updatingAutoStart = true; autoStartCheck.Checked = !v; updatingAutoStart = false;
                    MessageBox.Show(this, "设置失败：" + ex.Message, "青衡");
                }
            });
            sensorCheck = AddCheck(right, "内置硬件温度采集", 133, settings.EnableSensors, delegate(bool v)
            {
                settings.EnableSensors = v;
                health.ResetPending();
                if (current != null && overlay != null && overlay.Visible) overlay.UpdateSnapshot(current, paused);
                if (supportDialog != null) supportDialog.UpdateSnapshot(current, paused);
            });
            sensorCheck.Width = 220; sensorCheck.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            var sensorSupport = ActionButton("温度支持", false); sensorSupport.SetBounds(257, 132, 116, 32);
            sensorSupport.Click += delegate { OpenTemperatureSupport(); }; right.Controls.Add(sensorSupport);
            var desc = TextLabel("已内置 LibreHardwareMonitor，无需另开程序。\nGPU 尝试直接读取；CPU 需驱动和管理员权限。\n点击“温度支持”查看状态与启用方式。", 8.5f, Theme.Muted, false); desc.SetBounds(23, 175, Math.Max(1, right.ClientSize.Width - 46), 72); desc.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right; right.Controls.Add(desc);
            var folder = ActionButton("打开数据目录", false); folder.SetBounds(20, 255, 140, 32); folder.Click += delegate { Open(AppPaths.Data); }; right.Controls.Add(folder);
            var services = ActionButton("系统服务", false); services.SetBounds(173, 255, 115, 32); services.Click += delegate { Open("services.msc"); }; right.Controls.Add(services);
            overlayEnabledCheck = new CheckBox { Text = "显示桌面悬浮窗", Checked = settings.OverlayEnabled, ForeColor = Theme.Text, BackColor = Color.Transparent, Location = new Point(20, 302), Size = new Size(220, 30), Font = Theme.Font(9) };
            overlayEnabledCheck.CheckedChanged += delegate
            {
                if (syncingOverlay) return;
                settings.OverlayEnabled = overlayEnabledCheck.Checked; SaveSettings(); SyncOverlay();
            };
            right.Controls.Add(overlayEnabledCheck);
            var configureOverlay = ActionButton("配置展示", true); configureOverlay.SetBounds(257, 300, 116, 34); configureOverlay.Click += delegate { OpenOverlaySettings(); }; right.Controls.Add(configureOverlay);
            panel.Controls.Add(right, 1, 0);
            eventGrid = Grid("时间", "级别", "事件"); eventGrid.Columns[2].FillWeight = 350;
            var events = Card("本次运行 · 告警与恢复", eventGrid); layout.Controls.Add(events, 0, 2);
            Shown += delegate
            {
                Action arrange = delegate
                {
                    // The settings cards stack when their measured content would
                    // exceed a column, instead of clipping buttons at fixed X.
                    bool stacked = p.ClientSize.Width < sensorSupport.Right * 2 + right.Padding.Horizontal * 2;
                    panel.SuspendLayout();
                    panel.ColumnCount = stacked ? 1 : 2; panel.RowCount = stacked ? 2 : 1;
                    panel.ColumnStyles.Clear(); panel.RowStyles.Clear();
                    panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, stacked ? 100 : 50));
                    if (!stacked) panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                    panel.RowStyles.Add(new RowStyle(SizeType.Percent, stacked ? 50 : 100));
                    if (stacked) panel.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                    panel.SetCellPosition(right, new TableLayoutPanelCellPosition(stacked ? 0 : 1, stacked ? 1 : 0));
                    left.Margin = stacked ? new Padding(0, 0, 0, 7) : new Padding(0, 0, 7, 0);
                    right.Margin = stacked ? new Padding(0, 7, 0, 0) : new Padding(7, 0, 0, 0);
                    int cardHeight = panel.MinimumSize.Height;
                    layout.RowStyles[0].Height = cardHeight * (stacked ? 2 : 1);
                    layout.MinimumSize = new Size(0, cardHeight * (stacked ? 2 : 1) + events.Padding.Vertical + eventGrid.ColumnHeadersHeight + eventGrid.RowTemplate.Height * 3 + 60);
                    layout.Height = Math.Max(p.ClientSize.Height, layout.MinimumSize.Height);
                    panel.ResumeLayout(true);
                };
                p.ClientSizeChanged += delegate { arrange(); }; arrange();
            };
        }
        void AddThreshold(Control panel, string name, int y, int value, Action<int> changed)
        {
            var label = TextLabel(name, 10, Theme.Muted, false); label.SetBounds(19, y, 145, 25); panel.Controls.Add(label);
            var number = new NumericUpDown { Minimum = 50, Maximum = 100, Value = value, Location = new Point(164, y - 2), Width = 100, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
            number.ValueChanged += delegate { changed((int)number.Value); health.ResetPending(); SaveSettings(); }; panel.Controls.Add(number);
            var percent = TextLabel("%", 10, Theme.Muted, false); percent.SetBounds(274, y, 35, 25); panel.Controls.Add(percent);
        }
        CheckBox AddCheck(Control parent, string label, int y, bool value, Action<bool> changed)
        {
            var check = new CheckBox { Text = label, Checked = value, ForeColor = Theme.Text, BackColor = Color.Transparent, Location = new Point(20, y), Size = new Size(Math.Max(1, parent.ClientSize.Width - 40), 29), Font = Theme.Font(9), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            check.CheckedChanged += delegate { changed(check.Checked); SaveSettings(); }; parent.Controls.Add(check); return check;
        }
        void SaveSettings() { try { settings.Save(); } catch (Exception ex) { AppPaths.Log(ex); footer.Text = "设置保存失败：" + ex.Message; } }
        void CreateOverlay()
        {
            overlay = new FloatingWindow(settings);
            overlay.OpenMainRequested += delegate { Restore(); };
            overlay.ReplayRequested += delegate { OpenReplay(); };
            overlay.DiskActivityRequested += OpenDiskActivity;
            overlay.ConfigureRequested += delegate { OpenOverlaySettings(); };
            overlay.TemperatureSupportRequested += delegate { OpenTemperatureSupport(); };
            overlay.HideRequested += delegate { settings.OverlayEnabled = false; SaveSettings(); SyncOverlay(); };
            overlay.PreferencesChanged += delegate { SaveSettings(); SyncOverlay(); };
        }
        void SyncOverlay()
        {
            if (quitting) return;
            collector.SuspendProcessNetwork(!CaptureProcessNetwork());
            if (overlay == null || overlay.IsDisposed) CreateOverlay();
            syncingOverlay = true;
            overlayEnabledCheck.Checked = settings.OverlayEnabled;
            if (overlayMenu != null) overlayMenu.Checked = settings.OverlayEnabled;
            syncingOverlay = false;
            if (!settings.OverlayEnabled) { overlay.Hide(); return; }
            overlay.ApplySnapshotSettings(current, paused);
            if (!preview && !overlay.Visible) overlay.Show();
        }
        void OpenOverlaySettings()
        {
            using (var dialog = new FloatingSettingsDialog(settings, current, delegate { return current; }))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.ResultSettings == null) return;
                settings.ApplyOverlay(dialog.ResultSettings); SaveSettings(); SyncOverlay(); RefreshPage();
            }
        }
        void OpenReplay()
        {
            if (replayDialog != null) { replayDialog.Activate(); return; }
            using (var dialog = new ReplayDialog(replay, settings, SaveSettings))
            {
                replayDialog = dialog;
                try { if (Visible) dialog.ShowDialog(this); else dialog.ShowDialog(); }
                finally { replayDialog = null; }
            }
        }
        void OpenDiskActivity(string drive, bool? write = null)
        {
            if (activityDialog != null)
            {
                if (write.HasValue) activityDialog.SelectDrive(drive, write.Value);
                else if (drive != null) activityDialog.SelectDrive(drive);
                activityDialog.Activate(); return;
            }
            using (var dialog = write.HasValue ? new DiskActivityDialog(drive, write.Value) : new DiskActivityDialog(drive))
            {
                activityDialog = dialog;
                try { if (Visible) dialog.ShowDialog(this); else dialog.ShowDialog(); }
                finally { activityDialog = null; }
            }
        }
        void OpenTemperatureSupport()
        {
            if (supportDialog != null) { supportDialog.Activate(); return; }
            using (var dialog = new SensorSupportDialog(current, settings, RestartForHardwareAccess, delegate { sensorCheck.Checked = true; }))
            {
                supportDialog = dialog;
                try
                {
                    dialog.UpdateSnapshot(current, paused);
                    if (Visible) dialog.ShowDialog(this);
                    else dialog.ShowDialog();
                }
                finally { supportDialog = null; }
            }
        }
        void RestartForHardwareAccess()
        {
            if (SensorSupport.IsAdministrator) { footer.Text = "当前已处于管理员模式，驱动安装完成后重启青衡即可刷新硬件。"; return; }
            try
            {
                settings.EnableSensors = true; settings.Save();
                var start = new ProcessStartInfo(Application.ExecutablePath, "--wait-for-pid " + Process.GetCurrentProcess().Id) { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory };
                using (var elevated = Process.Start(start)) { if (elevated != null) CloseForReal(); }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) footer.Text = "管理员授权已取消，青衡继续普通模式监测。";
                else MessageBox.Show(this, "未能启动硬件访问模式：" + ex.Message, "青衡");
            }
        }
        void Navigate(string key)
        {
            page = key; foreach (var pair in pages) pair.Value.Visible = pair.Key == key;
            foreach (var pair in nav) { pair.Value.Selected = pair.Key == key; pair.Value.Invalidate(); }
            string[] keys = { "overview", "processes", "storage", "network", "system", "settings" };
            string[] titles = { "状态总览", "进程管理", "磁盘与存储", "网络状态", "系统与传感器", "设置与记录" };
            string[] subs = { "负载、温度与运行状态，一眼掌握", "查看资源占用，管理正在运行的程序", "查看容量与吞吐，留意剩余空间", "查看网卡速率、连接与累计流量", "查看设备信息与硬件传感器", "按需采样，数据保存在本机" };
            int index = Array.IndexOf(keys, key); heading.Text = titles[index]; subtitle.Text = subs[index];
            RefreshPage();
        }
        async Task CollectAsync()
        {
            if (busy || quitting) return; busy = true;
            try
            {
                int generation = samplingGeneration;
                bool resetCpu = rebaselineCpu;
                rebaselineCpu = false;
                bool sensors = settings.EnableSensors, keepHistory = settings.KeepHistory;
                bool processNetwork = CaptureProcessNetwork();
                Snapshot s = await Task.Run(delegate { return collector.Collect(sensors, processNetwork, resetCpu); });
                if (quitting || IsDisposed || generation != samplingGeneration) return;
                ApplySample(s);
                if (keepHistory && settings.KeepHistory && !preview)
                {
                    var changes = health.Changes.ToArray();
                    Action saveClip = settings.SaveReplays ? replay.SaveWork(AppPaths.Data) : null;
                    pendingHistory = Task.Run(delegate { history.Record(s, changes); if (saveClip != null) saveClip(); });
                    try { await pendingHistory; }
                    catch (Exception ex)
                    {
                        AppPaths.Log(ex);
                        if (saveClip != null) replay.Changed = true;
                        if (!quitting) footer.Text = "本地历史保存失败，请检查数据目录。";
                    }
                    finally { pendingHistory = null; }
                }
            }
            catch (Exception ex) { AppPaths.Log(ex); if (!quitting) { footer.Text = "采样失败：" + ex.Message; sideStatus.Text = "●  采集暂不可用"; sideStatus.ForeColor = Theme.Red; } }
            finally
            {
                busy = false;
                if (quitting) collector.Dispose();
                else if (!paused && rebaselineCpu) BeginInvoke((MethodInvoker)RefreshAfterResume);
            }
        }
        void FlushHistory()
        {
            if (preview) return;
            try
            {
                if (pendingHistory != null) pendingHistory.GetAwaiter().GetResult();
                history.Flush();
                if (settings.KeepHistory && settings.SaveReplays)
                {
                    replay.Break();
                    var action = replay.SaveWork(AppPaths.Data);
                    if (action != null) action();
                }
            }
            catch (Exception ex) { AppPaths.Log(ex); }
        }
        void ApplySample(Snapshot s)
        {
            if (current != null && (s.Time < current.Time || (s.Time - current.Time).TotalSeconds > Math.Max(15, settings.IntervalSeconds * 2))) samples.Clear();
            current = s; samples.Add(s);
            if (overlay != null && !overlay.IsDisposed && overlay.Visible) overlay.UpdateSnapshot(s, paused);
            if (supportDialog != null) supportDialog.UpdateSnapshot(s, paused);
            samples.RemoveAll(x => (s.Time - x.Time).TotalMinutes > 10);
            if (samples.Count > 600) samples.RemoveAt(0);
            // The trend cache stores scalar values only; retain process details for the latest sample.
            if (samples.Count > 1)
            {
                var previous = samples[samples.Count - 2];
                previous.ExpiredTemperatures = null;
                previous.Processes = new List<ProcessSample>(); previous.ProcessNetworks = new List<ProcessNetworkSample>(); previous.Networks = new List<NetworkSample>(); previous.Disks = new List<DiskSample>(); previous.Cores = new List<CoreLoad>(); previous.Sensors = new List<SensorSample>();
            }
            var fresh = health.Update(s, settings);
            replay.Sample(s, settings, health.Changes);
            if (replayDialog != null) replayDialog.RefreshFrames(null);
            if (!preview && !paused)
            {
                quality.OnSample(s, settings.KeepHistory);
                diskHealth.Tick();
            }
            if (settings.Notifications && fresh.Count > 0 && !preview) tray.ShowBalloonTip(5000, "青衡 · 状态提醒", fresh[0].Message, ToolTipIcon.Warning);
            tray.Text = "青衡  CPU " + OverlayMetrics.Value("cpu", s, settings) + "  内存 " + OverlayMetrics.Value("memory", s, settings);
            footer.Text = "青衡占用  " + (s.AppCpuAvailable ? Theme.Percent(s.AppCpuPercent) : "—") + " CPU · " + (s.AppMemoryAvailable ? Theme.Bytes(s.AppMemoryBytes) : "—") + " 内存    /    " + settings.IntervalSeconds + " 秒采样" + (paused ? " · 已暂停" : "") + (s.Warnings.Count > 0 ? "    /    " + s.Warnings.Count + " 项采集提示" : "");
            detailTip.SetToolTip(footer, s.Warnings.Count > 0 ? string.Join("\n", s.Warnings) + "\n\n完整说明见“系统与传感器 → 采集能力”。" : "所有监测数据仅在本机处理。");
            sampleTime.Text = "更新于 " + s.Time.ToString("HH:mm:ss");
            sideStatus.Text = paused ? "●  自动采样已暂停" : "●  监测运行中"; sideStatus.ForeColor = paused ? Theme.Orange : Theme.Accent;
            if (Visible || preview) RefreshPage();
        }
        void RefreshPage()
        {
            if (current == null) return;
            Snapshot s = current;
            if (page == "overview")
            {
                cpuCard.Value = OverlayMetrics.Value("cpu", s, settings); cpuCard.Detail = s.System.LogicalCores + " 个逻辑处理器  ·  " + s.ProcessCount + " 个进程"; cpuCard.Progress = s.CpuPercent; cpuCard.History = samples.Select(x => x.CpuAvailable ? x.CpuPercent : double.NaN).ToList(); cpuCard.Invalidate();
                memoryCard.Value = OverlayMetrics.Value("memory", s, settings); memoryCard.Detail = s.MemoryReadingAvailable ? Theme.Bytes(s.MemoryUsed) + " / " + Theme.Bytes(s.MemoryTotal) : "物理内存暂不可用"; memoryCard.Progress = s.MemoryPercent; memoryCard.History = samples.Select(x => x.MemoryReadingAvailable ? x.MemoryPercent : double.NaN).ToList();
                netCard.Value = OverlayMetrics.Value("download", s, settings); netCard.Detail = "上传  ↑ " + OverlayMetrics.Value("upload", s, settings); netCard.History = samples.Select(x => x.NetworkReceiveAvailable ? x.NetworkReceiveBytes : double.NaN).ToList();
                diskCard.Value = s.DiskReadAvailable && s.DiskWriteAvailable ? Theme.Rate(s.DiskReadBytes + s.DiskWriteBytes) : "—"; diskCard.Detail = "读 " + (s.DiskReadAvailable ? Theme.Rate(s.DiskReadBytes) : "不可用") + "  /  写 " + (s.DiskWriteAvailable ? Theme.Rate(s.DiskWriteBytes) : "不可用"); diskCard.History = samples.Select(x => x.DiskReadAvailable && x.DiskWriteAvailable ? x.DiskReadBytes + x.DiskWriteBytes : double.NaN).ToList(); diskCard.Invalidate();
                string span = "已采集 " + Theme.Duration((s.Time - samples[0].Time).TotalSeconds) + "  ·  最多保留 10 分钟";
                cpuChart.Subtitle = span; memoryChart.Subtitle = span; cpuChart.SetValues(cpuCard.History); memoryChart.SetValues(memoryCard.History);
                topGrid.Columns[0].HeaderText = settings.GroupApplications ? "应用名称" : "进程名称";
                topGrid.Columns[1].HeaderText = settings.GroupApplications ? "进程数" : "PID";
                if (settings.GroupApplications)
                    UpdateRows(topGrid, ProcessRanking.Select(s, "cpu", 5, true), p => p.Name,
                        p => new object[] { p.Name, p.GroupSize, ProcessRanking.CpuText(p), ProcessRanking.MemoryText(p) });
                else FillProcesses(topGrid, ProcessRanking.Select(s, "cpu", 5), false);
                bool complete = s.CpuAvailable && s.MemoryReadingAvailable && s.Disks.Count > 0;
                string normal = s.CpuWarmingUp ? "CPU 重新采样中" : complete ? "资源负载正常" : "部分负载指标暂不可用";
                healthLabel.Text = "●  " + (health.Summary ?? normal);
                detailTip.SetToolTip(healthLabel, healthLabel.Text);
                healthLabel.ForeColor = health.HasAlarm ? Theme.Red : health.Summary != null ? Theme.Orange : complete ? Theme.Accent : Theme.Muted;
                healthDetail.Text = "已运行 " + Theme.Duration(s.System.UptimeSeconds) + "   ·   " + s.System.MachineName;
                for (int i = 0; i < 3; i++)
                {
                    var disk = s.Disks.Skip(i).FirstOrDefault();
                    summaryNames[i].Text = disk == null ? "—" : disk.Name;
                    summaryValues[i].Text = disk == null ? "未检测到磁盘" : Theme.Bytes(disk.Free) + " 可用 · " + disk.UsedPercent.ToString("F0") + "% 已用";
                }
                summaryValues[3].Text = "CPU " + TemperatureStatus.Display("cpuTemp", s, settings) + "  /  GPU " + TemperatureStatus.Display("gpuTemp", s, settings);
                detailTip.SetToolTip(summaryValues[3], summaryValues[3].Text);
                bool pinned = GpuSelection.IsPinned(settings);
                summaryNames[4].Text = pinned ? "指定显卡" : "GPU 引擎";
                string gpuLoad = OverlayMetrics.Value("gpu", s, settings);
                summaryValues[4].Text = pinned ? gpuLoad + " · " + GpuSelection.Model(settings) : gpuLoad + " 峰值占用";
                detailTip.SetToolTip(summaryValues[4], summaryValues[4].Text);
            }
            else if (page == "processes") RefreshProcessGrid();
            else if (page == "storage")
            {
                diskSummary.Text = "读取 " + (s.DiskReadAvailable ? Theme.Rate(s.DiskReadBytes) : "不可用") + "    /    写入 " + (s.DiskWriteAvailable ? Theme.Rate(s.DiskWriteBytes) : "不可用") + "\r\n\r\n基础健康\r\n" + s.System.DiskHealth;
                UpdateRows(diskGrid, s.Disks, d => d.Name, d => new object[] {
                    d.Name, d.Label, Theme.VolumeRate(d, false), Theme.VolumeRate(d, true), d.Format,
                    Theme.Bytes(d.Total), Theme.Bytes(d.Free), Theme.Percent(d.UsedPercent) });
                foreach (DataGridViewRow row in diskGrid.Rows)
                    row.DefaultCellStyle.ForeColor = ((DiskSample)row.Tag).UsedPercent >= settings.DiskThreshold ? Theme.Orange : Theme.Text;
            }
            else if (page == "network")
            {
                networkSummary.Text = "↓ 下载 " + OverlayMetrics.Value("download", s, settings) + "     ↑ 上传 " + OverlayMetrics.Value("upload", s, settings)
                    + "\r\n" + quality.Summary;
                var values = samples.Select(x => x.NetworkReceiveAvailable ? x.NetworkReceiveBytes / 1048576d : double.NaN).ToList();
                networkChart.Maximum = Math.Max(1, values.Where(PaintUtil.IsFinite).DefaultIfEmpty(0).Max() * 1.15); networkChart.SetValues(values);
                UpdateRows(networkGrid, s.Networks, n => n.Name, n => new object[] {
                    n.Name, n.LinkUnknown ? "未知" : n.IsUp ? "已连接" : "未连接", n.Address, n.ReceiveAvailable ? Theme.Rate(n.ReceiveBytes) : "—",
                    n.SendAvailable ? Theme.Rate(n.SendBytes) : "—", n.CountersAvailable ? Theme.Bytes(n.ReceivedTotal) : "—",
                    n.Speed > 0 ? (n.Speed / 1000000d).ToString("0.#") + " Mbps" : "—" });
            }
            else if (page == "system")
            {
                systemInfo.Text = "设备名称     " + s.System.MachineName + "\n\n操作系统     " + s.System.OS + "  /  " + s.System.Architecture + "\n\n处理器         " + s.System.CPU + "\n\n显卡             " + s.System.GPU + "\n\n开机时间     " + s.System.BootTime + "    ·    已运行 " + Theme.Duration(s.System.UptimeSeconds) + "\n\n电池             " + s.System.Battery;
                UpdateRows(coreGrid, s.Cores, core => core.Name, core => new object[] { core.Name, Theme.Percent(core.Percent) });
                sensorHint.Text = settings.EnableSensors ? (s.SensorSource ?? "内置硬件采集") + " · CPU " + TemperatureStatus.Display("cpuTemp", s, settings) + " · GPU " + TemperatureStatus.Display("gpuTemp", s, settings) + "\n" + (string.IsNullOrEmpty(s.SensorStatus) ? "读取正常" : s.SensorStatus) : "内置温度读取已关闭，可在“设置与记录”中开启。";
                UpdateRows(sensorGrid, s.Sensors, x => Tuple.Create(x.Hardware, x.Source, x.Type, x.Name), x => new object[] {
                    x.Hardware, x.Name, x.Type, x.Value.ToString("0.##") + " " + x.Unit,
                    x.Source ?? "—", x.ObservedAt.HasValue ? x.ObservedAt.Value.ToString("HH:mm:ss") : "—" });
                UpdateRows(startupGrid, s.System.Startup, x => Tuple.Create(x.Location, x.Name, x.Command),
                    x => new object[] { x.Name, x.Command, x.Location });
                capabilityInfo.Text = "数据口径\r\n\r\nCPU 为采样间隔的系统忙碌时间比例；进程 CPU 按整机逻辑处理器归一化。\r\nGPU 为可读引擎的最大占用率，非整张显卡综合利用率。\r\n常规磁盘摘要为 WMI 基础状态；在“磁盘与存储 → 硬盘检查”中可按需读取 SMART / NVMe 健康与设备自检。\r\n网速排除回环；虚拟接口可能重复计数。\r\n\r\n本次采样提示\r\n\r\n" + string.Join("\r\n\r\n", s.Warnings);
            }
            else if (page == "settings")
            {
                UpdateRows(eventGrid, health.Events, x => x, x => new object[] { x.Time.ToString("MM-dd HH:mm:ss"), x.Level, x.Message });
            }
        }
        static void UpdateRows<T>(DataGridView grid, IList<T> data, Func<T, object> identity, Func<T, object[]> cells)
        {
            DataGridViewRow selected = grid.SelectedRows.Count == 0 ? null : grid.SelectedRows[0];
            int first = grid.FirstDisplayedScrollingRowIndex;
            DataGridViewRow anchor = first > 0 ? grid.Rows[first] : null;
            int column = Math.Max(0, grid.CurrentCellAddress.X);
            // Keep duplicate sensor labels as separate rows in their original order.
            var previous = grid.Rows.Cast<DataGridViewRow>().GroupBy(row => identity((T)row.Tag) ?? "")
                .ToDictionary(group => group.Key, group => new Queue<DataGridViewRow>(group));
            grid.SuspendLayout();
            try
            {
                for (int i = 0; i < data.Count; i++)
                {
                    T item = data[i];
                    Queue<DataGridViewRow> matches;
                    DataGridViewRow row;
                    if (previous.TryGetValue(identity(item) ?? "", out matches) && matches.Count > 0)
                    {
                        row = matches.Dequeue();
                        if (row.Index != i)
                        {
                            grid.Rows.Remove(row);
                            grid.Rows.Insert(i, row);
                        }
                    }
                    else
                    {
                        grid.Rows.Insert(i, 1);
                        row = grid.Rows[i];
                    }
                    row.Tag = item;
                    object[] values = cells(item);
                    for (int c = 0; c < values.Length; c++) SetCell(row, c, values[c]);
                }
                while (grid.Rows.Count > data.Count) grid.Rows.RemoveAt(grid.Rows.Count - 1);
                if (selected != null && selected.DataGridView == grid)
                {
                    if (grid.CurrentRow != selected) grid.CurrentCell = selected.Cells[column];
                    if (!selected.Selected) selected.Selected = true;
                }
                else if (grid.SelectedRows.Count != 0) grid.ClearSelection();
                int target = anchor != null && anchor.DataGridView == grid ? anchor.Index : Math.Min(first, data.Count - 1);
                if (target >= 0 && grid.FirstDisplayedScrollingRowIndex != target)
                    grid.FirstDisplayedScrollingRowIndex = target;
            }
            finally { grid.ResumeLayout(); }
        }
        void RefreshProcessGrid()
        {
            if (current == null || processGrid == null) return;
            IEnumerable<ProcessSample> list = current.Processes;
            string filter = search.Text.Trim();
            if (settings.GroupApplications)
            {
                var members = list.Where(p => p.Id > 0 && !String.IsNullOrWhiteSpace(p.Name)).ToLookup(p => p.Name, StringComparer.OrdinalIgnoreCase);
                var groups = ProcessRanking.Groups(list);
                if (filter.Length != 0) groups = groups.Where(g => g.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    members[g.Name].Any(p => p.Id.ToString().Contains(filter)));
                var rows = new List<ProcessSample>();
                int count = 0;
                foreach (var group in SortProcesses(groups))
                {
                    count++; rows.Add(group);
                    if (expandedApps.Contains(group.Name)) rows.AddRange(SortProcesses(members[group.Name]));
                }
                processGrid.Columns[0].HeaderText = "应用 · 双击展开";
                processGrid.Columns[1].HeaderText = "PID";
                processGrid.Columns[5].HeaderText = "数量 / 启动时间";
                UpdateRows(processGrid, rows, p => p.GroupSize > 0 ? (object)p.Name : Tuple.Create(p.Id, p.Started),
                    p => new object[] {
                        p.GroupSize > 0 ? (expandedApps.Contains(p.Name) ? "−  " : "+  ") + p.Name : "      " + p.Name,
                        p.GroupSize > 0 ? "" : p.Id.ToString(), ProcessRanking.CpuText(p), ProcessRanking.MemoryText(p),
                        p.ThreadsAvailable ? p.Threads.ToString() : "—", p.GroupSize > 0 ? p.GroupSize + " 个进程" :
                            p.Started.HasValue ? p.Started.Value.ToString("MM-dd HH:mm:ss") : "—" });
                foreach (DataGridViewRow row in processGrid.Rows)
                    row.DefaultCellStyle.ForeColor = ((ProcessSample)row.Tag).GroupSize > 0 ? Theme.Text : Theme.Accent;
                processCount.Text = count + " 组 · 按进程名合计，≥ 表示部分可读。共享内存可能重复计入。";
                return;
            }
            processGrid.Columns[0].HeaderText = "进程名称"; processGrid.Columns[5].HeaderText = "启动时间";
            if (filter.Length > 0) list = list.Where(x => x.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 || x.Id.ToString().Contains(filter));
            FillProcesses(processGrid, SortProcesses(list), true);
            processCount.Text = current.ProcessCount + " 个进程  ·  显示 " + processGrid.Rows.Count + " 项  ·  CPU 按整机归一化  ·  受保护进程不可结束";
        }
        IEnumerable<ProcessSample> SortProcesses(IEnumerable<ProcessSample> list)
        {
            if (processSort.SelectedIndex == 2) return list.OrderBy(x => x.Name).ThenBy(x => x.Id);
            if (processSort.SelectedIndex == 1) return list.OrderByDescending(x => x.MemoryAvailable ? x.MemoryBytes : -1).ThenBy(x => x.Name);
            return list.OrderByDescending(x => x.CpuAvailable ? x.CpuPercent : -1).ThenByDescending(x => x.MemoryBytes).ThenBy(x => x.Name);
        }
        bool ToggleApp(ProcessSample group)
        {
            if (group == null || group.GroupSize <= 0 || !settings.GroupApplications) return false;
            if (!expandedApps.Add(group.Name)) expandedApps.Remove(group.Name);
            RefreshProcessGrid(); return true;
        }
        internal static void FillProcesses(DataGridView grid, IEnumerable<ProcessSample> processes, bool detailed)
        {
            var desired = processes.ToList();
            var order = new Dictionary<int, int>(desired.Count);
            for (int i = 0; i < desired.Count; i++) order[desired[i].Id] = i;
            var rows = new Dictionary<int, DataGridViewRow>(grid.Rows.Count);
            var selected = grid.SelectedRows.Count > 0 ? grid.SelectedRows[0].Tag as ProcessSample : null;
            int first = grid.FirstDisplayedScrollingRowIndex;
            grid.SuspendLayout();
            try
            {
                for (int i = grid.Rows.Count - 1; i >= 0; i--)
                {
                    var row = grid.Rows[i];
                    var previous = row.Tag as ProcessSample;
                    int index;
                    if (previous != null && order.TryGetValue(previous.Id, out index) && previous.Started == desired[index].Started)
                        rows.Add(previous.Id, row);
                    else grid.Rows.RemoveAt(i);
                }

                bool reordered = false;
                DataGridViewRow restore = null;
                for (int i = 0; i < desired.Count; i++)
                {
                    var process = desired[i];
                    DataGridViewRow row;
                    if (!rows.TryGetValue(process.Id, out row)) row = grid.Rows[grid.Rows.Add()];
                    reordered |= row.Index != i;
                    var previous = row.Tag as ProcessSample;
                    row.Tag = process;
                    if (previous == null)
                    {
                        row.Cells[1].Value = process.Id;
                        if (detailed) row.Cells[5].Value = process.Started.HasValue ? process.Started.Value.ToString("MM-dd HH:mm:ss") : "权限不足";
                    }
                    if (previous == null || previous.Name != process.Name) SetCell(row, 0, process.Name);
                    if (previous == null || previous.CpuAvailable != process.CpuAvailable || previous.CpuPercent != process.CpuPercent)
                        SetCell(row, 2, process.CpuAvailable ? Theme.Percent(process.CpuPercent) : "—");
                    if (previous == null || previous.MemoryAvailable != process.MemoryAvailable || previous.MemoryBytes != process.MemoryBytes)
                        SetCell(row, 3, process.MemoryAvailable ? Theme.Bytes(process.MemoryBytes) : "—");
                    if (detailed && (previous == null || previous.ThreadsAvailable != process.ThreadsAvailable || previous.Threads != process.Threads))
                        SetCell(row, 4, process.ThreadsAvailable ? process.Threads.ToString() : "—");
                    if (selected != null && selected.Started.HasValue && selected.Id == process.Id && selected.Started == process.Started)
                        restore = row;
                }
                if (reordered) grid.Sort(new ProcessRowOrder(order));
                if (restore == null)
                {
                    if (grid.SelectedRows.Count > 0) grid.ClearSelection();
                }
                else if (!restore.Selected || grid.CurrentRow != restore)
                {
                    grid.CurrentCell = restore.Cells[0];
                    restore.Selected = true;
                }
                if (first >= 0 && first < grid.Rows.Count && grid.FirstDisplayedScrollingRowIndex != first)
                    grid.FirstDisplayedScrollingRowIndex = first;
            }
            finally { grid.ResumeLayout(); }
        }
        static void SetCell(DataGridViewRow row, int column, object value)
        {
            var cell = row.Cells[column];
            if (!Object.Equals(cell.Value, value)) cell.Value = value;
        }
        sealed class ProcessRowOrder : System.Collections.IComparer
        {
            readonly Dictionary<int, int> order;
            internal ProcessRowOrder(Dictionary<int, int> indices) { order = indices; }
            public int Compare(object left, object right)
            {
                int a = ((ProcessSample)((DataGridViewRow)left).Tag).Id;
                int b = ((ProcessSample)((DataGridViewRow)right).Tag).Id;
                return order[a].CompareTo(order[b]);
            }
        }
        void EndSelectedProcess()
        {
            var row = processGrid.SelectedRows.Cast<DataGridViewRow>().FirstOrDefault(); var process = row == null ? null : row.Tag as ProcessSample;
            string refusal = ProcessActions.Refusal(process);
            if (refusal != null) { MessageBox.Show(this, refusal, "青衡", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (MessageBox.Show(this, "结束 " + process.Name + "（PID " + process.Id + "）？\n未保存的工作可能丢失。", "确认结束进程", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try { ProcessActions.End(process); footer.Text = "已结束 " + process.Name + "，下次采样后刷新。"; }
            catch (Exception ex) { MessageBox.Show(this, "未能结束进程：" + ex.Message, "青衡", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }
        void TogglePause()
        {
            samplingGeneration++;
            paused = !paused; pauseButton.Text = paused ? "继续监测" : "暂停监测";
            collector.SuspendProcessNetwork(!CaptureProcessNetwork());
            if (paused) { timer.Stop(); quality.Pause(); replay.StopClips(); }
            else { rebaselineCpu = true; timer.Start(); }
            health.ResetPending(); sideStatus.Text = paused ? "●  自动采样已暂停" : "●  监测运行中"; sideStatus.ForeColor = paused ? Theme.Orange : Theme.Accent;
            if (paused && overlay != null && overlay.Visible && current != null) overlay.UpdateSnapshot(current, true);
            if (supportDialog != null) supportDialog.UpdateSnapshot(current, paused);
            if (replayDialog != null) replayDialog.RefreshFrames(null);
            if (page == "network" && current != null) RefreshPage();
            footer.Text = paused ? "自动采样已暂停，可点击立即刷新获取一次数据。" : "正在重新采集 CPU 使用率…";
            if (!paused) RefreshAfterResume();
        }
        async void RefreshAfterResume()
        {
            if (rebaselineCpu && !paused && !quitting) await CollectAsync();
        }
        bool CaptureProcessNetwork()
        {
            return !preview && !paused && settings.OverlayEnabled && !settings.OverlayLocked && settings.OverlayItems != null && settings.OverlayItems.Any(x => x == "download" || x == "upload");
        }
        void ExportReport()
        {
            if (current == null) { MessageBox.Show(this, "请等待首次采样完成。", "青衡"); return; }
            using (var dialog = new SaveFileDialog { Title = "导出本地状态报告（包含设备名、进程与网络信息）", Filter = "JSON 状态报告|*.json", FileName = "青衡状态-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json", InitialDirectory = AppPaths.Data })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string json = ReportJson.Build(current, samples, health.Events);
                    File.WriteAllText(dialog.FileName, json, new UTF8Encoding(true)); footer.Text = "报告已保存：" + dialog.FileName;
                }
                catch (Exception ex) { MessageBox.Show(this, "导出失败：" + ex.Message, "青衡"); }
            }
        }
        void Open(string target)
        { try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(this, "无法打开：" + ex.Message, "青衡"); } }
        void Restore() { Show(); WindowState = FormWindowState.Normal; Activate(); RefreshPage(); }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == Program.CloseForUpdateMessage)
            {
                if (!IsDisposed && !Disposing) BeginInvoke((MethodInvoker)delegate { CloseForReal(); });
                message.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref message);
        }
        public void CloseForReal() { quitting = true; Close(); }
        public void CapturePreview(string path)
        {
            collector.Collect(false); System.Threading.Thread.Sleep(1200);
            ApplySample(collector.Collect(false)); Application.DoEvents();
            using (var bitmap = new Bitmap(Width, Height)) { DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height)); bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png); }
        }
    }
}
