// Fixture values in this file are synthetic. Its screenshots are kept under
// synthetic-hover/ so they cannot be confused with the real telemetry QA shots.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace QingMonitor
{
    public static class HoverDetailsChecks
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        public static void SettingsCompatibility()
        {
            Check(!new Settings().OverlayLocked, "New floating windows must start unlocked.");
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            Settings legacy = serializer.Deserialize<Settings>("{\"OverlayOpacity\":67}");
            legacy.Validate();
            Check(!legacy.OverlayLocked && legacy.OverlayOpacity == 67, "An older settings file must acquire the unlocked default without losing its preferences.");
            Settings locked = serializer.Deserialize<Settings>("{\"OverlayLocked\":true,\"OverlayFontSize\":12}");
            locked.Validate();
            Check(locked.OverlayLocked, "An explicitly saved locked preference must remain selectable.");
            Settings roundTrip = serializer.Deserialize<Settings>(serializer.Serialize(locked));
            Check(roundTrip.OverlayLocked && roundTrip.OverlayFontSize == 12, "Persisted lock and font preferences did not round-trip.");
            roundTrip.OverlayLocked = false;
            locked.ApplyOverlay(roundTrip);
            Check(!locked.OverlayLocked && locked.OverlayFontSize == 12, "Unlocking should apply without resetting other floating preferences.");
        }

        public static void DataChecks()
        {
            Snapshot fixture = Fixture();
            ExpectNetworkIds(NetworkRanking.Select(fixture, false, 5), 21, 23, 22);
            ExpectNetworkIds(NetworkRanking.Select(fixture, true, 5), 22, 23, 21);
            ProcessNetworkSample[] original = fixture.ProcessNetworks.ToArray();
            NetworkRanking.Select(fixture, false, 1);
            Check(fixture.ProcessNetworks.SequenceEqual(original), "Network ranking reordered its shared snapshot.");

            fixture.ProcessNetworks.Add(Network(25, 900, 10));
            fixture.ProcessNetworks.Add(Network(24, 900, 10));
            fixture.ProcessNetworks.Add(Network(26, 1500, 10));
            List<ProcessNetworkSample> limited = NetworkRanking.Select(fixture, false, 5);
            Check(limited.Count == 5 && limited[0].Id == 26, "Hover ranking must show at most five programs with the primary rate first.");
            Check(limited.FindIndex(x => x.Id == 24) < limited.FindIndex(x => x.Id == 25), "Equal network samples need deterministic PID order.");

            fixture = Fixture();
            fixture.ProcessNetworks.Add(null);
            fixture.ProcessNetworks.Add(Network(0, 90000, 90000));
            fixture.ProcessNetworks.Add(Network(-2, 90000, 90000));
            fixture.ProcessNetworks.Add(Network(27, double.NaN, double.NaN));
            fixture.ProcessNetworks.Add(Network(28, double.PositiveInfinity, double.PositiveInfinity));
            fixture.ProcessNetworks.Add(Network(29, -10, -10));
            fixture.ProcessNetworks.Add(Network(30, 0, 0));
            ExpectNetworkIds(NetworkRanking.Select(fixture, false, 5), 21, 23, 22);
            ExpectNetworkIds(NetworkRanking.Select(fixture, true, 5), 22, 23, 21);
            Check(NetworkRanking.Select(null, false, 5).Count == 0, "A missing snapshot must not produce network programs.");

            MetricDetailsContent download = MetricDetails.Build("download", fixture, new Settings(), false);
            MetricDetailsContent upload = MetricDetails.Build("upload", fixture, new Settings(), false);
            Check(download.Rows.Count == 3 && download.Rows[0].Name.Contains("Fixture Browser"), "Download hover should rank actual per-process receive rates.");
            Check(upload.Rows.Count == 3 && upload.Rows[0].Name.Contains("Fixture Sync"), "Upload hover should rank actual per-process send rates independently.");
            Check(download.Rows[0].Primary.Contains(Theme.Rate(900)), "Download detail did not display the sampled receive rate.");
            Check(download.Rows[0].Secondary.Contains(Theme.Rate(10)), "Download detail must retain the other direction's real rate.");

            Snapshot directions = Fixture();
            directions.ProcessNetworks.Add(Network(34, 0, 1000)); directions.ProcessNetworks.Add(Network(35, 1000, 0));
            ExpectNetworkIds(NetworkRanking.Select(directions, false, 5), 35, 21, 23, 22);
            ExpectNetworkIds(NetworkRanking.Select(directions, true, 5), 34, 22, 23, 21);
            directions.ProcessNetworks.Add(Network(36, 1100, double.NaN));
            Check(NetworkRanking.Select(directions, false, 5)[0].Id == 36, "A valid primary rate must not be discarded because its secondary metric is unavailable.");
            Check(MetricDetails.Build("download", directions, new Settings(), false).Rows[0].Secondary == "—", "An invalid secondary rate must display unavailable, rather than zero or NaN.");

            fixture.ProcessNetworkAvailable = false;
            fixture.ProcessNetworkStatus = "Fixture permission unavailable";
            Check(NetworkRanking.Select(fixture, false, 5).Count == 0, "An unavailable network stream must not expose cached programs as current traffic.");
            MetricDetailsContent denied = MetricDetails.Build("download", fixture, new Settings(), false);
            Check(denied.Rows.Count == 0 && Describe(denied).Contains(fixture.ProcessNetworkStatus), "Unavailable network details must explain the actual capability status.");
            fixture.ProcessNetworkAvailable = true; fixture.ProcessNetworkWarmedUp = false;
            Check(NetworkRanking.Select(fixture, false, 5).Count == 0, "A network baseline must finish before rates can rank.");
            Check(MetricDetails.Build("download", fixture, new Settings(), false).Rows.Count == 0, "Warm-up must not display old network values.");

            fixture = Fixture();
            MetricDetailsContent cpu = MetricDetails.Build("cpu", fixture, new Settings(), false);
            MetricDetailsContent memory = MetricDetails.Build("memory", fixture, new Settings(), false);
            Check(cpu.Rows.Count > 0 && cpu.Rows[0].Name.Contains("Fixture Compute"), "CPU hover lost the CPU ranking.");
            Check(memory.Rows.Count > 0 && memory.Rows[0].Name.Contains("Fixture Memory"), "Memory hover must use its own ranking.");
            MetricDetailsContent cpuTemperature = MetricDetails.Build("cpuTemp", fixture, new Settings(), false);
            MetricDetailsContent gpuTemperature = MetricDetails.Build("gpuTemp", fixture, new Settings(), false);
            Check(Describe(cpuTemperature).Contains("Fixture CPU Package") && !Describe(cpuTemperature).Contains("Fixture GPU Core"), "CPU temperature hover mixed hardware categories.");
            Check(Describe(gpuTemperature).Contains("Fixture GPU Core") && !Describe(gpuTemperature).Contains("Fixture CPU Package"), "GPU temperature hover mixed hardware categories.");
            MetricDetailsContent disk = MetricDetails.Build("diskRead", fixture, new Settings(), false);
            Check(!Describe(disk).Contains("Fixture Compute"), "Disk detail must not substitute CPU-ranked programs for unmeasured process disk traffic.");
            Check(Describe(MetricDetails.Build("download", fixture, new Settings(), true)).Contains("暂停"), "A paused hover must label its retained sample as paused.");
            foreach (string key in OverlayMetrics.Keys)
                Check(MetricDetails.Build(key, fixture, new Settings(), false) != null, "A configured overlay metric has no detail content: " + key);
        }

        public static void VolumeCounters()
        {
            var previous = new Dictionary<string, DiskSample>(StringComparer.OrdinalIgnoreCase);
            var first = new List<DiskSample> { new DiskSample { Name = @"C:\", Label = "System" } };
            Check(TelemetryCollector.PrepareVolumeRates(first, previous).Count == 0 && Theme.VolumeRate(first[0], false) == "采样中",
                "The first observation is a baseline.");
            var next = new List<DiskSample> {
                new DiskSample { Name = @"C:\", Label = "System", Free = 1234 }, new DiskSample { Name = @"E:\", Label = "USB" }
            };
            var ready = TelemetryCollector.PrepareVolumeRates(next, previous);
            Check(ready.Count == 1 && !next[0].RatesWarmingUp && next[1].RatesWarmingUp, "A hotplug must only prime the new drive.");
            foreach (string instance in new[] { "_Total", "HarddiskVolume3", @"C:\mounted", "E:", null })
                TelemetryCollector.ApplyVolumeRate(ready, instance, 123, false);
            foreach (double invalid in new[] { -1, double.NaN, double.PositiveInfinity })
                TelemetryCollector.ApplyVolumeRate(ready, "C:", invalid, false);
            Check(next.All(d => !d.ReadBytesPerSecond.HasValue), "Invalid instances and rates became volume rates.");
            TelemetryCollector.ApplyVolumeRate(ready, @"c:\", 0, true);
            string report = ReportJson.Serialize(next[0]);
            Check(report.Contains("\"ReadBytesPerSecond\":null") && report.Contains("\"WriteBytesPerSecond\":0"),
                "Reports must distinguish missing reads from idle writes.");
            TelemetryCollector.ApplyVolumeRate(ready, "C:", 2345.75, false);
            Check(next[0].ReadBytesPerSecond == 2345.75 && next[0].WriteBytesPerSecond == 0, "Direction or counter instance mismatch.");
            var replaced = new List<DiskSample> { new DiskSample { Name = @"E:\", Label = "replacement" } };
            Check(TelemetryCollector.PrepareVolumeRates(replaced, previous).Count == 0 && replaced[0].RatesWarmingUp, "Replaced media reused the prior baseline.");
            Check(TelemetryCollector.PrepareVolumeRates(first, previous).Count == 0, "A reattached drive reused old samples.");
        }

        public static void VolumeHover(string output)
        {
            Directory.CreateDirectory(output);
            Snapshot sample = Fixture();
            sample.Disks.Clear();
            string[] labels = { "System", "all", "Program", "GAME-steam", "仓库", "存档与备份 · 超长卷标显示测试" };
            double[] reads = { 122880, 0, 4194304, 0, 512, 0 };
            double[] writes = { 2752512, 0, 65536, 4194304, 0, 0 };
            sample.DiskReadBytes = reads.Sum(); sample.DiskWriteBytes = writes.Sum();
            for (int i = 0; i < labels.Length; i++)
                sample.Disks.Add(new DiskSample { Name = (char)('C' + i) + @":\", Label = labels[i], Total = 4096, Free = 1024,
                    UsedPercent = 75, ReadBytesPerSecond = reads[i], WriteBytesPerSecond = writes[i] });
            var settings = new Settings { OverlayLocked = false, OverlayTopMost = false, OverlayShowTopProcesses = false,
                OverlayFontSize = 12, OverlayItems = new[] { "diskRead", "diskWrite" }, OverlayDrive = @"G:\" };
            var read = MetricDetails.Build("diskRead", sample, settings, false);
            var write = MetricDetails.Build("diskWrite", sample, settings, false);
            Check(read.Rows.Count == 6 && read.Rows[0].Name.StartsWith("E:") && read.Rows[3].Name.StartsWith("D:") &&
                write.Rows[0].Name.StartsWith("F:") && write.Rows[0].Primary == "0 B/s" && write.Rows[0].Secondary == Theme.Rate(writes[3]) &&
                read.PrimaryHeading.Contains("↓") && write.SecondaryHeading.Contains("↓"), "Disk hover omitted idle drives, changed columns or used the wrong order.");
            Check(read.Summary.Contains(Theme.Rate(sample.DiskReadBytes)) && read.Summary.Contains(Theme.Rate(sample.DiskWriteBytes)),
                "Both physical totals must be visible.");
            var free = MetricDetails.Build("freeDisk", sample, settings, false);
            Check(free.Rows[0].Name.StartsWith("G:") && free.Rows[0].Primary == Theme.Bytes(1024), "Free disk lost its own capacity view.");
            DiskSample longLabel = sample.Disks.Last();
            sample.Disks.Remove(longLabel);
            using (var window = new FloatingWindow(settings))
            {
                window.Show(); StopHoverTimers(window); window.UpdateSnapshot(sample, false); Settle(window);
                Point point = window.PointToScreen(MetricPoint(window, "diskWrite"));
                window.TickHover(point, 0); window.TickHover(point, 350); Settle(window);
                Check(window.DetailsVisible && window.DetailKey == "diskWrite", "Write hover did not open.");
                var details = window.DetailWindow;
                Check(Field<int>(details, "visibleRows") == 5, "Normal display clipped a drive.");
                Point firstDrive = Enumerable.Range(0, details.Height).Select(y => new Point(details.Width / 2, y))
                    .First(p => details.VolumeAt(p) != null);
                Check(details.VolumeAt(firstDrive) == @"F:\" && details.VolumeAt(new Point(firstDrive.X, firstDrive.Y - 1)) == null,
                    "Drive hit test included the header or missed the sorted drive.");
                SaveScreenshot(details, Path.Combine(output, "fixture-volume-write.png"));
                sample.Disks.Add(longLabel);
                longLabel.ReadBytesPerSecond = 1023 * 1048576;
                longLabel.WriteBytesPerSecond = 1023 * 1048576;
                sample.DiskReadBytes += longLabel.ReadBytesPerSecond.Value;
                sample.DiskWriteBytes += longLabel.WriteBytesPerSecond.Value;
                window.UpdateSnapshot(sample, false); Settle(details);
                Check(Field<int>(details, "visibleRows") == 6, "New drive failed to appear.");
                SaveScreenshot(details, Path.Combine(output, "fixture-volume-wide.png"));
                longLabel.WriteBytesPerSecond = 0;
                sample.Disks[3].WriteBytesPerSecond = null;
                window.UpdateSnapshot(sample, false); Settle(details);
                var updated = Field<MetricDetailsContent>(details, "content");
                Check(updated.Rows[0].Name.StartsWith("C:") && updated.Rows.Last().Name.StartsWith("F:") &&
                    updated.Rows.Last().Secondary == "—" && updated.Rows.Last().Primary == "0 B/s" && sample.Disks[0].Name == @"C:\",
                    "Live refresh lost the good direction, reordered the shared snapshot or reused stale writes.");
                window.UpdateSnapshot(sample, true);
                Check(Field<MetricDetailsContent>(details, "content").Status.Contains("暂停"), "Paused rates look live.");
                for (char id = 'I'; id <= 'Z'; id++) sample.Disks.Add(new DiskSample { Name = id + @":\", RatesWarmingUp = true });
                var many = MetricDetails.Build("diskRead", sample, settings, false);
                var area = new Rectangle(0, 0, 940, 470);
                details.SetContent(many, area);
                int shown = Field<int>(details, "visibleRows");
                Check(shown > 0 && shown < many.Rows.Count && details.Height <= area.Height, "Many drives overflowed the screen.");
                for (int i = 0; i < 10; i++)
                    typeof(MetricDetailsWindow).GetMethod("OnMouseWheel", PrivateInstance).Invoke(details,
                        new object[] { new MouseEventArgs(MouseButtons.None, 0, 10, 10, -120) });
                details.SetContent(many, area);
                Check(Field<int>(details, "firstRow") + shown == many.Rows.Count, "Last drive unreachable or scroll reset on refresh.");
                details.SetContent(write, area);
                Check(Field<int>(details, "firstRow") == 0, "New direction retained a stale scroll position.");
                string clicked = null; bool? descending = null;
                window.DiskActivityRequested += (drive, order) => { clicked = drive; descending = order; };
                foreach (var method in new[] { "OnMouseDown", "OnMouseUp" })
                    typeof(MetricDetailsWindow).GetMethod(method, PrivateInstance).Invoke(details, new object[] {
                        new MouseEventArgs(MouseButtons.Left, 1, firstDrive.X, firstDrive.Y + 3, 0) });
                Check(clicked == @"F:\" && descending == true && !window.DetailsVisible, "Click lost the drive or sort order.");
                window.Hide();
            }
        }

        public static void GeometryAndStateChecks()
        {
            Size popup = new Size(360, 280);
            Rectangle[] workAreas = { new Rectangle(0, 0, 1920, 1080), new Rectangle(-1920, -120, 1920, 1080) };
            foreach (Rectangle work in workAreas)
            {
                foreach (Rectangle anchor in new[] {
                    new Rectangle(work.Left + 8, work.Top + 8, 280, 30),
                    new Rectangle(work.Right - 290, work.Bottom - 38, 280, 30),
                    new Rectangle(work.Right - 290, work.Top + 150, 280, 30) })
                {
                    Point location = MetricDetails.Place(anchor, popup, work, 10);
                    Check(work.Contains(new Rectangle(location, popup)), "Hover detail extends off its chosen screen, including a negative-coordinate monitor.");
                    Check(!new Rectangle(location, popup).IntersectsWith(anchor), "A side-mounted hover detail should not cover its metric when either side has room.");
                }
            }

            MetricHoverState hover = new MetricHoverState();
            Check(hover.Update("download", false, true, false, 0) == null, "Hover must wait before displaying.");
            Check(hover.Update("download", false, true, false, 349) == null, "Hover opened before the dwell threshold.");
            Check(hover.Update("download", false, true, false, 350) == "download", "A stable metric hover did not open after the dwell threshold.");
            Check(hover.Update(null, true, true, false, 500) == "download", "Moving into the detail must keep it open.");
            Check(hover.Update(null, false, true, false, 600) == "download", "The gap to a detail must allow a brief crossing grace period.");
            Check(hover.Update(null, false, true, false, 849) == "download", "Detail closed before the exit grace period.");
            Check(hover.Update(null, false, true, false, 850) == null, "Leaving both floating windows must close the detail.");
            hover.Update("cpu", false, true, false, 1000);
            Check(hover.Update("cpu", false, true, false, 1350) == "cpu", "Hover did not reopen for a new indicator.");
            Check(hover.Update("memory", false, true, false, 1400) == null, "Moving to a new metric must stop displaying a stale title and values.");
            Check(hover.Update("memory", false, true, false, 1750) == "memory", "The new metric should receive its own dwell time.");
            Check(hover.Update("memory", false, false, false, 1800) == null, "Locking must immediately hide hover content.");
            hover.Update("cpu", false, true, false, 1900); hover.Update("cpu", false, true, false, 2250);
            Check(hover.Update("cpu", false, true, true, 2260) == null, "A pressed mouse button or drag must immediately hide hover content.");
            hover.Reset();
            Check(hover.Update(null, true, true, false, 5000) == null, "Reset must not resurrect a stale detail when the pointer is on its old bounds.");
        }

        public static void InteractionChecks(string output)
        {
            Directory.CreateDirectory(output);
            Settings settings = new Settings { OverlayLocked = false, OverlayTopMost = false, OverlayItems = new[] { "cpu", "memory", "download", "upload" }, OverlayShowTopProcesses = false, OverlayOpacity = 95 };
            using (FloatingWindow window = new FloatingWindow(settings))
            {
                window.Show(); StopHoverTimers(window); window.UpdateSnapshot(Fixture(), false); Settle(window);
                Point download = MetricPoint(window, "download");
                Check(window.MetricAt(new Point(download.X, 0)) == null, "The title bar must not be treated as a metric.");
                Check(window.MetricAt(new Point(download.X, window.ClientSize.Height - 1)) == null, "The footer must not be treated as a metric.");
                Point screenDownload = window.PointToScreen(download);
                window.TickHover(screenDownload, 1000); window.TickHover(screenDownload, 1350); Settle(window);
                Check(window.DetailsVisible && window.DetailKey == "download", "The real floating window did not open the hovered metric.");
                MetricDetailsWindow details = window.DetailWindow;
                Check(details != null && details.Visible && !details.ShowInTaskbar && details.FormBorderStyle == FormBorderStyle.None, "Detail should be a lightweight floating tool window.");
                PropertyInfo noActivation = typeof(MetricDetailsWindow).GetProperty("ShowWithoutActivation", PrivateInstance);
                Check(noActivation != null && (bool)noActivation.GetValue(details, null), "Hover details must not activate or steal keyboard focus.");
                SaveScreenshot(details, Path.Combine(output, "fixture-network-download.png"));
                Point insideDetails = details.PointToScreen(new Point(details.ClientSize.Width / 2, details.ClientSize.Height / 2));
                window.TickHover(insideDetails, 1500); window.TickHover(insideDetails, 3000);
                Check(window.DetailsVisible, "The detail disappeared while its own content was being read.");
                Point outside = new Point(Screen.PrimaryScreen.WorkingArea.Left - 5000, Screen.PrimaryScreen.WorkingArea.Top - 5000);
                window.TickHover(outside, 3100); window.TickHover(outside, 3349);
                Check(window.DetailsVisible, "The real detail ignored the exit grace period.");
                window.TickHover(outside, 3350);
                Check(!window.DetailsVisible, "The real detail remained open after leaving both windows.");

                window.TickHover(screenDownload, 4000); window.TickHover(screenDownload, 4350);
                settings.OverlayLocked = true; window.ApplySettings();
                Check(!window.DetailsVisible, "Applying the lock must close an existing detail.");
                window.TickHover(screenDownload, 5000); window.TickHover(screenDownload, 6000);
                Check(!window.DetailsVisible, "Locked floating windows must never open metric details.");
                settings.OverlayLocked = false; window.ApplySettings();
                StopHoverTimers(window);
                screenDownload = window.PointToScreen(MetricPoint(window, "download"));
                window.TickHover(screenDownload, 7000); window.TickHover(screenDownload, 7350);
                Check(window.DetailsVisible, "Unlocking should restore hover without requiring a restart.");
                InvokeMouse(window, "OnMouseWheel", new MouseEventArgs(MouseButtons.None, 0, 10, 100, -120));
                Check(!window.DetailsVisible, "Scrolling must clear a detail even before a new indicator is hovered.");
                window.TickHover(screenDownload, 8000); window.TickHover(screenDownload, 8350);
                Point click = MetricPoint(window, "download"); Rectangle previousBounds = window.Bounds;
                InvokeMouse(window, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, click.X, click.Y, 0));
                Check(!window.DetailsVisible && window.Bounds == previousBounds, "Pressing should close hover without moving the floating window before drag threshold.");
                InvokeMouse(window, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, click.X, click.Y, 0));
                window.TickHover(screenDownload, 9000); window.TickHover(screenDownload, 9350);
                window.Hide();
                Check(!window.DetailsVisible, "Hiding the overlay left an orphan detail window.");
            }

            Settings scrolling = new Settings { OverlayLocked = false, OverlayTopMost = false, OverlayItems = OverlayMetrics.Keys.ToArray(), OverlayShowTopProcesses = true, OverlayProcessCount = 5, OverlayFontSize = 14 };
            using (FloatingWindow window = new FloatingWindow(scrolling))
            {
                window.Show(); StopHoverTimers(window); window.UpdateSnapshot(Fixture(), false); Settle(window);
                int header = Field<int>(window, "headerHeight"), row = Field<int>(window, "rowHeight");
                SetField(window, "viewportHeight", row * 3);
                InvokeMouse(window, "OnMouseWheel", new MouseEventArgs(MouseButtons.None, 0, 10, header + row, -120));
                int offset = Field<int>(window, "contentOffset");
                Check(offset > 0, "The overflow fixture did not actually scroll.");
                int index = offset / row;
                Check(index < scrolling.OverlayItems.Length, "The fixture scrolled beyond its metric rows.");
                Check(window.MetricAt(new Point(window.ClientSize.Width / 2, header + row / 2)) == scrolling.OverlayItems[index], "Hover hit testing ignored the scrolled content offset.");
                window.Hide();
            }
        }

        private static Snapshot Fixture()
        {
            Snapshot snapshot = new Snapshot {
                Time = new DateTime(2026, 10, 24, 12, 0, 0), RatesWarmedUp = true, CpuAvailable = true,
                CpuPercent = 25, MemoryTotal = 8L * 1024 * 1024 * 1024, MemoryUsed = 4L * 1024 * 1024 * 1024, MemoryPercent = 50,
                NetworkReceiveBytes = 940, NetworkSendBytes = 930, ProcessNetworkAvailable = true, ProcessNetworkWarmedUp = true,
                DiskReadAvailable = true, DiskWriteAvailable = true, DiskReadBytes = 1024, DiskWriteBytes = 2048, GpuPercent = 20, ProcessCount = 3
            };
            snapshot.ProcessNetworks.Add(Network(21, 900, 10)); snapshot.ProcessNetworks.Add(Network(22, 10, 900)); snapshot.ProcessNetworks.Add(Network(23, 30, 20));
            snapshot.Processes.Add(new ProcessSample { Id = 31, Name = "Fixture Compute", CpuAvailable = true, CpuPercent = 70, MemoryAvailable = true, MemoryBytes = 1024 });
            snapshot.Processes.Add(new ProcessSample { Id = 32, Name = "Fixture Memory", CpuAvailable = true, CpuPercent = 1, MemoryAvailable = true, MemoryBytes = 1024 * 1024 });
            snapshot.Sensors.Add(new SensorSample { Hardware = "Cpu [/amdcpu/0] Fixture Ryzen", Name = "Fixture CPU Package", Type = "Temperature", Unit = "°C", Value = 61 });
            snapshot.Sensors.Add(new SensorSample { Hardware = "GpuAmd [/gpu-amd/0] Fixture Radeon", Name = "Fixture GPU Core", Type = "Temperature", Unit = "°C", Value = 50 });
            snapshot.Disks.Add(new DiskSample { Name = "C:\\", Total = 1000000, Free = 400000, UsedPercent = 60 });
            snapshot.System = new SystemDetails { MachineName = "FIXTURE", CPU = "Fixture Ryzen", GPU = "Fixture Radeon", UptimeSeconds = 600 };
            return snapshot;
        }

        private static ProcessNetworkSample Network(int id, double received, double sent)
        {
            return new ProcessNetworkSample { Id = id, Name = id == 21 ? "Fixture Browser" : id == 22 ? "Fixture Sync" : id == 23 ? "Fixture Chat" : "Fixture Program " + id, Started = new DateTime(2026, 10, 24), ReceiveBytes = received, SendBytes = sent };
        }

        private static string Describe(MetricDetailsContent content) { return new JavaScriptSerializer().Serialize(content); }
        private static void ExpectNetworkIds(List<ProcessNetworkSample> actual, params int[] ids)
        {
            Check(actual.Select(x => x.Id).SequenceEqual(ids), "Unexpected network ranking: " + string.Join(",", actual.Select(x => x.Id)) + "; expected " + string.Join(",", ids));
        }
        private static Point MetricPoint(FloatingWindow window, string key)
        {
            for (int y = 0; y < window.ClientSize.Height; y++)
            {
                Point point = new Point(window.ClientSize.Width / 2, y);
                if (window.MetricAt(point) == key) return new Point(point.X, y + 1);
            }
            throw new InvalidOperationException("Metric row is not visible: " + key);
        }
        private static void InvokeMouse(FloatingWindow window, string name, MouseEventArgs args)
        { typeof(FloatingWindow).GetMethod(name, PrivateInstance).Invoke(window, new object[] { args }); }
        private static T Field<T>(object value, string name) { return (T)value.GetType().GetField(name, PrivateInstance).GetValue(value); }
        private static void SetField(object value, string name, object data) { value.GetType().GetField(name, PrivateInstance).SetValue(value, data); }
        private static void StopHoverTimers(FloatingWindow window)
        {
            // TickHover is still production code; the deterministic test only
            // prevents real user pointer movement from racing its injected points.
            foreach (FieldInfo field in typeof(FloatingWindow).GetFields(PrivateInstance))
                if (typeof(System.Windows.Forms.Timer).IsAssignableFrom(field.FieldType))
                {
                    System.Windows.Forms.Timer timer = field.GetValue(window) as System.Windows.Forms.Timer;
                    if (timer != null) timer.Stop();
                }
        }
        private static void Settle(Form form) { form.PerformLayout(); Application.DoEvents(); form.Refresh(); Application.DoEvents(); }
        private static void SaveScreenshot(Form form, string target)
        {
            using (Bitmap bitmap = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size)); bitmap.Save(target, ImageFormat.Png); }
            Check(new FileInfo(target).Length > 2048, "Synthetic hover screenshot was unexpectedly empty.");
            Console.WriteLine("SHOT SYNTHETIC " + Path.GetFileName(target));
        }
        private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
