using System;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace QingMonitor
{
    public static class GpuChecks
    {
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        public static void Run()
        {
            const string discrete = "GpuAmd [/gpu-amd/5] AMD Radeon RX 7600 XT";
            const string integrated = "GpuAmd [/gpu-amd/0] AMD Radeon(TM) Graphics";
            const string duplicate = "GpuAmd [/gpu-amd/6] AMD Radeon RX 7600 XT";
            var sample = new Snapshot { Time = DateTime.Now, GpuPercent = 92 };
            sample.Sensors.Add(new SensorSample { Hardware = integrated, Name = "GPU Core", Type = "Load", Value = 71 });
            sample.Sensors.Add(new SensorSample { Hardware = integrated, Name = "GPU Core", Type = "Temperature", Value = 85 });
            sample.Sensors.Add(new SensorSample { Hardware = discrete, Name = "D3D 3D", Type = "Load", Value = 22 });
            sample.Sensors.Add(new SensorSample { Hardware = discrete, Name = "GPU Memory", Type = "Load", Value = 99 });
            sample.Sensors.Add(new SensorSample { Hardware = discrete, Name = "GPU Core", Type = "Temperature", Value = 47 });
            sample.Sensors.Add(new SensorSample { Hardware = duplicate, Name = "GPU Core", Type = "Temperature", Value = 90 });
            var core = new SensorSample { Hardware = discrete, Name = "GPU Core", Type = "Load", Value = 18 };
            sample.Sensors.Add(core);
            var serializer = new JavaScriptSerializer();
            var settings = serializer.Deserialize<Settings>("{}");
            Require(!GpuSelection.IsPinned(settings) && OverlayMetrics.Value("gpu", sample, settings) == Theme.Percent(92), "Legacy settings must default to system engine peak.");
            Require(GpuSelection.Devices(sample).Count() == 3, "Identical model names must remain distinct.");
            using (var dialog = new FloatingSettingsDialog(settings, sample))
            {
                var choices = (ComboBox)dialog.Controls.Find("gpuInput", true).Single();
                Require(choices.Items.Count == 4, "GPU selection must include all adapters and a global mode.");
                choices.SelectedIndex = choices.FindString("AMD Radeon RX 7600 XT");
                Require(choices.SelectedIndex > 0 && !GpuSelection.IsPinned(settings), "Editing GPU preferences must not mutate the original.");
                dialog.Show();
                dialog.AcceptButton.PerformClick();
                Require(dialog.ResultSettings != null && dialog.ResultSettings.OverlayGpu == discrete, "The picker lost the selected adapter identifier.");
                settings.ApplyOverlay(dialog.ResultSettings);
            }
            settings = serializer.Deserialize<Settings>(serializer.Serialize(settings));
            Require(OverlayMetrics.Value("gpu", sample, settings) == Theme.Percent(18), "Pinned GPU needs its own core load.");
            Require(OverlayMetrics.Value("gpuTemp", sample, settings) == "47 °C", "Pinned GPU temperature must ignore other adapters.");
            foreach (string key in new[] { "gpu", "gpuTemp" })
            {
                var detail = MetricDetails.Build(key, sample, settings, false);
                Require(detail.Note.Contains("7600 XT") && detail.Rows.Count > 0 && detail.Rows.All(x => x.Secondary.Contains("7600 XT")), "GPU details must identify the selected model only.");
            }
            sample.Sensors.Remove(core);
            Require(OverlayMetrics.Value("gpu", sample, settings) == Theme.Percent(22), "Only a local D3D engine may replace an absent core load.");
            sample.Sensors.RemoveAll(x => x.Hardware == discrete);
            Require(OverlayMetrics.Value("gpu", sample, settings) == "—" && OverlayMetrics.Value("gpuTemp", sample, settings) == "—", "A missing selected GPU must not silently fall back to another GPU.");
            using (var dialog = new FloatingSettingsDialog(settings, sample))
            {
                var choices = (ComboBox)dialog.Controls.Find("gpuInput", true).Single();
                Require(choices.Text.Contains("暂不可用"), "The unavailable selected card must still be shown.");
            }
        }
    }
}
