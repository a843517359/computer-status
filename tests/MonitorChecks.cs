using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace QingMonitor
{
    internal static class MonitorChecks
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        static T Field<T>(object owner, string name)
        {
            return (T)owner.GetType().GetField(name, Private).GetValue(owner);
        }

        static void Invoke(MainForm form, string method, object argument)
        {
            typeof(MainForm).GetMethod(method, Private).Invoke(form, new[] { argument });
        }

        static Snapshot Reading(DateTime time, double temperature, double cpu)
        {
            var sample = new Snapshot { Time = time, CpuAvailable = true, CpuPercent = cpu, MemoryTotal = 100, MemoryPercent = 50 };
            sample.Disks.Add(new DiskSample { Name = @"C:\", UsedPercent = 40 });
            if (temperature > 0)
                sample.Sensors.Add(new SensorSample { Hardware = "AMD Ryzen 7", Type = "Temperature", Name = "Core (Tctl/Tdie)", Value = temperature, ObservedAt = time });
            return sample;
        }

        internal static void Health()
        {
            DateTime start = DateTime.Now;
            using (var form = new MainForm(true))
            {
                var health = Field<HealthEngine>(form, "health");
                var banner = Field<Label>(form, "healthLabel");
                foreach (int second in new[] { 0, 5, 10, 15 })
                    Invoke(form, "ApplySample", Reading(start.AddSeconds(second), 95, 20));
                Require(health.HasAlarm && banner.Text.Contains("CPU 封装 95°C") && banner.Text.Contains("15秒") &&
                    banner.ForeColor == Theme.Red && health.Events.Count == 1, "Sustained heat must stay on the dashboard during cooldown.");
                Invoke(form, "ApplySample", Reading(start.AddSeconds(17), 0, 20));
                Require(!health.HasAlarm && health.Changes.Count == 0, "Sensor loss is not recovery.");
                Invoke(form, "ApplySample", Reading(start.AddSeconds(20), 62, 20));
                Require(banner.Text.Contains("正常") && health.Changes.Single().Level == "恢复", "A confirmed recovery should clear the banner.");
                var settings = new Settings();
                health.Update(Reading(start.AddSeconds(22), 93, 20), settings);
                var notices = health.Update(Reading(start.AddSeconds(32), 93, 20), settings);
                Require(notices.Count == 0 && health.HasAlarm && health.Changes.Single().Level == "告警", "Cooldown must only silence notifications.");
                Field<TelemetryCollector>(form, "collector").Dispose();
            }
        }

        internal static void History(string output)
        {
            string folder = Path.Combine(output, "synthetic-history-" + Guid.NewGuid().ToString("N"));
            DateTime time = DateTime.Today.AddDays(-1).AddHours(23).AddMinutes(59);
            var history = new HistoryStore(folder, delegate { return 0; });
            var engine = new HealthEngine();
            var settings = new Settings();
            foreach (int seconds in new[] { 0, 5, 10, 15, 20, 60 })
            {
                var sample = Reading(time.AddSeconds(seconds), seconds < 15 ? 95 : 55, seconds == 5 ? 100 : 10);
                if (seconds == 20 || seconds == 60) sample.CpuAvailable = false;
                if (seconds == 5) sample.Sensors.Add(new SensorSample { Hardware = "Radeon", Type = "Temperature", Name = "Hotspot", Value = 80.5 });
                engine.Update(sample, settings);
                history.Record(sample, engine.Changes);
            }
            history.Flush();
            history.Flush();
            string[] files = Directory.GetFiles(folder, "metrics-*.csv").OrderBy(x => x).ToArray();
            Require(files.Length == 2, "Midnight should split summaries.");
            string[] first = File.ReadAllLines(files[0]).Last().Split(',');
            Require(first[2] == "4" && first[3] == "32.50" && first[4] == "100.00" && first[5] == "95.00" && first[6] == "80.50",
                "CPU average, spike, temperature peaks or missing values were mishandled.");
            string[] last = File.ReadAllLines(files[1]);
            Require(last.Length == 2 && last[1].EndsWith(",0,,,55.00,"), "Empty CPU and GPU readings or repeated flush.");
            var events = File.ReadAllLines(Directory.GetFiles(folder, "alerts-*.csv").Single());
            Require(events.Length == 3 && events[1].Contains(",告警,") && events[2].Contains(",恢复,"), "Missing alert transition.");
            using (var dialog = new HistoryDialog(folder))
            {
                dialog.Show();
                Application.DoEvents();
                Field<ComboBox>(dialog, "dates").SelectedIndex = 1;
                Application.DoEvents();
                Require(Field<DataGridView>(dialog, "metrics").Rows.Count == 1 && Field<DataGridView>(dialog, "alerts").Rows.Count == 2,
                    "History must be readable in the UI after reopening.");
                using (var image = new Bitmap(dialog.Width, dialog.Height))
                {
                    dialog.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                    image.Save(Path.Combine(output, "synthetic-history.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                Field<ComboBox>(dialog, "view").SelectedIndex = 1;
                var raw = Field<DataGridView>(dialog, "metrics");
                Require(raw.Rows.Count == 1 && (string)raw.Rows[0].Cells[1].Value == "10.00%" &&
                    (string)raw.Rows[0].Cells[3].Value == "—", "Legacy samples must be viewable without fabricating peaks.");
            }
        }

        internal static void Tables()
        {
            using (var form = new MainForm(true))
            {
                form.ClientSize = new Size(1100, 760);
                form.Show();
                var sample = Reading(DateTime.Now, 60, 10);
                sample.Disks[0].WriteBytesPerSecond = 1023 * 1048576;
                sample.Disks.Add(new DiskSample { Name = @"D:\", UsedPercent = 99, ReadBytesPerSecond = 0, WriteBytesPerSecond = 1024 });
                for (int i = 0; i < 60; i++)
                    sample.Sensors.Add(new SensorSample { Hardware = "CPU", Name = "core" + i, Type = "Load", Value = i });
                Invoke(form, "ApplySample", sample);
                Invoke(form, "Navigate", "storage");
                var disks = Field<DataGridView>(form, "diskGrid");
                var drive = disks.Rows[1];
                Application.DoEvents();
                foreach (DataGridViewColumn column in disks.Columns)
                    Require(column.Width >= column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, true),
                        "Narrow storage window clipped header " + column.HeaderText);
                Require(disks.Columns[3].Width >= disks.Columns[3].GetPreferredWidth(DataGridViewAutoSizeColumnMode.AllCells, true),
                    "Narrow storage window clipped a four-digit rate.");
                Require((string)drive.Cells["读取速率"].Value == "0 B/s" && (string)drive.Cells["写入速率"].Value == Theme.Rate(1024)
                    && (string)disks.Rows[0].Cells["读取速率"].Value == "—", "Storage grid confused missing, idle and active volume rates.");
                disks.CurrentCell = drive.Cells[2];
                drive.Selected = true;
                sample.Disks.Reverse();
                sample.Disks[0].WriteBytesPerSecond = null;
                Invoke(form, "Navigate", "storage");
                Require((string)drive.Cells["写入速率"].Value == "—", "Stale volume write rate survived refresh.");
                Require(drive.Selected && disks.CurrentRow == drive && drive.Index == 0, "Reordered drive lost focus.");
                sample.Disks.RemoveAt(0);
                Invoke(form, "Navigate", "storage");
                Require(disks.SelectedRows.Count == 0, "A removed volume must never redirect the action to another drive.");
                Invoke(form, "Navigate", "system");
                var sensors = Field<DataGridView>(form, "sensorGrid");
                Control page = sensors.Parent;
                while (!(page is TabPage)) page = page.Parent;
                ((TabControl)page.Parent).SelectedTab = (TabPage)page;
                Application.DoEvents();
                var selected = sensors.Rows[31];
                sensors.CurrentCell = selected.Cells[3];
                selected.Selected = true;
                sensors.FirstDisplayedScrollingRowIndex = 27;
                var anchor = sensors.Rows[27];
                sample.Sensors.Insert(0, new SensorSample { Hardware = "new", Name = "test" });
                Invoke(form, "Navigate", "system");
                Require(sensors.CurrentRow == selected && selected.Selected && sensors.FirstDisplayedScrollingRowIndex == anchor.Index,
                    "Sensor insertion moved the selected device or scrolled the table.");
                form.CloseForReal();
            }
        }

        internal static void Resume()
        {
            using (var collector = new TelemetryCollector())
            {
                collector.Collect(false);
                foreach (bool explicitReset in new[] { true, false })
                {
                    if (!explicitReset)
                        typeof(TelemetryCollector).GetField("_lastSampleTick", Private).SetValue(collector, Stopwatch.GetTimestamp() - 31L * Stopwatch.Frequency);
                    var baseline = collector.Collect(false, false, explicitReset);
                    Require(!baseline.CpuAvailable && baseline.CpuWarmingUp && baseline.Cores.Count == 0 &&
                        !baseline.AppCpuAvailable && ProcessRanking.Select(baseline, "cpu", 3).Count == 0 &&
                        baseline.Processes.All(x => !x.CpuAvailable), "The resumed frame retained earlier CPU baselines.");
                    Thread.Sleep(150);
                    var next = collector.Collect(false);
                    Require(next.CpuAvailable && !next.CpuWarmingUp && ProcessRanking.Select(next, "cpu", 3).Count > 0,
                        "CPU or process ranking did not recover on the next sample.");
                }
            }
            using (var form = new MainForm(true))
            {
                Field<Settings>(form, "settings").EnableSensors = false;
                bool warmed = false;
                using (var check = new System.Windows.Forms.Timer { Interval = 25 })
                {
                    var deadline = new Stopwatch();
                    form.Shown += delegate
                    {
                        var pause = Field<Button>(form, "pauseButton");
                        pause.PerformClick();
                        pause.PerformClick();
                        deadline.Start();
                        check.Start();
                    };
                    check.Tick += delegate
                    {
                        if (Field<bool>(form, "busy") && deadline.ElapsedMilliseconds < 5000) return;
                        check.Stop();
                        warmed = Field<MetricCard>(form, "cpuCard").Value == "采样中" && Field<DataGridView>(form, "topGrid").Rows.Count == 0;
                        form.CloseForReal();
                    };
                    Application.Run(form);
                }
                Require(warmed, "Pause and resume must request a fresh, unranked CPU baseline via the real button.");
            }
        }
    }
}
