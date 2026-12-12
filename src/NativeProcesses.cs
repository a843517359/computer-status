using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace QingMonitor
{
    internal sealed class NativeProcessInfo
    {
        internal int Id, Threads;
        internal string Name;
        internal long CpuTicks, MemoryBytes;
        internal DateTime? Started;
    }

    /// <summary>
    /// Read-only Win64 SYSTEM_PROCESS_INFORMATION reader. A single kernel snapshot
    /// supplies process counters without creating Process or ProcessThread wrappers.
    /// Unsupported layouts or invalid data return false so callers can use their
    /// managed fallback. The reusable unmanaged buffer is owned by this instance.
    /// </summary>
    internal sealed class NativeProcessReader : IDisposable
    {
        private const int HeaderSize = 152;
        private const int MaximumBuffer = 16 * 1024 * 1024;
        private const uint StatusLengthMismatch = 0xC0000004U;
        private const uint StatusBufferTooSmall = 0xC0000023U;
        private readonly object _gate = new object();
        private IntPtr _buffer;
        private int _capacity, _lastCount = 512;
        private bool _disposed;

        internal bool TryRead(out List<NativeProcessInfo> entries)
        {
            lock (_gate)
            {
                entries = null;
                if (_disposed || IntPtr.Size != 8) return false;
                try
                {
                    if (_buffer == IntPtr.Zero && !Resize(256 * 1024)) return false;
                    int returned = 0;
                    uint status = 0;
                    for (int attempt = 0; attempt < 8; attempt++)
                    {
                        status = unchecked((uint)NtQuerySystemInformation(5, _buffer, _capacity, out returned));
                        if (status == 0) break;
                        if (status != StatusLengthMismatch && status != StatusBufferTooSmall) return false;
                        if (_capacity >= MaximumBuffer || returned > MaximumBuffer || returned < 0) return false;
                        long target = Math.Max((long)_capacity * 2, (long)returned + 64 * 1024);
                        if (!Resize((int)Math.Min(MaximumBuffer, target))) return false;
                    }
                    if (status != 0 || returned < HeaderSize || returned > _capacity) return false;

                    List<NativeProcessInfo> result = new List<NativeProcessInfo>(_lastCount);
                    long start = _buffer.ToInt64(), end = checked(start + returned);
                    int offset = 0;
                    for (int record = 0; record < 100000; record++)
                    {
                        if (offset < 0 || offset > returned - HeaderSize) return false;
                        IntPtr current = IntPtr.Add(_buffer, offset);
                        // Fixed offsets from the Win64 SYSTEM_PROCESS_INFORMATION ABI.
                        // Reading primitive fields directly avoids boxed structure copies.
                        uint next = unchecked((uint)Marshal.ReadInt32(current, 0));
                        uint threadCount = unchecked((uint)Marshal.ReadInt32(current, 4));
                        long created = Marshal.ReadInt64(current, 32);
                        long user = Marshal.ReadInt64(current, 40);
                        long kernel = Marshal.ReadInt64(current, 48);
                        ushort nameLength = unchecked((ushort)Marshal.ReadInt16(current, 56));
                        ushort nameCapacity = unchecked((ushort)Marshal.ReadInt16(current, 58));
                        long namePointer = Marshal.ReadIntPtr(current, 64).ToInt64();
                        long pid = Marshal.ReadIntPtr(current, 80).ToInt64();
                        long workingSet = Marshal.ReadInt64(current, 144);

                        if (pid < 0 || pid > Int32.MaxValue || threadCount > Int32.MaxValue || user < 0 || kernel < 0 || workingSet < 0) return false;
                        if ((nameLength & 1) != 0 || nameLength > nameCapacity) return false;
                        if (next != 0 && ((next & 7U) != 0 || next < HeaderSize || next > returned - offset - HeaderSize)) return false;
                        string name;
                        if (nameLength == 0)
                        {
                            name = pid == 0 ? "Idle" : pid == 4 ? "System" : "PID " + pid.ToString(CultureInfo.InvariantCulture);
                        }
                        else
                        {
                            // UNICODE_STRING is length-delimited, not necessarily NUL
                            // terminated. Its readable bytes must remain in this snapshot.
                            if ((namePointer & 1L) != 0 || namePointer < start || namePointer > end || nameLength > end - namePointer) return false;
                            name = Marshal.PtrToStringUni(new IntPtr(namePointer), nameLength / 2);
                            if (name == null || name.IndexOf('\0') >= 0) return false;
                            if (name.Length > 4 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                        }
                        DateTime? started = null;
                        if (created > 0)
                        {
                            try { started = DateTime.FromFileTimeUtc(created).ToLocalTime(); }
                            catch (ArgumentOutOfRangeException) { return false; }
                        }
                        result.Add(new NativeProcessInfo
                        {
                            Id = (int)pid, Threads = (int)threadCount, Name = name,
                            CpuTicks = checked(user + kernel), MemoryBytes = workingSet, Started = started
                        });
                        if (next == 0)
                        {
                            _lastCount = Math.Max(16, result.Count);
                            entries = result;
                            return true;
                        }
                        offset = checked(offset + (int)next);
                    }
                }
                catch (ArgumentException) { }
                catch (OverflowException) { }
                catch (OutOfMemoryException) { }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                catch (System.Security.SecurityException) { }
                catch (SEHException) { }
                return false;
            }
        }

        private bool Resize(int size)
        {
            if (size < HeaderSize || size > MaximumBuffer) return false;
            IntPtr replacement = Marshal.AllocHGlobal(size);
            if (replacement == IntPtr.Zero) return false;
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _buffer = replacement;
            _capacity = size;
            return true;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                if (_buffer != IntPtr.Zero) { Marshal.FreeHGlobal(_buffer); _buffer = IntPtr.Zero; }
                _capacity = 0;
            }
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int informationClass, IntPtr information, int length, out int returnLength);
    }
}
