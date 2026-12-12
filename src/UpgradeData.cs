using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace QingMonitor
{
    internal static class UpgradeData
    {
        const string ReleaseName = @"QingMonitor-\d+\.\d+\.\d+(?:\.\d+)?-win-x64(?:-[a-f0-9]{8}(?:-\d+)?)?";
        const string SourceName = @"^(?:dist|(?:最新完整包|dist)\\" + ReleaseName + @")\z";
        const string HistoryName = @"^(?:history|metrics|alerts)-\d{4}-\d{2}-\d{2}\.csv\z";
        static readonly string[] StateNames = { "network-quality.json", "disk-health.json", "replays.json" };

        sealed class Pending
        {
            public string[] Sources { get; set; }
            public string SettingsHash { get; set; }
            public Dictionary<string, string> StateHashes { get; set; }
        }

        static bool IsLocal(FileSystemInfo item)
        {
            return item.Exists && (item.Attributes & FileAttributes.ReparsePoint) == 0;
        }

        // A chain of prepared but unopened releases may refer to the same snapshot.
        // Resolve the most recently used source again after the old instance has exited.
        static FileInfo[] LastUsed(DirectoryInfo release, IEnumerable<string> sources)
        {
            var latest = release.Parent;
            var files = new FileInfo[0];
            DateTime newest = DateTime.MinValue;
            foreach (string source in sources)
            {
                if (String.IsNullOrEmpty(source) || !Regex.IsMatch(source, SourceName, RegexOptions.IgnoreCase)) continue;
                var previous = new DirectoryInfo(Path.Combine(latest.Parent.FullName, source));
                if (String.Equals(previous.FullName, release.FullName, StringComparison.OrdinalIgnoreCase) ||
                    !IsLocal(previous.Parent) || !IsLocal(previous)) continue;
                var data = new DirectoryInfo(Path.Combine(previous.FullName, "data"));
                if (!IsLocal(data)) continue;
                var candidate = data.GetFiles().Where(file => IsLocal(file) &&
                    (file.Name == "settings.json" || StateNames.Contains(file.Name) || Regex.IsMatch(file.Name, HistoryName))).ToArray();
                if (candidate.Length == 0) continue;
                DateTime modified = candidate.Max(file => file.LastWriteTimeUtc);
                if (modified <= newest) continue;
                newest = modified;
                files = candidate;
            }
            return files;
        }

        internal static void Complete(string directory)
        {
            var release = new DirectoryInfo(directory);
            var marker = new FileInfo(Path.Combine(release.FullName, ".upgrade-pending.json"));
            if (!IsLocal(marker) || !IsLocal(release) || release.Parent == null ||
                release.Parent.Name != "最新完整包" || !IsLocal(release.Parent) ||
                !Regex.IsMatch(release.Name, "^" + ReleaseName + @"\z", RegexOptions.IgnoreCase)) return;
            var serializer = new JavaScriptSerializer();
            var pending = serializer.Deserialize<Pending>(File.ReadAllText(marker.FullName));
            if (pending == null || pending.Sources == null || pending.SettingsHash == null)
                throw new InvalidDataException("升级记录不完整。");
            var destination = Directory.CreateDirectory(Path.Combine(release.FullName, "data"));
            if (!IsLocal(destination)) return;
            foreach (var source in LastUsed(release, pending.Sources))
            {
                var target = new FileInfo(Path.Combine(destination.FullName, source.Name));
                if (target.Exists && !IsLocal(target)) continue;
                if (source.Name == "settings.json")
                {
                    // Keep any edits made directly in the newly prepared folder.
                    if (!String.Equals(Digest(target), pending.SettingsHash, StringComparison.OrdinalIgnoreCase) ||
                        String.Equals(Digest(source), pending.SettingsHash, StringComparison.OrdinalIgnoreCase)) continue;
                    string settings = File.ReadAllText(source.FullName);
                    if (serializer.DeserializeObject(settings) is Dictionary<string, object>) Publish(target, settings);
                }
                else if (StateNames.Contains(source.Name))
                {
                    string baseline;
                    if (pending.StateHashes == null || !pending.StateHashes.TryGetValue(source.Name, out baseline) ||
                        !String.Equals(Digest(target), baseline, StringComparison.OrdinalIgnoreCase) ||
                        String.Equals(Digest(source), baseline, StringComparison.OrdinalIgnoreCase) ||
                        source.Length > 16 * 1024 * 1024) continue;
                    // Each service publishes a complete JSON document atomically.
                    Publish(target, File.ReadAllText(source.FullName));
                }
                else MergeHistory(source, target);
            }
            // Every write is individually atomic and repeatable if the app is interrupted.
            marker.Delete();
        }

        static string Digest(FileInfo file)
        {
            if (!file.Exists) return "";
            using (var hash = SHA256.Create())
            using (var stream = file.OpenRead())
                return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
        }

        static void MergeHistory(FileInfo source, FileInfo target)
        {
            string incoming = File.ReadAllText(source.FullName);
            string local = target.Exists ? File.ReadAllText(target.FullName) : "";
            if (local.StartsWith(incoming, StringComparison.Ordinal)) return;
            // The usual case also repairs a record copied midway through an append.
            if (incoming.StartsWith(local, StringComparison.Ordinal))
            {
                Publish(target, incoming);
                return;
            }

            // Both copies have new rows. Keep local rows and append only unseen records.
            var existing = new HashSet<string>(StringComparer.Ordinal);
            var merged = new StringBuilder(local.TrimEnd('\r', '\n'));
            bool changed = false;
            using (var saved = new StringReader(local))
            using (var rows = new StringReader(incoming))
            {
                if (rows.ReadLine() != saved.ReadLine()) return;
                string row;
                while ((row = saved.ReadLine()) != null) existing.Add(row);
                while ((row = rows.ReadLine()) != null)
                {
                    if (row.Length == 0 || !existing.Add(row)) continue;
                    merged.AppendLine().Append(row);
                    changed = true;
                }
            }
            if (changed) Publish(target, merged.AppendLine().ToString());
        }

        static void Publish(FileInfo target, string content)
        {
            string temp = Path.Combine(target.DirectoryName, ".upgrade-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temp, content, Encoding.UTF8);
                if (target.Exists) File.Replace(temp, target.FullName, null);
                else File.Move(temp, target.FullName);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
