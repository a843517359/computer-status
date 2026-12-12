using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace QingMonitor
{
    internal static class ReviewStateChecks
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        public static void Alerts()
        {
            var engine = new HealthEngine();
            var prefs = new Settings();
            var start = new DateTime(2026, 12, 1, 9, 0, 0);
            for (int seconds = 0; seconds <= 30; seconds += 2)
            {
                var s = new Snapshot { Time = start.AddSeconds(seconds), MemoryPercent = 100 };
                // Missing on four ticks. Subsequent cached readings advance only at :10, :16, :22.
                int observed = seconds == 0 ? 0 : 10 + (seconds - 10) / 6 * 6;
                if (seconds == 0 || seconds >= 10) s.Sensors.Add(new SensorSample {
                    Source = "QA", Hardware = "CPU", Name = "Package", Type = "Temperature",
                    Value = 96, ObservedAt = start.AddSeconds(observed)
                });
                var alerts = engine.Update(s, prefs);
                Require(alerts.Count == (seconds == 22 ? 1 : 0), "Temperature lost its identity, freshness or sustain interval at " + seconds);
            }
            Require(engine.Events.Count == 1 && engine.Events[0].Time == start.AddSeconds(22), "Only a new hardware reading may complete a temperature alert.");

            var disk = new DiskSample { Name = "Q:", Total = 100, UsedPercent = 99 };
            var now = new Snapshot { Time = start };
            now.Disks.Add(disk);
            now.System.UptimeSeconds = 10000;
            Require(engine.Update(now, prefs).Count == 1, "Disk alert should fire immediately.");
            now.Time = start.AddHours(-1); now.System.UptimeSeconds += 299;
            Require(engine.Update(now, prefs).Count == 0, "Clock rollback must preserve cooldown.");
            now.System.UptimeSeconds += 1;
            Require(engine.Update(now, prefs).Count == 1, "Cooldown should expire after five actual minutes.");
        }

        public static void History(string output)
        {
            string folder = Path.Combine(output, "history-" + Guid.NewGuid().ToString("N"));
            long tick = 0;
            var history = new HistoryStore(folder, delegate { return tick; });
            var start = new DateTime(2026, 12, 1, 0, 3, 0);
            var s = new Snapshot { Time = start, NetworkSendAvailable = true };
            history.Write(s);
            s.Time = start.AddMinutes(-30);
            tick = 59L * Stopwatch.Frequency;
            history.Write(s);
            Require(Directory.GetFiles(folder).Length == 1, "History cadence followed the wall clock.");
            tick += Stopwatch.Frequency;
            history.Write(s);
            string[] row = File.ReadAllLines(Path.Combine(folder, "history-2026-11-30.csv")).Last().Split(',');
            Require(row.Length == 9 && row[2] == "" && row[3] == "" && row[6] == "" && row[7] == "0", "Missing metrics and real zero in CSV must remain distinguishable.");
            Require(File.ReadAllLines(Path.Combine(folder, "history-2026-12-01.csv")).Length == 2, "History crossed a file boundary incorrectly.");
        }

        public static void AutoStartPaths(string output)
        {
            string project = Path.Combine(output, "项目 A " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(project);
            File.WriteAllText(Path.Combine(project, "start-latest.ps1"), "# test fixture");
            string latest = Path.Combine(project, "最新完整包");
            string a = Path.Combine(latest, "QingMonitor-1.6.0-win-x64", "QingMonitor.exe");
            string b = Path.Combine(latest, "QingMonitor-1.7.0-win-x64-dededeff", "QingMonitor.exe");
            string portable = Path.Combine(project, "custom", "QingMonitor.exe");
            string stable = AutoStart.CommandFor(b);
            Require(stable == AutoStart.CommandFor(a) && stable.Contains("start-latest.ps1\" -Tray"), "Workspace versions must share the login target.");
            Require(AutoStart.IsOurRegistration("\"" + a + "\" --tray", b), "Existing project login registration should migrate.");
            Require(AutoStart.IsOurRegistration(stable, b), "Stable registration must be recognized.");
            Require(AutoStart.CommandFor(portable) == "\"" + portable + "\" --tray", "Standalone portable launch changed.");
            Require(!AutoStart.IsOurRegistration(null, b) && !AutoStart.IsOurRegistration(AutoStart.CommandFor(portable), b), "Registration from another location must be left alone.");
        }
    }
}
