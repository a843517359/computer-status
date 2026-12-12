using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace QingMonitor
{
    internal sealed class ReplayDialog : Form
    {
        readonly ReplayRecorder recorder;
        readonly ComboBox clips = new ComboBox();
        readonly ReplayGraph graph = new ReplayGraph();
        readonly Label caption = Line(""), detail = Line(""), totals = Line(""), note = Line("");
        readonly DataGridView programs = Grid("进程", "PID", "CPU", "工作集");
        readonly DataGridView volumes = Grid("盘符", "读取", "写入", "活动率");
        readonly Button mark = Button("标记刚才卡顿"), previous = Button("上一个"), next = Button("下一个");
        readonly ComboBox ranking = new ComboBox();
        bool updating;
        ReplayPoint selected;
        List<ReplayPoint> Frames { get { var clip = clips.SelectedItem as ReplayClip; return clip == null ? recorder.Recent : clip.Frames; } }

        internal ReplayDialog(ReplayRecorder recorder, Settings settings, Action save)
        {
            this.recorder = recorder;
            Text = "青衡 · 卡顿回溯"; BackColor = Theme.Bg; ForeColor = Theme.Text;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            Font = Theme.Font(9); ClientSize = new Size(960, 650); MinimumSize = new Size(820, 590);
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(19, 14, 19, 12), ColumnCount = 1, RowCount = 8 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int size in new[] { 43, 31, -43, 47, 36, 35, -57, 33 })
                layout.RowStyles.Add(new RowStyle(size > 0 ? SizeType.Absolute : SizeType.Percent, Math.Abs(size)));
            Controls.Add(layout);
            var header = LineLayout(0, 130, 260);
            Prepare(clips); clips.DropDownWidth = 680; clips.MaxDropDownItems = 14;
            header.Controls.Add(clips, 0, 0); header.Controls.Add(mark, 1, 0);
            mark.BackColor = Theme.Accent; mark.ForeColor = Theme.Bg;
            mark.Click += delegate { var clip = recorder.Mark("手动标记 · 刚才卡顿"); RefreshFrames(clip); };
            var persist = new CheckBox { Dock = DockStyle.Fill, Text = settings.KeepHistory ? "保留 7 天（含进程名）" : "需先开启历史记录",
                Enabled = settings.KeepHistory, Checked = settings.KeepHistory && settings.SaveReplays, Margin = new Padding(10,0,0,0) };
            persist.CheckedChanged += delegate {
                settings.SaveReplays = persist.Checked;
                if (persist.Checked) { recorder.Load(AppPaths.Data); recorder.Changed = true; RefreshFrames(null); }
                save();
            };
            header.Controls.Add(persist, 2, 0); layout.Controls.Add(header, 0, 0);
            caption.ForeColor = Theme.Muted; layout.Controls.Add(caption, 0, 1);
            layout.Controls.Add(graph, 0, 2);
            var nav = LineLayout(80, 80, 0);
            previous.Click += delegate { SelectIndex(graph.Position - 1); };
            next.Click += delegate { SelectIndex(graph.Position + 1); };
            nav.Controls.Add(previous, 0, 0); nav.Controls.Add(next, 1, 0);
            detail.ForeColor = Theme.Accent; detail.TextAlign = ContentAlignment.MiddleRight;
            nav.Controls.Add(detail, 2, 0); layout.Controls.Add(nav, 0, 3);
            layout.Controls.Add(totals, 0, 4);
            var labels = LineLayout(0, 365);
            Prepare(ranking); ranking.Dock = DockStyle.Left; ranking.Width = 230;
            ranking.Items.AddRange(new object[] { "高占用进程 · CPU 前 5", "高占用进程 · 内存前 5" }); ranking.SelectedIndex = 0;
            ranking.SelectedIndexChanged += delegate { ShowPoint(); };
            labels.Controls.Add(ranking, 0, 0); labels.Controls.Add(Line("各盘实时读写"), 1, 0); layout.Controls.Add(labels, 0, 5);
            var grids = LineLayout(0, 365);
            programs.Columns[0].FillWeight = 170; programs.Columns[1].FillWeight = 72;
            volumes.Columns[0].FillWeight = 54; volumes.Columns[3].FillWeight = 76;
            programs.Margin = new Padding(0, 4, 12, 1); volumes.Margin = new Padding(0, 4, 0, 1);
            grids.Controls.Add(programs, 0, 0); grids.Controls.Add(volumes, 1, 0); layout.Controls.Add(grids, 0, 6);
            note.ForeColor = Theme.Muted; layout.Controls.Add(note, 0, 7);
            graph.Pick = SelectIndex;
            clips.SelectedIndexChanged += delegate { if (!updating) JumpToClip(); };
            Shown += delegate {
                Rectangle area = Screen.FromControl(this).WorkingArea;
                MinimumSize = new Size(Math.Min(area.Width, 910), Math.Min(area.Height, 660));
                Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            };
            RefreshFrames(null);
        }

        static TableLayoutPanel LineLayout(params int[] widths)
        {
            var line = new TableLayoutPanel { RowCount = 1, ColumnCount = widths.Length, Margin = Padding.Empty, Dock = DockStyle.Fill };
            line.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            foreach (int width in widths) line.ColumnStyles.Add(new ColumnStyle(width == 0 ? SizeType.Percent : SizeType.Absolute, width == 0 ? 100 : width));
            return line;
        }
        static Label Line(string text)
        { return new Label { Text = text, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, Margin = Padding.Empty }; }
        static Button Button(string text)
        {
            var b = new Button { Text = text, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 5, 7, 5), BackColor = Theme.Surface2 };
            b.FlatAppearance.BorderSize = 0; return b;
        }
        static void Prepare(ComboBox box)
        {
            box.DropDownStyle = ComboBoxStyle.DropDownList; box.Dock = DockStyle.Fill; box.Margin = new Padding(0, 6, 12, 0);
            box.BackColor = Theme.Surface2; box.ForeColor = Theme.Text; box.FlatStyle = FlatStyle.Flat;
        }
        static DataGridView Grid(params string[] columns)
        {
            var g = new DataGridView { Dock = DockStyle.Fill };
            Theme.StyleGrid(g); g.RowTemplate.Height = 29; g.ColumnHeadersHeight = 32;
            g.DefaultCellStyle.Padding = g.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
            foreach (string name in columns) g.Columns[g.Columns.Add(name, name)].SortMode = DataGridViewColumnSortMode.NotSortable;
            return g;
        }
        internal void RefreshFrames(ReplayClip jump)
        {
            if (IsDisposed || clips.DroppedDown) return;
            var clip = jump ?? clips.SelectedItem as ReplayClip;
            if (jump != null || clips.Items.Count != recorder.Clips.Count + 1 ||
                (recorder.Clips.Count > 0 && clips.Items[1] != recorder.Clips[0]))
            {
                updating = true; clips.BeginUpdate(); clips.Items.Clear(); clips.Items.Add("最近 10 分钟 · 本次运行");
                clips.Items.AddRange(recorder.Clips.ToArray());
                clips.SelectedIndex = clip == null ? 0 : recorder.Clips.IndexOf(clip) + 1;
                clips.EndUpdate(); updating = false;
            }
            mark.Enabled = recorder.Recent.Count > 0;
            if (jump != null || selected == null) JumpToClip();
            else
            {
                int keep = Frames.IndexOf(selected);
                SelectIndex(keep < 0 || graph.Follow ? Frames.Count - 1 : keep);
            }
        }
        void JumpToClip()
        {
            var clip = clips.SelectedItem as ReplayClip;
            SelectIndex(clip == null ? Frames.Count - 1 : Frames.FindIndex(p => p.Time >= clip.At));
            graph.Follow = clip == null;
        }
        internal void SelectIndex(int index)
        {
            var frames = Frames;
            graph.Points = frames; graph.Position = Math.Min(frames.Count - 1, Math.Max(0, index));
            graph.Follow = graph.Position == frames.Count - 1 && clips.SelectedIndex == 0;
            graph.Invalidate();
            previous.Enabled = graph.Position > 0; next.Enabled = graph.Position >= 0 && graph.Position < frames.Count - 1;
            selected = graph.Position < 0 ? null : frames[graph.Position];
            var clip = clips.SelectedItem as ReplayClip;
            caption.Text = selected == null ? "等待采样，可从下拉列表选择已记录的片段。" :
                frames[0].Time.ToString("HH:mm:ss") + " – " + frames.Last().Time.ToString("HH:mm:ss") + "   ·   " +
                frames.Count + " 次采样   ·   CPU 峰值 " + Percent(frames.Max(p => p.Cpu)) + "   ·   内存峰值 " +
                Percent(frames.Max(p => p.Memory)) + (clip != null && clip.Recording ? "   ·   正在补充后续采样" : "");
            ShowPoint();
        }
        static string Percent(double? value) { return Theme.Percent(value ?? double.NaN); }
        static string Rate(double? value) { return Theme.Rate(value ?? double.NaN); }
        static void Rows(DataGridView grid, string[][] rows)
        {
            grid.Rows.Clear();
            if (rows != null) foreach (var row in rows)
                if (row != null && row.Length == grid.Columns.Count) grid.Rows.Add(row);
            if (grid.Rows.Count == 0) grid.Rows.Add("无有效读数");
            grid.ClearSelection();
        }
        void ShowPoint()
        {
            ReplayPoint p = selected;
            note.Text = ReplayRecorder.Insight(Frames, graph.Position, ranking.SelectedIndex == 1);
            note.ForeColor = p != null && (p.HighCpu || p.HighMemory) ? Theme.Orange : Theme.Muted;
            detail.Text = p == null ? "" : p.Time.ToString("HH:mm:ss") + "   ·   CPU " + Percent(p.Cpu) + "   内存 " + Percent(p.Memory)
                + "   GPU 引擎 " + Percent(p.Gpu) + "   ·   CPU " + p.CpuTemp + "   GPU " + p.GpuTemp;
            totals.Text = p == null ? "" : "整机读取 " + Rate(p.Read) + "    写入 " + Rate(p.Write)
                + "       下载 " + Rate(p.Down) + "    上传 " + Rate(p.Up);
            Rows(programs, p == null ? null : ranking.SelectedIndex == 0 ? p.TopCpu : p.TopMemory);
            Rows(volumes, p == null ? null : p.Volumes);
        }
    }

    internal sealed class ReplayGraph : Control
    {
        internal List<ReplayPoint> Points = new List<ReplayPoint>();
        internal int Position;
        internal bool Follow;
        internal Action<int> Pick;
        int LeftEdge { get { return Font.Height * 3; } }
        int Span { get { return Math.Max(1, Width - LeftEdge - Font.Height); } }
        internal ReplayGraph()
        {
            DoubleBuffered = true; ResizeRedraw = true; BackColor = Theme.Surface;
            Dock = DockStyle.Fill; Cursor = Cursors.Hand; Margin = Padding.Empty;
        }
        int X(int index)
        {
            double duration = (Points.Last().Time - Points[0].Time).TotalMilliseconds;
            return LeftEdge + (int)Math.Round(Span * (duration <= 0 ? 0 : (Points[index].Time - Points[0].Time).TotalMilliseconds / duration));
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Points.Count > 0 && Pick != null && e.Button == MouseButtons.Left)
                Pick(Enumerable.Range(0, Points.Count).OrderBy(i => Math.Abs(e.X - X(i))).First());
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; PaintUtil.Prepare(g);
            int h = Font.Height, top = h * 2, bottom = Math.Max(top + 1, Height - h - 5);
            using (var pen = new Pen(Theme.Border))
                for (int i = 0; i <= 2; i++)
                {
                    int y = top + (bottom - top) * i / 2;
                    g.DrawLine(pen, LeftEdge, y, LeftEdge + Span, y);
                    PaintUtil.Text(g, (100 - 50 * i) + "%", Font, Theme.Muted, new Rectangle(0,y-h/2,LeftEdge-6,h), ContentAlignment.MiddleRight);
                }
            if (Points.Count == 0) return;
            for (int i = 0; i <= 4; i++)
            {
                DateTime time = Points[0].Time.AddTicks((Points.Last().Time - Points[0].Time).Ticks * i / 4);
                var align = i == 0 ? ContentAlignment.MiddleLeft : i == 4 ? ContentAlignment.MiddleRight : ContentAlignment.MiddleCenter;
                int x = LeftEdge + Span * i / 4 - (i == 0 ? 0 : i == 4 ? h * 5 : h * 5 / 2);
                if (Points.Count == 1 && i > 0) break;
                PaintUtil.Text(g, time.ToString("HH:mm:ss"), Font, Theme.Muted, new Rectangle(x, bottom + 2, h * 5, h), align);
            }
            if (Position >= 0 && Position < Points.Count)
                using (var pen = new Pen(Theme.Muted)) g.DrawLine(pen, X(Position), top, X(Position), bottom);
            string[] labels = { "CPU", "内存", "GPU 引擎峰值", "最高磁盘活动率" };
            Color[] colors = { Theme.Accent, Theme.Blue, Theme.Orange, Color.FromArgb(190, 160, 255) };
            for (int s = 0; s < labels.Length; s++)
            {
                PaintUtil.Text(g, "● " + labels[s], Font, colors[s], new Rectangle(LeftEdge+(s == 3 ? 18 : s*5)*h, 3, 8*h, h+4), ContentAlignment.MiddleLeft);
                Point? last = null;
                using (var pen = new Pen(colors[s], Math.Max(1.5F, g.DpiX / 60)))
                using (var fill = new SolidBrush(colors[s]))
                    for (int i = 0; i < Points.Count; i++)
                    {
                        var p = Points[i]; double? value = s == 0 ? p.Cpu : s == 1 ? p.Memory : s == 2 ? p.Gpu : p.MaxActive;
                        if (!value.HasValue || value < 0 || value > 100) { last = null; continue; }
                        Point now = new Point(X(i), bottom - (int)Math.Round((bottom-top)*value.Value/100));
                        if (last.HasValue) g.DrawLine(pen, last.Value, now);
                        if (i == Position || !last.HasValue) g.FillEllipse(fill, now.X-3, now.Y-3, 6, 6);
                        last = now;
                    }
            }
        }
    }
}
