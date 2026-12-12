using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace QingMonitor
{
    internal sealed class DiskHealthDialog : Form
    {
        readonly DiskHealthService service;
        readonly Font body = Theme.Font(9), heading = Theme.Font(15, FontStyle.Bold);
        readonly Button check;
        readonly CheckBox daily;
        readonly ComboBox dates;
        readonly Label status, description, writes, selected;
        readonly DataGridView devices, history, space;
        readonly TrendChart temperature, endurance;
        readonly TabControl tabs;
        readonly Control empty;
        bool rendering;

        internal DiskHealthDialog(DiskHealthService service)
        {
            this.service = service;
            SuspendLayout();
            Text = "青衡 · 硬盘健康趋势"; Font = body;
            BackColor = Theme.Bg; ForeColor = Theme.Text;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1050, 697); MinimumSize = new Size(840, 610);
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            var layout = Column(8); layout.Padding = new Padding(20, 15, 20, 12);
            layout.RowStyles[3] = new RowStyle(SizeType.Percent, 39);
            layout.RowStyles[6] = new RowStyle(SizeType.Percent, 61);
            Controls.Add(layout);
            var bar = Flow();
            var title = Caption("硬盘健康趋势", Theme.Text); title.Font = heading;
            title.Margin = new Padding(0, 2, 24, 6); bar.Controls.Add(title);
            check = new Button { Name = "captureDiskHealth", Text = "检查并留档", FlatStyle = FlatStyle.Flat,
                Width = 122, Height = 36, ForeColor = Theme.Bg, BackColor = Theme.Accent, Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 18, 5), UseVisualStyleBackColor = false };
            check.FlatAppearance.BorderSize = 0;
            check.Click += async delegate { await service.RefreshAsync(); };
            daily = new CheckBox { Text = "每 24 小时检查并留档", AutoSize = true, Margin = new Padding(0, 8, 10, 5) };
            daily.CheckedChanged += async delegate { if (!rendering) await service.SetDailyAsync(daily.Checked); };
            bar.Controls.Add(check); bar.Controls.Add(daily); layout.Controls.Add(bar, 0, 0);
            status = Caption("", Theme.Muted); layout.Controls.Add(status, 0, 1);

            var picker = Flow();
            dates = new ComboBox { Name = "diskHealthDates", Width = 209, FlatStyle = FlatStyle.Flat, BackColor = Theme.Surface2,
                ForeColor = Theme.Text, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 15, 8) };
            dates.SelectedIndexChanged += delegate { if (!rendering) ShowRecord(); };
            picker.Controls.Add(dates); description = Caption("", Theme.Text);
            description.Margin = new Padding(0, 3, 0, 7); picker.Controls.Add(description); layout.Controls.Add(picker, 0, 2);

            var listArea = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
            devices = Grid("healthDrives", "物理硬盘", "本地卷", "健康状态", "温度", "耐久剩余", "累计写入");
            devices.Columns[0].FillWeight = 255; devices.Columns[1].FillWeight = 110;
            devices.Columns[2].FillWeight = 186; devices.Columns[3].FillWeight = 70;
            devices.Columns[4].FillWeight = 86;
            devices.SelectionChanged += delegate { if (!rendering) ShowDrive(); };
            empty = new Label { BackColor = Theme.Surface, ForeColor = Theme.Text, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter, Text = "首次检查后将在这里列出每块物理硬盘及其盘符。\r\n后续检查可对比温度、耐久度和异常计数。" };
            listArea.Controls.Add(devices); listArea.Controls.Add(empty); layout.Controls.Add(listArea, 0, 3);
            selected = Caption("", Theme.Text); layout.Controls.Add(selected, 0, 4);
            writes = Caption("", Theme.Accent); layout.Controls.Add(writes, 0, 5);

            tabs = new TabControl { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 8) };
            layout.Controls.Add(tabs, 0, 6);
            var table = Column(2); table.RowStyles[0] = new RowStyle(SizeType.Percent, 100);
            history = Grid("healthChanges", "检查时间", "温度", "耐久已用", "累计写入", "异常断电", "介质错误", "05", "C5", "C6", "变化");
            history.Columns[0].FillWeight = 168; history.Columns[3].FillWeight = 116;
            history.Columns[9].FillWeight = 193;
            foreach (int i in new[] { 6, 7, 8 }) history.Columns[i].FillWeight = 47;
            table.Controls.Add(history, 0, 0);
            table.Controls.Add(Caption("05 重映射扇区    C5 待定扇区    C6 离线不可恢复扇区    ·    ATA 原始值由厂商定义，— 表示缺少读数。", Theme.Muted), 0, 1);
            AddTab("变化记录", table);
            var charts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            charts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            temperature = new TrendChart { Dock = DockStyle.Fill, Title = "硬盘温度", Maximum = 60, Unit = "°C", LineColor = Theme.Orange };
            endurance = new TrendChart { Dock = DockStyle.Fill, Title = "额定耐久度已用", Maximum = 100, Unit = "%", LineColor = Theme.Blue };
            temperature.MinimumSize = endurance.MinimumSize = new Size(180, 142);
            charts.Controls.Add(temperature, 0, 0); charts.Controls.Add(endurance, 1, 0);
            AddTab("温度与耐久度", charts);
            var volumes = Column(2); volumes.RowStyles[0] = new RowStyle(SizeType.Percent, 100);
            space = Grid("healthVolumes", "本地卷", "物理磁盘号", "总容量", "剩余空间", "已用", "预计用满时间");
            space.Columns[0].FillWeight = 74; space.Columns[4].FillWeight = 74; space.Columns[5].FillWeight = 270;
            volumes.Controls.Add(space, 0, 0);
            volumes.Controls.Add(Caption("按同一卷最近 14 天有效记录首尾的净变化估算，至少间隔 24 小时。大文件删除、迁移可能影响结果。", Theme.Muted), 0, 1);
            AddTab("全部卷 · 剩余空间", volumes);
            layout.Controls.Add(Caption("本地保留 90 天。剩余耐久度为设备估算，无法预测故障时间。部分设备需管理员权限。", Theme.Muted), 0, 7);
            ResumeLayout(true);
            int minHeight;
            using (var g = CreateGraphics()) minHeight = Theme.Scale(552, g.DpiY);
            service.Changed += RefreshState;
            RefreshState();
            Shown += delegate
            {
                Rectangle area = Screen.FromControl(this).WorkingArea;
                MinimumSize = new Size(Math.Min(840, area.Width), Math.Min(Math.Max(610, minHeight + Height - ClientSize.Height), area.Height));
                Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                if (ClientSize.Height < minHeight)
                {
                    AutoScroll = true;
                    layout.Dock = DockStyle.Top;
                    layout.Height = minHeight;
                }
                Location = new Point(Math.Max(area.Left, Math.Min(Left, area.Right - Width)), Math.Max(area.Top, Math.Min(Top, area.Bottom - Height)));
            };
        }

        static Label Caption(string text, Color color)
        {
            return new Label { Text = text, AutoSize = true, ForeColor = color, BackColor = Color.Transparent,
                UseMnemonic = false, Margin = new Padding(0, 3, 0, 6), Dock = DockStyle.Fill };
        }

        static TableLayoutPanel Column(int rows)
        {
            var panel = new TableLayoutPanel { ColumnCount = 1, RowCount = rows, Dock = DockStyle.Fill, Margin = Padding.Empty };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < rows; i++) panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return panel;
        }

        static FlowLayoutPanel Flow()
        {
            return new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true,
                Margin = Padding.Empty, Padding = Padding.Empty, Dock = DockStyle.Fill };
        }

        static DataGridView Grid(string name, params string[] columns)
        {
            var table = new DataGridView { Name = name, Dock = DockStyle.Fill, Margin = Padding.Empty };
            Theme.StyleGrid(table);
            table.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            table.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells;
            table.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
            table.DefaultCellStyle.Padding = new Padding(5, 6, 5, 6);
            table.ColumnHeadersHeight = 38;
            foreach (string text in columns)
            {
                var col = table.Columns[table.Columns.Add(text, text)];
                col.SortMode = DataGridViewColumnSortMode.NotSortable;
                col.MinimumWidth = Math.Max(42, TextRenderer.MeasureText(text, table.ColumnHeadersDefaultCellStyle.Font,
                    Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + 23);
            }
            return table;
        }

        void AddTab(string text, Control child)
        {
            var tab = new TabPage(text) { ForeColor = Theme.Text, BackColor = Theme.Surface, Padding = new Padding(10) };
            tab.Controls.Add(child); tabs.TabPages.Add(tab);
        }

        void RefreshState()
        {
            if (IsDisposed || Disposing) return;
            rendering = true;
            status.Text = ShortText(service.Status);
            daily.Checked = service.Log.Daily;
            daily.Enabled = check.Enabled = !service.Busy;
            if (!service.Busy && (dates.Items.Count != service.Log.Records.Count ||
                (dates.Items.Count > 0 && dates.Items[0] != service.Log.Records.Last())))
            {
                dates.BeginUpdate(); dates.Items.Clear();
                foreach (var record in service.Log.Records.AsEnumerable().Reverse()) dates.Items.Add(record);
                if (dates.Items.Count > 0) dates.SelectedIndex = 0;
                dates.EndUpdate();
            }
            rendering = false;
            ShowRecord();
        }

        static string Temp(HealthDrive d) { return d.Temperature.HasValue ? d.Temperature.Value.ToString("0.#", CultureInfo.InvariantCulture) + " °C" : "—"; }
        static string Wear(HealthDrive d, bool remaining)
        {
            return d.EnduranceUsed.HasValue ? (remaining ? Math.Max(0, 100 - d.EnduranceUsed.Value) : d.EnduranceUsed.Value).ToString("0.#", CultureInfo.InvariantCulture) + "%" : "—";
        }
        static string Written(HealthDrive d) { return d.WrittenBytes.HasValue ? Theme.Bytes((double)d.WrittenBytes.Value) : "—"; }
        static string NameOf(HealthDrive d) { return (d.PhysicalIndex.HasValue ? "磁盘 " + d.PhysicalIndex + "  " : d.Device + "  ") + d.Model; }
        static string ShortText(string text)
        {
            text = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            return text.Length > 112 ? text.Substring(0, 111) + "…" : text;
        }

        void ShowRecord()
        {
            var record = dates.SelectedItem as DiskHealthRecord;
            var prior = devices.CurrentRow == null ? null : devices.CurrentRow.Tag as HealthDrive;
            rendering = true;
            devices.Rows.Clear(); space.Rows.Clear();
            dates.Visible = record != null;
            empty.Visible = record == null || record.Drives.Count == 0;
            empty.BringToFront();
            if (record != null && record.Drives.Count == 0) empty.Text = "未检测到可读取的物理硬盘。可查看之前的检查记录或检查设备权限。";
            devices.Visible = record != null && record.Drives.Count > 0;
            description.Text = record == null ? "手动检查与每日检查均只读取健康数据，不启动自检。" : record.Note;
            if (record != null)
            {
                foreach (var disk in record.Drives)
                {
                    var letters = record.Volumes.Where(v => disk.PhysicalIndex.HasValue && v.Disks.Contains(disk.PhysicalIndex.Value))
                        .Select(v => v.Letter).OrderBy(x => x).ToArray();
                    string health = String.IsNullOrEmpty(disk.Change) ? disk.Status : "有新变化 · " + disk.Status;
                    var row = devices.Rows[devices.Rows.Add(NameOf(disk), letters.Length > 0 ? String.Join("  ", letters) : "未确认",
                        health, Temp(disk), Wear(disk, true), Written(disk))];
                    row.Tag = disk;
                    if (disk.Warning || !String.IsNullOrEmpty(disk.Change))
                        row.DefaultCellStyle.ForeColor = row.DefaultCellStyle.SelectionForeColor = Theme.Orange;
                    if (prior != null && prior.Key != null && prior.Key == disk.Key) devices.CurrentCell = row.Cells[0];
                }
                foreach (var volume in record.Volumes.OrderBy(v => v.Letter))
                    space.Rows.Add(volume.Letter, volume.Disks.Count > 0 ? String.Join(" / ", volume.Disks) : "未确认", Theme.Bytes(volume.Total),
                        Theme.Bytes(volume.Free), Theme.Percent(100.0 * (volume.Total - volume.Free) / volume.Total), service.Log.Forecast(volume, record.Utc));
            }
            rendering = false;
            ShowDrive();
        }

        void ShowDrive()
        {
            var record = dates.SelectedItem as DiskHealthRecord;
            var disk = devices.CurrentRow == null ? null : devices.CurrentRow.Tag as HealthDrive;
            history.Rows.Clear();
            var series = record == null ? new List<HealthDrivePoint>() : service.Log.Series(disk, record.Utc);
            if (disk == null)
            {
                selected.Text = "在“全部卷”查看盘符映射和剩余空间。"; writes.Text = "";
            }
            else
            {
                selected.Text = NameOf(disk) + "    " + (String.IsNullOrEmpty(disk.Change) ? "" : disk.Change + "    ");
                if (disk.Key == null) selected.Text += "缺少唯一硬盘身份，无法跨次对比。 " + ShortText(disk.Detail);
                selected.ForeColor = String.IsNullOrEmpty(disk.Change) ? Theme.Text : Theme.Orange;
                writes.Text = (record.Utc.ToLocalTime().Date == DateTime.Today ? "今日写入  " : "当日写入  ") +
                    DiskHealthLog.Writes(series, true) + "     ·     近 7 天写入  " + DiskHealthLog.Writes(series, false);
                if (series.Count == 0) series.Add(new HealthDrivePoint { Utc = record.Utc, Drive = disk });
            }
            foreach (var point in series.AsEnumerable().Reverse())
            {
                var d = point.Drive;
                var row = history.Rows[history.Rows.Add(point.Utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), Temp(d), Wear(d, false),
                    Written(d), d.UnsafeShutdowns, d.MediaErrors, d.Reallocated, d.Pending, d.OfflineUncorrectable, d.Change)];
                if (!String.IsNullOrEmpty(d.Change)) row.Cells[9].Style.ForeColor = row.Cells[9].Style.SelectionForeColor = Theme.Orange;
            }
            temperature.SetValues(series.Select(p => p.Drive.Temperature ?? double.NaN));
            endurance.SetValues(series.Select(p => p.Drive.EnduranceUsed ?? double.NaN));
            temperature.Subtitle = TrendStatus(temperature);
            endurance.Subtitle = TrendStatus(endurance);
        }

        static string TrendStatus(TrendChart chart)
        {
            int n = chart.Values.Count(PaintUtil.IsFinite);
            return n == 0 ? "缺少有效读数" : n == 1 ? "已取得一次读数，再次检查可对比" : "按检查顺序排列，共 " + n + " 个有效读数";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) service.Changed -= RefreshState;
            base.Dispose(disposing);
            if (disposing) { body.Dispose(); heading.Dispose(); }
        }
    }
}
