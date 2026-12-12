using System;

namespace QingMonitor
{
    internal static class SensorClassification
    {
        internal static bool IsGpuHardware(string hardware)
        {
            string name = (hardware ?? "").ToLowerInvariant();
            return name.Contains("gpu") || name.Contains("显卡") || name.Contains("radeon") ||
                name.Contains("geforce") || name.Contains("nvidia") || name.Contains("graphics") || name.Contains("intel arc");
        }

        internal static bool IsTemperature(SensorSample sensor, bool gpu)
        {
            if (sensor == null || (sensor.Type != "Temperature" && sensor.Unit != "°C") ||
                sensor.Value <= 0 || Double.IsNaN(sensor.Value) || Double.IsInfinity(sensor.Value)) return false;
            string hardware = (sensor.Hardware ?? "").ToLowerInvariant();
            bool isGpu = IsGpuHardware(hardware);
            bool isCpu = hardware.Contains("cpu") || hardware.Contains("processor") || hardware.Contains("处理器") ||
                hardware.Contains("ryzen") || hardware.Contains("threadripper") || hardware.Contains("xeon") ||
                hardware.Contains("epyc") || hardware.Contains("athlon") || hardware.Contains("intel core") || hardware.Contains("intel(r) core");
            return gpu ? isGpu && !isCpu : isCpu && !isGpu;
        }
    }
}
