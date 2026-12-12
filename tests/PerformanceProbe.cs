using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace QingMonitor
{
    public static class PerformanceProbe
    {
        [STAThread]
        public static void Main()
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new MainForm(true))
            using (var own = Process.GetCurrentProcess())
            {
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var collector = (TelemetryCollector)typeof(MainForm).GetField("collector", flags).GetValue(form);
                var settings = (Settings)typeof(MainForm).GetField("settings", flags).GetValue(form);
                settings.KeepHistory = false; settings.Notifications = false;
                MethodInfo apply = typeof(MainForm).GetMethod("ApplySample", flags);
                form.Show(); Application.DoEvents();
                collector.Collect(false); Thread.Sleep(2000);
                apply.Invoke(form, new object[] { collector.Collect(false) }); Application.DoEvents();
                var phases = new List<object>();
                foreach (string phase in new[] { "dashboard", "tray" })
                {
                    if (phase == "tray") form.Hide();
                    var latencies = new List<double>(); var memory = new List<long>();
                    own.Refresh(); TimeSpan initialCpu = own.TotalProcessorTime; var clock = Stopwatch.StartNew();
                    for (int i = 0; i < 15; i++)
                    {
                        Thread.Sleep(2000);
                        var sampleClock = Stopwatch.StartNew();
                        Snapshot snapshot = collector.Collect(false);
                        latencies.Add(sampleClock.Elapsed.TotalMilliseconds);
                        apply.Invoke(form, new object[] { snapshot }); Application.DoEvents();
                        own.Refresh(); memory.Add(own.WorkingSet64);
                    }
                    own.Refresh(); double cpu = (own.TotalProcessorTime - initialCpu).TotalSeconds / clock.Elapsed.TotalSeconds / Environment.ProcessorCount * 100;
                    latencies.Sort();
                    phases.Add(new { phase = phase, sampleCount = latencies.Count, durationSeconds = clock.Elapsed.TotalSeconds, averageCpuPercent = cpu, memoryMinBytes = memory.Min(), memoryMaxBytes = memory.Max(), averageCollectionMs = latencies.Average(), p95CollectionMs = latencies[(int)Math.Ceiling(latencies.Count * .95) - 1] });
                    Console.WriteLine(phase + ": CPU=" + cpu.ToString("F3") + "% RAM=" + (memory.Max() / 1048576d).ToString("F1") + "MiB collect=" + latencies.Average().ToString("F1") + "ms");
                }
                string output = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "performance.json");
                File.WriteAllText(output, new JavaScriptSerializer().Serialize(new { time = DateTime.Now.ToString("o"), cpu = Environment.ProcessorCount, phases = phases }));
                form.CloseForReal();
            }
        }
    }
}
