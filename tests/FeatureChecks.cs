using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace QingMonitor
{
    internal static class FeatureChecks
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        static void Test(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        static T Field<T>(object source, string name) { return (T)source.GetType().GetField(name, Private).GetValue(source); }
        static object Invoke(MainForm form, string name, object arg) { return typeof(MainForm).GetMethod(name, Private).Invoke(form, new[] { arg }); }
        static void Shot(Form form, string output, string name)
        {
            Application.DoEvents();
            string dir = Directory.CreateDirectory(Path.Combine(output, "synthetic-features")).FullName;
            using (var bmp = new Bitmap(form.Width, form.Height))
            { form.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size)); bmp.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png); }
        }
        static Snapshot Sample(int i)
        {
            bool peak = i >= 30 && i < 37;
            var s = new Snapshot {
                Time = DateTime.Today.AddHours(11).AddSeconds(i * 2), CpuPercent = peak ? 98 : 28 + 11 * Math.Sin(i), CpuAvailable = true,
                MemoryTotal = 32L << 30, MemoryPercent = 62 + Math.Cos(i * 0.3) * 3, GpuPercent = 46 + 10 * Math.Sin(i * 0.35),
                NetworkReceiveAvailable = true, NetworkReceiveBytes = 10 * 1048576, DiskReadAvailable = true, DiskWriteAvailable = true,
                DiskReadBytes = 32768, DiskWriteBytes = peak ? 128 * 1048576 : 0, ProcessCount = 5 };
            string[] names = { "Browser", "browser", "Player", "Editor", "Monitor" };
            for (int j = 0; j < 5; j++)
            {
                s.Processes.Add(new ProcessSample { Id = 54120 + j, Started = s.Time.Date.AddHours(10), Name = names[j],
                    CpuAvailable = true, CpuPercent = new[] { 27, 19, 35, 10, 3 }[j] * (peak ? 1 : .1),
                    MemoryBytes = (new long[] { 1050, 2413, 500, 1900, 70 })[j] << 20, MemoryAvailable = true,
                    ThreadsAvailable = true, Threads = j + 5 });
                s.Disks.Add(new DiskSample { Name = (char)('C' + j) + @":\", ReadBytesPerSecond = j == 0 ? s.DiskReadBytes : 0,
                    WriteBytesPerSecond = j == 2 ? s.DiskWriteBytes : 0,
                    ActivePercent = j == 2 ? (peak ? 87 : 9 + 6 * Math.Cos(i)) : 4 });
            }
            return s;
        }
        internal static void Replay(string output)
        {
            var store = new ReplayRecorder(); var settings = new Settings(); var health = new HealthEngine();
            Test(!settings.SaveReplays && store.Mark("manual") == null, "Persistence must be opt-in and an empty marker must not be created.");
            for (int i = 0; i <= 46; i++)
            {
                var s = Sample(i); health.Update(s, settings); store.Sample(s, settings, health.Changes);
                s.Processes.Clear(); s.Disks.Clear();
            }
            var clip = store.Clips.Single();
            Test(ReplayRecorder.Insight(clip.Frames, 30, false).Contains("12秒") && ReplayRecorder.Insight(clip.Frames, 30, false).Contains("Player"),
                "Threshold interval or corresponding sampled program was lost.");
            Test(!clip.Recording && clip.Frames.Count == 46 && clip.Frames.Last().Time == clip.At.AddSeconds(30) &&
                clip.Frames[0].Time == clip.At.AddSeconds(-60), "Wrong clip length or duplicate sustained alarm.");
            Test(clip.Frames[30].TopCpu[0][0] == "Player" && clip.Frames[30].TopMemory[0][0] == "browser" &&
                clip.Frames[30].Volumes[0][0] == @"E:\" && !clip.Frames[30].Up.HasValue, "Trend cleanup corrupted archived details.");
            using (var view = new ReplayDialog(store, settings, delegate {}))
            {
                view.Show(); view.RefreshFrames(clip); Application.DoEvents();
                Test(Field<ReplayPoint>(view, "selected").Time == clip.At, "Opening clip missed trigger point.");
                Shot(view, output, "replay");
                view.SelectIndex(8); view.RefreshFrames(null);
                Test(Field<ReplayPoint>(view, "selected") == clip.Frames[8], "Live refresh changed a manually selected frame.");
                view.Size = view.MinimumSize; Shot(view, output, "replay-compact"); view.Close();
            }
            var manual = store.Mark("manual");
            var dir = Path.Combine(output, "replay-fixture");
            Action save = store.SaveWork(dir);
            store.Sample(Sample(47), settings, new HealthEvent[0]); save();
            var loaded = new ReplayRecorder(); loaded.Load(dir);
            Test(loaded.Clips.Count == 2 && loaded.Clips[1].At == clip.At && loaded.Clips[0].Frames.Count < manual.Frames.Count
                && !loaded.Clips[0].Recording && !File.ReadAllText(Path.Combine(dir, "replays.json")).Contains("Networks"),
                "Save retained a mutable list, shifted time or captured network metadata.");
            store.Sample(Sample(98), settings, new HealthEvent[0]);
            Test(!manual.Recording && store.Recent.Count == 1, "Resume gap crossed a clip boundary.");
            for (int i = 100; i < 500; i++) { store.Sample(Sample(i), settings, new HealthEvent[0]); if (i % 10 == 0) store.Mark("test"); }
            Test(store.Clips.Count == 20 && store.Recent.Count == 301, "Replay buffer is unbounded.");
            var io = new ReplayRecorder();
            for (int i = 0; i < 3; i++)
            {
                var idleCpu = Sample(i); idleCpu.Disks[2].ActivePercent = 99;
                io.Sample(idleCpu, settings, new HealthEvent[0]);
            }
            Test(io.Clips.Count == 1 && io.Clips[0].Title.Contains("E:") && io.Clips[0].At == Sample(1).Time,
                "Disk pressure didn't capture the busiest volume after two samples.");
        }
        internal static void Apps(string output)
        {
            var s = Sample(30);
            var top = ProcessRanking.Select(s, "cpu", 5, true);
            Test(top.Count == 4 && top[0].GroupSize == 2 && top[0].CpuPercent == 46 && top[0].MemoryBytes == (3463L << 20) &&
                 ProcessActions.Refusal(top[0]) != null && s.Processes.Count == 5, "Group total or process action guard failed.");
            var prefs = new Settings { OverlayGroupApplications = true, OverlayShowTopProcesses = true };
            Test(MetricDetails.Build("memory", s, prefs, false).Rows[0].Name.Contains("2 个进程"), "No grouped hover detail.");
            using (var overlay = new FloatingWindow(prefs))
            {
                overlay.UpdateSnapshot(s, false);
                Test(Field<List<ProcessSample>>(overlay, "topProcesses")[0].GroupSize == 2, "Grouped overlay not refreshed.");
            }
            using (var form = new MainForm(true))
            {
                form.Show(); form.ClientSize = new Size(1100,760); Invoke(form, "ApplySample", s); Invoke(form, "Navigate", "processes");
                var group = Field<CheckBox>(form, "groupApps"); group.Checked = true;
                var table = Field<DataGridView>(form, "processGrid");
                var totals = table.Rows[0]; totals.Selected = true;
                Test(table.Rows.Count == 4 && !Field<Button>(form,"endButton").Enabled, "Process action enabled on group.");
                Invoke(form,"ToggleApp",totals.Tag);
                Test(table.Rows.Count == 6 && ((ProcessSample)table.Rows[1].Tag).Id == 54120, "Failed to expand group.");
                Shot(form, output, "applications");
                var child = table.Rows[1]; table.CurrentCell = child.Cells[0]; child.Selected = true;
                var replacement = Sample(31); replacement.Processes[0].Started = s.Time;
                Invoke(form, "ApplySample", replacement);
                Test(table.SelectedRows.Count == 0, "PID reuse kept a stale grouped selection.");
                Field<TextBox>(form, "search").Text = "54121";
                Test(table.Rows.Count == 3 && ((ProcessSample)table.Rows[0].Tag).GroupSize == 2, "PID filter changed group totals.");
                group.Checked = false;
                Test(table.Rows.Count == 1 && ((ProcessSample)table.Rows[0].Tag).Id == 54121, "Single PID mode broken.");
                form.CloseForReal();
            }
            var partial = Sample(30); partial.Processes[1].MemoryAvailable = false; partial.Processes[0].CpuAvailable = false;
            var row = ProcessRanking.Groups(partial.Processes).Single(p => p.GroupSize == 2);
            Test(ProcessRanking.CpuText(row).StartsWith("≥") && ProcessRanking.MemoryText(row).StartsWith("≥"), "Missing members presented as exact totals.");
        }
    }
}
