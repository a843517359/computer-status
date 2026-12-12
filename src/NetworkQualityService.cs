using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace QingMonitor
{
    internal sealed class NetworkQualityOptions
    {
        public string Adapter = "", Target = "";
        public bool CheckGateway, CheckTarget;

        internal static bool ValidTarget(string host)
        {
            if (String.IsNullOrWhiteSpace(host) || host.Length > 253 || host.Any(Char.IsWhiteSpace)) return false;
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip))
                return !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any) && !ip.Equals(IPAddress.Broadcast) && !ip.IsIPv6Multicast;
            return Uri.CheckHostName(host) == UriHostNameType.Dns;
        }
    }

    internal sealed class ConnectionIncident
    {
        public long Start, Restored;
        public string Kind;
        // An interrupted observation, including an app restart, is not a confirmed recovery.
        internal bool Active;
    }

    internal sealed class QualityHistory
    {
        public NetworkQualityOptions Options = new NetworkQualityOptions();
        public long Day;
        public long? Received, Sent;
        public List<ConnectionIncident> Events = new List<ConnectionIncident>();
    }

    internal sealed class ConnectionWatch
    {
        readonly int threshold;
        readonly Action<ConnectionIncident> changed;
        int failures;
        long firstMiss;
        ConnectionIncident open;
        bool previouslyUp;

        internal ConnectionWatch(int threshold, Action<ConnectionIncident> changed)
        { this.threshold = threshold; this.changed = changed; }

        internal void Observe(bool ok, DateTime time, string name)
        {
            if (ok)
            {
                failures = 0;
                previouslyUp = true;
                if (open == null) return;
                open.Restored = time.Ticks;
                open.Active = false;
                changed(open);
                open = null;
            }
            else if (previouslyUp && open == null)
            {
                if (failures++ == 0) firstMiss = time.Ticks;
                if (failures < threshold) return;
                open = new ConnectionIncident { Kind = name, Start = firstMiss, Active = true };
                changed(open);
            }
        }

        internal void Reset()
        {
            previouslyUp = false;
            failures = 0;
            if (open != null) open.Active = false;
            open = null;
        }

        internal void Unknown() { failures = 0; }
    }

    // Network I/O happens only on the worker. All state transitions and UI reads
    // happen on the form thread. No catch-up pings are sent after a sampling gap.
    internal sealed class QualityProbe
    {
        internal sealed class Result
        {
            internal long? Latency;
            internal string Error;
        }

        readonly string failureName;
        readonly ConnectionWatch watch;
        readonly Queue<long?> replies = new Queue<long?>();
        Task<Result> pending;
        CancellationTokenSource cancellation;
        DateTime started;
        string endpoint;
        internal string Status { get; private set; }
        internal int Count { get { return replies.Count; } }
        internal long? Current { get; private set; }
        internal double? Average { get { return replies.Average(x => (double?)x); } }
        internal double? Loss { get { return Count > 0 ? (double?)(100.0 * replies.Count(x => !x.HasValue) / Count) : null; } }
        internal double? Jitter
        {
            get
            {
                long? last = null;
                double sum = 0;
                int pairs = 0;
                foreach (long? value in replies)
                {
                    if (value.HasValue && last.HasValue) { sum += Math.Abs(value.Value - last.Value); pairs++; }
                    last = value;
                }
                return pairs > 0 ? (double?)(sum / pairs) : null;
            }
        }

        internal QualityProbe(string name, Action<ConnectionIncident> changed)
        {
            failureName = name;
            watch = new ConnectionWatch(3, changed);
            Status = "未启用";
        }

        internal void Reset(string status)
        {
            if (cancellation != null) { cancellation.Cancel(); cancellation.Dispose(); cancellation = null; }
            pending = null;
            endpoint = null;
            started = DateTime.MinValue;
            watch.Reset();
            replies.Clear();
            Current = null;
            Status = status;
        }

        internal void Sample(string host, DateTime now)
        {
            if (host != endpoint) { Reset("采样中"); endpoint = host; }
            if (pending != null)
            {
                if (!pending.IsCompleted)
                {
                    if ((now - started).TotalSeconds > 15) { Current = null; Status = "等待解析"; }
                    return;
                }
                if ((now - started).TotalSeconds > 30) Reset("结果过期");
                else
                {
                    Record(pending.Result, started);
                    cancellation.Dispose();
                    cancellation = null;
                    pending = null;
                }
            }
            if ((now - started).TotalSeconds < 5) return;
            started = now;
            cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            pending = Task.Run(() => Send(host, token));
        }

        internal void Record(Result result, DateTime time)
        {
            Current = result.Latency;
            if (result.Error != null) { Status = result.Error; watch.Reset(); return; }
            Status = Current.HasValue ? "已响应" : "未响应";
            replies.Enqueue(Current);
            if (replies.Count > 30) replies.Dequeue();
            watch.Observe(Current.HasValue, time, failureName);
        }

        static Result Send(string host, CancellationToken token)
        {
            try
            {
                if (token.IsCancellationRequested) return new Result { Error = "已停止" };
                IPAddress address;
                if (!IPAddress.TryParse(host, out address))
                {
                    var addresses = Dns.GetHostAddresses(host);
                    address = addresses.FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork) ?? addresses.FirstOrDefault();
                }
                if (address == null || !NetworkQualityOptions.ValidTarget(address.ToString())) return new Result { Error = "地址不可用" };
                if (token.IsCancellationRequested) return new Result { Error = "已停止" };
                using (var ping = new Ping())
                {
                    PingReply reply = ping.Send(address, 1500);
                    return new Result { Latency = reply.Status == IPStatus.Success ? (long?)reply.RoundtripTime : null };
                }
            }
            catch (SocketException) { return new Result { Error = "解析失败" }; }
            catch (Exception) { return new Result { Error = "探测不可用" }; }
        }
    }

    internal sealed class NetworkQualityService : IDisposable
    {
        readonly string file;
        readonly ConnectionWatch link;
        readonly QualityHistory stored;
        internal readonly QualityProbe Gateway, Target;
        internal readonly List<ConnectionIncident> Events;
        internal NetworkQualityOptions Options { get { return stored.Options; } }
        internal NetworkSample Adapter { get; private set; }
        internal List<NetworkSample> Adapters { get; private set; }
        internal string LinkStatus { get; private set; }
        internal bool Paused { get; private set; }
        internal bool Remember { get; private set; }
        internal string SaveError { get; private set; }
        internal long? Received { get; private set; }
        internal long? Sent { get; private set; }
        DateTime lastTime, lastSave;
        NetworkSample previous;
        string routedAdapter;
        Task<string> writer;
        bool dirty, disposed, readOnly;

        internal NetworkQualityService() : this(AppPaths.Data) { }
        internal NetworkQualityService(string directory)
        {
            file = Path.Combine(directory, "network-quality.json");
            stored = Load();
            if (stored.Day == DateTime.Today.Ticks) { Received = stored.Received; Sent = stored.Sent; }
            Events = new List<ConnectionIncident>(stored.Events);
            Adapters = new List<NetworkSample>();
            LinkStatus = "等待采样";
            link = new ConnectionWatch(2, Changed);
            Gateway = new QualityProbe("网关无响应", Changed);
            Target = new QualityProbe("自定义目标无响应", Changed);
        }

        QualityHistory Load()
        {
            try
            {
                if (!File.Exists(file)) return new QualityHistory();
                if (new FileInfo(file).Length > 512 * 1024) throw new InvalidDataException();
                var state = new JavaScriptSerializer().Deserialize<QualityHistory>(File.ReadAllText(file));
                if (state == null || state.Options == null || state.Events == null) throw new InvalidDataException();
                if (!NetworkQualityOptions.ValidTarget(state.Options.Target)) state.Options.CheckTarget = false;
                Trim(state.Events, DateTime.Today);
                return state;
            }
            catch (Exception)
            {
                readOnly = true;
                SaveError = "网络记录读取失败，本次设置和统计仅在内存中生效";
                return new QualityHistory();
            }
        }

        internal static NetworkSample SelectAdapter(IEnumerable<NetworkSample> list, string pinned, string lastId)
        {
            if (!String.IsNullOrEmpty(pinned)) return list.FirstOrDefault(x => x.InterfaceId == pinned);
            return list.OrderByDescending(x => x.IsUp)
                .ThenByDescending(x => !String.IsNullOrEmpty(x.Gateway))
                .ThenByDescending(x => x.InterfaceId == lastId)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }

        internal void Apply(NetworkQualityOptions options)
        {
            if (options.CheckTarget && !NetworkQualityOptions.ValidTarget(options.Target))
                throw new ArgumentException("请填写单个 IP 地址或主机名。");
            if (Options.Adapter != options.Adapter)
            {
                ResetTracking();
                Adapter = SelectAdapter(Adapters, options.Adapter, null);
                LinkStatus = "等待采样";
            }
            if (Options.CheckGateway != options.CheckGateway) Gateway.Reset(options.CheckGateway ? "等待采样" : "未启用");
            if (Options.CheckTarget != options.CheckTarget || Options.Target != options.Target)
                Target.Reset(options.CheckTarget ? "等待采样" : "未启用");
            stored.Options = options;
            dirty = true;
            Save(true);
        }

        internal void OnSample(Snapshot sample, bool keepHistory = true)
        {
            if (disposed || sample == null || sample.Time == DateTime.MinValue) return;
            Paused = false;
            if (Remember != keepHistory) { Remember = keepHistory; ResetTracking(); }
            DateTime now = sample.Time;
            double elapsed = (now - lastTime).TotalSeconds;
            if (elapsed <= 0 || elapsed > 30 || sample.CpuWarmingUp) ResetTracking();
            if (stored.Day != now.Date.Ticks && Remember)
            {
                stored.Day = now.Date.Ticks;
                stored.Received = stored.Sent = null;
                Trim(stored.Events, now);
                dirty = true;
            }
            if ((lastTime == DateTime.MinValue ? DateTime.Today : lastTime.Date) != now.Date)
            {
                Received = Sent = null;
                Trim(Events, now);
            }

            Adapters = (sample.Networks ?? new List<NetworkSample>())
                .Where(x => x != null && !String.IsNullOrEmpty(x.InterfaceId) && x.Type != "Loopback" && x.Type != "Tunnel")
                .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            string lastId = Adapter == null ? null : Adapter.InterfaceId;
            Adapter = SelectAdapter(Adapters, Options.Adapter, lastId);
            bool automatic = String.IsNullOrEmpty(Options.Adapter);
            if (automatic)
            {
                // A host-only virtual switch can stay up after the cable is pulled.
                // Follow an alternate gateway if one exists; otherwise keep watching
                // the former routed adapter, even while it is absent.
                if (Adapter != null && Adapter.IsUp && !String.IsNullOrEmpty(Adapter.Gateway))
                    routedAdapter = Adapter.InterfaceId;
                else if (routedAdapter != null)
                    Adapter = Adapters.FirstOrDefault(x => x.InterfaceId == routedAdapter);
            }

            bool connected = Adapter != null && Adapter.IsUp;
            if ((!sample.NetworkListComplete && !connected) || (Adapter != null && Adapter.LinkUnknown))
            {
                LinkStatus = "网卡状态未知";
                link.Unknown();
            }
            else
            {
                LinkStatus = connected ? "网卡已连接" : Adapter == null ? "监控网卡不可用" : "网卡已断开";
                link.Observe(connected, now, automatic ? "网络连接断开" : "选定网卡断开");
            }
            if (connected && previous != null && Adapter.InterfaceId == previous.InterfaceId && Adapter.CountersAvailable && previous.CountersAvailable)
            {
                // One adapter only. Never add a virtual/VPN counter to its underlying physical interface.
                double share = now.Date == lastTime.Date ? 1 : now.TimeOfDay.TotalSeconds / elapsed;
                long? down = Difference(Adapter.ReceivedTotal, previous.ReceivedTotal, share);
                long? up = Difference(Adapter.SentTotal, previous.SentTotal, share);
                Received = Add(Received, down);
                Sent = Add(Sent, up);
                if (Remember)
                {
                    long? received = Add(stored.Received, down), sent = Add(stored.Sent, up);
                    dirty |= received != stored.Received || sent != stored.Sent;
                    stored.Received = received;
                    stored.Sent = sent;
                }
            }
            previous = connected ? Adapter : null;
            lastTime = now;
            if (!connected || lastId != Adapter.InterfaceId) ResetProbes();
            if (connected && Options.CheckGateway)
            {
                if (String.IsNullOrEmpty(Adapter.Gateway)) Gateway.Reset("无网关");
                else Gateway.Sample(Adapter.Gateway, now);
            }
            if (connected && Options.CheckTarget) Target.Sample(Options.Target, now);
            Save(false);
        }

        static long? Difference(long value, long start, double share)
        {
            if (start < 0 || value < start || share <= 0) return null;
            return share >= 1 ? value - start : (long?)Math.Round((value - start) * share);
        }

        static long? Add(long? current, long? amount)
        {
            long total = current.GetValueOrDefault();
            return amount.HasValue && total <= long.MaxValue - amount.Value ? total + amount.Value : current;
        }

        internal string Daily
        {
            get { return "今日下载 " + Theme.Bytes(Received ?? double.NaN) + "    上传 " + Theme.Bytes(Sent ?? double.NaN); }
        }

        internal string Summary
        {
            get
            {
                if (Paused) return "已暂停 · " + Daily;
                string text = Daily;
                if (Options.CheckGateway) text += "    网关 " + Latency(Gateway);
                if (Options.CheckTarget) text += "    目标 " + Latency(Target);
                return text;
            }
        }

        static string Latency(QualityProbe probe)
        { return probe.Current.HasValue ? probe.Current + " ms" : probe.Status; }

        static void Trim(List<ConnectionIncident> events, DateTime time)
        {
            long oldest = time.Date.AddDays(-6).Ticks;
            events.RemoveAll(x => x == null || x.Start < oldest || x.Start > DateTime.MaxValue.Ticks ||
                x.Restored > DateTime.MaxValue.Ticks || x.Restored < 0);
            if (events.Count > 100) events.RemoveRange(0, events.Count - 100);
        }

        void Changed(ConnectionIncident item)
        {
            if (item.Active)
            {
                Events.Add(item);
                Trim(Events, new DateTime(item.Start));
                if (Remember) { stored.Events.Add(item); Trim(stored.Events, new DateTime(item.Start)); }
            }
            if (Remember) dirty = true;
        }

        void ResetProbes()
        {
            Gateway.Reset(Options.CheckGateway ? "等待连接" : "未启用");
            Target.Reset(Options.CheckTarget ? "等待连接" : "未启用");
        }

        void ResetTracking()
        {
            previous = null;
            routedAdapter = null;
            link.Reset();
            ResetProbes();
        }

        internal void Pause()
        {
            Paused = true;
            ResetTracking();
            Save(true);
        }

        void Save(bool force)
        {
            if (readOnly) return;
            if (writer != null && (writer.IsCompleted || disposed))
            {
                SaveError = writer.Result;
                if (SaveError != null) dirty = true;
                writer = null;
            }
            DateTime now = DateTime.UtcNow;
            if (!dirty || (!force && (now - lastSave).Duration().TotalSeconds < 60)) return;
            string json = new JavaScriptSerializer().Serialize(stored);
            writer = writer == null ? Task.Run(() => Write(file, json)) :
                writer.ContinueWith(_ => Write(file, json), TaskScheduler.Default);
            lastSave = now;
            dirty = false;
        }

        static string Write(string path, string content)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(temp, content, Encoding.UTF8);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                return null;
            }
            catch (Exception)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                return "网络记录未保存，请检查数据目录权限或磁盘空间";
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Pause();
            if (writer != null) SaveError = writer.Result;
        }
    }
}
