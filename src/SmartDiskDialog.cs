using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace QingMonitor
{
    public sealed class SmartDiskDialog : Form
    {
        readonly SmartDiskReader reader = new SmartDiskReader();
        readonly Font bodyFont, headingFont, emphasisFont, monoFont;
        readonly bool readOnShown;
        readonly DataGridView deviceGrid, attributesGrid;
        readonly Button scanButton, refreshButton, saveButton, shortButton, longButton, abortButton;
        readonly Label selectedHeading, statusLabel;
        readonly TextBox summaryText, selfTestText, rawText;
        readonly TabControl tabs;
        SmartDiskReport report;
        bool busy, updatingRows, closing, readerDisposed;

        internal SmartDiskReport CurrentReport { get { return report; } }
        internal bool WorkInProgress { get { return busy; } }
        internal SmartDiskDevice SelectedDevice
        {
            get { return deviceGrid.SelectedRows.Count == 0 ? null : deviceGrid.SelectedRows[0].Tag as SmartDiskDevice; }
        }

        public SmartDiskDialog() : this(true) { }

        // UI fixtures can render a report without issuing hardware commands.
        internal SmartDiskDialog(bool readOnShown)
        {
            this.readOnShown = readOnShown;
            bodyFont = Theme.Font(9F); headingFont = Theme.Font(16F, FontStyle.Bold);
            emphasisFont = Theme.Font(11F, FontStyle.Bold); monoFont = new Font("Consolas", 9F);
            SuspendLayout();
            Font = bodyFont; Text = "青衡 · 硬盘检查"; Name = "smartDiskDialog";
            BackColor = Theme.Bg; ForeColor = Theme.Text;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1060, 780); MinimumSize = new Size(880, 660);
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            MinimizeBox = false;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22, 18, 22, 16), ColumnCount = 1, RowCount = 6, Margin = Padding.Empty };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 156));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            var heading = TextLabel("硬盘健康检查", Theme.Text); heading.Font = headingFont;
            heading.Margin = new Padding(0, 0, 0, 8); layout.Controls.Add(heading, 0, 0);
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0, 0, 0, 6), Padding = Padding.Empty };
            scanButton = MakeButton("重新扫描", "scanButton", true); scanButton.Click += async delegate { await ScanAsync(); };
            refreshButton = MakeButton("刷新所选", "refreshButton", false); refreshButton.Click += async delegate { await RefreshSelectedAsync(); };
            saveButton = MakeButton("导出报告", "saveButton", false); saveButton.Click += delegate { SaveReport(); };
            toolbar.Controls.Add(scanButton); toolbar.Controls.Add(refreshButton); toolbar.Controls.Add(saveButton);
            layout.Controls.Add(toolbar, 0, 1);

            var note = TextLabel("按需读取 SMART / NVMe 数据。下方按物理硬盘列出，盘符与物理硬盘不一定一一对应。", Theme.Muted);
            note.Margin = new Padding(0, 0, 0, 10); layout.Controls.Add(note, 0, 2);

            deviceGrid = MakeGrid("deviceGrid", "物理设备", "硬盘型号", "协议", "容量", "健康状态", "温度");
            deviceGrid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            deviceGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            deviceGrid.Margin = new Padding(0, 0, 0, 10);
            deviceGrid.Columns[0].FillWeight = 90; deviceGrid.Columns[1].FillWeight = 270;
            deviceGrid.Columns[2].FillWeight = 66; deviceGrid.Columns[3].FillWeight = 82;
            deviceGrid.Columns[4].FillWeight = 100; deviceGrid.Columns[5].FillWeight = 68;
            foreach (DataGridViewColumn column in deviceGrid.Columns) column.MinimumWidth = column.Index == 1 ? 160 : 62;
            deviceGrid.SelectionChanged += delegate { if (!updatingRows) RefreshSelection(); };
            layout.Controls.Add(deviceGrid, 0, 3);

            tabs = new TabControl { Name = "smartTabs", Dock = DockStyle.Fill, Margin = Padding.Empty, Font = bodyFont };
            var overview = NewTab("健康概览");
            var overviewLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            overviewLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); overviewLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); overviewLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            selectedHeading = TextLabel("选择一块物理硬盘", Theme.Text); selectedHeading.Name = "selectedHeading"; selectedHeading.Font = emphasisFont;
            selectedHeading.Margin = new Padding(0, 0, 0, 12); overviewLayout.Controls.Add(selectedHeading, 0, 0);
            summaryText = DetailText("summaryText", false); overviewLayout.Controls.Add(summaryText, 0, 1); overview.Controls.Add(overviewLayout); tabs.TabPages.Add(overview);

            var attributes = NewTab("SMART 属性");
            attributesGrid = MakeGrid("attributesGrid", "ID", "属性名称", "当前值", "最差值", "阈值", "原始值", "状态");
            attributesGrid.DefaultCellStyle.WrapMode = DataGridViewTriState.True; attributesGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            attributesGrid.Columns[0].FillWeight = 40; attributesGrid.Columns[1].FillWeight = 180;
            attributesGrid.Columns[2].FillWeight = attributesGrid.Columns[3].FillWeight = attributesGrid.Columns[4].FillWeight = 58;
            attributesGrid.Columns[5].FillWeight = 125; attributesGrid.Columns[6].FillWeight = 95;
            foreach (DataGridViewColumn column in attributesGrid.Columns) column.MinimumWidth = column.Index == 1 ? 150 : 52;
            attributes.Controls.Add(attributesGrid); tabs.TabPages.Add(attributes);

            var tests = NewTab("自检与日志");
            var testLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
            testLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); testLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); testLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); testLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var testActions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0, 0, 0, 8), Padding = Padding.Empty };
            shortButton = MakeButton("短自检", "shortButton", false); shortButton.Click += async delegate { await StartSelfTestAsync(false); };
            longButton = MakeButton("长自检", "longButton", false); longButton.Click += async delegate { await StartSelfTestAsync(true); };
            abortButton = MakeButton("中止本次自检", "abortButton", false); abortButton.Width = 132; abortButton.ForeColor = Theme.Orange; abortButton.Click += async delegate { await AbortSelfTestAsync(); };
            testActions.Controls.Add(shortButton); testActions.Controls.Add(longButton); testActions.Controls.Add(abortButton); testLayout.Controls.Add(testActions, 0, 0);
            selfTestText = DetailText("selfTestText", false); testLayout.Controls.Add(selfTestText, 0, 1);
            var testNote = TextLabel("自检在硬盘内部运行。点击“刷新所选”查看进度，核实本次自检后可中止。关闭窗口后测试继续。", Theme.Muted);
            testNote.Margin = new Padding(0, 10, 0, 0); testLayout.Controls.Add(testNote, 0, 2); tests.Controls.Add(testLayout); tabs.TabPages.Add(tests);

            var raw = NewTab("原始 JSON"); rawText = DetailText("rawText", true); rawText.Font = monoFont; raw.Controls.Add(rawText); tabs.TabPages.Add(raw);
            layout.Controls.Add(tabs, 0, 4);

            statusLabel = TextLabel("尚未读取。部分硬盘需要管理员权限；权限不足时，请手动以管理员身份运行青衡后重试。", Theme.Muted);
            statusLabel.Name = "statusLabel"; statusLabel.Margin = new Padding(0, 12, 0, 0); layout.Controls.Add(statusLabel, 0, 5);
            ResumeLayout(true);
            UpdateActions();
            Shown += async delegate
            {
                Rectangle work = Screen.FromControl(this).WorkingArea;
                MinimumSize = new Size(Math.Min(880, work.Width), Math.Min(660, work.Height));
                ClientSize = new Size(Math.Min(ClientSize.Width, work.Width - (Width - ClientSize.Width)), Math.Min(ClientSize.Height, work.Height - (Height - ClientSize.Height)));
                if (readOnShown) await ScanAsync();
            };
            FormClosing += delegate { closing = true; };
            FormClosed += delegate { DisposeReader(); };
        }

        static Label TextLabel(string text, Color color)
        {
            return new Label { Text = text, Dock = DockStyle.Fill, AutoSize = true, AutoEllipsis = false, ForeColor = color, BackColor = Color.Transparent, UseCompatibleTextRendering = false, Margin = Padding.Empty };
        }

        static Button MakeButton(string text, string name, bool primary)
        {
            var button = new SmartActionButton { Name = name, Text = text, Width = 112, Height = 36, FlatStyle = FlatStyle.Flat, BackColor = primary ? Theme.Accent : Theme.Surface2, ForeColor = primary ? Theme.Bg : Theme.Text, Margin = new Padding(0, 0, 8, 6), UseVisualStyleBackColor = false, Cursor = Cursors.Hand };
            button.FlatAppearance.BorderSize = primary ? 0 : 1; button.FlatAppearance.BorderColor = Theme.Border;
            return button;
        }

        static DataGridView MakeGrid(string name, params string[] columns)
        {
            var grid = new DataGridView { Name = name, Dock = DockStyle.Fill, Margin = Padding.Empty };
            Theme.StyleGrid(grid); grid.RowTemplate.Height = 32; grid.ColumnHeadersHeight = 36;
            grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(7, 0, 5, 0); grid.DefaultCellStyle.Padding = new Padding(7, 5, 5, 5);
            foreach (string column in columns) grid.Columns.Add(column, column);
            foreach (DataGridViewColumn column in grid.Columns) { column.SortMode = DataGridViewColumnSortMode.NotSortable; column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; }
            return grid;
        }

        static TabPage NewTab(string title) { return new TabPage(title) { BackColor = Theme.Surface, ForeColor = Theme.Text, Padding = new Padding(14) }; }

        static TextBox DetailText(string name, bool horizontalScroll)
        {
            return new TextBox { Name = name, Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Theme.Surface, ForeColor = Theme.Text, WordWrap = !horizontalScroll, ScrollBars = horizontalScroll ? ScrollBars.Both : ScrollBars.Vertical, Margin = Padding.Empty };
        }

        bool CanUpdate { get { return !closing && !IsDisposed && !Disposing; } }

        async Task ScanAsync()
        {
            if (busy || !CanUpdate) return;
            SetBusy("正在扫描物理硬盘并读取健康数据…");
            try
            {
                SmartDiskReport result = await Task.Run(delegate { return reader.ReadAll(); });
                if (CanUpdate) ApplyReport(result);
            }
            catch (Exception ex) { if (CanUpdate) ShowError("无法读取硬盘：" + ex.Message); }
            finally { if (CanUpdate) { busy = false; UpdateActions(); } }
        }

        async Task RefreshSelectedAsync()
        {
            SmartDiskDevice device = SelectedDevice;
            if (busy || device == null || !CanUpdate) return;
            SetBusy("正在刷新 " + Display(device.Model, device.Name) + "…");
            try
            {
                SmartDiskDevice result = await Task.Run(delegate { return reader.ReadDevice(device); });
                if (CanUpdate)
                {
                    ReplaceDevice(device, result);
                    statusLabel.Text = "已刷新所选硬盘，其余为上次扫描结果。最近读取 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    statusLabel.ForeColor = Theme.Muted;
                }
            }
            catch (Exception ex) { if (CanUpdate) ShowError("刷新失败：" + ex.Message); }
            finally { if (CanUpdate) { busy = false; UpdateActions(); } }
        }

        internal void ApplyReport(SmartDiskReport value)
        {
            if (!CanUpdate) return;
            SmartDiskDevice previous = SelectedDevice;
            report = value ?? new SmartDiskReport { CapturedAt = DateTime.Now, Status = "未返回检测结果。" };
            updatingRows = true;
            try
            {
                deviceGrid.Rows.Clear();
                foreach (SmartDiskDevice device in report.Devices ?? new List<SmartDiskDevice>()) AddDeviceRow(device);
                deviceGrid.ClearSelection();
                DataGridViewRow selected = deviceGrid.Rows.Cast<DataGridViewRow>().FirstOrDefault(x => SameAddress(x.Tag as SmartDiskDevice, previous));
                if (selected == null && deviceGrid.Rows.Count > 0) selected = deviceGrid.Rows[0];
                if (selected != null) { selected.Selected = true; deviceGrid.CurrentCell = selected.Cells[0]; }
            }
            finally { updatingRows = false; }
            statusLabel.Text = Display(report.Status, "读取完成。") + "  ·  " + report.CapturedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            statusLabel.ForeColor = Theme.Muted; RefreshSelection();
        }

        void AddDeviceRow(SmartDiskDevice device)
        {
            if (device == null) return;
            int index = deviceGrid.Rows.Add(Display(device.Name, "—"), Display(device.Model, "未读取到型号"), Display(device.Protocol, device.Type), device.CapacityBytes.HasValue ? Theme.Bytes(device.CapacityBytes.Value) : "—", HealthText(device), device.TemperatureC.HasValue ? device.TemperatureC.Value.ToString("0.#", CultureInfo.InvariantCulture) + " °C" : "—");
            DataGridViewRow row = deviceGrid.Rows[index]; row.Tag = device;
            row.Cells[4].Style.ForeColor = HealthColor(device);
        }

        void ReplaceDevice(SmartDiskDevice previous, SmartDiskDevice updated)
        {
            if (updated == null || report == null) return;
            int index = report.Devices.FindIndex(x => SameAddress(x, previous));
            if (index >= 0) report.Devices[index] = updated;
            ApplyReport(report);
        }

        void RefreshSelection()
        {
            SmartDiskDevice device = SelectedDevice;
            attributesGrid.Rows.Clear();
            if (device == null)
            {
                selectedHeading.Text = "选择一块物理硬盘"; selectedHeading.ForeColor = Theme.Text;
                summaryText.Text = "暂无可显示的硬盘数据。\r\n\r\n" + (report == null ? "点击“重新扫描”开始读取。" : report.Status) + "\r\n\r\n如提示权限不足，请手动以管理员身份运行青衡后重试。";
                selfTestText.Text = "选择硬盘后可查看它支持的自检类型及日志。"; rawText.Clear(); UpdateActions(); return;
            }
            selectedHeading.Text = Display(device.Model, device.Name) + "  ·  " + HealthText(device); selectedHeading.ForeColor = HealthColor(device);
            var summary = new StringBuilder();
            Append(summary, "健康状态", Display(device.Status, HealthText(device)) + "  ·  温度 " + (device.TemperatureC.HasValue ? device.TemperatureC.Value.ToString("0.#", CultureInfo.InvariantCulture) + " °C" : "未提供"));
            List<SmartDiskMetric> metrics = (device.Metrics ?? new List<SmartDiskMetric>()).Where(x => x != null).ToList();
            foreach (SmartDiskMetric metric in metrics.Where(x => !IdentityMetric(x.Name)).OrderBy(x => MetricPriority(x.Name))) Append(summary, metric.Name, metric.Value);
            summary.AppendLine();
            summary.AppendLine("设备信息");
            Append(summary, "型号", Display(device.Model, "未提供"));
            Append(summary, "物理设备", Display(device.Name, "—") + "  ·  类型 " + Display(device.Type, "—") + "  ·  协议 " + Display(device.Protocol, "—"));
            Append(summary, "序列号", Display(device.Serial, "未提供"));
            Append(summary, "总容量", device.CapacityBytes.HasValue ? Theme.Bytes(device.CapacityBytes.Value) : "未提供");
            SmartDiskMetric firmware = metrics.FirstOrDefault(x => x.Name == "固件");
            if (firmware != null) Append(summary, firmware.Name, firmware.Value);
            if (device.Messages != null && device.Messages.Count > 0) { summary.AppendLine(); summary.AppendLine("读取提示"); foreach (string message in device.Messages) if (!string.IsNullOrWhiteSpace(message)) summary.AppendLine(message); }
            summary.AppendLine(); summary.Append("SMART 未报告异常并不保证硬盘不会故障；未公开的项目按不可用处理。");
            summaryText.Text = summary.ToString(); summaryText.SelectionStart = 0; summaryText.ScrollToCaret();
            foreach (SmartDiskAttribute attribute in device.Attributes ?? new List<SmartDiskAttribute>())
            {
                if (attribute == null) continue;
                attributesGrid.Rows.Add(attribute.Id.ToString(CultureInfo.InvariantCulture), attribute.Name, attribute.Current, attribute.Worst, attribute.Threshold, attribute.Raw, attribute.Status);
            }
            if (attributesGrid.Rows.Count == 0) attributesGrid.Rows.Add("—", device.Protocol != null && device.Protocol.IndexOf("NVMe", StringComparison.OrdinalIgnoreCase) >= 0 ? "NVMe 使用健康日志，详见“健康概览”。" : "设备未提供 ATA 属性表，详见健康概览和读取提示。", "—", "—", "—", "—", "—");
            var selfTest = new StringBuilder();
            Append(selfTest, "自检能力", device.SelfTestSupported ? "设备明确报告支持" : "不支持或未能确认");
            Append(selfTest, "当前状态", Display(device.SelfTestStatus, "未提供自检状态或日志"));
            if (device.SelfTestRunning) Append(selfTest, "运行中", device.SelfTestRemainingPercent.HasValue ? "剩余 " + device.SelfTestRemainingPercent.Value + "%" : "是，设备未提供进度");
            if (device.ShortTestMinutes.HasValue) Append(selfTest, "短自检预计耗时", Minutes(device.ShortTestMinutes));
            if (device.ExtendedTestMinutes.HasValue) Append(selfTest, "长自检预计耗时", Minutes(device.ExtendedTestMinutes));
            if (!device.CanStartSelfTest && !device.SelfTestRunning) selfTest.AppendLine("\r\n仅在数据读取成功、设备身份可核验且明确支持自检时，才能启动测试。");
            if (device.SelfTestRunning && !device.CanAbortSelfTest) selfTest.AppendLine("\r\n请刷新以核验本窗口的启动记录、当前测试类型、进度和完成日志。设备信息不足或任务已变化时仅可查看。");
            selfTest.AppendLine("\r\n自检检查硬盘本身，不代替文件系统检查或数据恢复。报告不完整时，请查看“原始 JSON”中的具体原因。");
            selfTestText.Text = selfTest.ToString(); selfTestText.SelectionStart = 0; selfTestText.ScrollToCaret();
            rawText.Text = Display(device.RawJson, "未返回原始 JSON。"); rawText.SelectionStart = 0; rawText.ScrollToCaret();
            UpdateActions();
        }

        async Task StartSelfTestAsync(bool extended)
        {
            SmartDiskDevice device = SelectedDevice;
            if (busy || device == null || !device.CanStartSelfTest || !CanUpdate) return;
            string kind = extended ? "长自检" : "短自检";
            string estimate = Minutes(extended ? device.ExtendedTestMinutes : device.ShortTestMinutes);
            string prompt = "将在以下物理硬盘上启动" + kind + "：\r\n\r\n" + Display(device.Model, "未知型号") + "\r\n" + device.Name + "\r\n\r\n预计耗时：" + estimate + "。\r\n测试不修改用户文件，会增加硬盘负载并可能影响读写性能。" + (extended ? "长自检可能持续数小时。" : "") + "\r\n\r\n是否开始？";
            if (MessageBox.Show(this, prompt, "青衡 · 启动" + kind, MessageBoxButtons.OKCancel, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            await RunSelfTestOperation(device, "正在提交" + kind + "…", delegate { return reader.StartSelfTest(device, extended); });
        }

        async Task AbortSelfTestAsync()
        {
            SmartDiskDevice device = SelectedDevice;
            if (busy || device == null || !device.CanAbortSelfTest || !CanUpdate) return;
            if (MessageBox.Show(this, "中止本窗口在以下硬盘发起的自检？\r\n\r\n" + Display(device.Model, device.Name) + "\r\n" + device.Name, "青衡 · 中止自检", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            await RunSelfTestOperation(device, "正在中止本次自检…", delegate { return reader.AbortSelfTest(device); });
        }

        async Task RunSelfTestOperation(SmartDiskDevice previous, string message, Func<SmartDiskOperation> action)
        {
            SetBusy(message);
            try
            {
                SmartDiskOperation result = await Task.Run(action);
                if (CanUpdate)
                {
                    if (result != null && result.Device != null) ReplaceDevice(previous, result.Device);
                    statusLabel.Text = result == null ? "未收到操作结果，请刷新所选硬盘确认状态。" : result.Message;
                    statusLabel.ForeColor = result != null && result.Success ? Theme.Accent : Theme.Orange;
                    tabs.SelectedIndex = 2;
                }
            }
            catch (Exception ex) { if (CanUpdate) ShowError("操作未完成：" + ex.Message + "。请刷新所选硬盘确认状态。"); }
            finally { if (CanUpdate) { busy = false; UpdateActions(); } }
        }

        void SaveReport()
        {
            if (busy || report == null || !CanUpdate) return;
            using (var dialog = new SaveFileDialog { Title = "保存本地硬盘检查报告", Filter = "JSON 报告 (*.json)|*.json", DefaultExt = "json", AddExtension = true, FileName = "青衡-硬盘检查-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var serializer = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
                    File.WriteAllText(dialog.FileName, serializer.Serialize(new { tool = "smartmontools smartctl 7.5", exportedAt = DateTime.Now.ToString("o", CultureInfo.InvariantCulture), report = report }), new UTF8Encoding(true));
                    statusLabel.Text = "报告已保存：" + dialog.FileName; statusLabel.ForeColor = Theme.Accent;
                }
                catch (Exception ex) { ShowError("报告保存失败：" + ex.Message); }
            }
        }

        void SetBusy(string message) { busy = true; statusLabel.Text = message; statusLabel.ForeColor = Theme.Muted; UpdateActions(); }
        void ShowError(string message) { statusLabel.Text = message; statusLabel.ForeColor = Theme.Orange; }
        void UpdateActions()
        {
            SmartDiskDevice device = SelectedDevice;
            scanButton.Enabled = !busy; refreshButton.Enabled = !busy && device != null;
            saveButton.Enabled = !busy && report != null; deviceGrid.Enabled = !busy;
            shortButton.Enabled = longButton.Enabled = !busy && device != null && device.CanStartSelfTest;
            abortButton.Enabled = !busy && device != null && device.CanAbortSelfTest;
            UseWaitCursor = busy;
        }

        static string Display(string value, string fallback) { return string.IsNullOrWhiteSpace(value) ? fallback : value; }
        static bool SameAddress(SmartDiskDevice a, SmartDiskDevice b) { return a != null && b != null && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Type, b.Type, StringComparison.OrdinalIgnoreCase); }
        static bool PartialData(SmartDiskDevice device) { return device.ReadSucceeded && ((device.Status ?? "").Contains("部分项目不可用") || (device.Messages != null && device.Messages.Any(x => x != null && x.Contains("部分可选命令未完成")))); }
        static string HealthText(SmartDiskDevice device) { return !device.ReadSucceeded ? "读取不可用" : device.Passed == false ? "健康告警" : device.Warning ? "需要关注" : PartialData(device) ? "部分数据可用" : device.Passed == true ? "未报告异常" : "健康未知"; }
        static Color HealthColor(SmartDiskDevice device) { return device.Passed == false ? Theme.Red : device.Warning ? Theme.Orange : PartialData(device) ? Theme.Muted : device.ReadSucceeded && device.Passed == true ? Theme.Accent : Theme.Muted; }
        static bool IdentityMetric(string name) { return new[] { "型号", "序列号", "固件", "协议", "容量", "总容量", "温度", "SMART 健康结论", "设备类型", "物理设备" }.Contains(name); }
        static int MetricPriority(string name)
        {
            if (name == "额定耐久度已用") return 0;
            if (name == "可用备用空间") return 1;
            if (name == "累计通电" || name == "累计通电（小时）") return 2;
            if (name == "累计读取") return 3;
            if (name == "累计写入") return 4;
            if (name == "介质与数据完整性错误" || (name ?? "").StartsWith("重映射扇区") || (name ?? "").StartsWith("当前待定扇区") || (name ?? "").StartsWith("离线不可恢复扇区")) return 5;
            if (name == "NVMe 严重警告位") return 6;
            if (name == "通电次数") return 7;
            return 20;
        }
        static string Minutes(int? minutes) { return minutes.HasValue && minutes.Value > 0 ? minutes.Value.ToString(CultureInfo.InvariantCulture) + " 分钟" : "设备未提供"; }
        static void Append(StringBuilder builder, string name, string value) { builder.Append(Display(name, "项目")).Append("  ").AppendLine(Display(value, "未提供")); }

        void DisposeReader() { if (!readerDisposed) { readerDisposed = true; reader.Dispose(); } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { closing = true; DisposeReader(); }
            base.Dispose(disposing);
            if (disposing) { bodyFont.Dispose(); headingFont.Dispose(); emphasisFont.Dispose(); monoFont.Dispose(); }
        }

        sealed class SmartActionButton : Button
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Enabled) { base.OnPaint(e); return; }
                e.Graphics.Clear(Theme.Surface2);
                using (var border = new Pen(Theme.Border)) e.Graphics.DrawRectangle(border, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
        }
    }
}
