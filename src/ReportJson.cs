using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;

namespace QingMonitor
{
    internal static class ReportJson
    {
        internal static string Build(Snapshot snapshot, IEnumerable<Snapshot> trend, IEnumerable<HealthEvent> events)
        {
            var recent = trend.Select(x => new {
                time = x.Time.ToString("o"),
                cpu = x.CpuAvailable ? x.CpuPercent : (double?)null,
                memory = x.MemoryReadingAvailable ? x.MemoryPercent : (double?)null,
                download = x.NetworkReceiveAvailable ? x.NetworkReceiveBytes : (double?)null,
                upload = x.NetworkSendAvailable ? x.NetworkSendBytes : (double?)null
            });
            return Serialize(new { version = Program.VersionLabel, capturedAt = snapshot.Time.ToString("o"), snapshot, events, recentTrend = recent });
        }

        internal static string Serialize(object value)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
            serializer.RegisterConverters(new[] { new ReadingConverter() });
            return serializer.Serialize(value);
        }

        // Keep the established field names and availability flags. Null describes
        // missing readings in both reports and command-line diagnostic snapshots.
        sealed class ReadingConverter : JavaScriptConverter
        {
            public override IEnumerable<Type> SupportedTypes { get { return new[] { typeof(Snapshot), typeof(NetworkSample), typeof(ProcessSample) }; } }
            public override object Deserialize(IDictionary<string, object> values, Type type, JavaScriptSerializer serializer)
            {
                throw new NotSupportedException();
            }
            public override IDictionary<string, object> Serialize(object value, JavaScriptSerializer serializer)
            {
                var fields = new Dictionary<string, object>();
                Type type = value.GetType();
                foreach (var field in type.GetFields()) fields[field.Name] = field.GetValue(value);
                foreach (var property in type.GetProperties()) fields[property.Name] = property.GetValue(value, null);
                var snapshot = value as Snapshot;
                var network = value as NetworkSample;
                var process = value as ProcessSample;
                if (snapshot != null)
                {
                    if (!snapshot.CpuAvailable) fields["CpuPercent"] = null;
                    if (!snapshot.MemoryReadingAvailable) fields["MemoryPercent"] = fields["MemoryUsed"] = fields["MemoryTotal"] = fields["MemoryAvailable"] = null;
                    if (!snapshot.NetworkReceiveAvailable) fields["NetworkReceiveBytes"] = null;
                    if (!snapshot.NetworkSendAvailable) fields["NetworkSendBytes"] = null;
                    if (!snapshot.DiskReadAvailable) fields["DiskReadBytes"] = null;
                    if (!snapshot.DiskWriteAvailable) fields["DiskWriteBytes"] = null;
                    if (!snapshot.AppCpuAvailable) fields["AppCpuPercent"] = null;
                    if (!snapshot.AppMemoryAvailable) fields["AppMemoryBytes"] = null;
                }
                else if (network != null)
                {
                    if (!network.CountersAvailable) fields["ReceivedTotal"] = fields["SentTotal"] = null;
                    if (!network.ReceiveAvailable) fields["ReceiveBytes"] = null;
                    if (!network.SendAvailable) fields["SendBytes"] = null;
                }
                else if (process != null)
                {
                    if (!process.CpuAvailable) fields["CpuPercent"] = null;
                    if (!process.MemoryAvailable) fields["MemoryBytes"] = null;
                    if (!process.ThreadsAvailable) fields["Threads"] = null;
                }
                return fields;
            }
        }
    }
}
