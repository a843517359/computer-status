using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace QingMonitor
{
    public sealed class FloatingSettingsDialog : Form
    {
        readonly Settings draft;
        readonly CheckBox enabledCheck, topMostCheck, lockedCheck, topProcessesCheck, groupAppsCheck;
        readonly NumericUpDown opacityInput, fontSizeInput, processCountInput;
        readonly CheckedListBox metricList;
        readonly ComboBox driveInput, gpuInput, processSortInput;
        readonly Font dialogFont, headingFont;

        public Settings ResultSettings { get; private set; }

        public FloatingSettingsDialog(Settings original, Snapshot snapshot = null, Func<Snapshot> currentSnapshot = null)
        {
            var serializer = new JavaScriptSerializer();
            draft = serializer.Deserialize<Settings>(serializer.Serialize(original ?? new Settings()));
            draft.Validate();
            Text = "青衡 · 悬浮窗设置";
            dialogFont = Theme.Font(9.5F);
            headingFont = Theme.Font(16, FontStyle.Bold);
            Font = dialogFont;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(520, 720);
            MinimumSize = new Size(510, 640);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22, 18, 22, 14), ColumnCount = 1, RowCount = 10 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 62, 32, 34, 70, 27 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            Controls.Add(layout);

            var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 33)); heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var title = Label("桌面上的状态一览", Theme.Text); title.Font = headingFont;
            var subtitle = Label("选择关注的指标，调整通透感与文字大小。", Theme.Muted);
            heading.Controls.Add(title, 0, 0); heading.Controls.Add(subtitle, 0, 1); layout.Controls.Add(heading, 0, 0);

            enabledCheck = Check("显示桌面悬浮窗", "enabledCheck", draft.OverlayEnabled);
            layout.Controls.Add(enabledCheck, 0, 1);
            var options = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            topMostCheck = Check("始终置顶", "topMostCheck", draft.OverlayTopMost); topMostCheck.Width = 180;
            lockedCheck = Check("锁定悬浮窗", "lockedCheck", draft.OverlayLocked); lockedCheck.Width = 180;
            options.Controls.Add(topMostCheck); options.Controls.Add(lockedCheck); layout.Controls.Add(options, 0, 2);

            var appearance = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2 };
            appearance.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
            appearance.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            appearance.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 75));
            appearance.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            appearance.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            appearance.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            appearance.Controls.Add(Label("不透明度", Theme.Text), 0, 0);
            opacityInput = Number("opacityInput", 40, 100, draft.OverlayOpacity); appearance.Controls.Add(opacityInput, 1, 0);
            appearance.Controls.Add(Label("字号 pt", Theme.Text), 2, 0);
            fontSizeInput = Number("fontSizeInput", 9, 14, draft.OverlayFontSize); appearance.Controls.Add(fontSizeInput, 3, 0);
            var appearanceHint = Label("40% 更通透，100% 完全不透明。", Theme.Muted); appearance.SetColumnSpan(appearanceHint, 4); appearance.Controls.Add(appearanceHint, 0, 1);
            layout.Controls.Add(appearance, 0, 3);
            layout.Controls.Add(Label("显示指标  ·  勾选后按列表顺序展示", Theme.Text), 0, 4);

            var metricArea = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            metricArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            metricArea.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            metricList = new CheckedListBox { Name = "metricList", Dock = DockStyle.Fill, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, CheckOnClick = true, IntegralHeight = false };
            string[] selected = draft.OverlayItems ?? new string[0];
            foreach (string key in selected.Concat(OverlayMetrics.Keys).Distinct()) metricList.Items.Add(new MetricChoice(key), selected.Contains(key));
            metricArea.Controls.Add(metricList, 0, 0);
            var order = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new Padding(5, 0, 0, 0) };
            Button up = Button("上移", "upButton", false); up.Width = 74; up.Margin = new Padding(0, 0, 0, 7); up.Click += delegate { MoveMetric(-1); };
            Button down = Button("下移", "downButton", false); down.Width = 74; down.Margin = new Padding(0, 0, 0, 7); down.Click += delegate { MoveMetric(1); };
            order.Controls.Add(up); order.Controls.Add(down); metricArea.Controls.Add(order, 1, 0); layout.Controls.Add(metricArea, 0, 5);

            var processes = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, Padding = new Padding(0, 5, 0, 0) };
            processes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184));
            processes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            processes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60));
            processes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
            processes.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            processes.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var processHeading = Label("高占用程序", Theme.Text); processes.Controls.Add(processHeading, 0, 0);
            groupAppsCheck = Check("按同名应用合并排行", "groupAppsCheck", draft.OverlayGroupApplications);
            processes.SetColumnSpan(groupAppsCheck, 3); processes.Controls.Add(groupAppsCheck, 1, 0);
            topProcessesCheck = Check("显示高占用程序", "topProcessesCheck", draft.OverlayShowTopProcesses); topProcessesCheck.Width = 180;
            processSortInput = new ComboBox { Name = "processSortInput", Dock = DockStyle.Top, BackColor = Theme.Surface2, ForeColor = Theme.Text, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 3, 12, 0) };
            processSortInput.Items.AddRange(new object[] { "CPU 优先", "内存优先" });
            processSortInput.SelectedIndex = draft.OverlayProcessSort == "memory" ? 1 : 0;
            processCountInput = Number("processCountInput", 1, 5, draft.OverlayProcessCount); processCountInput.Margin = new Padding(0, 3, 0, 0);
            processSortInput.Enabled = processCountInput.Enabled = topProcessesCheck.Checked;
            topProcessesCheck.CheckedChanged += delegate { processSortInput.Enabled = processCountInput.Enabled = topProcessesCheck.Checked; };
            processes.Controls.Add(topProcessesCheck, 0, 1); processes.Controls.Add(processSortInput, 1, 1); processes.Controls.Add(Label("数量", Theme.Text), 2, 1); processes.Controls.Add(processCountInput, 3, 1);
            layout.Controls.Add(processes, 0, 6);

            var hardware = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 2 };
            hardware.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            hardware.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            hardware.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            hardware.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            hardware.Controls.Add(Label("剩余空间", Theme.Text), 0, 0);
            driveInput = new ComboBox { Name = "driveInput", Dock = DockStyle.Fill, BackColor = Theme.Surface2, ForeColor = Theme.Text, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
            PopulateDrives();
            hardware.Controls.Add(driveInput, 1, 0);
            hardware.Controls.Add(Label("监控显卡", Theme.Text), 0, 1);
            gpuInput = new ComboBox { Name = "gpuInput", Dock = DockStyle.Fill, BackColor = Theme.Surface2, ForeColor = Theme.Text, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
            PopulateGpus(snapshot);
            if (currentSnapshot != null) gpuInput.DropDown += delegate { PopulateGpus(currentSnapshot()); };
            hardware.Controls.Add(gpuInput, 1, 1);
            layout.Controls.Add(hardware, 0, 7);
            var note = Label("固定显卡需开启内置硬件温度采集。解锁后可拖动边缘调整大小，悬停指标查看详情。程序网速排行需管理员权限。", Theme.Muted);
            note.AutoSize = false; note.Dock = DockStyle.Fill; layout.Controls.Add(note, 0, 8);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
            Button ok = Button("确定", "okButton", true); ok.Click += delegate { Confirm(); };
            Button cancel = Button("取消", "cancelButton", false); cancel.DialogResult = DialogResult.Cancel;
            Button resetSize = Button("恢复自动尺寸", "resetSizeButton", false); resetSize.Width = 128;
            resetSize.Click += delegate { draft.OverlayWidth = 0; draft.OverlayHeight = 0; resetSize.Text = "已选自动尺寸"; };
            buttons.Controls.Add(ok); buttons.Controls.Add(cancel); buttons.Controls.Add(resetSize); layout.Controls.Add(buttons, 0, 9);
            AcceptButton = ok; CancelButton = cancel;
        }

        private void Confirm()
        {
            string[] selected = metricList.CheckedItems.Cast<MetricChoice>().Select(x => x.Key).ToArray();
            if (enabledCheck.Checked && selected.Length == 0 && !topProcessesCheck.Checked)
            {
                MessageBox.Show(this, "请至少选择一个显示指标或开启高占用程序。", "青衡", MessageBoxButtons.OK, MessageBoxIcon.Information);
                metricList.Focus(); return;
            }
            draft.OverlayEnabled = enabledCheck.Checked;
            draft.OverlayTopMost = topMostCheck.Checked;
            draft.OverlayLocked = lockedCheck.Checked;
            draft.OverlayOpacity = (int)opacityInput.Value;
            draft.OverlayFontSize = (int)fontSizeInput.Value;
            draft.OverlayItems = selected;
            draft.OverlayShowTopProcesses = topProcessesCheck.Checked;
            draft.OverlayGroupApplications = groupAppsCheck.Checked;
            draft.OverlayProcessSort = processSortInput.SelectedIndex == 1 ? "memory" : "cpu";
            draft.OverlayProcessCount = (int)processCountInput.Value;
            var drive = driveInput.SelectedItem as DeviceChoice;
            if (drive != null) draft.OverlayDrive = drive.Name;
            var gpu = gpuInput.SelectedItem as DeviceChoice;
            if (gpu != null) draft.OverlayGpu = gpu.Name;
            draft.Validate();
            ResultSettings = draft;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void MoveMetric(int direction)
        {
            int index = metricList.SelectedIndex;
            int target = index + direction;
            if (index < 0 || target < 0 || target >= metricList.Items.Count) return;
            object item = metricList.Items[index];
            bool check = metricList.GetItemChecked(index);
            metricList.Items.RemoveAt(index);
            metricList.Items.Insert(target, item);
            metricList.SetItemChecked(target, check);
            metricList.SelectedIndex = target;
        }

        private void PopulateGpus(Snapshot snapshot)
        {
            var previous = gpuInput.SelectedItem as DeviceChoice;
            string selected = previous == null ? draft.OverlayGpu : previous.Name;
            var devices = GpuSelection.Devices(snapshot).ToList();
            gpuInput.BeginUpdate();
            try
            {
                gpuInput.Items.Clear();
                gpuInput.Items.Add(new DeviceChoice("", "全部显卡 · 系统引擎峰值"));
                gpuInput.SelectedIndex = 0;
                foreach (string device in devices)
                {
                    string model = GpuSelection.Model(device);
                    bool duplicate = devices.Count(x => GpuSelection.Model(x) == model) > 1;
                    string display = duplicate ? model + "  " + device.Substring(0, device.IndexOf(']') + 1) : model;
                    var choice = new DeviceChoice(device, display);
                    gpuInput.Items.Add(choice);
                    if (String.Equals(device, selected, StringComparison.OrdinalIgnoreCase)) gpuInput.SelectedItem = choice;
                }
                if (!String.IsNullOrEmpty(selected) && gpuInput.SelectedIndex == 0)
                {
                    var missing = new DeviceChoice(selected, GpuSelection.Model(selected) + "（暂不可用）");
                    gpuInput.Items.Add(missing);
                    gpuInput.SelectedItem = missing;
                }
                int widest = gpuInput.Items.Cast<DeviceChoice>().Max(x => TextRenderer.MeasureText(x.Display, gpuInput.Font).Width);
                gpuInput.DropDownWidth = Math.Max(gpuInput.Width, widest + SystemInformation.VerticalScrollBarWidth + 12);
            }
            finally { gpuInput.EndUpdate(); }
        }

        private void PopulateDrives()
        {
            var choices = new List<DeviceChoice>();
            try
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    try
                    {
                        if ((drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) || !drive.IsReady) continue;
                        choices.Add(new DeviceChoice(drive.Name, drive.Name + (string.IsNullOrEmpty(drive.VolumeLabel) ? "" : "  " + drive.VolumeLabel)));
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (IOException) { }
            if (!choices.Any(x => string.Equals(x.Name, draft.OverlayDrive, StringComparison.OrdinalIgnoreCase))) choices.Add(new DeviceChoice(draft.OverlayDrive, draft.OverlayDrive + "（当前不可用）"));
            foreach (DeviceChoice choice in choices)
            {
                driveInput.Items.Add(choice);
                if (string.Equals(choice.Name, draft.OverlayDrive, StringComparison.OrdinalIgnoreCase)) driveInput.SelectedItem = choice;
            }
        }

        private static Label Label(string text, Color color)
        {
            return new Label { Text = text, ForeColor = color, BackColor = Color.Transparent, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoSize = false, Margin = new Padding(0, 0, 5, 0) };
        }
        private static CheckBox Check(string text, string name, bool value)
        {
            return new CheckBox { Name = name, Text = text, Checked = value, AutoSize = false, Width = 250, Height = 28, ForeColor = Theme.Text, BackColor = Color.Transparent, Margin = new Padding(0, 0, 8, 0) };
        }
        private static NumericUpDown Number(string name, int min, int max, int value)
        {
            return new NumericUpDown { Name = name, Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)), BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Dock = DockStyle.Top, Width = 90, Margin = new Padding(0, 3, 16, 0) };
        }
        private static Button Button(string text, string name, bool primary)
        {
            var button = new Button { Name = name, Text = text, Width = 92, Height = 33, FlatStyle = FlatStyle.Flat, BackColor = primary ? Theme.Accent : Theme.Surface2, ForeColor = primary ? Theme.Bg : Theme.Text, Margin = new Padding(6, 0, 0, 7), UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderSize = primary ? 0 : 1;
            button.FlatAppearance.BorderColor = Theme.Border;
            return button;
        }
        private sealed class MetricChoice
        {
            public readonly string Key;
            public MetricChoice(string key) { Key = key; }
            public override string ToString() { return Key == "gpu" ? "GPU 占用" : OverlayMetrics.Label(Key); }
        }
        private sealed class DeviceChoice
        {
            public readonly string Name, Display;
            public DeviceChoice(string name, string display) { Name = name; Display = display; }
            public override string ToString() { return Display; }
        }
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { dialogFont.Dispose(); headingFont.Dispose(); }
        }
    }
}
