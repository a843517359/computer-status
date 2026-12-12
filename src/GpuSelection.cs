using System;
using System.Collections.Generic;
using System.Linq;

namespace QingMonitor
{
    internal static class GpuSelection
    {
        internal static bool IsPinned(Settings settings)
        {
            return settings != null && !String.IsNullOrWhiteSpace(settings.OverlayGpu);
        }

        // Embedded labels include the LHM hardware identifier and model. Preserve
        // both so equal model names and a reused adapter index cannot cross-match.
        static string Device(string hardware)
        {
            if (String.IsNullOrEmpty(hardware) || !hardware.StartsWith("Gpu", StringComparison.OrdinalIgnoreCase)) return null;
            int id = hardware.IndexOf(" [/", StringComparison.Ordinal);
            if (id < 0) return null;
            int end = hardware.IndexOf("] ", id, StringComparison.Ordinal);
            if (end < 0) return null;
            int child = hardware.IndexOf(" / ", end, StringComparison.Ordinal);
            return child < 0 ? hardware : hardware.Substring(0, child);
        }

        internal static IEnumerable<string> Devices(Snapshot snapshot)
        {
            if (snapshot == null || snapshot.Sensors == null) return Enumerable.Empty<string>();
            return snapshot.Sensors.Where(x => x != null).Select(x => Device(x.Hardware))
                .Where(x => x != null).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => Model(x));
        }

        internal static string Model(string hardware)
        {
            if (String.IsNullOrWhiteSpace(hardware)) return "全部显卡";
            int end = hardware.IndexOf("] ", StringComparison.Ordinal);
            return end < 0 ? hardware : hardware.Substring(end + 2);
        }

        internal static string Model(Settings settings)
        {
            return Model(IsPinned(settings) ? settings.OverlayGpu : "");
        }

        internal static bool Matches(SensorSample sensor, Settings settings)
        {
            if (sensor == null) return false;
            if (!IsPinned(settings)) return SensorClassification.IsGpuHardware(sensor.Hardware);
            return String.Equals(Device(sensor.Hardware), settings.OverlayGpu, StringComparison.OrdinalIgnoreCase);
        }

        internal static IEnumerable<SensorSample> Sensors(Snapshot snapshot, Settings settings)
        {
            if (snapshot == null || snapshot.Sensors == null || (settings != null && !settings.EnableSensors))
                return Enumerable.Empty<SensorSample>();
            return snapshot.Sensors.Where(x => Matches(x, settings));
        }

        internal static SensorSample SelectedLoad(Snapshot snapshot, Settings settings)
        {
            if (!IsPinned(settings) || !settings.EnableSensors) return null;
            SensorSample busiest = null;
            foreach (var sensor in Sensors(snapshot, settings))
            {
                if (sensor.Type != "Load" || !PaintUtil.IsFinite(sensor.Value) || sensor.Value < 0 || sensor.Value > 100) continue;
                if (String.Equals(sensor.Name, "GPU Core", StringComparison.OrdinalIgnoreCase)) return sensor;
                if (IsEngine(sensor) && (busiest == null || sensor.Value > busiest.Value)) busiest = sensor;
            }
            return busiest;
        }

        static bool IsEngine(SensorSample sensor)
        {
            return (sensor.Name ?? "").StartsWith("D3D ", StringComparison.OrdinalIgnoreCase);
        }
    }
}
