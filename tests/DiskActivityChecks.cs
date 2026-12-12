using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace QingMonitor
{
    internal static class DiskActivityChecks
    {
        internal static void Run()
        {
            Check(DiskActivityExtent.Letter(@"f:\") == "F:" && DiskActivityExtent.Letter(@"C:\folder") == null &&
                DiskActivityExtent.Letter(@"\\server\volume") == null, "Drive validation failed.");
            byte[] data = new byte[56];
            BitConverter.GetBytes(2).CopyTo(data, 0);
            BitConverter.GetBytes(3).CopyTo(data, 8);
            BitConverter.GetBytes(4096L).CopyTo(data, 16);
            BitConverter.GetBytes(4096L).CopyTo(data, 24);
            BitConverter.GetBytes(8).CopyTo(data, 32);
            BitConverter.GetBytes(16384L).CopyTo(data, 40);
            BitConverter.GetBytes(8192L).CopyTo(data, 48);
            Check(DiskActivityExtent.Parse(data, 54) == null, "An incomplete range list was accepted.");
            var ranges = DiskActivityExtent.Parse(data, data.Length);
            Check(ranges.Length == 2 && ranges[1].Contains(8, 16384, 8192) && !ranges[1].Contains(8, 16385, 8192)
                && !ranges[1].Contains(3, 16384, 8192), "Extent matching leaked into another partition or disk.");
            var collector = new DiskActivityEvents(ranges);
            DateTime stamp = DateTime.UtcNow;
            Deliver(collector, stamp, 10, 3, 4096, 4096, 552);
            Deliver(collector, stamp, 11, 8, 16384, 2048, 553, true);
            Deliver(collector, stamp, 10, 8, 16384, 1024, 554);
            Deliver(collector, stamp, 10, 8, 16384, 512, 555);
            Deliver(collector, stamp, 10, 8, 16384, 512, 0);
            Deliver(collector, stamp, 11, 3, 8192, 1024, 552);
            Deliver(collector, stamp, 12, 3, 4096, 1024, 552);
            Deliver(collector, stamp, 10, 3, 4096, 1024, 552, false, true);
            bool incomplete;
            var interval = collector.Drain(out incomplete);
            Check(!incomplete && interval.Count == 5 && collector.Drain(out incomplete).Count == 0,
                "Disk callback accepted the wrong provider/opcode or retained stale events.");
            var processes = new Dictionary<int, NativeProcessInfo> {
                { 24, new NativeProcessInfo { Id = 24, Name = "fixture", Started = stamp.AddMinutes(-5) } },
                { 25, new NativeProcessInfo { Id = 25, Name = "reused", Started = stamp.AddMinutes(1) } }
            };
            var sample = new DiskActivitySample { Read = 1024, Write = 2048 };
            DiskActivityEvents.Attribute(sample, interval, processes, 2, (id, time) => id == 552 || id == 553 ? 24 : id == 554 ? 25 : 0);
            Check(sample.Rows.Count == 2 && sample.Rows.Single(x => x.Pid == 24).Read == 2048 &&
                sample.Rows.Single(x => x.Pid == 24).Write == 1024 && sample.Rows.Single(x => x.Pid == 0).Read == 1024,
                "Thread aggregation, identity reuse or unassigned totals were incorrect.");
            sample.Rows.Add(new DiskActivityRow { Pid = 123, Name = "writer", Read = 17, Write = 1200 });
            Check(DiskActivityRow.Ordered(sample.Rows, 2).First().Pid == 123 && DiskActivityRow.Ordered(sample.Rows, 1).First().Pid == 24,
                "Read and write rankings are not independent.");
            var before = new DiskActivityGlobal.Previous { Created = 30, Io = new DiskActivityGlobal.Io { ReadBytes = 200 } };
            var now = new DiskActivityGlobal.Previous { Created = 30, Io = new DiskActivityGlobal.Io { ReadBytes = 500, WriteBytes = 20 } };
            var changes = DiskActivityGlobal.Delta(12, "test", before, now, 2);
            Check(changes.Read == 150 && changes.Write == 10 && DiskActivityGlobal.Delta(12, "test", now, before, 2) == null,
                "Global I/O delta did not handle counter reset.");
            now.Created++;
            Check(DiskActivityGlobal.Delta(12, "test", before, now, 2) == null, "Global I/O crossed a reused PID.");
            using (var session = new ProcessNetworkReader(collector.Accept))
            {
                Check(session.DiskSessionStatus(false, out incomplete) != null && !session.Read(null).Available,
                    "Construction silently started an ETW session.");
            }
            using (var view = new DiskActivityDialog(@"C:\", 2, false))
            {
                view.Show(); view.ClientSize = new Size(710, 458); view.Present(sample); Application.DoEvents();
                var table = (DataGridView)view.Controls.Find("activityRows", true).Single();
                Check(table.Rows.Count == 3 && (string)table.Rows[0].Cells[0].Value == "writer" && table.Height >= 100,
                    "Disk activity table lost rows or direction.");
                sample.Global = true; sample.Status = "按盘追踪进程需要管理员权限。";
                view.SelectDrive(@"E:\", false); view.Present(sample); Application.DoEvents();
                var labels = view.Controls[0].Controls.OfType<Label>();
                Check(labels.Any(x => x.Text.Contains("整机进程综合 I/O")) && labels.Any(x => x.Text.Contains("无法按盘归属"))
                    && (string)table.Rows[0].Cells[0].Value == "fixture",
                    "Global counters were mislabeled as per-drive rates.");
                view.Present(new DiskActivitySample { Warming = true });
                Check(table.Rows.Count == 0, "Stale rows survived rebaselining.");
                view.Close();
            }
        }

        static void Deliver(DiskActivityEvents collector, DateTime stamp, byte opcode, int disk, long offset, int bytes, int tid,
            bool pointers32 = false, bool unrelated = false)
        {
            IntPtr data = Marshal.AllocHGlobal(64);
            try
            {
                for (int i = 0; i < 64; i++) Marshal.WriteByte(data, i, 0);
                Marshal.WriteInt32(data, 0, disk); Marshal.WriteInt32(data, 8, bytes); Marshal.WriteInt64(data, 16, offset);
                Marshal.WriteInt32(data, pointers32 ? 40 : 48, tid);
                var record = new ProcessNetworkReader.EventRecord { UserData = data, UserDataLength = pointers32 ? (ushort)44 : (ushort)52 };
                record.Header.ProviderId = unrelated ? Guid.Empty : DiskActivityEvents.Provider;
                record.Header.Flags = pointers32 ? (ushort)0x20 : (ushort)0x40;
                record.Header.TimeStamp = stamp.ToFileTimeUtc();
                record.Header.ProcessId = 7777; record.Header.ThreadId = 3333;
                record.Header.Descriptor.Opcode = opcode;
                collector.Accept(ref record);
            }
            finally { Marshal.FreeHGlobal(data); }
        }

        static void Check(bool condition, string reason)
        { if (!condition) throw new InvalidOperationException(reason); }
    }
}
