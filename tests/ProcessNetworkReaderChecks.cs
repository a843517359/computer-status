using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace QingMonitor
{
    public static class ProcessNetworkReaderChecks
    {
        static readonly BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

        public static void Run()
        {
            Check(ProcessNetworkReader.NativeLayoutValid(), "ETW native structures must match the x64 Windows SDK ABI.");
            CheckDecoder();
            CheckLifecycle();
            CheckIdentityAndIntervals();
        }

        static void CheckDecoder()
        {
            IntPtr payload = Marshal.AllocHGlobal(64);
            try
            {
                foreach (Guid provider in new[] { ProcessNetworkReader.TcpProvider, ProcessNetworkReader.UdpProvider })
                foreach (byte opcode in new byte[] { 10, 11, 26, 27 })
                {
                    FillPayload(payload, 1984, 4096, opcode >= 26);
                    int pid; uint bytes; bool receive;
                    Check(ProcessNetworkReader.TryDecodePacket(provider, 2, opcode, payload, 64, out pid, out bytes, out receive), "Known IPv4/IPv6 TCP/UDP data events must decode.");
                    Check(pid == 1984 && bytes == 4096 && receive == (opcode == 11 || opcode == 27), "PID, size or direction was decoded incorrectly.");
                    Check(!ProcessNetworkReader.TryDecodePacket(provider, 0, opcode, payload, 64, out pid, out bytes, out receive), "Unknown legacy event layouts must not be misattributed.");
                    Check(!ProcessNetworkReader.TryDecodePacket(provider, 2, opcode, payload, 7, out pid, out bytes, out receive), "Truncated network payload must be rejected.");
                }
                int ignoredPid; uint ignoredBytes; bool ignoredDirection;
                FillPayload(payload, 1984, 4096, false);
                Check(!ProcessNetworkReader.TryDecodePacket(Guid.Empty, 2, 10, payload, 64, out ignoredPid, out ignoredBytes, out ignoredDirection), "Unrelated providers must be ignored.");
                foreach (byte opcode in new byte[] { 12, 14, 18, 20, 30, 34 })
                    Check(!ProcessNetworkReader.TryDecodePacket(ProcessNetworkReader.TcpProvider, 2, opcode, payload, 64, out ignoredPid, out ignoredBytes, out ignoredDirection), "Connection, retransmit, copy and ACK events must not double-count data.");
                Marshal.WriteByte(payload, 8, 127);
                Check(!ProcessNetworkReader.TryDecodePacket(ProcessNetworkReader.TcpProvider, 2, 10, payload, 64, out ignoredPid, out ignoredBytes, out ignoredDirection), "IPv4 127/8 destination must be excluded.");
                FillPayload(payload, 1984, 4096, false); Marshal.WriteByte(payload, 12, 127);
                Check(!ProcessNetworkReader.TryDecodePacket(ProcessNetworkReader.UdpProvider, 2, 11, payload, 64, out ignoredPid, out ignoredBytes, out ignoredDirection), "IPv4 loopback source must be excluded.");
                FillPayload(payload, 1984, 4096, true);
                for (int i = 8; i < 24; i++) Marshal.WriteByte(payload, i, 0);
                Marshal.WriteByte(payload, 23, 1);
                Check(!ProcessNetworkReader.TryDecodePacket(ProcessNetworkReader.TcpProvider, 2, 26, payload, 64, out ignoredPid, out ignoredBytes, out ignoredDirection), "IPv6 ::1 must be excluded.");
                Marshal.WriteByte(payload, 23, 9); Marshal.WriteByte(payload, 18, 255); Marshal.WriteByte(payload, 19, 255); Marshal.WriteByte(payload, 20, 127);
                Check(!ProcessNetworkReader.TryDecodePacket(ProcessNetworkReader.UdpProvider, 2, 27, payload, 64, out ignoredPid, out ignoredBytes, out ignoredDirection), "IPv4-mapped IPv6 loopback must be excluded.");
                FillPayload(payload, 0, 4096, false);
                Check(!ProcessNetworkReader.TryDecodePacket(ProcessNetworkReader.TcpProvider, 2, 10, payload, 64, out ignoredPid, out ignoredBytes, out ignoredDirection), "PID zero must not appear in process network rankings.");
                FillPayload(payload, 1984, 0, false);
                Check(!ProcessNetworkReader.TryDecodePacket(ProcessNetworkReader.TcpProvider, 2, 10, payload, 64, out ignoredPid, out ignoredBytes, out ignoredDirection), "Zero-sized data events must not create activity rows.");
            }
            finally { Marshal.FreeHGlobal(payload); }
        }

        static void CheckLifecycle()
        {
            var reader = new ProcessNetworkReader();
            Check((long)Get(reader, "sessionHandle") == 0 && Get(reader, "worker") == null, "Constructing a reader must not open a trace or worker thread.");
            reader.Dispose(); reader.Dispose();
            ProcessNetworkReadResult closed = reader.Read(new List<ProcessSample>());
            Check(!closed.Available && !closed.WarmedUp && closed.Samples.Count == 0 && !string.IsNullOrEmpty(closed.Status), "Disposed reader must return explicit unavailability without restarting ETW.");
        }

        // Synthetic ETW records exercise the real callback-to-read boundary.
        // Native session handles remain zero, so this never creates a session.
        static void CheckIdentityAndIntervals()
        {
            DateTime firstStart = DateTime.UtcNow.AddMinutes(-1);
            DateTime reusedStart = firstStart.AddSeconds(30);
            var first = new List<ProcessSample> { new ProcessSample { Id = 1984, Name = "fixture-first", Started = firstStart } };
            var reused = new List<ProcessSample> { new ProcessSample { Id = 1984, Name = "fixture-reused", Started = reusedStart } };
            using (var reader = new ProcessNetworkReader())
            {
                Set(reader, "active", true);
                MethodInfo identities = typeof(ProcessNetworkReader).GetMethod("BuildIdentities", BindingFlags.NonPublic | BindingFlags.Static);
                Set(reader, "identities", identities.Invoke(null, new object[] { first }));
                ResetInterval(reader, 2);
                Deliver(reader, firstStart.AddSeconds(10).ToFileTimeUtc(), 4096, true);
                ProcessNetworkReadResult read = reader.Read(first);
                Check(read.Available && read.WarmedUp && read.Samples.Count == 1, "A validated packet must produce one active process sample.");
                Check(read.Samples[0].Id == 1984 && read.Samples[0].Name == "fixture-first" && read.Samples[0].Started == firstStart, "Payload PID must select the validated process instance, not the event header PID.");
                Check(read.Samples[0].ReceiveBytes > 0 && read.Samples[0].SendBytes == 0, "Receive events must remain distinct from upload rates.");
                Deliver(reader, DateTime.UtcNow.ToFileTimeUtc(), 8192, false);
                ResetInterval(reader, 1);
                ProcessNetworkReadResult changed = reader.Read(reused);
                Check(changed.Available && changed.WarmedUp && changed.Samples.Count == 0, "A reused PID must discard counts belonging to the previous creation time.");
                Deliver(reader, firstStart.AddSeconds(10).ToFileTimeUtc(), 8192, true);
                ResetInterval(reader, 1);
                ProcessNetworkReadResult delayed = reader.Read(reused);
                Check(delayed.Samples.Count == 0 && !string.IsNullOrEmpty(delayed.Status), "Delayed packets from before process creation must not be attributed to the reused PID.");
                ResetInterval(reader, 1);
                ProcessNetworkReadResult idle = reader.Read(reused);
                Check(idle.Available && idle.WarmedUp && idle.Samples.Count == 0, "A successful zero-traffic interval must remain distinct from unavailable statistics.");
                Deliver(reader, DateTime.UtcNow.ToFileTimeUtc(), 8192, true);
                ResetInterval(reader, 60);
                ProcessNetworkReadResult resumed = reader.Read(reused);
                Check(resumed.Available && !resumed.WarmedUp && resumed.Samples.Count == 0, "A paused interval must warm up again instead of displaying stale averages.");
            }
        }

        static void Deliver(ProcessNetworkReader reader, long timestamp, int size, bool receive)
        {
            IntPtr payload = Marshal.AllocHGlobal(64);
            try
            {
                FillPayload(payload, 1984, size, false);
                Type readerType = typeof(ProcessNetworkReader);
                Type descriptorType = readerType.GetNestedType("EventDescriptor", BindingFlags.NonPublic);
                object descriptor = Activator.CreateInstance(descriptorType);
                descriptorType.GetField("Version").SetValue(descriptor, (byte)2);
                descriptorType.GetField("Opcode").SetValue(descriptor, (byte)(receive ? 11 : 10));
                Type headerType = readerType.GetNestedType("EventHeader", BindingFlags.NonPublic);
                object header = Activator.CreateInstance(headerType);
                headerType.GetField("Descriptor").SetValue(header, descriptor);
                headerType.GetField("ProviderId").SetValue(header, ProcessNetworkReader.TcpProvider);
                headerType.GetField("TimeStamp").SetValue(header, timestamp);
                headerType.GetField("ProcessId").SetValue(header, (uint)7777);
                Type recordType = readerType.GetNestedType("EventRecord", BindingFlags.NonPublic);
                object record = Activator.CreateInstance(recordType);
                recordType.GetField("Header").SetValue(record, header);
                recordType.GetField("UserData").SetValue(record, payload);
                recordType.GetField("UserDataLength").SetValue(record, (ushort)64);
                readerType.GetMethod("OnEvent", Hidden).Invoke(reader, new object[] { record });
            }
            finally { Marshal.FreeHGlobal(payload); }
        }

        static void FillPayload(IntPtr payload, int pid, int bytes, bool ipv6)
        {
            for (int i = 0; i < 64; i++) Marshal.WriteByte(payload, i, 0);
            Marshal.WriteInt32(payload, 0, pid); Marshal.WriteInt32(payload, 4, bytes);
            Marshal.WriteByte(payload, 8, ipv6 ? (byte)0x20 : (byte)10);
            Marshal.WriteByte(payload, ipv6 ? 24 : 12, ipv6 ? (byte)0x20 : (byte)192);
        }

        static void ResetInterval(ProcessNetworkReader reader, int seconds)
        { Set(reader, "lastReadTick", Stopwatch.GetTimestamp() - Stopwatch.Frequency * (long)seconds); }
        static object Get(object target, string name) { return target.GetType().GetField(name, Hidden).GetValue(target); }
        static void Set(object target, string name, object value) { target.GetType().GetField(name, Hidden).SetValue(target, value); }
        static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
