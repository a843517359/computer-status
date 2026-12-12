using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace QingMonitor
{
    internal static class NetworkQualityChecks
    {
        static void Check(bool ok, string message)
        { if (!ok) throw new InvalidOperationException(message); }

        static NetworkSample Port(string id, long bytes, bool up = true)
        {
            return new NetworkSample { InterfaceId = id, Name = id, Type = "Ethernet", IsUp = up, CountersAvailable = true,
                ReceivedTotal = bytes, SentTotal = bytes * 2, Gateway = id == "LAN" ? "192.0.2.1" : null };
        }

        static Snapshot Frame(DateTime time, params NetworkSample[] adapters)
        { return new Snapshot { Time = time, Networks = adapters.ToList(), NetworkListComplete = true }; }

        static void MissingInterfaces(string directory)
        {
            foreach (string pinned in new[] { "", "LAN" })
            using (var service = new NetworkQualityService(directory + "-" + pinned))
            {
                var at = DateTime.Today;
                if (pinned.Length != 0) service.Apply(new NetworkQualityOptions { Adapter = pinned });
                service.OnSample(Frame(at, Port("LAN", 1), Port("Virtual", 500)), false);
                var unknown = Port("LAN", 1, false);
                unknown.LinkUnknown = true;
                service.OnSample(Frame(at.AddMilliseconds(500), unknown), false);
                service.OnSample(Frame(at.AddMilliseconds(1000), unknown), false);
                Check(service.Events.Count == 0 && service.LinkStatus.Contains("未知"), "Unknown link state became an outage.");
                for (int i = 1; i <= 3; i++) service.OnSample(new Snapshot { Time = at.AddSeconds(i * 2) }, false);
                Check(service.Events.Count == 0 && service.LinkStatus.Contains("未知"), "Enumeration failure became an outage.");
                service.OnSample(Frame(at.AddSeconds(8), Port("Virtual", 600)), false);
                service.OnSample(Frame(at.AddSeconds(10)), false);
                Check(service.Events.Count == 1 && service.Events[0].Active && service.Events[0].Start == at.AddSeconds(8).Ticks,
                    "An unplugged adapter was hidden by a virtual switch or an empty inventory.");
                service.OnSample(Frame(at.AddSeconds(12), Port("LAN", 750)), false);
                Check(service.Events[0].Restored == at.AddSeconds(12).Ticks && !service.Received.HasValue,
                    "Adapter reattachment must restore connectivity with a fresh counter baseline.");
            }
        }

        static void ProbeMetrics()
        {
            DateTime at = DateTime.Today;
            foreach (string valid in new[] { "example.org", "192.0.2.8", "2001:db8::3" })
                Check(NetworkQualityOptions.ValidTarget(valid), "Valid target rejected.");
            foreach (string invalid in new[] { "", "0.0.0.0", "::", "a b", "https://example.org/path", "example.org:443" })
                Check(!NetworkQualityOptions.ValidTarget(invalid), "Unexpected string accepted as a probe target.");

            var events = new List<ConnectionIncident>();
            var probe = new QualityProbe("test", e => { if (e.Active) events.Add(e); });
            Action<long?> record = value => { at = at.AddSeconds(6); probe.Record(new QualityProbe.Result { Latency = value }, at); };
            record(null); record(null); record(null);
            Check(events.Count == 0 && probe.Loss == 100, "A target blocking all ICMP must not create repeated outages.");
            probe.Reset("test");
            record(0); record(4); record(10); record(null);
            Check(probe.Average > 4.6 && probe.Average < 4.7 && probe.Jitter == 5 && probe.Loss == 25 && probe.Current == null,
                "Counts, zero RTT, jitter or packet loss are inaccurate.");
            long firstMiss = at.Ticks;
            record(null); record(null);
            Check(events.Count == 1 && events[0].Active && events[0].Start == firstMiss, "Unresponsive target was not recorded once.");
            record(2);
            Check(!events[0].Active && events[0].Restored == at.Ticks, "Recovery timestamp missing.");
            probe.Record(new QualityProbe.Result { Error = "解析失败" }, at);
            Check(probe.Count == 7 && probe.Current == null && probe.Status == "解析失败", "DNS failure counted as packet loss.");
            for (int i = 0; i < 31; i++) record(5);
            Check(probe.Count == 30 && probe.Jitter == 0 && probe.Loss == 0, "Probe history did not roll over.");
        }

        internal static void Run()
        {
            ProbeMetrics();
            string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "network-fixture-" + Guid.NewGuid().ToString("N"));
            MissingInterfaces(directory);
            DateTime t = DateTime.Today;
            using (var service = new NetworkQualityService(directory))
            {
                Check(!service.Options.CheckGateway && !service.Options.CheckTarget, "Unrequested active network probes.");
                service.OnSample(Frame(t.AddSeconds(-1), Port("LAN", 10), Port("Bridge", 200)));
                Check(service.Adapter.Name == "LAN" && !service.Received.HasValue, "Wrong adapter, or invented a baseline.");
                service.OnSample(Frame(t.AddSeconds(1), Port("Bridge", 14000), Port("LAN", 30)));
                Check(service.Received == 10 && service.Sent == 20, "Midnight split or bridge deduplication failed.");
                service.OnSample(Frame(t.AddSeconds(3), Port("LAN", 12)));
                service.OnSample(Frame(t.AddSeconds(5), Port("LAN", 20)));
                Check(service.Received == 18, "Counter reset inflated daily bytes.");
                service.OnSample(Frame(t.AddSeconds(7), Port("LAN", 21, false)));
                service.Pause();
                service.OnSample(Frame(t.AddSeconds(9), Port("LAN", 200, false)));
                service.OnSample(Frame(t.AddSeconds(12), Port("LAN", 201)));
                Check(service.Events.Count == 0 && service.Received == 18, "Pause was counted as disconnection or usage.");
                service.OnSample(Frame(t.AddSeconds(14), Port("LAN", 202, false)));
                service.OnSample(Frame(t.AddSeconds(16), Port("LAN", 202, false)));
                service.OnSample(Frame(t.AddSeconds(20), Port("LAN", 212)));
                Check(service.Events.Count == 1 && service.Events[0].Start == t.AddSeconds(14).Ticks &&
                    service.Events[0].Restored == t.AddSeconds(20).Ticks, "Disconnect and resume times lost.");
                service.OnSample(Frame(t.AddSeconds(120), Port("LAN", 1212)));
                Check(service.Received == 18, "Suspended interval counted as continuous traffic.");
                service.Apply(new NetworkQualityOptions { Adapter = "Bridge" });
                service.OnSample(Frame(t.AddSeconds(122), Port("LAN", 1234)));
                Check(service.Adapter == null && service.Received == 18, "Missing selected adapter fell back to an unrelated card.");
                service.OnSample(Frame(t.AddSeconds(124), Port("Bridge", 3200)), false);
                service.OnSample(Frame(t.AddSeconds(126), Port("Bridge", 3220)), false);
                Check(service.Received == 38 && service.Sent == 76, "Current session totals should work without recording.");
                using (var dialog = new NetworkQualityDialog(service))
                {
                    dialog.Show();
                    Application.DoEvents();
                    Check(dialog.Controls.Count != 0 && dialog.Visible, "Quality dialog failed to open.");
                    dialog.Close();
                }
            }
            using (var loaded = new NetworkQualityService(directory))
                Check(loaded.Received == 18 && loaded.Sent == 36 && loaded.Events.Count == 1 && loaded.Options.Adapter == "Bridge",
                    "History-off traffic was persisted, or saved network state failed to load.");
        }
    }
}
