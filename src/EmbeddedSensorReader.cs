using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using Microsoft.Win32;
using LibreHardwareMonitor.Hardware;

namespace QingMonitor
{
    /// <summary>
    /// Reuses an in-process LHM session. Read and Reset belong on the collector's
    /// background thread. Never installs a driver, elevates, or changes controls.
    /// </summary>
    public sealed class EmbeddedSensorReader : IDisposable
    {
        private readonly object _gate = new object();
        private ISensorSession _session;
        private long _retryAfter;
        private string _lastWarning;
        private bool _disposed;

        // The outer type intentionally has no LHM-typed fields. A missing optional
        // DLL must reach Read's catch, rather than fail while loading the collector.
        private interface ISensorSession : IDisposable
        {
            List<SensorSample> Read(out string warning);
            string Report();
        }

        public static bool IsAdministrator
        {
            get
            {
                try
                {
                    using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
                catch { return false; }
            }
        }

        public static bool PawnIoInstalled
        {
            get
            {
                // Read both views: the official installer may register its path
                // in a different registry view from this 64-bit application.
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                        {
                            using (RegistryKey service = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO", false))
                                if (service != null && !String.IsNullOrEmpty(Convert.ToString(service.GetValue("ImagePath")))) return true;
                            using (RegistryKey install = machine.OpenSubKey(@"SOFTWARE\PawnIO", false))
                            {
                                if (install == null) continue;
                                string path = Convert.ToString(install.GetValue("Path"));
                                if (!String.IsNullOrWhiteSpace(path) && (Directory.Exists(path) || File.Exists(path))) return true;
                            }
                        }
                    }
                    catch { }
                }
                return false;
            }
        }

        public List<SensorSample> Read(out string warning)
        {
            lock (_gate)
            {
                warning = null;
                if (_disposed)
                {
                    warning = "内置硬件传感器已关闭。";
                    return new List<SensorSample>();
                }
                if (_session == null && Stopwatch.GetTimestamp() < _retryAfter)
                {
                    warning = _lastWarning;
                    return new List<SensorSample>();
                }
                try
                {
                    if (_session == null) _session = OpenSession();
                    List<SensorSample> samples = _session.Read(out warning);
                    _lastWarning = warning;
                    return samples;
                }
                catch (Exception error)
                {
                    CloseSession();
                    _retryAfter = Stopwatch.GetTimestamp() + 30L * Stopwatch.Frequency;
                    warning = _lastWarning = OpenError(error);
                    return new List<SensorSample>();
                }
            }
        }

        // Keep JIT resolution of the optional library inside a protected call.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ISensorSession OpenSession()
        {
            return new LibrarySession();
        }

        public string Report()
        {
            lock (_gate)
            {
                try { return _session == null ? (_lastWarning ?? "内置硬件传感器尚未初始化。") : _session.Report(); }
                catch (Exception error) { return "硬件诊断报告不可用：" + ShortError(error); }
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                if (_disposed) return;
                CloseSession();
                _retryAfter = 0;
                _lastWarning = null;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                CloseSession();
            }
        }

        private void CloseSession()
        {
            ISensorSession session = _session;
            _session = null;
            if (session != null) try { session.Dispose(); } catch { }
        }

        private static string OpenError(Exception error)
        {
            Exception cause = Unwrap(error);
            if (cause is FileNotFoundException || cause is FileLoadException || cause is DllNotFoundException || cause is BadImageFormatException || cause is TypeLoadException)
                return "内置硬件库或其依赖缺失/版本不匹配，请重新解压完整的 x64 发行包。30 秒后自动重试：" + ShortError(cause);
            return "内置硬件传感器初始化失败，30 秒后自动重试：" + ShortError(cause);
        }

        private static Exception Unwrap(Exception error)
        {
            while ((error is TargetInvocationException || error is TypeInitializationException) && error.InnerException != null)
                error = error.InnerException;
            return error;
        }

        private static string ShortError(Exception error)
        {
            string text = Unwrap(error).Message.Replace('\r', ' ').Replace('\n', ' ');
            return text.Length > 180 ? text.Substring(0, 180) + "…" : text;
        }

        private sealed class LibrarySession : ISensorSession
        {
            private readonly Computer _computer;
            private readonly List<string> _openWarnings = new List<string>();
            private readonly bool _cpuAccessAtOpen;
            private bool _closed;

            internal LibrarySession()
            {
                _cpuAccessAtOpen = PawnIoInstalled && IsAdministrator;
                _computer = new Computer
                {
                    IsCpuEnabled = false,
                    IsGpuEnabled = false,
                    IsMotherboardEnabled = false,
                    IsControllerEnabled = false,
                    IsMemoryEnabled = false,
                    IsStorageEnabled = false,
                    IsNetworkEnabled = false,
                    IsPsuEnabled = false,
                    IsBatteryEnabled = false,
                    IsPowerMonitorEnabled = false
                };
                try
                {
                    // Open the empty session first, then isolate each category's
                    // initialization failure so a CPU fault cannot suppress GPU.
                    _computer.Open();
                    if (_cpuAccessAtOpen)
                    {
                        try { _computer.IsCpuEnabled = true; }
                        catch (Exception error) { _openWarnings.Add("CPU 传感器初始化失败：" + ShortError(error)); }
                    }
                    try { _computer.IsGpuEnabled = true; }
                    catch (Exception error) { _openWarnings.Add("GPU 传感器初始化失败：" + ShortError(error)); }
                }
                catch
                {
                    try { _computer.Close(); } catch { }
                    throw;
                }
            }

            public List<SensorSample> Read(out string warning)
            {
                List<SensorSample> result = new List<SensorSample>();
                List<string> warnings = new List<string>(_openWarnings);
                bool cpuTemperature = false, gpuTemperature = false;
                HashSet<IHardware> visited = new HashSet<IHardware>();
                foreach (IHardware hardware in _computer.Hardware)
                    ReadHardware(hardware, "", false, false, visited, result, warnings, ref cpuTemperature, ref gpuTemperature);

                // Report missing CPU and missing GPU independently. GPU load,
                // clock or temperature does not prove CPU temperature support.
                if (!cpuTemperature)
                {
                    bool installed = PawnIoInstalled, administrator = IsAdministrator;
                    if (!installed || !administrator)
                    {
                        List<string> missing = new List<string>();
                        if (!installed) missing.Add("未安装 PawnIO");
                        if (!administrator) missing.Add("当前未以管理员运行");
                        warnings.Add("CPU 温度需要 PawnIO 驱动和管理员硬件访问（" + String.Join("；", missing.ToArray()) + "）。");
                    }
                    else if (!_cpuAccessAtOpen)
                        warnings.Add("CPU 硬件访问现已可用，请重新启用传感器或重启青衡以读取 CPU 温度。");
                    else
                        warnings.Add("未读到有效 CPU 温度：请检查 PawnIO 驱动是否可用，或当前 CPU/固件是否受硬件库支持。");
                }
                if (!gpuTemperature)
                    warnings.Add("未读到有效 GPU 温度：显卡或显示驱动可能未提供温度接口；Intel 核显还需要 CPU 硬件访问。");
                warning = warnings.Count == 0 ? null : String.Join("；", warnings.ToArray());
                return result;
            }

            private static void ReadHardware(IHardware hardware, string parent, bool parentCpu, bool parentGpu,
                HashSet<IHardware> visited, List<SensorSample> result, List<string> warnings,
                ref bool cpuTemperature, ref bool gpuTemperature)
            {
                if (hardware == null || !visited.Add(hardware)) return;
                string label = parent;
                bool cpu = parentCpu, gpu = parentGpu;
                try
                {
                    string kind = hardware.HardwareType.ToString();
                    cpu = cpu || hardware.HardwareType == HardwareType.Cpu;
                    gpu = gpu || kind.StartsWith("Gpu", StringComparison.Ordinal);
                    string ownLabel = kind + " [" + hardware.Identifier + "] " + hardware.Name;
                    label = String.IsNullOrEmpty(parent) ? ownLabel : parent + " / " + ownLabel;
                    hardware.Update();
                    foreach (ISensor sensor in hardware.Sensors)
                    {
                        try
                        {
                            if (sensor == null) continue;
                            string unit = Unit(sensor.SensorType);
                            if (unit == null) continue;
                            float? reading = sensor.Value;
                            if (!reading.HasValue || Single.IsNaN(reading.Value) || Single.IsInfinity(reading.Value)) continue;
                            // In particular, do not present a failed AMD MSR read
                            // as a plausible 0 °C CPU temperature.
                            if (sensor.SensorType == SensorType.Temperature && reading.Value <= 0) continue;
                            result.Add(new SensorSample { Name = sensor.Name, Hardware = label, Type = sensor.SensorType.ToString(), Value = reading.Value, Unit = unit });
                            if (sensor.SensorType == SensorType.Temperature)
                            {
                                if (cpu && !gpu) cpuTemperature = true;
                                if (gpu) gpuTemperature = true;
                            }
                        }
                        catch (Exception error) { AddFailure(warnings, label + " 传感器", error); }
                    }
                }
                catch (Exception error) { AddFailure(warnings, label, error); }
                try
                {
                    foreach (IHardware child in hardware.SubHardware)
                        ReadHardware(child, label, cpu, gpu, visited, result, warnings, ref cpuTemperature, ref gpuTemperature);
                }
                catch (Exception error) { AddFailure(warnings, label + " 子设备", error); }
            }

            private static void AddFailure(List<string> warnings, string hardware, Exception error)
            {
                // Bound the diagnostic text for machines exposing many sensors.
                if (warnings.Count < 3) warnings.Add(hardware + " 读取失败：" + ShortError(error));
            }

            private static string Unit(SensorType type)
            {
                switch (type)
                {
                    case SensorType.Temperature: return "°C";
                    case SensorType.Fan: return "RPM";
                    case SensorType.Power: return "W";
                    case SensorType.Load: return "%";
                    case SensorType.Clock: return "MHz";
                    case SensorType.Voltage: return "V";
                    default: return null;
                }
            }

            public string Report() { return _computer.GetReport(); }

            public void Dispose()
            {
                if (_closed) return;
                _closed = true;
                _computer.Close();
            }
        }
    }
}
