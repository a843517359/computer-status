using System;
using System.Collections.Generic;
using System.Reflection;

namespace QingMonitor
{
    public static class EmbeddedSensorChecks
    {
        public static void Run()
        {
            CheckLifecycleWithoutOpeningHardware();
            CheckPackagedDependencies();
            CheckGpuTemperatureSelection();
            CheckCpuTemperatureSelection();
        }

        private static void CheckLifecycleWithoutOpeningHardware()
        {
            EmbeddedSensorReader reader = new EmbeddedSensorReader();
            Check(reader.Report().Contains("尚未初始化"), "Constructing a reader must not initialize hardware.");
            reader.Dispose();
            string warning;
            Check(reader.Read(out warning).Count == 0 && !String.IsNullOrWhiteSpace(warning),
                "A disposed reader must return no sensor readings and explain that it is closed.");
            reader.Reset();
            Check(reader.Read(out warning).Count == 0 && !String.IsNullOrWhiteSpace(warning),
                "Reset must not reopen a disposed reader.");
            reader.Dispose();

            // Only read capability state. Neither result is prescribed: these
            // checks must work before and after driver installation/elevation.
            GC.KeepAlive(new[] { EmbeddedSensorReader.IsAdministrator, EmbeddedSensorReader.PawnIoInstalled,
                SensorSupport.IsAdministrator, SensorSupport.PawnIoInstalled });
        }

        private static void CheckPackagedDependencies()
        {
            Assembly library = Assembly.Load("LibreHardwareMonitorLib");
            Check(library.GetName().Version == new Version(0, 9, 6, 0), "The packaged hardware library must be LHM 0.9.6.");
            Check(library.GetType("LibreHardwareMonitor.Hardware.Computer", false) != null,
                "The actual hardware library must be present at runtime.");
            SensorSupport.VerifyInstaller(); // Hash verification only; never launches the installer.
        }

        private static void CheckGpuTemperatureSelection()
        {
            const string gpu = "GpuAmd [/gpu-amd/0] AMD Radeon RX 7600";
            SensorSample core = Temperature("GPU Core", gpu, 51);
            SensorSample memory = Temperature("GPU Memory", gpu, 66);
            SensorSample hotspot = Temperature("GPU Hot Spot", gpu, 63);
            Snapshot sample = Sensors(memory, hotspot, core);
            Check(Display("gpuTemp", sample) == "51 °C", "GPU core temperature must take priority over hotter memory and hot spot readings.");
            sample.Sensors.Remove(core);
            Check(Display("gpuTemp", sample) == "热点 63 °C", "A fallback GPU hot spot temperature must be explicitly labeled.");
            sample.Sensors.Remove(hotspot);
            Check(Display("gpuTemp", sample) == "—", "GPU memory temperature must not stand in for GPU core temperature.");
        }

        private static void CheckCpuTemperatureSelection()
        {
            const string cpu = "Cpu [/amdcpu/0] AMD Ryzen 5 7600";
            SensorSample control = Temperature("CPU (Tctl/Tdie)", cpu, 72);
            Snapshot sample = Sensors(Temperature("Core #1", cpu, 89), Temperature("CPU Die (average)", cpu, 76), control);
            Check(Display("cpuTemp", sample) == "72 °C", "CPU Tctl temperature must take priority over individual core temperatures.");
            control.Value = 0;
            Check(Display("cpuTemp", sample) == "89 °C", "An invalid zero Tctl reading must not suppress a valid core temperature.");
            sample = Sensors(control, Temperature("CPU Package", cpu, double.NaN),
                Temperature("CPU Core", cpu, double.PositiveInfinity), Temperature("CPU Die", cpu, -1));
            Check(Display("cpuTemp", sample) == "—", "Zero, negative and non-finite CPU readings must remain unavailable.");
        }

        private static SensorSample Temperature(string name, string hardware, double value)
        {
            return new SensorSample { Name = name, Hardware = hardware, Type = "Temperature", Unit = "°C", Value = value };
        }

        private static Snapshot Sensors(params SensorSample[] sensors)
        {
            return new Snapshot { Sensors = new List<SensorSample>(sensors) };
        }

        private static string Display(string metric, Snapshot sample)
        {
            return OverlayMetrics.Value(metric, sample, new Settings());
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
