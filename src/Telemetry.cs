using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace QingMonitor
{
    public sealed class Snapshot
    {
        public DateTime Time;
        public double CpuPercent, MemoryPercent;
        public bool CpuAvailable, DiskReadAvailable, DiskWriteAvailable;
        public bool CpuWarmingUp;
        public bool NetworkReceiveAvailable, NetworkSendAvailable;
        internal bool NetworkListComplete;
        public bool RatesWarmedUp
        {
            get { return NetworkReceiveAvailable && NetworkSendAvailable; }
            set { NetworkReceiveAvailable = NetworkSendAvailable = value; }
        }
        public bool MemoryReadingAvailable { get { return MemoryTotal > 0; } }
        public long MemoryTotal, MemoryUsed, MemoryAvailable;
        public double DiskReadBytes, DiskWriteBytes, NetworkReceiveBytes, NetworkSendBytes;
        public int ProcessCount;
        public double? GpuPercent;
        public List<CoreLoad> Cores = new List<CoreLoad>();
        public List<ProcessSample> Processes = new List<ProcessSample>();
        public List<ProcessNetworkSample> ProcessNetworks = new List<ProcessNetworkSample>();
        public bool ProcessNetworkAvailable, ProcessNetworkWarmedUp;
        public string ProcessNetworkStatus;
        public List<DiskSample> Disks = new List<DiskSample>();
        public List<NetworkSample> Networks = new List<NetworkSample>();
        public List<SensorSample> Sensors = new List<SensorSample>();
        public List<string> Warnings = new List<string>();
        public string SensorSource, SensorStatus;
        internal bool TemperaturePending, TemperatureDisabled;
        internal TemperatureState CpuTemperatureAccess;
        internal List<SensorSample> ExpiredTemperatures;
        public SystemDetails System = new SystemDetails();
        public double AppCpuPercent;
        public long AppMemoryBytes;
        public bool AppCpuAvailable, AppMemoryAvailable;
    }

    public sealed class CoreLoad { public string Name; public double Percent; }
    public sealed class ProcessSample
    {
        public int Id;
        public string Name;
        public double CpuPercent;
        public bool CpuAvailable;
        public long MemoryBytes;
        public int Threads;
        public bool MemoryAvailable, ThreadsAvailable;
        public DateTime? Started;
        // Only set on display rows. A group is never a target for process actions.
        internal int GroupSize;
        internal bool PartialCpu, PartialMemory;
    }
    public sealed class DiskSample
    {
        public string Name, Label, Format;
        public long Total, Free;
        public double UsedPercent;
        public double? ReadBytesPerSecond, WriteBytesPerSecond;
        public double? ActivePercent;
        public bool RatesWarmingUp;
    }
    public sealed class ProcessNetworkSample
    {
        public int Id;
        public string Name;
        public DateTime? Started;
        // TCP / UDP bytes observed during the sampling interval, per second.
        public double ReceiveBytes, SendBytes;
    }
    public sealed class NetworkSample
    {
        public string Name, Description, Address, Type;
        internal string InterfaceId, Gateway;
        internal bool LinkUnknown;
        public bool IsUp;
        public bool CountersAvailable, ReceiveAvailable, SendAvailable;
        public long Speed;
        public double ReceiveBytes, SendBytes;
        public long ReceivedTotal, SentTotal;
    }
    public sealed class SensorSample
    {
        public string Name, Type, Hardware;
        public double Value;
        public string Unit;
        public DateTime? ObservedAt;
        public string Source;
    }
    public sealed class SystemDetails
    {
        public string MachineName, OS, CPU, GPU, Architecture;
        public int LogicalCores;
        public double UptimeSeconds;
        public string BootTime, Battery, DiskHealth;
        public DateTime? UpdatedAt;
        public List<StartupSample> Startup = new List<StartupSample>();
    }
    public sealed class StartupSample { public string Name, Command, Location; }

    /// <summary>
    /// Collect returns fast resource counters and the most recent completed hardware and system reads.
    /// Slow queries run independently. Explicit diagnostics can wait for their initial results.
    /// Process CPU is a percentage of the whole computer. Optional network sources are a
    /// local ETW session and the fixed loopback sensor endpoint.
    /// </summary>
    public sealed class TelemetryCollector : IDisposable
    {
        private readonly object _gate = new object();
        private readonly SystemDetails _system = new SystemDetails();
        private readonly List<string> _capabilityWarnings = new List<string>();
        private readonly NativeProcessReader _nativeProcesses = new NativeProcessReader();
        private ProcessNetworkReader _processNetworks;
        private volatile bool _suspendProcessNetwork;
        private Dictionary<int, ProcessPrevious> _processPrevious = new Dictionary<int, ProcessPrevious>();
        private Dictionary<string, NetworkPrevious> _networkPrevious = new Dictionary<string, NetworkPrevious>();
        private ProcessorTimes[] _corePrevious;
        private ulong _lastIdle, _lastKernel, _lastUser;
        private bool _hasCpuPrevious, _initialized, _disposed;
        private readonly int _logicalCores = Math.Max(1, Environment.ProcessorCount);
        private readonly int _ownPid;
        private IntPtr _query, _diskRead, _diskWrite, _volumeRead, _volumeWrite, _volumeIdle, _gpu;
        private readonly Dictionary<string, DiskSample> _previousVolumes = new Dictionary<string, DiskSample>(StringComparer.OrdinalIgnoreCase);
        private long _nextHealth, _nextSensors, _lastSampleTick;
        private Task _healthTask, _sensorTask, _sensorCleanup;
        private bool _hasSystemInfo;
        private List<string> _inventoryWarnings = new List<string>();
        private List<string> _healthWarnings = new List<string>();
        private string _healthError;
        private SystemDetails _publishedSystem;
        private SensorBatch _publishedSensors;
        private SensorSources _sensorSources;
        private readonly Action<SystemDetails> _readSystemOverride;
        private readonly Func<SensorBatch> _readSensorsOverride;

        private sealed class ProcessPrevious { public long Created, Cpu, Timestamp; }
        private sealed class NetworkPrevious { public long Received, Sent, Timestamp; public bool Up; }

        public TelemetryCollector() : this(null, null) { }

        internal TelemetryCollector(Action<SystemDetails> readSystemOverride, Func<SensorBatch> readSensorsOverride)
        {
            _readSystemOverride = readSystemOverride;
            _readSensorsOverride = readSensorsOverride;
            using (Process own = Process.GetCurrentProcess()) _ownPid = own.Id;
            _system.MachineName = Environment.MachineName;
            _system.OS = Environment.OSVersion.VersionString;
            _system.Architecture = Environment.Is64BitOperatingSystem ? "64 位" : "32 位";
            _system.LogicalCores = _logicalCores;
            _system.CPU = _system.GPU = _system.Battery = _system.DiskHealth = "尚未读取";
            _publishedSystem = CopySystem(_system);
            // Capture an initial baseline without sleeping or starting a worker thread.
            NativeFileTime idle, kernel, user;
            if (GetSystemTimes(out idle, out kernel, out user))
            {
                _lastIdle = ToUInt64(idle); _lastKernel = ToUInt64(kernel); _lastUser = ToUInt64(user);
                _hasCpuPrevious = true;
            }
            _corePrevious = ReadCoreTimes();
        }

        public Snapshot Collect(bool includeSensors)
        {
            return Collect(includeSensors, false);
        }

        public Snapshot Collect(bool includeSensors, bool includeProcessNetwork)
        {
            return Collect(includeSensors, includeProcessNetwork, false);
        }

        internal Snapshot Collect(bool includeSensors, bool includeProcessNetwork, bool resetCpu)
        {
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException("TelemetryCollector");
                Snapshot sample = new Snapshot();
                sample.Time = DateTime.Now;
                if (!_initialized)
                {
                    InitializePdh();
                    _initialized = true;
                }
                long timestamp = Stopwatch.GetTimestamp();
                if (resetCpu || (_lastSampleTick != 0 && timestamp - _lastSampleTick > 30L * Stopwatch.Frequency))
                {
                    _hasCpuPrevious = false;
                    _corePrevious = null;
                    _processPrevious.Clear();
                    _previousVolumes.Clear();
                    sample.CpuWarmingUp = true;
                }
                _lastSampleTick = timestamp;
                ScheduleSlowSources(timestamp, includeSensors);
                CollectCpu(sample);
                CollectMemory(sample);
                CollectProcesses(sample, timestamp);
                if (includeProcessNetwork && !_suspendProcessNetwork)
                {
                    if (_processNetworks == null) _processNetworks = new ProcessNetworkReader();
                    ProcessNetworkReadResult networkDetails = _processNetworks.Read(sample.Processes);
                    sample.ProcessNetworks = networkDetails.Samples;
                    sample.ProcessNetworkAvailable = networkDetails.Available;
                    sample.ProcessNetworkWarmedUp = networkDetails.WarmedUp;
                    sample.ProcessNetworkStatus = networkDetails.Status;
                    if (!networkDetails.Available && !string.IsNullOrEmpty(networkDetails.Status)) Warn(sample.Warnings, networkDetails.Status);
                }
                else
                {
                    if (_processNetworks != null) { _processNetworks.Dispose(); _processNetworks = null; }
                    sample.ProcessNetworkStatus = "未启用进程网络采集；解锁悬浮窗并显示网络指标后开始采样。";
                }
                CollectNetworks(sample, timestamp);
                CollectDisks(sample);
                CollectPdh(sample);
                ApplySensorCache(sample, _publishedSensors, includeSensors);
                sample.System = CopySystem(_publishedSystem);
                if (sample.System.UpdatedAt.HasValue && !ReadingCurrent(sample.Time, sample.System.UpdatedAt.Value, 120))
                    Warn(sample.Warnings, "系统与磁盘基础信息已经过期，上次读取于 " + sample.System.UpdatedAt.Value.ToString("HH:mm:ss") + "。");
                if (_healthError != null) Warn(sample.Warnings, _healthError);
                sample.Warnings.AddRange(_healthWarnings);
                foreach (string warning in _capabilityWarnings) Warn(sample.Warnings, warning);
                return sample;
            }
        }

        private static bool ReadingCurrent(DateTime now, DateTime reading, int maxAgeSeconds)
        {
            double age = (now - reading).TotalSeconds;
            return age >= 0 && age <= maxAgeSeconds;
        }

        internal static void ApplySensorCache(Snapshot sample, SensorBatch batch, bool enabled)
        {
            sample.TemperatureDisabled = !enabled;
            sample.TemperaturePending = batch == null;
            sample.SensorSource = batch == null ? (enabled ? "等待采样" : "未启用") : batch.Source;
            sample.SensorStatus = batch == null ? (enabled ? "正在读取温度传感器。" : "硬件温度读取已关闭。") : batch.Warning;
            if (batch != null)
            {
                sample.CpuTemperatureAccess = batch.CpuAccess;
                foreach (SensorSample item in batch.Items)
                {
                    if (item.ObservedAt.HasValue && ReadingCurrent(sample.Time, item.ObservedAt.Value, 25)) sample.Sensors.Add(item);
                    else if (item.Type == "Temperature" || item.Unit == "°C")
                    {
                        if (sample.ExpiredTemperatures == null) sample.ExpiredTemperatures = new List<SensorSample>();
                        sample.ExpiredTemperatures.Add(item);
                    }
                }
                if (sample.Sensors.Count < batch.Items.Count)
                    sample.SensorStatus = ("部分传感器读数已过期或系统时间已调整，等待重新采集。 " + sample.SensorStatus).TrimEnd();
            }
            if (!String.IsNullOrEmpty(sample.SensorStatus)) Warn(sample.Warnings, sample.SensorStatus);
        }

        private void ScheduleSlowSources(long tick, bool includeSensors)
        {
            if (tick >= _nextHealth && (_healthTask == null || _healthTask.IsCompleted))
            {
                _healthTask = Task.Run(delegate
                {
                    try
                    {
                        List<string> warnings = new List<string>();
                        if (_readSystemOverride != null) _readSystemOverride(_system);
                        else
                        {
                            if (!_hasSystemInfo)
                            {
                                _inventoryWarnings.Clear();
                                InitializeSystem(_inventoryWarnings);
                                _hasSystemInfo = _inventoryWarnings.Count == 0;
                            }
                            warnings.AddRange(_inventoryWarnings);
                            RefreshHealth(warnings);
                        }
                        _system.UpdatedAt = DateTime.Now;
                        lock (_gate)
                        {
                            if (_disposed) return;
                            _publishedSystem = CopySystem(_system); _healthWarnings = warnings; _healthError = null;
                        }
                    }
                    catch (Exception ex) { lock (_gate) _healthError = "系统信息刷新失败：" + ShortError(ex); }
                    finally { lock (_gate) _nextHealth = Stopwatch.GetTimestamp() + 60L * Stopwatch.Frequency; }
                });
            }
            if (!includeSensors) { ReleaseSensorSources(); return; }
            if (_sensorCleanup != null && !_sensorCleanup.IsCompleted) return;
            if (tick < _nextSensors || (_sensorTask != null && !_sensorTask.IsCompleted)) return;
            if (_sensorSources == null) _sensorSources = new SensorSources();
            SensorSources sources = _sensorSources;
            _sensorTask = Task.Run(delegate
            {
                SensorBatch batch;
                try { batch = _readSensorsOverride == null ? sources.Read() : _readSensorsOverride(); }
                catch (Exception ex) { batch = new SensorBatch { Warning = "温度采集失败：" + ShortError(ex) }; }
                lock (_gate)
                {
                    if (_disposed || sources != _sensorSources) return;
                    _publishedSensors = batch;
                    _nextSensors = Stopwatch.GetTimestamp() + (batch.Items.Count > 0 ? 5L : 30L) * Stopwatch.Frequency;
                }
            });
        }

        private void ReleaseSensorSources()
        {
            SensorSources old = _sensorSources;
            if (old == null) return;
            _sensorSources = null;
            _publishedSensors = null;
            _nextSensors = 0;
            // A hardware read may still be using the driver. Close on its worker after it returns.
            _sensorCleanup = _sensorTask.ContinueWith(delegate(Task ignored) { old.Dispose(); }, TaskScheduler.Default);
            _sensorTask = null;
        }

        public bool WaitForSlowSources()
        {
            // Used by explicit diagnostics that require the first hardware inventory.
            List<Task> pending = new List<Task>();
            lock (_gate)
            {
                if (_healthTask != null) pending.Add(_healthTask);
                if (_sensorTask != null) pending.Add(_sensorTask);
            }
            return Task.WaitAll(pending.ToArray(), TimeSpan.FromSeconds(20));
        }

        public void SuspendProcessNetwork(bool suspended)
        {
            bool changed = _suspendProcessNetwork != suspended;
            _suspendProcessNetwork = suspended;
            if (!suspended || !changed) return;
            // Pausing or hiding the overlay must release ETW even when the
            // normal sampling timer is stopped; never block the UI on shutdown.
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                lock (_gate)
                {
                    if (!_suspendProcessNetwork || _disposed || _processNetworks == null) return;
                    _processNetworks.Dispose(); _processNetworks = null;
                }
            });
        }

        private void CollectCpu(Snapshot sample)
        {
            NativeFileTime idle, kernel, user;
            if (GetSystemTimes(out idle, out kernel, out user))
            {
                ulong nextIdle = ToUInt64(idle), nextKernel = ToUInt64(kernel), nextUser = ToUInt64(user);
                if (_hasCpuPrevious && nextKernel >= _lastKernel && nextUser >= _lastUser && nextIdle >= _lastIdle)
                {
                    ulong total = (nextKernel - _lastKernel) + (nextUser - _lastUser);
                    ulong idleDelta = nextIdle - _lastIdle;
                    if (total > 0)
                    {
                        sample.CpuPercent = Clamp(100.0 * (1.0 - Math.Min((double)idleDelta / total, 1.0)));
                        sample.CpuAvailable = true;
                    }
                    else Warn(sample.Warnings, "CPU 采样间隔太短，当前 CPU 数值尚未就绪。");
                }
                else Warn(sample.Warnings, "CPU 首次采样正在建立基线，下一次刷新后可用。");
                _lastIdle = nextIdle; _lastKernel = nextKernel; _lastUser = nextUser; _hasCpuPrevious = true;
            }
            else Warn(sample.Warnings, "无法读取系统 CPU 时间（Win32 " + Marshal.GetLastWin32Error() + "）。");

            ProcessorTimes[] next = ReadCoreTimes();
            if (next == null)
            {
                Warn(sample.Warnings, "此系统无法读取每个逻辑核心的 CPU 时间。");
                return;
            }
            if (_corePrevious != null && _corePrevious.Length == next.Length)
            {
                for (int i = 0; i < next.Length; i++)
                {
                    long kernelDelta = next[i].KernelTime - _corePrevious[i].KernelTime;
                    long userDelta = next[i].UserTime - _corePrevious[i].UserTime;
                    long idleDelta = next[i].IdleTime - _corePrevious[i].IdleTime;
                    long total = kernelDelta + userDelta;
                    if (total > 0 && idleDelta >= 0)
                        sample.Cores.Add(new CoreLoad { Name = "CPU " + i, Percent = Clamp(100.0 * (total - idleDelta) / total) });
                }
            }
            _corePrevious = next;
        }

        private ProcessorTimes[] ReadCoreTimes()
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                int itemSize = Marshal.SizeOf(typeof(ProcessorTimes));
                int size = Math.Max(64, _logicalCores + 16) * itemSize;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    buffer = Marshal.AllocHGlobal(size);
                    int returned;
                    int status = NtQuerySystemInformation(8, buffer, size, out returned);
                    if (status == 0 && returned > 0 && returned <= size && returned % itemSize == 0)
                    {
                        ProcessorTimes[] result = new ProcessorTimes[returned / itemSize];
                        for (int i = 0; i < result.Length; i++)
                            result[i] = (ProcessorTimes)Marshal.PtrToStructure(IntPtr.Add(buffer, i * itemSize), typeof(ProcessorTimes));
                        return result;
                    }
                    Marshal.FreeHGlobal(buffer); buffer = IntPtr.Zero;
                    if (unchecked((uint)status) != 0xC0000004U) return null;
                    size = Math.Max(size * 2, returned);
                    if (size > itemSize * 4096) return null;
                }
            }
            catch (Exception ex) { Capability("每核心 CPU 采样不可用：" + ShortError(ex)); }
            finally { if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
            return null;
        }

        private static void CollectMemory(Snapshot sample)
        {
            MemoryStatus status = new MemoryStatus();
            status.Length = (uint)Marshal.SizeOf(typeof(MemoryStatus));
            if (GlobalMemoryStatusEx(ref status))
            {
                sample.MemoryTotal = (long)status.TotalPhysical;
                sample.MemoryAvailable = (long)status.AvailablePhysical;
                sample.MemoryUsed = Math.Max(0, sample.MemoryTotal - sample.MemoryAvailable);
                sample.MemoryPercent = sample.MemoryTotal > 0 ? 100.0 * sample.MemoryUsed / sample.MemoryTotal : 0;
            }
            else Warn(sample.Warnings, "无法读取物理内存状态（Win32 " + Marshal.GetLastWin32Error() + "）。");
        }

        private void CollectProcesses(Snapshot sample, long timestamp)
        {
            List<NativeProcessInfo> native;
            if (_nativeProcesses.TryRead(out native))
            {
                CollectNativeProcesses(sample, timestamp, native);
                return;
            }
            Warn(sample.Warnings, "原生进程快照不可用，使用兼容采集方式。");
            Process[] processes;
            try { processes = Process.GetProcesses(); }
            catch (Exception ex) { Warn(sample.Warnings, "进程列表不可用：" + ShortError(ex)); return; }
            sample.ProcessCount = processes.Length;
            Dictionary<int, ProcessPrevious> next = new Dictionary<int, ProcessPrevious>();
            int inaccessible = 0;
            bool baselinePending = _processPrevious.Count == 0;
            foreach (Process process in processes)
            {
                using (process)
                {
                    ProcessSample item = new ProcessSample();
                    try { item.Id = process.Id; item.Name = process.ProcessName; }
                    catch (InvalidOperationException) { continue; }
                    catch (System.ComponentModel.Win32Exception) { inaccessible++; continue; }
                    bool limited = false;
                    try { item.MemoryBytes = Math.Max(0, process.WorkingSet64); item.MemoryAvailable = true; }
                    catch (Exception ex) { if (!IsProcessAccessError(ex)) throw; limited = true; }
                    try { item.Threads = process.Threads.Count; item.ThreadsAvailable = true; }
                    catch (Exception ex) { if (!IsProcessAccessError(ex)) throw; limited = true; }
                    try
                    {
                        // Creation time is part of the identity: recycled PIDs never inherit CPU history.
                        DateTime created = process.StartTime;
                        item.Started = created;
                        long cpu = process.TotalProcessorTime.Ticks;
                        long identity = created.ToUniversalTime().Ticks;
                        ProcessPrevious previous;
                        if (_processPrevious.TryGetValue(item.Id, out previous) && previous.Created == identity && cpu >= previous.Cpu)
                        {
                            double seconds = (timestamp - previous.Timestamp) / (double)Stopwatch.Frequency;
                            if (seconds > 0)
                            {
                                item.CpuPercent = ProcessCpuPercent(cpu - previous.Cpu, seconds, _logicalCores);
                                item.CpuAvailable = true;
                            }
                        }
                        next[item.Id] = new ProcessPrevious { Created = identity, Cpu = cpu, Timestamp = timestamp };
                    }
                    catch (Exception ex)
                    {
                        if (!IsProcessAccessError(ex)) throw;
                        limited = true;
                    }
                    if (limited) inaccessible++;
                    sample.Processes.Add(item);
                    if (item.Id == _ownPid) SetApplicationUsage(sample, item);
                }
            }
            _processPrevious = next;
            sample.Processes.Sort(delegate(ProcessSample a, ProcessSample b)
            {
                int order = b.CpuPercent.CompareTo(a.CpuPercent);
                return order != 0 ? order : b.MemoryBytes.CompareTo(a.MemoryBytes);
            });
            if (baselinePending) Warn(sample.Warnings, "进程 CPU 首次采样正在建立基线；数值会在下一次刷新后可用。");
            if (inaccessible > 0) Warn(sample.Warnings, inaccessible + " 个进程已退出或访问受限，其 CPU、内存、线程或启动时间可能不可用。");
        }

        private void CollectNativeProcesses(Snapshot sample, long timestamp, List<NativeProcessInfo> entries)
        {
            sample.ProcessCount = entries.Count;
            var next = new Dictionary<int, ProcessPrevious>();
            bool warmingUp = _processPrevious.Count == 0;
            foreach (NativeProcessInfo entry in entries)
            {
                var item = new ProcessSample { Id = entry.Id, Name = entry.Name, Threads = entry.Threads, ThreadsAvailable = true, MemoryBytes = entry.MemoryBytes, MemoryAvailable = true, Started = entry.Started };
                long identity = entry.Started.HasValue ? entry.Started.Value.ToUniversalTime().Ticks : 0;
                ProcessPrevious previous;
                if (entry.Id != 0 && _processPrevious.TryGetValue(entry.Id, out previous) && previous.Created == identity && entry.CpuTicks >= previous.Cpu)
                {
                    double elapsed = (timestamp - previous.Timestamp) / (double)Stopwatch.Frequency;
                    if (elapsed > 0) { item.CpuPercent = ProcessCpuPercent(entry.CpuTicks - previous.Cpu, elapsed, _logicalCores); item.CpuAvailable = true; }
                }
                next[entry.Id] = new ProcessPrevious { Created = identity, Cpu = entry.CpuTicks, Timestamp = timestamp };
                sample.Processes.Add(item);
                if (entry.Id == _ownPid) SetApplicationUsage(sample, item);
            }
            _processPrevious = next;
            sample.Processes.Sort(delegate(ProcessSample a, ProcessSample b)
            {
                int order = b.CpuPercent.CompareTo(a.CpuPercent);
                return order != 0 ? order : b.MemoryBytes.CompareTo(a.MemoryBytes);
            });
            if (warmingUp) Warn(sample.Warnings, "进程 CPU 首次采样正在建立基线；下一次刷新后可用。");
        }

        internal static double ProcessCpuPercent(long ticks, double seconds, int cores)
        {
            return Clamp(100.0 * ticks / TimeSpan.TicksPerSecond / seconds / cores);
        }
        private static void SetApplicationUsage(Snapshot sample, ProcessSample own)
        {
            sample.AppCpuPercent = own.CpuPercent; sample.AppMemoryBytes = own.MemoryBytes;
            sample.AppCpuAvailable = own.CpuAvailable; sample.AppMemoryAvailable = own.MemoryAvailable;
        }
        private static bool IsProcessAccessError(Exception ex)
        {
            return ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException;
        }

        private void CollectNetworks(Snapshot sample, long timestamp)
        {
            NetworkInterface[] interfaces;
            try { interfaces = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (Exception ex) { _networkPrevious.Clear(); Warn(sample.Warnings, "网络接口不可用：" + ShortError(ex)); return; }
            Dictionary<string, NetworkPrevious> next = new Dictionary<string, NetworkPrevious>();
            bool missingInterface = false;
            foreach (NetworkInterface network in interfaces)
            {
                try
                {
                    NetworkSample item = new NetworkSample();
                    item.Name = network.Name; item.Description = network.Description;
                    item.InterfaceId = network.Id;
                    item.Type = network.NetworkInterfaceType.ToString();
                    var state = network.OperationalStatus;
                    item.IsUp = state == OperationalStatus.Up;
                    item.LinkUnknown = state == OperationalStatus.Unknown;
                    sample.Networks.Add(item);
                    item.Address = "—";
                    try
                    {
                        item.Speed = Math.Max(0, network.Speed);
                        IPInterfaceProperties properties = network.GetIPProperties();
                        foreach (UnicastIPAddressInformation address in properties.UnicastAddresses)
                        {
                            if (address.Address.AddressFamily == AddressFamily.InterNetwork) { item.Address = address.Address.ToString(); break; }
                            if (address.Address.AddressFamily == AddressFamily.InterNetworkV6 && item.Address == "—") item.Address = address.Address.ToString();
                        }
                        if (item.IsUp)
                        {
                            try
                            {
                                foreach (GatewayIPAddressInformation gateway in properties.GatewayAddresses)
                                {
                                    IPAddress address = gateway.Address;
                                    if (address == null || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) continue;
                                    item.Gateway = address.ToString();
                                    if (address.AddressFamily == AddressFamily.InterNetwork) break;
                                }
                            }
                            catch (Exception ex) { Warn(sample.Warnings, "默认网关暂不可读：" + ShortError(ex)); }
                        }
                    }
                    catch (Exception ex) { Warn(sample.Warnings, "网卡详细信息不可用：" + ShortError(ex)); }
                    try
                    {
                        IPInterfaceStatistics stats = network.GetIPStatistics();
                        item.ReceivedTotal = stats.BytesReceived; item.SentTotal = stats.BytesSent;
                        item.CountersAvailable = item.ReceivedTotal >= 0 && item.SentTotal >= 0;
                        if (item.CountersAvailable)
                        {
                            NetworkPrevious previous;
                            if (_networkPrevious.TryGetValue(network.Id, out previous) && previous.Up == item.IsUp)
                                ApplyNetworkDelta(item, previous.Received, previous.Sent, (timestamp - previous.Timestamp) / (double)Stopwatch.Frequency);
                            next[network.Id] = new NetworkPrevious { Received = item.ReceivedTotal, Sent = item.SentTotal, Timestamp = timestamp, Up = item.IsUp };
                        }
                    }
                    catch (Exception ex) { Warn(sample.Warnings, "网卡 " + item.Name + " 计数不可用：" + ShortError(ex)); }
                }
                catch (Exception ex) { missingInterface = true; Warn(sample.Warnings, "网络接口采样失败：" + ShortError(ex)); }
            }
            _networkPrevious = next;
            sample.NetworkListComplete = !missingInterface;
            SetNetworkTotals(sample, missingInterface);
            sample.Networks.Sort(delegate(NetworkSample a, NetworkSample b)
            {
                int order = b.IsUp.CompareTo(a.IsUp);
                return order != 0 ? order : String.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
        }

        internal static void ApplyNetworkDelta(NetworkSample item, long received, long sent, double seconds)
        {
            if (seconds <= 0 || seconds > 30 || !item.CountersAvailable) return;
            item.ReceiveAvailable = item.ReceivedTotal >= received;
            item.SendAvailable = item.SentTotal >= sent;
            if (item.ReceiveAvailable) item.ReceiveBytes = (item.ReceivedTotal - received) / seconds;
            if (item.SendAvailable) item.SendBytes = (item.SentTotal - sent) / seconds;
        }

        internal static void SetNetworkTotals(Snapshot sample, bool missingInterface)
        {
            int active = 0;
            double received = 0, sent = 0;
            bool allReceived = !missingInterface, allSent = !missingInterface;
            foreach (NetworkSample item in sample.Networks)
            {
                if (!item.IsUp || item.Type == "Loopback" || item.Type == "Tunnel") continue;
                active++;
                allReceived &= item.ReceiveAvailable;
                allSent &= item.SendAvailable;
                received += item.ReceiveBytes; sent += item.SendBytes;
            }
            sample.NetworkReceiveAvailable = active > 0 && allReceived;
            sample.NetworkSendAvailable = active > 0 && allSent;
            if (sample.NetworkReceiveAvailable) sample.NetworkReceiveBytes = received;
            if (sample.NetworkSendAvailable) sample.NetworkSendBytes = sent;
            if (!sample.RatesWarmedUp) Warn(sample.Warnings, "部分网速暂无可比较的活动接口计数。");
            if (active > 1) Warn(sample.Warnings, "网络总速率为全部活动接口之和；虚拟网卡、VPN 或桥接可能重复计量同一流量。");
        }

        private static void CollectDisks(Snapshot sample)
        {
            DriveInfo[] drives;
            try { drives = DriveInfo.GetDrives(); }
            catch (Exception ex) { Warn(sample.Warnings, "本地磁盘列表不可用：" + ShortError(ex)); return; }
            foreach (DriveInfo drive in drives)
            {
                try
                {
                    if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable && drive.DriveType != DriveType.Ram) continue;
                    if (!drive.IsReady) continue;
                    long total = drive.TotalSize, free = drive.TotalFreeSpace;
                    sample.Disks.Add(new DiskSample
                    {
                        Name = drive.Name, Label = drive.VolumeLabel, Format = drive.DriveFormat,
                        Total = total, Free = free, UsedPercent = total > 0 ? 100.0 * (total - free) / total : 0
                    });
                }
                catch (Exception ex) { Warn(sample.Warnings, "磁盘 " + drive.Name + " 不可读：" + ShortError(ex)); }
            }
        }

        private void InitializePdh()
        {
            try
            {
                uint status = PdhOpenQuery(null, UIntPtr.Zero, out _query);
                if (status != 0) { _query = IntPtr.Zero; Capability("性能计数器不可用（PDH " + status.ToString("X8") + "），磁盘吞吐与 GPU 负载无法读取。"); return; }
                AddCounter(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec", out _diskRead, "磁盘读取速率");
                AddCounter(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec", out _diskWrite, "磁盘写入速率");
                AddCounter(@"\LogicalDisk(*)\Disk Read Bytes/sec", out _volumeRead, "各盘读取速率");
                AddCounter(@"\LogicalDisk(*)\Disk Write Bytes/sec", out _volumeWrite, "各盘写入速率");
                AddCounter(@"\LogicalDisk(*)\% Idle Time", out _volumeIdle, "各盘活动率");
                AddCounter(@"\GPU Engine(*)\Utilization Percentage", out _gpu, "GPU 引擎负载");
                PdhCollectQueryData(_query);
            }
            catch (Exception ex)
            {
                Capability("性能计数器初始化失败：" + ShortError(ex));
                if (_query != IntPtr.Zero) { PdhCloseQuery(_query); _query = IntPtr.Zero; }
            }
        }

        private void AddCounter(string path, out IntPtr counter, string label)
        {
            uint status = PdhAddEnglishCounter(_query, path, UIntPtr.Zero, out counter);
            if (status != 0) { counter = IntPtr.Zero; Capability(label + "不可用（PDH " + status.ToString("X8") + "）。"); }
        }

        private void CollectPdh(Snapshot sample)
        {
            if (_query == IntPtr.Zero || (_diskRead == IntPtr.Zero && _diskWrite == IntPtr.Zero &&
                _volumeRead == IntPtr.Zero && _volumeWrite == IntPtr.Zero && _volumeIdle == IntPtr.Zero && _gpu == IntPtr.Zero)) return;
            uint status = PdhCollectQueryData(_query);
            if (status != 0)
            {
                _previousVolumes.Clear();
                Warn(sample.Warnings, "性能计数器本次采样不可用（PDH " + status.ToString("X8") + "）。");
                return;
            }
            CollectVolumeRates(sample);
            double value;
            if (_diskRead != IntPtr.Zero)
            {
                if (ReadCounter(_diskRead, out value)) { sample.DiskReadBytes = Math.Max(0, value); sample.DiskReadAvailable = true; }
                else Warn(sample.Warnings, "磁盘读取速率尚未就绪或计数器不可用。");
            }
            if (_diskWrite != IntPtr.Zero)
            {
                if (ReadCounter(_diskWrite, out value)) { sample.DiskWriteBytes = Math.Max(0, value); sample.DiskWriteAvailable = true; }
                else Warn(sample.Warnings, "磁盘写入速率尚未就绪或计数器不可用。");
            }
            if (_gpu != IntPtr.Zero)
            {
                double? gpuValue = ReadGpuMaximum();
                sample.GpuPercent = gpuValue;
                if (gpuValue.HasValue) Warn(sample.Warnings, "GPU 显示所有可读引擎实例中的最高占用率；它不是整张显卡的综合利用率。");
                else Warn(sample.Warnings, "GPU 性能计数器当前未返回有效实例。");
            }
        }

        private static bool ReadCounter(IntPtr counter, out double number)
        {
            PdhValue value;
            uint type;
            uint result = PdhGetFormattedCounterValue(counter, 0x00000200U, out type, out value);
            number = value.DoubleValue;
            return result == 0 && value.Status <= 1 && !Double.IsNaN(number) && !Double.IsInfinity(number);
        }

        private void CollectVolumeRates(Snapshot sample)
        {
            if (_volumeRead == IntPtr.Zero && _volumeWrite == IntPtr.Zero && _volumeIdle == IntPtr.Zero) return;
            var ready = PrepareVolumeRates(sample.Disks, _previousVolumes);
            if (ready.Count == 0) return;
            ReadVolumeRates(_volumeRead, ready, false, sample.Warnings);
            ReadVolumeRates(_volumeWrite, ready, true, sample.Warnings);
            if (_volumeIdle != IntPtr.Zero)
            {
                try
                {
                    ReadCounterItems(_volumeIdle, delegate(IntPtr instance, double idle)
                    {
                        DiskSample disk;
                        string key = Marshal.PtrToStringUni(instance);
                        if (idle >= 0 && key != null && ready.TryGetValue(key.TrimEnd('\\'), out disk))
                            disk.ActivePercent = Math.Max(0, 100 - idle);
                    });
                }
                catch (Exception ex) { Warn(sample.Warnings, "各盘活动率无法读取：" + ShortError(ex)); }
            }
            foreach (DiskSample disk in ready.Values)
                if (!disk.ReadBytesPerSecond.HasValue || !disk.WriteBytesPerSecond.HasValue)
                    Warn(sample.Warnings, disk.Name + " 部分读写速率暂不可用。");
        }

        // Counter instances use "C:" while DriveInfo uses "C:\". Match only the
        // listed roots, and warm up a new or replaced volume independently.
        internal static Dictionary<string, DiskSample> PrepareVolumeRates(List<DiskSample> disks, Dictionary<string, DiskSample> previous)
        {
            var ready = new Dictionary<string, DiskSample>(StringComparer.OrdinalIgnoreCase);
            foreach (DiskSample disk in disks)
            {
                DiskSample last;
                disk.RatesWarmingUp = !previous.TryGetValue(disk.Name, out last) ||
                    last.Total != disk.Total || last.Format != disk.Format || last.Label != disk.Label;
                if (!disk.RatesWarmingUp) ready[disk.Name.TrimEnd('\\')] = disk;
            }
            previous.Clear();
            foreach (DiskSample disk in disks) previous[disk.Name] = disk;
            return ready;
        }

        private static void ReadVolumeRates(IntPtr counter, Dictionary<string, DiskSample> volumes, bool write, List<string> warnings)
        {
            if (counter == IntPtr.Zero) return;
            try
            {
                ReadCounterItems(counter, delegate(IntPtr instance, double value)
                {
                    ApplyVolumeRate(volumes, Marshal.PtrToStringUni(instance), value, write);
                });
            }
            catch (Exception ex) { Warn(warnings, "按盘符采集速率失败：" + ShortError(ex)); }
        }

        internal static void ApplyVolumeRate(Dictionary<string, DiskSample> volumes, string instance, double value, bool write)
        {
            if (String.IsNullOrEmpty(instance) || value < 0 || Double.IsNaN(value) || Double.IsInfinity(value)) return;
            DiskSample disk;
            if (!volumes.TryGetValue(instance.TrimEnd('\\'), out disk)) return;
            if (write) disk.WriteBytesPerSecond = value;
            else disk.ReadBytesPerSecond = value;
        }

        private double? ReadGpuMaximum()
        {
            double? maximum = null;
            try
            {
                ReadCounterItems(_gpu, delegate(IntPtr instance, double value)
                {
                    maximum = Math.Max(maximum.GetValueOrDefault(0), Clamp(value));
                });
            }
            catch (Exception ex) { Capability("GPU 引擎采样不可用：" + ShortError(ex)); return null; }
            return maximum;
        }

        private static void ReadCounterItems(IntPtr counter, Action<IntPtr, double> consume)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                uint size = 0, count = 0;
                uint status = PdhGetFormattedCounterArray(counter, 0x00000200U, ref size, out count, IntPtr.Zero);
                if (status != 0x800007D2U || size == 0 || size > 16 * 1024 * 1024) return;
                uint capacity = size;
                IntPtr buffer = Marshal.AllocHGlobal((int)capacity);
                try
                {
                    status = PdhGetFormattedCounterArray(counter, 0x00000200U, ref size, out count, buffer);
                    if (status == 0x800007D2U) continue;
                    int stride = Marshal.SizeOf(typeof(PdhArrayItem));
                    if (status != 0 || (long)count * stride > capacity) return;
                    for (int i = 0; i < (int)count; i++)
                    {
                        var item = (PdhArrayItem)Marshal.PtrToStructure(IntPtr.Add(buffer, i * stride), typeof(PdhArrayItem));
                        double value = item.Value.DoubleValue;
                        if (item.Value.Status <= 1 && !Double.IsNaN(value) && !Double.IsInfinity(value))
                            consume(item.Name, value);
                    }
                    return;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }

        private void InitializeSystem(List<string> warnings)
        {
            _system.CPU = "不可用"; _system.GPU = "不可用";
            try
            {
                List<string> names = QueryNames("root\\cimv2", "SELECT Name FROM Win32_Processor", "Name");
                if (names.Count > 0) _system.CPU = String.Join(" / ", names.ToArray());
                else Warn(warnings, "WMI 未返回 CPU 型号。");
            }
            catch (Exception ex) { Warn(warnings, "CPU 型号不可用：" + ShortError(ex)); }
            try
            {
                List<string> names = QueryNames("root\\cimv2", "SELECT Name FROM Win32_VideoController", "Name");
                if (names.Count > 0) _system.GPU = String.Join(" / ", names.ToArray());
                else Warn(warnings, "WMI 未返回显卡型号。");
            }
            catch (Exception ex) { Warn(warnings, "显卡型号不可用：" + ShortError(ex)); }
            try
            {
                using (ManagementObjectSearcher searcher = Searcher("root\\cimv2", "SELECT Caption, Version, LastBootUpTime FROM Win32_OperatingSystem"))
                using (ManagementObjectCollection objects = searcher.Get())
                {
                    foreach (ManagementObject item in objects)
                    using (item)
                    {
                        _system.OS = Text(item["Caption"]) + " (" + Text(item["Version"]) + ")";
                        string boot = Text(item["LastBootUpTime"]);
                        if (!String.IsNullOrEmpty(boot)) _system.BootTime = ManagementDateTimeConverter.ToDateTime(boot).ToString("yyyy-MM-dd HH:mm:ss");
                        break;
                    }
                }
            }
            catch (Exception ex) { Warn(warnings, "系统详细信息部分不可用：" + ShortError(ex)); }
        }

        private void ReadStartup(List<string> warnings)
        {
            _system.Startup.Clear();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RegistryHive hive in new RegistryHive[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (RegistryView view in Environment.Is64BitOperatingSystem ? new RegistryView[] { RegistryView.Registry64, RegistryView.Registry32 } : new RegistryView[] { RegistryView.Registry32 })
            foreach (string path in new string[] { @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\RunOnce" })
            {
                try
                {
                    using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                    using (RegistryKey key = root.OpenSubKey(path, false))
                    {
                        if (key == null) continue;
                        foreach (string name in key.GetValueNames())
                        {
                            string command = Text(key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                            string location = (hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM") + "\\" + path;
                            if (view == RegistryView.Registry32 && Environment.Is64BitOperatingSystem) location += " (32 位)";
                            if (seen.Add(location + "|" + name + "|" + command))
                                _system.Startup.Add(new StartupSample { Name = name, Command = command, Location = location });
                        }
                    }
                }
                catch (Exception ex) { Warn(warnings, "部分启动项不可读：" + ShortError(ex)); }
            }
            foreach (Environment.SpecialFolder folder in new Environment.SpecialFolder[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup })
            {
                try
                {
                    string path = Environment.GetFolderPath(folder);
                    if (!String.IsNullOrEmpty(path) && Directory.Exists(path))
                        foreach (string file in Directory.GetFiles(path))
                        {
                            if (String.Equals(Path.GetFileName(file), "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                            if (seen.Add(file)) _system.Startup.Add(new StartupSample { Name = Path.GetFileNameWithoutExtension(file), Command = file, Location = path });
                        }
                }
                catch (Exception ex) { Warn(warnings, "部分启动文件夹不可读：" + ShortError(ex)); }
            }
            Warn(warnings, "启动项为 Run / RunOnce 注册表与启动文件夹的只读清单；任务计划、服务及已禁用状态不在此清单中。");
        }

        private void RefreshHealth(List<string> warnings)
        {
            ReadStartup(warnings);
            try
            {
                List<string> batteries = new List<string>();
                using (ManagementObjectSearcher searcher = Searcher("root\\cimv2", "SELECT EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery"))
                using (ManagementObjectCollection objects = searcher.Get())
                    foreach (ManagementObject item in objects)
                    using (item)
                    {
                        string charge = item["EstimatedChargeRemaining"] == null ? "电量未知" : Text(item["EstimatedChargeRemaining"]) + "%";
                        int state = item["BatteryStatus"] == null ? 0 : Convert.ToInt32(item["BatteryStatus"]);
                        string label = state == 1 ? "放电" : state == 2 ? "外接电源" : state == 3 ? "已充满" : (state >= 6 && state <= 9) ? "充电" : "状态 " + state;
                        batteries.Add(charge + " · " + label);
                    }
                _system.Battery = batteries.Count == 0 ? "未检测到电池" : String.Join(" / ", batteries.ToArray());
            }
            catch (Exception ex) { _system.Battery = "不可用"; Warn(warnings, "电池状态不可用：" + ShortError(ex)); }

            List<string> health = new List<string>();
            try
            {
                using (ManagementObjectSearcher searcher = Searcher("root\\cimv2", "SELECT Model, Status FROM Win32_DiskDrive"))
                using (ManagementObjectCollection objects = searcher.Get())
                    foreach (ManagementObject item in objects)
                    using (item) health.Add(Text(item["Model"]) + ": " + (String.IsNullOrEmpty(Text(item["Status"])) ? "状态未知" : Text(item["Status"])));
                _system.DiskHealth = health.Count > 0 ? String.Join("\r\n", health.ToArray()) + "\r\n（WMI 基础状态，不等同完整 SMART 检测）" : "未读取到磁盘健康信息";
            }
            catch (Exception ex) { _system.DiskHealth = "不可用"; Warn(warnings, "磁盘基础健康状态不可用：" + ShortError(ex)); }
            try
            {
                int reported = 0, failed = 0;
                using (ManagementObjectSearcher searcher = Searcher("root\\wmi", "SELECT PredictFailure FROM MSStorageDriver_FailurePredictStatus"))
                using (ManagementObjectCollection objects = searcher.Get())
                    foreach (ManagementObject item in objects)
                    using (item)
                    {
                        if (item["PredictFailure"] == null) continue;
                        reported++; if (Convert.ToBoolean(item["PredictFailure"])) failed++;
                    }
                if (reported > 0) _system.DiskHealth += "\r\n故障预测 " + reported + " 块磁盘：" + (failed > 0 ? failed + " 块报告风险" : "未报告风险") + "（仅覆盖驱动公开的磁盘）";
                else Warn(warnings, "存储驱动未公开故障预测数据；无法据此判断 SSD / NVMe 的寿命或完整 SMART 健康。");
            }
            catch (Exception ex) { Warn(warnings, "存储故障预测不可用（仍可显示基础磁盘状态）：" + ShortError(ex)); }
        }

        internal sealed class SensorBatch
        {
            public readonly List<SensorSample> Items = new List<SensorSample>();
            public TemperatureState CpuAccess;
            public string Source = "", Warning;
            public bool MissingTemperature(bool gpu) { return !Items.Exists(x => SensorClassification.IsTemperature(x, gpu)); }

            public void Merge(List<SensorSample> incoming, string source)
            {
                int count = Items.Count;
                bool cpu = MissingTemperature(false), gpu = MissingTemperature(true);
                foreach (SensorSample sensor in incoming)
                {
                    if (count == 0 || (cpu && SensorClassification.IsTemperature(sensor, false)) || (gpu && SensorClassification.IsTemperature(sensor, true)))
                        Items.Add(sensor);
                }
                if (count != Items.Count) Source = count == 0 ? source : Source + " + " + source;
            }
        }

        private static void StampSensors(List<SensorSample> list, string source)
        {
            DateTime observed = DateTime.Now;
            foreach (SensorSample sensor in list) { sensor.ObservedAt = observed; sensor.Source = source; }
        }

        internal sealed class CompatibleSensors
        {
            readonly string name;
            readonly Func<List<SensorSample>> read;
            long nextAttempt;
            List<SensorSample> latest = new List<SensorSample>();
            public string Error;

            public CompatibleSensors(string name, Func<List<SensorSample>> read) { this.name = name; this.read = read; }
            public void Supplement(SensorBatch batch)
            {
                if (!batch.MissingTemperature(false) && !batch.MissingTemperature(true)) return;
                if (Stopwatch.GetTimestamp() >= nextAttempt)
                {
                    int previousCount = batch.Items.Count;
                    try { latest = read(); StampSensors(latest, name); Error = null; }
                    catch (Exception ex) { latest = new List<SensorSample>(); Error = name + "：" + ShortError(ex); }
                    batch.Merge(latest, name);
                    nextAttempt = Stopwatch.GetTimestamp() + (previousCount == batch.Items.Count ? 30L : 5L) * Stopwatch.Frequency;
                }
                else batch.Merge(latest, name);
            }
        }

        private sealed class SensorSources : IDisposable
        {
            readonly EmbeddedSensorReader embedded = new EmbeddedSensorReader();
            readonly CompatibleSensors http = new CompatibleSensors("本机 HTTP", ReadHttpSensors);
            readonly CompatibleSensors wmi = new CompatibleSensors("外部 WMI", ReadWmiSensors);

            public SensorBatch Read()
            {
                const string source = "内置 LibreHardwareMonitor 0.9.6";
                var batch = new SensorBatch();
                string warning;
                var rows = embedded.Read(out warning);
                StampSensors(rows, source);
                batch.Merge(rows, source);
                http.Supplement(batch);
                wmi.Supplement(batch);
                if (batch.MissingTemperature(false))
                    batch.CpuAccess = TemperatureStatus.CpuAccess(EmbeddedSensorReader.PawnIoInstalled, EmbeddedSensorReader.IsAdministrator);
                if (batch.Items.Count == 0)
                {
                    batch.Source = source;
                    batch.Warning = String.Join(" ", new[] { warning ?? "未读取到传感器。", http.Error, wmi.Error }).Trim();
                }
                else if (batch.Items.Count == rows.Count) batch.Warning = warning;
                else if (batch.MissingTemperature(false))
                    batch.Warning = "仍未读取到 CPU 温度，请检查 CPU 硬件访问权限或本机兼容数据源。";
                else if (batch.MissingTemperature(true))
                    batch.Warning = "仍未读取到 GPU 温度，请检查显卡驱动或本机兼容数据源。";
                return batch;
            }

            public void Dispose() { embedded.Dispose(); }
        }

        private static List<SensorSample> ReadWmiSensors()
        {
            List<SensorSample> sensors = new List<SensorSample>();
            using (ManagementObjectSearcher searcher = Searcher("root\\LibreHardwareMonitor", "SELECT Name, SensorType, Value, Parent FROM Sensor"))
            using (ManagementObjectCollection objects = searcher.Get())
                foreach (ManagementObject item in objects)
                using (item)
                {
                    if (item["Value"] == null) continue;
                    string type = Text(item["SensorType"]), unit = SensorUnit(type);
                    if (unit == null) continue;
                    double value = Convert.ToDouble(item["Value"]);
                    if (Double.IsNaN(value) || Double.IsInfinity(value)) continue;
                    string name = Text(item["Name"]);
                    if (type == "Throughput" && name == "Connection Speed") unit = "bps";
                    sensors.Add(new SensorSample { Name = name, Type = type, Hardware = Text(item["Parent"]), Value = value, Unit = unit });
                    if (sensors.Count >= 256) break;
                }
            return sensors;
        }

        private static List<SensorSample> ReadHttpSensors()
        {
            const int maxBytes = 2 * 1024 * 1024;
            Stopwatch deadline = Stopwatch.StartNew();
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:8085/data.json");
            request.Method = "GET";
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = 800;
            request.ReadWriteTimeout = 800;
            request.KeepAlive = false;
            request.Credentials = null;
            request.MaximumResponseHeadersLength = 16;
            request.Accept = "application/json";
            string json;
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            {
                if (response.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException("本机传感器端点未返回 HTTP 200。");
                if (response.ContentLength > maxBytes) throw new InvalidOperationException("本机传感器响应超过 2 MB 限制。");
                using (Stream input = response.GetResponseStream())
                using (MemoryStream output = new MemoryStream())
                {
                    if (input == null) throw new InvalidOperationException("本机传感器响应为空。");
                    byte[] buffer = new byte[8192];
                    int count;
                    while (true)
                    {
                        int remaining = 800 - (int)deadline.ElapsedMilliseconds;
                        if (remaining <= 0) throw new TimeoutException("本机传感器读取超过 800 ms。");
                        if (input.CanTimeout) input.ReadTimeout = remaining;
                        count = input.Read(buffer, 0, buffer.Length);
                        if (count == 0) break;
                        if (output.Length + count > maxBytes) throw new InvalidOperationException("本机传感器响应超过 2 MB 限制。");
                        output.Write(buffer, 0, count);
                    }
                    json = Encoding.UTF8.GetString(output.ToArray());
                }
            }
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = maxBytes;
            serializer.RecursionLimit = 64;
            object tree = serializer.DeserializeObject(json.TrimStart('\uFEFF'));
            List<SensorSample> result = new List<SensorSample>();
            int visited = 0;
            WalkSensorTree(tree, "LibreHardwareMonitor", 0, ref visited, result);
            return result;
        }

        private static void WalkSensorTree(object node, string hardware, int depth, ref int visited, List<SensorSample> sensors)
        {
            if (depth > 32 || visited++ > 10000 || sensors.Count >= 256) return;
            IDictionary<string, object> entry = node as IDictionary<string, object>;
            if (entry == null) return;
            object nameObject, valueObject, childObject, typeObject, rawObject;
            entry.TryGetValue("Text", out nameObject);
            entry.TryGetValue("Value", out valueObject);
            entry.TryGetValue("Children", out childObject);
            entry.TryGetValue("Type", out typeObject);
            entry.TryGetValue("RawValue", out rawObject);
            string name = Text(nameObject).Trim(), valueText = Text(valueObject).Trim();
            SensorSample parsed = null;
            string rawType = Text(typeObject), rawUnit = SensorUnit(rawType);
            double rawValue;
            if (rawObject != null && rawUnit != null && Double.TryParse(Convert.ToString(rawObject, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out rawValue) && !Double.IsNaN(rawValue) && !Double.IsInfinity(rawValue))
            {
                if (rawType == "Throughput" && name == "Connection Speed") rawUnit = "bps";
                parsed = new SensorSample { Name = name, Type = rawType, Hardware = hardware, Value = rawValue, Unit = rawUnit };
            }
            if (parsed == null) parsed = ParseHttpSensor(name, valueText, hardware);
            if (parsed != null) sensors.Add(parsed);
            object[] children = childObject as object[];
            if (children == null) return;
            string nextHardware = String.IsNullOrEmpty(name) ? hardware : hardware + " / " + name;
            foreach (object child in children)
            {
                if (visited > 10000 || sensors.Count >= 256) break;
                WalkSensorTree(child, nextHardware, depth + 1, ref visited, sensors);
            }
        }

        private static SensorSample ParseHttpSensor(string name, string text, string hardware)
        {
            if (String.IsNullOrEmpty(name) || String.IsNullOrEmpty(text)) return null;
            Match match = Regex.Match(text, @"^\s*([+\-]?[\d\s\u00A0.,]+)\s*(°C|°F|RPM|W|V|%|MHz|GHz|A)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success) return null;
            string numeric = match.Groups[1].Value.Replace(" ", "").Replace("\u00A0", "").Trim();
            string unit = match.Groups[2].Value;
            int comma = numeric.LastIndexOf(','), dot = numeric.LastIndexOf('.');
            if (comma >= 0 && dot >= 0)
                numeric = comma > dot ? numeric.Replace(".", "").Replace(',', '.') : numeric.Replace(",", "");
            else if (comma >= 0)
            {
                // LHM generally uses one decimal place. Preserve localized decimal
                // commas while recognizing grouped integer fan/clock readings.
                bool integerGrouping = (unit.Equals("RPM", StringComparison.OrdinalIgnoreCase) || unit.Equals("MHz", StringComparison.OrdinalIgnoreCase)) && numeric.Length - comma - 1 == 3 && comma <= 3;
                numeric = integerGrouping ? numeric.Replace(",", "") : numeric.Replace(',', '.');
            }
            double value;
            if (!Double.TryParse(numeric, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || Double.IsNaN(value) || Double.IsInfinity(value)) return null;
            string normalized = unit.ToUpperInvariant(), type;
            if (normalized == "°C" || normalized == "°F")
            {
                type = "Temperature";
                if (normalized == "°F") value = (value - 32) * 5.0 / 9.0;
                unit = "°C";
            }
            else if (normalized == "RPM") { type = "Fan"; unit = "RPM"; }
            else if (normalized == "W") { type = "Power"; unit = "W"; }
            else if (normalized == "V") { type = "Voltage"; unit = "V"; }
            else if (normalized == "A") { type = "Current"; unit = "A"; }
            else if (normalized == "%") { type = "Load"; unit = "%"; }
            else if (normalized == "MHZ" || normalized == "GHZ")
            {
                type = "Clock";
                if (normalized == "GHZ") value *= 1000;
                unit = "MHz";
            }
            else return null;
            return new SensorSample { Name = name, Type = type, Hardware = hardware, Value = value, Unit = unit };
        }

        private static string SensorUnit(string type)
        {
            switch (type)
            {
                case "Temperature": return "°C";
                case "Fan": return "RPM";
                case "Power": return "W";
                case "Voltage": return "V";
                case "Clock": return "MHz";
                case "Load": case "Control": case "Level": return "%";
                case "Data": return "GB";
                case "SmallData": return "MB";
                case "Throughput": return "B/s";
                case "Current": return "A";
                case "Factor": return "";
                default: return null;
            }
        }

        private static SystemDetails CopySystem(SystemDetails source)
        {
            double uptime = GetTickCount64() / 1000.0;
            return new SystemDetails
            {
                MachineName = source.MachineName, OS = source.OS, CPU = source.CPU, GPU = source.GPU,
                Architecture = source.Architecture, LogicalCores = source.LogicalCores, UptimeSeconds = uptime,
                BootTime = source.BootTime ?? DateTime.Now.AddSeconds(-uptime).ToString("yyyy-MM-dd HH:mm:ss"),
                Battery = source.Battery, DiskHealth = source.DiskHealth, UpdatedAt = source.UpdatedAt,
                Startup = new List<StartupSample>(source.Startup)
            };
        }

        private static ManagementObjectSearcher Searcher(string scope, string query)
        {
            EnumerationOptions options = new EnumerationOptions();
            options.ReturnImmediately = false;
            options.Rewindable = false;
            options.Timeout = TimeSpan.FromSeconds(2);
            return new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(query), options);
        }

        private static List<string> QueryNames(string scope, string query, string property)
        {
            List<string> result = new List<string>();
            using (ManagementObjectSearcher searcher = Searcher(scope, query))
            using (ManagementObjectCollection objects = searcher.Get())
                foreach (ManagementObject item in objects)
                using (item)
                {
                    string name = Text(item[property]).Trim();
                    if (!String.IsNullOrEmpty(name) && !result.Contains(name)) result.Add(name);
                }
            return result;
        }

        private static string Text(object value) { return value == null ? String.Empty : Convert.ToString(value); }
        private static double Clamp(double value) { return Math.Max(0, Math.Min(100, value)); }
        private static ulong ToUInt64(NativeFileTime time) { return ((ulong)time.High << 32) | time.Low; }
        private static void Warn(List<string> warnings, string message) { if (!warnings.Contains(message)) warnings.Add(message); }
        private void Capability(string message) { Warn(_capabilityWarnings, message); }
        private static string ShortError(Exception ex)
        {
            ManagementException management = ex as ManagementException;
            if (management != null) return management.ErrorCode.ToString();
            return ex.GetType().Name + ": " + ex.Message.Replace("\r", " ").Replace("\n", " ");
        }

        public void Dispose()
        {
            Task cleanup;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _nativeProcesses.Dispose();
                if (_processNetworks != null) { _processNetworks.Dispose(); _processNetworks = null; }
                ReleaseSensorSources();
                cleanup = _sensorCleanup;
                if (_query != IntPtr.Zero) { PdhCloseQuery(_query); _query = IntPtr.Zero; }
            }
            // Normal shutdown closes the hardware library before the message loop exits.
            // A stuck driver read retains exclusive ownership until its continuation frees it.
            if (cleanup != null) cleanup.Wait(TimeSpan.FromSeconds(2));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeFileTime { public uint Low, High; }
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessorTimes
        {
            public long IdleTime, KernelTime, UserTime, DpcTime, InterruptTime;
            public uint InterruptCount;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            public uint Length, MemoryLoad;
            public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
        }
        [StructLayout(LayoutKind.Explicit)]
        private struct PdhValue
        {
            [FieldOffset(0)] public uint Status;
            [FieldOffset(8)] public double DoubleValue;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct PdhArrayItem { public IntPtr Name; public PdhValue Value; }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out NativeFileTime idle, out NativeFileTime kernel, out NativeFileTime user);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();
        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int informationClass, IntPtr information, int length, out int returnLength);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")]
        private static extern uint PdhOpenQuery(string source, UIntPtr userData, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")]
        private static extern uint PdhAddEnglishCounter(IntPtr query, string path, UIntPtr userData, out IntPtr counter);
        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")]
        private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhValue value);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhGetFormattedCounterArrayW")]
        private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr items);
        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);
    }
}
