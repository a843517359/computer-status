using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace QingMonitor
{
    internal sealed class HistoryDialog : Form
    {
        readonly string directory;
        readonly ComboBox dates = new ComboBox();
        readonly ComboBox view = new ComboBox();
        readonly Label hint = new Label();
        readonly Label status = new Label();
        static readonly string[] summaryColumns = { "采样时段", "CPU 样本", "平均 CPU", "峰值 CPU", "CPU 最高温", "GPU 最高温" };
        static readonly string[] sampleColumns = { "采样时间", "CPU", "内存", "GPU 引擎", "下载", "上传" };
        readonly DataGridView metrics = CreateGrid(summaryColumns);
        readonly DataGridView alerts = CreateGrid("时间", "状态", "告警与恢复");

        internal HistoryDialog(string directory)
        {
            this.directory = directory;
            Text = "青衡 · 监测历史";
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(820, 550);
            MinimumSize = new Size(710, 440);
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Font(9);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 4 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            dates.Width = 145;
            dates.DropDownStyle = ComboBoxStyle.DropDownList;
            dates.FlatStyle = FlatStyle.Flat;
            dates.BackColor = Theme.Surface2;
            dates.ForeColor = Theme.Text;
            for (int i = 0; i < 7; i++) dates.Items.Add(DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            view.Width = 120;
            view.DropDownStyle = ComboBoxStyle.DropDownList;
            view.FlatStyle = FlatStyle.Flat;
            view.BackColor = Theme.Surface2;
            view.ForeColor = Theme.Text;
            view.Items.AddRange(new[] { "分钟统计", "原始采样" });
            view.SelectedIndex = 0;
            view.SelectedIndexChanged += delegate { LoadDay(); };
            var reload = new Button { Text = "刷新", BackColor = Theme.Surface2, FlatStyle = FlatStyle.Flat, Width = 78, Height = 28 };
            reload.FlatAppearance.BorderColor = Theme.Border;
            reload.Click += delegate { LoadDay(); };
            status.AutoSize = true;
            status.ForeColor = Theme.Muted;
            status.Margin = new Padding(14, 8, 0, 0);
            bar.Controls.AddRange(new Control[] { dates, view, reload, status });
            layout.Controls.Add(bar, 0, 0);
            metrics.Columns[0].FillWeight = 170;
            alerts.Columns[2].FillWeight = 460;
            layout.Controls.Add(metrics, 0, 1);
            hint.Dock = DockStyle.Fill;
            hint.TextAlign = ContentAlignment.MiddleLeft;
            hint.ForeColor = Theme.Muted;
            layout.Controls.Add(hint, 0, 2);
            layout.Controls.Add(alerts, 0, 3);
            Controls.Add(layout);
            dates.SelectedIndexChanged += delegate { LoadDay(); };
            Shown += delegate { dates.SelectedIndex = 0; };
        }

        static DataGridView CreateGrid(params string[] headers)
        {
            var grid = new DataGridView { Dock = DockStyle.Fill };
            Theme.StyleGrid(grid);
            foreach (string header in headers)
            {
                int index = grid.Columns.Add(header, header);
                grid.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
                grid.Columns[index].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            }
            grid.RowTemplate.Height = 28;
            return grid;
        }

        static IEnumerable<string[]> ReadRows(string file, int fields)
        {
            if (!File.Exists(file)) yield break;
            var rows = new List<string[]>();
            using (var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream))
            {
                reader.ReadLine();
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string[] parts = line.Split(new[] { ',' }, fields);
                    if (parts.Length == fields && parts[0].Length >= 19) rows.Add(parts);
                }
            }
            for (int i = rows.Count - 1; i >= 0; i--) yield return rows[i];
        }

        static string Value(string raw, string unit)
        {
            return raw.Length == 0 ? "—" : raw + unit;
        }

        static string Rate(string raw)
        {
            double value;
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? Theme.Rate(value) : "—";
        }

        void LoadDay()
        {
            string day = (string)dates.SelectedItem;
            metrics.Rows.Clear();
            alerts.Rows.Clear();
            bool raw = view.SelectedIndex == 1;
            string[] labels = raw ? sampleColumns : summaryColumns;
            for (int i = 0; i < labels.Length; i++) metrics.Columns[i].HeaderText = labels[i];
            hint.Text = raw ? "每分钟保留一次即时读数，含旧版记录。GPU 为所有显卡中最忙的引擎。"
                : "每分钟结束后保存。最高温统计全部 CPU 和显卡温度传感器，含热点和显存。";
            try
            {
                string source = Path.Combine(directory, (raw ? "history-" : "metrics-") + day + ".csv");
                foreach (var row in ReadRows(source, raw ? 9 : 7))
                {
                    if (raw)
                    {
                        metrics.Rows.Add(row[0].Substring(11, 8), Value(row[1], "%"), Value(row[2], "%"),
                            Value(row[8], "%"), Rate(row[6]), Rate(row[7]));
                        continue;
                    }
                    if (row[1].Length < 19) continue;
                    metrics.Rows.Add(row[0].Substring(11, 8) + " – " + row[1].Substring(11, 8), row[2],
                        Value(row[3], "%"), Value(row[4], "%"), Value(row[5], " °C"), Value(row[6], " °C"));
                }
                foreach (var row in ReadRows(Path.Combine(directory, "alerts-" + day + ".csv"), 3))
                {
                    string message = row[2];
                    if (message.Length < 2 || message[0] != '"' || message[message.Length - 1] != '"') continue;
                    message = message.Substring(1, message.Length - 2).Replace("\"\"", "\"");
                    int index = alerts.Rows.Add(row[0].Substring(11, 8), row[1], message);
                    alerts.Rows[index].Cells[1].Style.ForeColor = row[1] == "恢复" ? Theme.Accent : Theme.Orange;
                }
                status.Text = metrics.Rows.Count + " 条采样  ·  " + alerts.Rows.Count + " 条事件";
                if (!raw && metrics.Rows.Count == 0 && File.Exists(Path.Combine(directory, "history-" + day + ".csv")))
                    status.Text = "当天已有原始采样，可切换查看";
                metrics.ClearSelection();
                alerts.ClearSelection();
            }
            catch (IOException ex) { status.Text = "无法读取记录，" + ex.Message; }
            catch (UnauthorizedAccessException) { status.Text = "当前用户无法读取历史文件"; }
        }
    }
}
