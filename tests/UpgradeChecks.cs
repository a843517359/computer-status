using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace QingMonitor
{
    internal static class UpgradeChecks
    {
        static void Require(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
        }

        public static void Run(string output)
        {
            string root = Path.Combine(output, "upgrade-" + Guid.NewGuid().ToString("N"));
            string older = @"最新完整包\QingMonitor-1.7.0-win-x64";
            string prepared = @"最新完整包\QingMonitor-1.8.0-win-x64";
            string release = Path.Combine(root, prepared + "-1234abcd");
            string old = Directory.CreateDirectory(Path.Combine(root, older, "data")).FullName;
            string interim = Directory.CreateDirectory(Path.Combine(root, prepared, "data")).FullName;
            string data = Directory.CreateDirectory(Path.Combine(release, "data")).FullName;
            string marker = Path.Combine(release, ".upgrade-pending.json");
            string settings = Path.Combine(data, "settings.json");
            string saved = Path.Combine(old, "settings.json");
            string prior = "{\"IntervalSeconds\":2}";
            string edited = "{\"IntervalSeconds\":5}";
            File.WriteAllText(settings, prior);
            File.WriteAllText(Path.Combine(interim, "settings.json"), prior);
            File.SetLastWriteTimeUtc(Path.Combine(interim, "settings.json"), DateTime.UtcNow.AddHours(-1));
            string baseline;
            using (var sha = SHA256.Create())
                baseline = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(settings))).Replace("-", "");
            string pending = new JavaScriptSerializer().Serialize(new {
                Sources = new[] { prepared, older, @"dist\..\outside", root }, SettingsHash = baseline,
                StateHashes = new System.Collections.Generic.Dictionary<string, string> {
                    { "network-quality.json", "" }, { "disk-health.json", "" }, { "replays.json", "" } }
            });
            File.WriteAllText(marker, pending);
            File.WriteAllText(saved, edited);
            string outside = Directory.CreateDirectory(Path.Combine(root, "outside", "data")).FullName;
            File.WriteAllText(Path.Combine(outside, "settings.json"), "{\"IntervalSeconds\":10}");
            File.SetLastWriteTimeUtc(Path.Combine(outside, "settings.json"), DateTime.UtcNow.AddHours(1));
            string history = "history-2026-12-10.csv";
            string metrics = "metrics-2026-12-11.csv";
            string alerts = "alerts-2026-12-11.csv";
            File.WriteAllText(Path.Combine(data, history), "header\r\nfirst\r\n");
            File.WriteAllText(Path.Combine(old, history), "header\r\nfirst\r\nsecond\r\n");
            File.WriteAllText(Path.Combine(old, metrics), "header\r\nthird\r\n");
            File.WriteAllText(Path.Combine(old, alerts), "header\r\nalert\r\n");
            File.WriteAllText(Path.Combine(data, alerts), "header\r\nlocal\r\n");
            File.WriteAllText(Path.Combine(old, "unrelated.json"), "{}");
            File.WriteAllText(Path.Combine(old, "network-quality.json"), "{\"Day\":1}");
            File.WriteAllText(Path.Combine(old, "disk-health.json"), "{}");
            File.WriteAllText(Path.Combine(old, "replays.json"), "[]");
            File.WriteAllText(Path.Combine(data, "disk-health.json"), "{\"Edited\":true}");

            UpgradeData.Complete(release + Path.DirectorySeparatorChar);
            Require(!File.Exists(marker) && File.ReadAllText(settings) == edited, "First launch must recover late settings from the last active version.");
            Require(File.ReadAllText(Path.Combine(data, "network-quality.json")) == "{\"Day\":1}" &&
                File.ReadAllText(Path.Combine(data, "replays.json")) == "[]" &&
                File.ReadAllText(Path.Combine(data, "disk-health.json")) == "{\"Edited\":true}", "Late module state or a local edit was lost.");
            Require(File.ReadAllLines(Path.Combine(data, history)).Length == 3 &&
                File.ReadAllLines(Path.Combine(data, metrics)).Last() == "third" &&
                File.ReadAllLines(Path.Combine(data, alerts)).SequenceEqual(new[] { "header", "local", "alert" }),
                "First launch must merge appended records, new days and local changes.");
            Require(!File.Exists(Path.Combine(data, "unrelated.json")) && File.ReadAllText(saved) == edited,
                "Upgrade must limit late copies and preserve the old directory.");
            File.WriteAllText(Path.Combine(old, metrics), "header\r\nthird\r\nfourth\r\n");
            UpgradeData.Complete(release);
            Require(File.ReadAllLines(Path.Combine(data, metrics)).Length == 2, "A used release must stay independent.");

            // Restoring the marker simulates retrying after interruption, with a manual local edit.
            File.WriteAllText(marker, pending);
            File.WriteAllText(settings, "{\"IntervalSeconds\":10}");
            UpgradeData.Complete(release);
            Require(File.ReadAllText(settings) == "{\"IntervalSeconds\":10}" &&
                File.ReadAllLines(Path.Combine(data, metrics)).Length == 3 &&
                File.ReadAllLines(Path.Combine(data, alerts)).Length == 3,
                "Retrying must preserve local settings and avoid duplicate records.");
        }
    }
}
