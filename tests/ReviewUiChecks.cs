using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace QingMonitor
{
    public static class ReviewUiChecks
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        static T Field<T>(object obj, string name)
        {
            return (T)obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(obj);
        }

        static void Invoke(object obj, string name, object argument)
        {
            obj.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(obj, new[] { argument });
        }

        public static void Readings()
        {
            var sample = new Snapshot { Time = DateTime.Now, NetworkSendAvailable = true };
            sample.Networks.Add(new NetworkSample { Name = "fixture", SendAvailable = true, CountersAvailable = true });
            sample.Processes.Add(new ProcessSample { Name = "unknown", Id = 30 });
            sample.Sensors.Add(new SensorSample { Hardware = "Intel(R) Core(TM) i7-8700", Name = "Package", Value = 55, Type = "Temperature", Unit = "°C" });
            var details = MetricDetails.Build("cpuTemp", sample, new Settings(), false);
            Check(details.Summary == "55 °C" && details.Rows.Count == 1, "Model-only temperature should have a matching detail row.");
            using (var form = new MainForm(true))
            {
                try
                {
                    Invoke(form, "ApplySample", sample);
                    Check(Field<MetricCard>(form,"memoryCard").Value == "—", "Missing RAM should not read as zero.");
                    Check(!Field<Label>(form,"healthLabel").Text.Contains("正常"), "Incomplete health cannot read normal.");
                    Check(Field<NotifyIcon>(form,"tray").Text.Contains("CPU —"), "Tray should preserve missing readings.");
                    Check(Field<Snapshot>(Field<FloatingWindow>(form,"overlay"),"snapshot") == null, "A hidden overlay should skip data and ranking updates.");
                    Invoke(form, "Navigate", "network");
                    var net = Field<DataGridView>(form, "networkGrid").Rows[0];
                    Check((string)net.Cells[3].Value == "—" && (string)net.Cells[4].Value == Theme.Rate(0), "Per-interface warmup and zero should differ.");
                    string summary = Field<Label>(form,"networkSummary").Text;
                    Check(summary.Contains("下载 —") && summary.Contains("上传 " + Theme.Rate(0)), "Summary should respect each direction.");
                }
                finally { Field<TelemetryCollector>(form,"collector").Dispose(); }
            }
            var valid = new Snapshot { Time = sample.Time.AddSeconds(2), CpuAvailable = true, MemoryTotal = 100, NetworkReceiveAvailable = true };
            var serializer = new JavaScriptSerializer();
            var report = serializer.Deserialize<Dictionary<string, object>>(ReportJson.Build(sample, new[] { sample, valid }, new HealthEvent[0]));
            var raw = (Dictionary<string, object>)report["snapshot"];
            Check(raw["MemoryUsed"] == null && raw["CpuPercent"] == null && raw["NetworkReceiveBytes"] == null && Convert.ToDouble(raw["NetworkSendBytes"]) == 0 && raw["NetworkSendBytes"] != null, "Report snapshot must preserve null vs zero.");
            var nic = (Dictionary<string, object>)((System.Collections.ArrayList)raw["Networks"])[0];
            var pid = (Dictionary<string, object>)((System.Collections.ArrayList)raw["Processes"])[0];
            Check(nic["ReceiveBytes"] == null && nic["SendBytes"] != null && nic["ReceivedTotal"] != null, "Network fields should gate rates and totals separately.");
            Check(pid["CpuPercent"] == null && pid["MemoryBytes"] == null && pid["Threads"] == null, "An inaccessible process should export unavailable readings as null.");
            var trend = (System.Collections.ArrayList)report["recentTrend"];
            var before = (Dictionary<string, object>)trend[0]; var after = (Dictionary<string, object>)trend[1];
            Check(before["memory"] == null && before["download"] == null && after["memory"] != null && after["download"] != null, "Trend should preserve missing and true zero.");
        }

        public static void ProcessGrid()
        {
            using (var form = new MainForm(true))
            {
                try
                {
                    var grid = Field<DataGridView>(form, "processGrid");
                    IntPtr handle = grid.Handle;
                    var started = new DateTime(2026, 1, 1);
                    var rows = Enumerable.Range(10001, 500).Select(id => new ProcessSample { Name = "p" + id, Id = id, Started = started, CpuAvailable = true, MemoryAvailable = true }).ToArray();
                    MainForm.FillProcesses(grid, rows, true);
                    var first = grid.Rows[0];
                    grid.CurrentCell = first.Cells[0]; first.Selected = true;
                    int added = 0, removed = 0;
                    grid.RowsAdded += delegate(object sender, DataGridViewRowsAddedEventArgs e) { added += e.RowCount; };
                    grid.RowsRemoved += delegate(object sender, DataGridViewRowsRemovedEventArgs e) { removed += e.RowCount; };
                    var durations = new List<double>();
                    for (int i = 0; i < 15; i++)
                    {
                        var clock = Stopwatch.StartNew(); MainForm.FillProcesses(grid, rows, true); durations.Add(clock.Elapsed.TotalMilliseconds);
                    }
                    Check(added == 0 && removed == 0 && grid.SelectedRows.Count == 1 && first.Selected, "Unchanged samples must retain the same rows and selection.");
                    durations.Sort();
                    Console.WriteLine("500 unchanged rows, 15 updates: additions/removals 0, median " + durations[7].ToString("F2") + " ms.");
                    var replacement = new ProcessSample { Name = rows[0].Name, Id = rows[0].Id, Started = started.AddSeconds(1) };
                    rows[0] = replacement;
                    MainForm.FillProcesses(grid, rows, true);
                    Check(grid.SelectedRows.Count == 0 && ReferenceEquals(grid.Rows[0].Tag, replacement), "PID reuse must clear selection.");
                    var retained = grid.Rows[1]; grid.CurrentCell = retained.Cells[0]; retained.Selected = true;
                    Array.Reverse(rows);
                    MainForm.FillProcesses(grid, rows, true);
                    Check(ReferenceEquals(grid.Rows[0].Tag, rows[0]) && retained.Selected && grid.CurrentRow == retained, "Reordering must retain identified selection and sort correctly.");
                    var unknown = new ProcessSample { Id = 101, Name = "unknown" };
                    MainForm.FillProcesses(grid, new[] { unknown }, true);
                    grid.Rows[0].Selected = true;
                    MainForm.FillProcesses(grid, new[] { unknown }, true);
                    Check(grid.SelectedRows.Count == 0, "Unknown creation time cannot retain selection across refresh.");
                }
                finally { Field<TelemetryCollector>(form,"collector").Dispose(); }
            }
        }
    }
}
