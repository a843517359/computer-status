using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace QingMonitor
{
    // The form owns one service and calls it on its UI thread. Both scheduled
    // and manual checks use the same in-flight guard and the same reader.
    internal sealed class DiskHealthService : IDisposable
    {
        const int MaxFileBytes = 16 * 1024 * 1024;
        readonly string file;
        readonly Func<SmartDiskReader> newReader;
        readonly Func<DiskHealthMap> readMapping;
        readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = MaxFileBytes, RecursionLimit = 20 };
        SmartDiskReader active;
        volatile bool disposed;
        DateTime lastAttempt;
        string storageError;
        internal DiskHealthLog Log { get; private set; }
        internal bool Busy { get; private set; }
        internal string Status { get; private set; }
        internal event Action Changed;
        internal event Action<string> Alert;

        internal DiskHealthService() : this(Path.Combine(AppPaths.Data, "disk-health.json"), () => new SmartDiskReader(), DiskHealthMap.Read) { }

        internal DiskHealthService(string path, Func<SmartDiskReader> factory, Func<DiskHealthMap> mapping)
        {
            file = path; newReader = factory; readMapping = mapping;
            Log = new DiskHealthLog();
            Status = "点击“检查并留档”创建第一份记录。";
            if (!File.Exists(file)) return;
            try
            {
                if (new FileInfo(file).Length > MaxFileBytes) throw new InvalidDataException("文件超过大小限制。");
                var data = serializer.Deserialize<DiskHealthLog>(File.ReadAllText(file));
                if (data == null || data.Records == null || data.Records.Any(r => r == null || r.Utc.Year < 2000 ||
                    r.Drives == null || r.Volumes == null || r.Drives.Any(d => d == null) || r.Volumes.Any(v => v == null || v.Disks == null)))
                    throw new InvalidDataException("文件内容不完整。");
                Log = data;
                Log.Records.Sort((a, b) => a.Utc.CompareTo(b.Utc));
                if (Log.Records.Count != 0)
                {
                    lastAttempt = Log.Records.Last().Utc;
                    Status = "上次检查于 " + Log.Records.Last() + "。";
                }
            }
            catch (Exception ex)
            {
                storageError = "无法载入 disk-health.json，已保留原文件。本次仅在内存中查看。";
                Status = storageError;
                AppPaths.Log(ex);
            }
        }

        internal bool Due(DateTime utc)
        {
            return !disposed && Log.Daily && !Busy && (utc - lastAttempt).TotalHours >= 24;
        }

        internal async void Tick()
        {
            if (Due(DateTime.UtcNow)) await RefreshAsync();
        }

        internal async Task SetDailyAsync(bool value)
        {
            if (disposed || Busy || value == Log.Daily) return;
            Busy = true;
            Log.Daily = value;
            Notify();
            try
            {
                await Task.Run(() => Save(Log));
                Status = value ? "监测运行期间每 24 小时检查一次。" : "已关闭自动检查，仍可手动检查。";
            }
            catch (Exception ex)
            {
                if (value) Log.Daily = false;
                Status = "未能保存自动检查设置。" + ex.Message;
            }
            finally { Busy = false; Notify(); }
        }

        internal async Task RefreshAsync()
        {
            if (disposed || Busy) return;
            Busy = true;
            lastAttempt = DateTime.UtcNow;
            Status = "正在后台读取硬盘与盘符，请稍候。关闭本窗口后可继续检查。";
            Notify();
            try
            {
                active = newReader();
                var reader = active;
                var next = new DiskHealthLog { Daily = Log.Daily, Records = Log.Records.ToList() };
                string result = null;
                var record = await Task.Run(delegate
                {
                    var report = reader.ReadAll();
                    if (disposed) return null;
                    var captured = readMapping().Capture(report, DateTime.UtcNow);
                    next.Append(captured);
                    if (disposed) return null;
                    result = captured.Drives.Count == 0 ? report.Status : "本次检查完成。";
                    try { Save(next); }
                    catch (Exception ex) { result = "本次记录仅保留在内存中。" + ex.Message; }
                    return captured;
                });
                if (record == null || disposed) return;
                lastAttempt = record.Utc;
                Log = next;
                Status = result;
                string[] changes = record.Drives.Where(d => !String.IsNullOrEmpty(d.Change))
                    .Select(d => (String.IsNullOrWhiteSpace(d.Model) ? d.Device : d.Model) + "  " + d.Change).ToArray();
                if (changes.Length != 0 && Alert != null) Alert("硬盘健康变化 · " + String.Join(" / ", changes.Take(3)));
            }
            catch (Exception ex) { Status = "检查未完成。" + ex.GetBaseException().Message; }
            finally
            {
                if (active != null) active.Dispose();
                active = null; Busy = false; Notify();
            }
        }

        void Save(DiskHealthLog log)
        {
            if (storageError != null) throw new InvalidDataException(storageError);
            string json = serializer.Serialize(log);
            if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes) throw new InvalidDataException("健康记录超过文件大小限制。");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        void Notify() { if (!disposed && Changed != null) Changed(); }

        public void Dispose()
        {
            disposed = true;
            if (active != null) active.Dispose();
        }
    }
}
