using System;
using System.Linq;
using System.Windows.Forms;

namespace QingMonitor
{
    internal static class TemperatureChecks
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        public static void Run()
        {
            var settings = new Settings { EnableSensors = false };
            var at = new DateTime(2026, 12, 12, 10, 0, 0);
            var sample = new Snapshot { Time = at };
            TelemetryCollector.ApplySensorCache(sample, null, false);
            Check(TemperatureStatus.Display("cpuTemp", sample, settings) == "采集已关", "Disabled sampling needs a direct explanation.");
            Check(MetricDetails.Build("gpuTemp", null, settings, false).Summary == "采集已关", "Disabled sampling must take precedence over a missing snapshot.");
            settings.EnableSensors = true;
            Check(TemperatureStatus.Display("cpuTemp", sample, settings) == "待采样", "A newly enabled sensor must warm up first.");

            var pending = new Snapshot { Time = at };
            TelemetryCollector.ApplySensorCache(pending, null, true);
            Check(TemperatureStatus.Display("cpuTemp", pending, settings) == "待采样", "A first read is not a missing driver.");
            var missing = new Snapshot { Time = at };
            var batch = new TelemetryCollector.SensorBatch { CpuAccess = TemperatureStatus.CpuAccess(false, false) };
            TelemetryCollector.ApplySensorCache(missing, batch, true);
            Check(TemperatureStatus.Display("cpuTemp", missing, settings) == "缺驱动", "Missing driver was not distinguished.");
            missing.CpuTemperatureAccess = TemperatureStatus.CpuAccess(true, false);
            var details = MetricDetails.Build("cpuTemp", missing, settings, false);
            Check(details.Summary == "需管理员" && details.Status.Contains("管理员模式重启") && details.Status.Contains("右键"), "Missing permission needs an action and entry point.");
            Check(TemperatureStatus.Display("gpuTemp", missing, settings) == "无读数", "CPU privileges must not affect the GPU.");
            missing.CpuTemperatureAccess = TemperatureStatus.CpuAccess(true, true);
            Check(TemperatureStatus.Display("cpuTemp", missing, settings) == "无读数", "No reading with full access was misdiagnosed.");

            var fresh = new Snapshot { Time = at };
            batch.Items.Add(new SensorSample { Hardware = "CPU", Name = "Package", Type = "Temperature", ObservedAt = at, Value = 67 });
            batch.Items.Add(new SensorSample { Hardware = "GpuAmd [/gpu-amd/0] Radeon", Name = "GPU Core", Type = "Temperature", ObservedAt = at.AddSeconds(-26), Value = 49 });
            TelemetryCollector.ApplySensorCache(fresh, batch, true);
            Check(TemperatureStatus.Display("cpuTemp", fresh, settings) == "67 °C", "A compatible reading must supersede the missing embedded driver.");
            Check(TemperatureStatus.Display("gpuTemp", fresh, settings) == "已过期", "Expired GPU temperature must stay distinct from missing readings.");
            settings.OverlayGpu = "GpuAmd [/gpu-amd/1] Radeon";
            Check(TemperatureStatus.Display("gpuTemp", fresh, settings) == "无读数", "Stale values on a different device must not affect the pinned card.");
            settings.OverlayGpu = "";
            settings.EnableSensors = false;
            Check(MetricDetails.Build("cpuTemp", fresh, settings, false).Rows.Count == 0, "Disabling must hide cached readings immediately.");
            using (var dialog = new SensorSupportDialog(fresh, settings, null, delegate { settings.EnableSensors = true; }))
            {
                dialog.Show();
                var cpu = dialog.Controls.Find("cpuReading", true).Single();
                var button = (Button)dialog.Controls.Find("installSensorSupport", true).Single();
                Check(cpu.Text.Contains("采集已关") && button.Text == "开启温度采集", "A disabled sensor should offer the local switch first.");
                button.PerformClick();
                Check(settings.EnableSensors && cpu.Text.Contains("待采样"), "Enabling should return to warmup.");
                dialog.UpdateSnapshot(fresh, false);
                Check(cpu.Text.Contains("67 °C"), "An open support dialog must show the new reading.");
                dialog.Close();
            }
            using (var overlay = new FloatingWindow(settings))
            {
                bool requested = false;
                overlay.TemperatureSupportRequested += delegate { requested = true; };
                overlay.ContextMenuStrip.Items.Cast<ToolStripItem>().Single(x => x.Text == "温度支持…").PerformClick();
                Check(requested, "The floating window must open temperature support through its menu.");
            }
        }
    }
}
