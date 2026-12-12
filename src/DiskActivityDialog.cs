using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace QingMonitor
{
    public sealed class DiskActivityDialog : Form
    {
        readonly Font bodyFont = Theme.Font(9), titleFont = Theme.Font(15, FontStyle.Bold), valueFont = Theme.Font(11, FontStyle.Bold);
        readonly Timer timer = new Timer { Interval = 2000 };
        readonly ComboBox drives, sort;
        readonly Label[] values = new Label[5];
        readonly Label scope, status, note, updated;
        readonly DataGridView grid;
        readonly bool live;
        DiskActivityReader reader;
        DiskActivitySample shown;
        bool switching, initialized, busy, closed;

        public DiskActivityDialog(string drive) : this(drive, 0, true) { }
        public DiskActivityDialog(string drive, bool writeFirst) : this(drive, writeFirst ? 2 : 1, true) { }

        internal DiskActivityDialog(string drive, int direction, bool live)
        {
            this.live = live;
            SuspendLayout();
            Text = "青衡 · 磁盘程序排行";
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = bodyFont;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            ClientSize = new Size(810, 542); MinimumSize = new Size(700, 452);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20, 18, 20, 16), ColumnCount = 1, RowCount = 6 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < layout.RowCount; i++)
                layout.RowStyles.Add(i == 4 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            var bar = new TableLayoutPanel { ColumnCount = 4, RowCount = 1, Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 14) };
            for (int i = 0; i < 4; i++) bar.ColumnStyles.Add(i == 1 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
            bar.Controls.Add(Caption("磁盘活动", titleFont, Theme.Text), 0, 0);
            updated = Caption("等待采样", bodyFont, Theme.Muted); updated.Margin = new Padding(14, 0, 6, 0);
            bar.Controls.Add(updated, 1, 0);
            drives = Selector(92, "本地盘符");
            sort = Selector(148, "排行方式");
            sort.Items.AddRange(new[] { "按读写合计", "按读取速度", "按写入速度" }); sort.SelectedIndex = direction;
            bar.Controls.Add(drives, 2, 0); bar.Controls.Add(sort, 3, 0);
            layout.Controls.Add(bar, 0, 0);

            var summary = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 2, AutoSize = true,
                Margin = new Padding(0, 0, 0, 12), Padding = new Padding(6, 12, 6, 12), BackColor = Theme.Surface };
            string[] titles = { "本卷读取", "本卷写入", "活动率", "平均响应时间", "当前队列长度" };
            for (int i = 0; i < titles.Length; i++)
            {
                summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
                var caption = Caption(titles[i], bodyFont, Theme.Muted);
                caption.TextAlign = ContentAlignment.MiddleCenter;
                values[i] = Caption("—", valueFont, i == 0 ? Theme.Blue : i == 1 ? Theme.Accent : Theme.Text);
                values[i].TextAlign = ContentAlignment.MiddleCenter; values[i].Margin = new Padding(0, 6, 0, 0);
                summary.Controls.Add(caption, i, 0); summary.Controls.Add(values[i], i, 1);
            }
            layout.Controls.Add(summary, 0, 1);
            scope = Caption("正在获取本卷活动…", valueFont, Theme.Text);
            status = Caption("", bodyFont, Theme.Muted); status.Margin = new Padding(0, 5, 0, 10);
            layout.Controls.Add(scope, 0, 2); layout.Controls.Add(status, 0, 3);
            grid = new DataGridView { Dock = DockStyle.Fill, Margin = Padding.Empty, Name = "activityRows" };
            Theme.StyleGrid(grid);
            grid.DefaultCellStyle.Padding = grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(7, 0, 7, 0);
            grid.RowTemplate.Height = Math.Max(32, grid.DefaultCellStyle.Font.Height + 12);
            grid.ColumnHeadersHeight = Math.Max(36, grid.ColumnHeadersDefaultCellStyle.Font.Height + 12);
            foreach (string name in new[] { "进程名称", "PID", "读取", "写入", "合计" })
            {
                var column = grid.Columns[grid.Columns.Add(name, name)];
                column.SortMode = DataGridViewColumnSortMode.NotSortable;
                column.FillWeight = column.Index == 0 ? 173 : column.Index == 1 ? 65 : 105;
                if (column.Index >= 2)
                    column.DefaultCellStyle.Alignment = column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            }
            layout.Controls.Add(grid, 0, 4);
            note = Caption("仅在此窗口可见时采集。", bodyFont, Theme.Muted);
            note.Margin = new Padding(0, 10, 0, 0); layout.Controls.Add(note, 0, 5);
            ResumeLayout(true);

            SelectDrive(drive);
            drives.SelectedIndexChanged += delegate { if (!switching) Restart(); };
            drives.DropDown += delegate { RefreshList(drives.SelectedItem as string); };
            sort.SelectedIndexChanged += delegate { if (shown != null) ShowRows(shown); };
            timer.Tick += delegate { Poll(); };
            Shown += delegate
            {
                Rectangle work = Screen.FromControl(this).WorkingArea;
                if (Width > work.Width || Height > work.Height)
                    Bounds = new Rectangle(work.Location, new Size(Math.Min(work.Width, Width), Math.Min(work.Height, Height)));
                initialized = true; Restart();
            };
            VisibleChanged += delegate { if (initialized) Restart(); };
            Resize += delegate
            {
                if (initialized && (WindowState == FormWindowState.Minimized || !timer.Enabled)) Restart();
            };
            FormClosed += delegate { closed = true; Release(); };
        }

        static Label Caption(string text, Font font, Color color)
        {
            return new Label { Text = text, Font = font, ForeColor = color, AutoSize = true, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill, Margin = Padding.Empty };
        }

        static ComboBox Selector(int width, string name)
        {
            return new ComboBox { AccessibleName = name, Width = width, DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat, Anchor = AnchorStyles.Right,
                Margin = new Padding(10, 2, 0, 2) };
        }

        internal void SelectDrive(string drive, bool writeFirst)
        {
            sort.SelectedIndex = writeFirst ? 2 : 1;
            SelectDrive(drive);
        }

        internal void SelectDrive(string drive)
        {
            string previous = drives.SelectedItem as string;
            RefreshList(DiskActivityExtent.Letter(drive) ?? previous);
            if (initialized && (previous != (string)drives.SelectedItem || reader == null)) Restart();
        }

        void RefreshList(string selected)
        {
            switching = true;
            try
            {
                var letters = new List<string>();
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                    if (drive.DriveType == DriveType.Fixed || drive.DriveType == DriveType.Removable || drive.DriveType == DriveType.Ram)
                        letters.Add(DiskActivityExtent.Letter(drive.Name));
                // Keep a removed selection until the user actually changes it.
                if (selected != null && !letters.Contains(selected)) letters.Add(selected);
                drives.Items.Clear();
                foreach (string letter in letters) drives.Items.Add(letter);
                if (selected != null) drives.SelectedItem = selected;
                else if (drives.Items.Count > 0) drives.SelectedIndex = 0;
            }
            catch (IOException) { status.Text = "盘符列表暂时不可用。"; }
            finally { switching = false; }
        }

        void Restart()
        {
            if (!initialized || closed || !live) return;
            Release();
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            Clear("正在建立速率基线…");
            if (drives.SelectedIndex < 0) { status.Text = "暂无本地卷。"; return; }
            timer.Start();
            Poll();
        }

        void Clear(string message)
        {
            foreach (var value in values) value.Text = "—";
            shown = null; grid.Rows.Clear();
            updated.Text = "等待采样";
            scope.Text = drives.SelectedItem + "  ·  磁盘读写"; scope.ForeColor = Theme.Text;
            status.Text = message; note.Text = "仅在此窗口可见时采集。";
        }

        async void Poll()
        {
            if (busy || closed || !timer.Enabled || drives.SelectedIndex < 0) return;
            if (reader == null) reader = new DiskActivityReader((string)drives.SelectedItem);
            DiskActivityReader active = reader;
            busy = true;
            try
            {
                DiskActivitySample sample = await Task.Run(() => active.Read());
                if (!closed && active == reader) Present(sample);
            }
            catch (Exception error)
            {
                if (!closed && active == reader)
                {
                    Clear(error.Message); reader = null;
                    Retire(active);
                }
            }
            finally { busy = false; }
        }

        internal void Present(DiskActivitySample sample)
        {
            shown = sample;
            updated.Text = DateTime.Now.ToString("HH:mm:ss") + "   ·   每 2 秒刷新";
            values[0].Text = Theme.Rate(sample.Read ?? double.NaN);
            values[1].Text = Theme.Rate(sample.Write ?? double.NaN);
            values[2].Text = Theme.Percent(sample.Active ?? double.NaN);
            values[3].Text = sample.LatencyMs.HasValue ? sample.LatencyMs.Value.ToString("0.00", CultureInfo.InvariantCulture) + " ms" : "—";
            values[4].Text = sample.Queue.HasValue ? sample.Queue.Value.ToString("0", CultureInfo.InvariantCulture) : "—";
            scope.Text = sample.Global ? "整机进程综合 I/O · 含所有盘、网络和设备" : drives.SelectedItem + "  ·  进程磁盘读写";
            scope.ForeColor = sample.Global ? Theme.Orange : Theme.Text;
            string result = sample.Warming ? "正在建立进程速率基线。" : sample.Rows.Count == 0 ? "本轮未记录到活动。" :
                sample.Rows.Count > 100 ? "显示前 100 项。" : sample.Rows.Count + " 项活动。";
            status.Text = String.Join(" ", new[] { sample.VolumeStatus, sample.Status, result }.Where(s => !String.IsNullOrWhiteSpace(s)));
            note.Text = sample.Global ? "上方指标属于所选卷。下方排行无法按盘归属，仅供参考。管理员模式下可尝试按盘追踪。"
                : "按完成的磁盘请求及发起线程统计。缓存回写可能归入系统进程，排行与卷速率可能不同。";
            ShowRows(sample);
        }

        void ShowRows(DiskActivitySample sample)
        {
            var rows = DiskActivityRow.Ordered(sample.Rows, sort.SelectedIndex).Take(100).ToArray();
            int first = Math.Max(0, grid.FirstDisplayedScrollingRowIndex);
            grid.SuspendLayout();
            try
            {
                if (grid.RowCount != rows.Length) grid.RowCount = rows.Length;
                for (int i = 0; i < rows.Length; i++)
                {
                    var row = rows[i];
                    grid.Rows[i].SetValues(row.Name, row.Pid == 0 ? "—" : row.Pid.ToString(),
                        Theme.Rate(row.Read), Theme.Rate(row.Write), Theme.Rate(row.Read + row.Write));
                    grid.Rows[i].DefaultCellStyle.ForeColor = row.Pid == 0 ? Theme.Muted : Theme.Text;
                }
                grid.ClearSelection();
                if (first > 0 && first < rows.Length && grid.Visible) grid.FirstDisplayedScrollingRowIndex = first;
            }
            finally { grid.ResumeLayout(); }
        }

        void Release()
        {
            timer.Stop();
            var retiring = reader;
            reader = null;
            if (retiring != null) Retire(retiring);
        }

        // ControlTrace can wait for a pending ETW buffer. Keep it off the UI thread.
        static void Retire(DiskActivityReader reader) { Task.Run((Action)reader.Dispose); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                closed = true; Release(); timer.Dispose();
                bodyFont.Dispose(); titleFont.Dispose(); valueFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
