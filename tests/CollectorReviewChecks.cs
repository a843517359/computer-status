using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;

namespace QingMonitor
{
    internal static class CollectorReviewChecks
    {
        static void Check(bool ok, string reason)
        { if (!ok) throw new InvalidOperationException(reason); }

        public static void Run()
        {
            Check(Math.Abs(TelemetryCollector.ProcessCpuPercent(90000, 2, 16) - 0.028125) < 0.0000001,
                "Sub-percent native CPU must preserve the fractional tick delta.");
            CheckNetworkValidity();
            CheckSensorSupplement();
            CheckSlowWorkers();
            using (var reader = new ProcessNetworkReader())
            {
                typeof(ProcessNetworkReader).GetField("retryAfterTick", BindingFlags.NonPublic | BindingFlags.Instance)
                    .SetValue(reader, long.MaxValue);
                Check(!reader.Read(new ForbiddenProcessEnumeration()).Available, "ETW backoff must bypass identity construction.");
            }
        }

        sealed class ForbiddenProcessEnumeration : List<ProcessSample>, IEnumerable<ProcessSample>
        {
            IEnumerator<ProcessSample> IEnumerable<ProcessSample>.GetEnumerator()
            { throw new InvalidOperationException("Retried ETW before its backoff expired."); }
        }

        static void CheckNetworkValidity()
        {
            var sample = new Snapshot();
            var item = new NetworkSample { IsUp = true, CountersAvailable = true, ReceivedTotal = 32, SentTotal = 40 };
            sample.Networks.Add(item);
            TelemetryCollector.SetNetworkTotals(sample, false);
            Check(!sample.NetworkReceiveAvailable && !sample.NetworkSendAvailable, "A new interface needs its own baseline.");
            TelemetryCollector.ApplyNetworkDelta(item, 32, 40, 2);
            TelemetryCollector.SetNetworkTotals(sample, false);
            Check(sample.RatesWarmedUp && sample.NetworkReceiveBytes == 0 && sample.NetworkSendBytes == 0, "Comparable zero deltas are valid rates.");
            TelemetryCollector.ApplyNetworkDelta(item, 35, 20, 2);
            TelemetryCollector.SetNetworkTotals(sample, false);
            Check(!sample.NetworkReceiveAvailable && sample.NetworkSendAvailable && sample.NetworkSendBytes == 10, "Reset of receive must preserve the independent send direction.");
            sample.Networks.Add(new NetworkSample { IsUp = true, Type = "Loopback" });
            TelemetryCollector.SetNetworkTotals(sample, false);
            Check(sample.NetworkSendAvailable, "Unavailable loopback is excluded from totals.");
            sample.Networks.Add(new NetworkSample { IsUp = true, Type = "Ethernet" });
            TelemetryCollector.SetNetworkTotals(sample, false);
            Check(!sample.NetworkSendAvailable, "An active unmeasured adapter makes the total incomplete.");
            var gap = new NetworkSample { CountersAvailable = true, ReceivedTotal = 100, SentTotal = 100 };
            TelemetryCollector.ApplyNetworkDelta(gap, 32, 40, 61);
            Check(!gap.ReceiveAvailable && !gap.SendAvailable, "Resume after a long gap must rebaseline.");
        }

        static SensorSample Temperature(string hardware, double value)
        { return new SensorSample { Hardware = hardware, Name = "Core", Unit = "°C", Type = "Temperature", Value = value }; }

        static void CheckSensorSupplement()
        {
            var batch = new TelemetryCollector.SensorBatch();
            batch.Merge(new List<SensorSample> { Temperature("GPU", 50) }, "embedded");
            int queries = 0;
            var external = new TelemetryCollector.CompatibleSensors("test", delegate
            {
                queries++;
                return new List<SensorSample> { Temperature("CPU", 60), Temperature("GPU", 57) };
            });
            external.Supplement(batch);
            Check(batch.Items.Count == 2 && batch.Items[0].Value == 50 && batch.Items[1].Value == 60, "Supplement missing CPU without duplicating or replacing native GPU.");
            var observed = batch.Items[1].ObservedAt;
            var cached = new TelemetryCollector.SensorBatch();
            cached.Merge(new List<SensorSample> { Temperature("GPU", 52) }, "embedded");
            external.Supplement(cached);
            Check(observed.HasValue && queries == 1 && cached.Items[1].ObservedAt == observed && cached.Items[1].Source == "test",
                "Reusing a compatibility read must preserve its timestamp and source.");
            var at = DateTime.Now;
            batch.Items[0].ObservedAt = at.AddSeconds(-26);
            batch.Items[1].ObservedAt = at;
            var fresh = new Snapshot { Time = at };
            TelemetryCollector.ApplySensorCache(fresh, batch, true);
            Check(fresh.Sensors.Count == 1 && fresh.Sensors[0].Value == 60 && !string.IsNullOrEmpty(fresh.SensorStatus),
                "A stuck source must age out individually without hiding a fresh group.");
            var backwards = new Snapshot { Time = at.AddHours(-1) };
            TelemetryCollector.ApplySensorCache(backwards, batch, true);
            Check(backwards.Sensors.Count == 0 && !string.IsNullOrEmpty(backwards.SensorStatus), "Wall-clock rollback must invalidate future sensor readings.");
        }

        static void CheckSlowWorkers()
        {
            using (var entered = new CountdownEvent(2))
            using (var release = new ManualResetEvent(false))
            using (var finished = new CountdownEvent(2))
            using (var collector = new TelemetryCollector(delegate(SystemDetails d)
            {
                entered.Signal();
                try { if (!release.WaitOne(5000)) throw new TimeoutException(); d.CPU = "fixture CPU"; }
                finally { finished.Signal(); }
            }, delegate
            {
                entered.Signal();
                try
                {
                    if (!release.WaitOne(5000)) throw new TimeoutException();
                    var s = new TelemetryCollector.SensorBatch();
                    s.Items.Add(Temperature("CPU", 96));
                    return s;
                }
                finally { finished.Signal(); }
            }))
            {
                try
                {
                    collector.Collect(true);
                    Check(entered.Wait(3000) && !finished.IsSet, "Slow health and sensor reads must run independently of fast sampling.");
                    Snapshot s = collector.Collect(true);
                    Check(!finished.IsSet && s.MemoryReadingAvailable && s.ProcessCount > 0 && s.Sensors.Count == 0, "Busy slow workers must not delay the next fast sample.");
                    collector.Collect(false);
                }
                finally { release.Set(); finished.Wait(5000); }
                Check(collector.WaitForSlowSources(), "Explicit diagnostic wait failed.");
                Snapshot after = collector.Collect(false);
                Check(after.System.CPU == "fixture CPU" && after.System.UpdatedAt.HasValue && after.Sensors.Count == 0, "Disabled in-flight readings must never repopulate the public cache.");
            }
        }
    }
}
