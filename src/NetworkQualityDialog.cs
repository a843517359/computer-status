using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace QingMonitor
{
    internal sealed class NetworkQualityDialog : Form
    {
        readonly NetworkQualityService service;
        readonly Timer refresh = new Timer { Interval = 1000 };
        readonly ComboBox adapters = new ComboBox();
        readonly CheckBox gateway = new CheckBox(), target = new CheckBox();
        readonly TextBox host = new TextBox();
        readonly Label daily = Caption("", Theme.Accent), detail = Caption("", Theme.Muted);
        readonly Label status = Caption("", Theme.Text), history = Caption("", Theme.Text), feedback = Caption("", Theme.Muted);
        readonly DataGridView probes = Grid("探测位置", "当前延迟", "平均延迟", "抖动", "丢包率", "样本", "状态");
        readonly DataGridView events = Grid("开始时间", "事件", "恢复时间", "持续时间");
        readonly Button apply = new Button();
        string adapterKey, eventKey;

        sealed class Choice
        {
            internal string Id, Label;
            public override string ToString() { return Label; }
        }

        internal NetworkQualityDialog(NetworkQualityService service)
        {
            this.service = service;
            Text = "青衡 · 网络质量";
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(876, 546);
            MinimumSize = new Size(760, 485);
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Font(9);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18, 12, 18, 12), ColumnCount = 1, RowCount = 10 };
            foreach (int height in new[] { 36, 29, 38, 40, 30, 103, 32, 34, 0, 28 })
                layout.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
            var header = Bar(0, 255);
            daily.Font = Theme.Font(13, FontStyle.Bold);
            status.TextAlign = ContentAlignment.MiddleRight;
            header.Controls.Add(daily, 0, 0);
            header.Controls.Add(status, 1, 0);
            layout.Controls.Add(header, 0, 0);
            layout.Controls.Add(detail, 0, 1);

            var selection = Bar(78, 0, 280);
            selection.Controls.Add(Caption("监控网卡", Theme.Text), 0, 0);
            adapters.DropDownStyle = ComboBoxStyle.DropDownList;
            adapters.FlatStyle = FlatStyle.Flat;
            adapters.DrawMode = DrawMode.OwnerDrawFixed;
            adapters.ItemHeight = Font.Height + 6;
            adapters.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                if (e.Index < 0 || e.Index >= adapters.Items.Count) return;
                bool highlight = (e.State & DrawItemState.Selected) != 0;
                using (var brush = new SolidBrush(highlight ? Theme.Border : Theme.Surface2)) e.Graphics.FillRectangle(brush, e.Bounds);
                TextRenderer.DrawText(e.Graphics, adapters.Items[e.Index].ToString(), e.Font, e.Bounds, Theme.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            };
            adapters.ForeColor = Theme.Text;
            adapters.BackColor = Theme.Surface2;
            adapters.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            selection.Controls.Add(adapters, 1, 0);
            selection.Controls.Add(Caption("自动模式优先选择有网关的网卡", Theme.Muted), 2, 0);
            layout.Controls.Add(selection, 0, 2);

            var options = Bar(113, 147, 0, 112);
            gateway.Text = "探测网关";
            target.Text = "探测自定义目标";
            gateway.Dock = target.Dock = DockStyle.Fill;
            gateway.Checked = service.Options.CheckGateway;
            target.Checked = service.Options.CheckTarget;
            host.Text = service.Options.Target;
            host.Enabled = target.Checked;
            host.MaxLength = 253;
            host.ForeColor = Theme.Text;
            host.BackColor = Theme.Surface2;
            host.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            target.CheckedChanged += delegate { host.Enabled = target.Checked; if (target.Checked) host.Focus(); };
            apply.Text = "应用设置";
            apply.BackColor = Theme.Accent;
            apply.ForeColor = Theme.Bg;
            apply.FlatStyle = FlatStyle.Flat;
            apply.FlatAppearance.BorderSize = 0;
            apply.Dock = DockStyle.Fill;
            apply.Click += delegate { ApplyOptions(); };
            options.Controls.Add(gateway, 0, 0);
            options.Controls.Add(target, 1, 0);
            options.Controls.Add(host, 2, 0);
            options.Controls.Add(apply, 3, 0);
            layout.Controls.Add(options, 0, 3);
            feedback.Text = "填写一个 IP 地址或主机名。启用后每隔至少 5 秒发送一次 ICMP 探测，自定义目标沿系统路由访问。";
            layout.Controls.Add(feedback, 0, 4);
            probes.Columns[0].FillWeight = 215;
            probes.Columns[3].FillWeight = 78;
            probes.Columns[5].FillWeight = 65;
            probes.Rows.Add(2);
            layout.Controls.Add(probes, 0, 5);
            layout.Controls.Add(Caption("最近 30 次探测 · 抖动为相邻成功响应的延迟差绝对值的平均数。解析或探测错误单列。", Theme.Muted), 0, 6);
            layout.Controls.Add(history, 0, 7);
            layout.Controls.Add(events, 0, 8);
            layout.Controls.Add(Caption("网卡连续两次断开时记录。目标曾响应后连续三次未响应时单独记录，可能是目标限制了 ICMP。", Theme.Muted), 0, 9);
            Controls.Add(layout);
            refresh.Tick += delegate { RefreshReadings(); };
            Shown += delegate { RefreshReadings(); refresh.Start(); };
        }

        static TableLayoutPanel Bar(params int[] widths)
        {
            var bar = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = widths.Length, RowCount = 1 };
            foreach (int width in widths)
                bar.ColumnStyles.Add(width == 0 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.Absolute, width));
            return bar;
        }

        static Label Caption(string text, Color color)
        {
            return new Label { Text = text, TextAlign = ContentAlignment.MiddleLeft, ForeColor = color, Dock = DockStyle.Fill, AutoEllipsis = true };
        }

        static DataGridView Grid(params string[] headers)
        {
            var grid = new DataGridView { Dock = DockStyle.Fill, Margin = new Padding(3, 0, 3, 0) };
            Theme.StyleGrid(grid);
            grid.DefaultCellStyle.Padding = grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
            grid.RowTemplate.Height = Math.Max(29, grid.DefaultCellStyle.Font.Height + 10);
            grid.ColumnHeadersHeight = Math.Max(29, grid.ColumnHeadersDefaultCellStyle.Font.Height + 10);
            foreach (string header in headers)
            {
                var column = grid.Columns[grid.Columns.Add(header, header)];
                column.SortMode = DataGridViewColumnSortMode.NotSortable;
                column.MinimumWidth = TextRenderer.MeasureText(header, grid.ColumnHeadersDefaultCellStyle.Font).Width + 16;
            }
            return grid;
        }

        void RefreshChoices()
        {
            if (adapters.DroppedDown) return;
            string key = String.Join("\n", service.Adapters.Select(a => a.InterfaceId + "\t" + a.Name));
            if (key == adapterKey) return;
            adapterKey = key;
            var selected = adapters.SelectedItem as Choice;
            string id = selected == null ? service.Options.Adapter : selected.Id;
            adapters.BeginUpdate();
            try
            {
                adapters.Items.Clear();
                adapters.Items.Add(new Choice { Id = "", Label = "自动选择一张网卡" });
                foreach (var item in service.Adapters) adapters.Items.Add(new Choice { Id = item.InterfaceId, Label = item.Name });
                var next = adapters.Items.Cast<Choice>().FirstOrDefault(x => x.Id == id);
                if (next == null && !String.IsNullOrEmpty(id))
                {
                    next = new Choice { Id = id, Label = "已选择的网卡暂不可用" };
                    adapters.Items.Add(next);
                }
                adapters.SelectedItem = next ?? adapters.Items[0];
            }
            finally { adapters.EndUpdate(); }
        }

        void ApplyOptions()
        {
            string name = host.Text.Trim();
            if (target.Checked && !NetworkQualityOptions.ValidTarget(name))
            {
                feedback.ForeColor = Theme.Orange;
                feedback.Text = "请填写单个有效的 IP 地址或主机名，无需网址前缀、端口和路径。";
                host.Focus();
                return;
            }
            var selected = adapters.SelectedItem as Choice;
            service.Apply(new NetworkQualityOptions { CheckGateway = gateway.Checked, CheckTarget = target.Checked, Target = name,
                Adapter = selected == null ? "" : selected.Id });
            feedback.ForeColor = Theme.Accent;
            feedback.Text = "设置已应用。启用后每隔至少 5 秒发送一次 ICMP 探测，自定义目标沿系统路由访问。";
            RefreshReadings();
        }

        void RefreshReadings()
        {
            RefreshChoices();
            daily.Text = service.Daily;
            var active = service.Adapter;
            status.Text = service.Paused ? "已暂停" : service.LinkStatus;
            detail.Text = (active == null ? "等待采样" : active.Name) + "    ·    仅累计监测期间单张网卡的流量，跨午夜按采样时长估算";
            UpdateProbe(0, "网关", active == null ? null : active.Gateway, service.Gateway);
            UpdateProbe(1, "目标", service.Options.Target, service.Target);
            history.Text = "连接事件    ·    " + (service.Remember ? "保留最近 7 天，最多 100 条" : "历史已关闭，新事件和流量仅在内存中统计");
            if (!String.IsNullOrEmpty(service.SaveError)) { history.Text = service.SaveError; history.ForeColor = Theme.Orange; }
            else history.ForeColor = Theme.Text;
            var key = String.Join(",", service.Events.Select(x => x.Start + "/" + x.Restored + "/" + x.Active));
            if (key == eventKey) return;
            eventKey = key;
            events.Rows.Clear();
            foreach (var incident in service.Events.AsEnumerable().Reverse())
            {
                bool restored = incident.Restored >= incident.Start;
                events.Rows.Add(new DateTime(incident.Start).ToString("MM-dd HH:mm:ss"), incident.Kind,
                    restored ? new DateTime(incident.Restored).ToString("MM-dd HH:mm:ss") : incident.Active ? "等待恢复" : "监测中断",
                    restored ? Theme.Duration(TimeSpan.FromTicks(incident.Restored - incident.Start).TotalSeconds) : "—");
            }
            if (events.Rows.Count == 0) events.Rows.Add("暂无连接事件", "", "", "");
            events.ClearSelection();
        }

        static string Ms(double? value) { return value.HasValue ? value.Value.ToString("0.#", CultureInfo.InvariantCulture) + " ms" : "—"; }

        void UpdateProbe(int index, string name, string endpoint, QualityProbe probe)
        {
            var row = probes.Rows[index];
            string label = name + (String.IsNullOrEmpty(endpoint) ? "" : "  " + endpoint);
            var values = new[] { label, Ms(probe.Current), Ms(probe.Average), Ms(probe.Jitter), Theme.Percent(probe.Loss ?? double.NaN),
                probe.Count.ToString(), service.Paused ? "已暂停" : probe.Status };
            for (int i = 0; i < values.Length; i++)
                if (!Object.Equals(values[i], row.Cells[i].Value)) row.Cells[i].Value = values[i];
            row.Cells[0].ToolTipText = label;
            row.Cells[1].Style.ForeColor = probe.Current.HasValue ? Theme.Accent : Theme.Muted;
            probes.ClearSelection();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) refresh.Dispose();
            base.Dispose(disposing);
        }
    }
}
