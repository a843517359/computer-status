// Synthetic overlay data only. These checks do not move the OS pointer, save
// user preferences, launch a release, or collect any hardware information.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace QingMonitor
{
    public static class OverlayResizeChecks
    {
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        [STAThread] public static int Main(string[] args)
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            try { SettingsChecks(); Console.WriteLine("PASS overlay dimension settings and geometry"); InteractionChecks(args[0]); Console.WriteLine("PASS overlay resizing and compact content"); return 0; }
            catch (Exception error) { Console.WriteLine(error); return 1; }
        }

        public static void SettingsChecks()
        {
            var serializer = new JavaScriptSerializer();
            Settings legacy = serializer.Deserialize<Settings>("{\"OverlayOpacity\":67,\"OverlayLocked\":true}");
            legacy.Validate();
            Check(legacy.OverlayWidth == 0 && legacy.OverlayHeight == 0 && legacy.OverlayOpacity == 67 && legacy.OverlayLocked, "Old settings must acquire automatic dimensions without changing other preferences.");
            Settings source = new Settings { OverlayWidth = 321, OverlayHeight = 267, OverlayX = -360, OverlayY = 42, CpuThreshold = 72, IntervalSeconds = 5 };
            Settings restored = serializer.Deserialize<Settings>(serializer.Serialize(source)); restored.Validate();
            Check(restored.OverlayWidth == 321 && restored.OverlayHeight == 267 && restored.OverlayX == -360 && restored.OverlayY == 42, "Logical overlay dimensions and position must round-trip together.");
            foreach (int value in new[] { Int32.MinValue, -1, 0 })
            {
                restored.OverlayWidth = restored.OverlayHeight = value; restored.Validate();
                Check(restored.OverlayWidth == 0 && restored.OverlayHeight == 0, "Nonpositive dimensions must select automatic sizing.");
            }
            restored.OverlayWidth = restored.OverlayHeight = 1; restored.Validate();
            Check(restored.OverlayWidth == 200 && restored.OverlayHeight == 80, "Positive manual sizes below the supported range must be clamped.");
            restored.OverlayWidth = restored.OverlayHeight = Int32.MaxValue; restored.Validate();
            Check(restored.OverlayWidth == 900 && restored.OverlayHeight == 1600, "Corrupt oversized settings must not request an unbounded window.");
            restored.OverlayWidth = 384; restored.OverlayHeight = 286;
            source.ApplyOverlay(restored);
            Check(source.OverlayWidth == 384 && source.OverlayHeight == 286 && source.CpuThreshold == 72 && source.IntervalSeconds == 5, "Applying manual overlay dimensions must preserve unrelated monitor settings.");

            string before = serializer.Serialize(source);
            using (var dialog = new FloatingSettingsDialog(source))
            {
                dialog.Show(); Settle(dialog); Button(dialog, "resetSizeButton").PerformClick();
                Check(serializer.Serialize(source) == before, "Selecting automatic dimensions must only edit the dialog draft.");
                dialog.CancelButton.PerformClick(); Application.DoEvents();
                Check(dialog.ResultSettings == null && serializer.Serialize(source) == before, "Cancelling an automatic-size reset must preserve the saved dimensions.");
            }
            using (var dialog = new FloatingSettingsDialog(source))
            {
                dialog.Show(); Settle(dialog); dialog.AcceptButton.PerformClick(); Application.DoEvents();
                Check(dialog.ResultSettings != null && dialog.ResultSettings.OverlayWidth == 384 && dialog.ResultSettings.OverlayHeight == 286, "Changing other overlay options must not erase a manual size.");
                Check(serializer.Serialize(source) == before, "Confirming should return a draft without mutating the original settings.");
            }
            using (var dialog = new FloatingSettingsDialog(source))
            {
                dialog.Show(); Settle(dialog); Button(dialog, "resetSizeButton").PerformClick(); dialog.AcceptButton.PerformClick(); Application.DoEvents();
                Check(dialog.ResultSettings != null && dialog.ResultSettings.OverlayWidth == 0 && dialog.ResultSettings.OverlayHeight == 0, "Confirming automatic sizing must clear both manual dimensions.");
                source.ApplyOverlay(dialog.ResultSettings);
                Check(source.OverlayWidth == 0 && source.OverlayHeight == 0 && source.CpuThreshold == 72 && source.IntervalSeconds == 5, "Applying automatic sizing must preserve non-overlay options.");
            }
            GeometryChecks();
        }

        static void GeometryChecks()
        {
            Rectangle work = new Rectangle(-1920, -180, 1920, 1080), origin = new Rectangle(-1600, 100, 460, 350);
            Size minimum = new Size(240, 120), maximum = new Size(700, 600);
            foreach (int edge in new[] { 1, 2, 4, 8, 5, 6, 9, 10 })
            {
                Point outward = new Point((edge & 1) != 0 ? -5000 : (edge & 2) != 0 ? 5000 : 0, (edge & 4) != 0 ? -5000 : (edge & 8) != 0 ? 5000 : 0);
                Rectangle expanded = FloatingWindow.ResizeRectangle(origin, outward, edge, minimum, maximum, work);
                Check(work.Contains(expanded) && expanded.Width >= minimum.Width && expanded.Height >= minimum.Height && expanded.Width <= maximum.Width && expanded.Height <= maximum.Height, "An edge resize must obey the negative-coordinate monitor's visible and readable limits: " + edge);
                CheckAnchors(origin, expanded, edge);
                Rectangle reduced = FloatingWindow.ResizeRectangle(origin, new Point(-outward.X, -outward.Y), edge, minimum, maximum, work);
                Check(work.Contains(reduced) && reduced.Width >= minimum.Width && reduced.Height >= minimum.Height, "Shrinking past the opposite edge must stop at a readable size: " + edge);
                CheckAnchors(origin, reduced, edge);
            }
            Check(FloatingWindow.ResizeRectangle(origin, new Point(50, 50), 0, minimum, maximum, work) == origin, "A point outside resize edges must not alter the window bounds.");
            Rectangle tinyWork = new Rectangle(-180, -80, 180, 80);
            Rectangle tiny = FloatingWindow.ResizeRectangle(tinyWork, new Point(5000, 5000), 10, minimum, maximum, tinyWork);
            Check(tinyWork.Contains(tiny), "A working area smaller than the normal minimum must still retain the whole window.");
        }

        static void CheckAnchors(Rectangle before, Rectangle after, int edges)
        {
            if ((edges & 1) != 0) Check(after.Right == before.Right, "Dragging the left edge must anchor the right edge.");
            if ((edges & 2) != 0) Check(after.Left == before.Left, "Dragging the right edge must anchor the left edge.");
            if ((edges & 4) != 0) Check(after.Bottom == before.Bottom, "Dragging the top edge must anchor the bottom edge.");
            if ((edges & 8) != 0) Check(after.Top == before.Top, "Dragging the bottom edge must anchor the top edge.");
            if ((edges & 3) == 0) Check(after.Left == before.Left && after.Width == before.Width, "Vertical-only resizing must preserve the horizontal placement.");
            if ((edges & 12) == 0) Check(after.Top == before.Top && after.Height == before.Height, "Horizontal-only resizing must preserve the vertical placement.");
        }

        public static void InteractionChecks(string screenshotDirectory)
        {
            string output = Path.Combine(screenshotDirectory, "synthetic-resize"); Directory.CreateDirectory(output);
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            var settings = new Settings {
                OverlayTopMost = false, OverlayLocked = false, OverlayShowTopProcesses = true, OverlayProcessCount = 5,
                OverlayItems = new[] { "cpu", "memory", "download", "upload" }, OverlayOpacity = 100, OverlayFontSize = 10,
                OverlayX = work.Left + 24, OverlayY = work.Top + 24
            };
            using (var window = new FloatingWindow(settings))
            {
                window.Show(); StopTimers(window); window.UpdateSnapshot(Fixture(5), false); Settle(window);
                Size fullAutomaticSize = window.ClientSize;
                float dpiScale = Field<float>(window, "scale");
                Check(window.Width / dpiScale < 330, "The default window must eliminate the previous fixed 330-logical-pixel width.");
                int changes = 0;
                window.PreferencesChanged += delegate { changes++; settings.Validate(); window.ApplySettings(); StopTimers(window); };

                window.UpdateSnapshot(Fixture(1), false); Settle(window);
                int oneProcessHeight = window.Height;
                Check(fullAutomaticSize.Height - oneProcessHeight >= Field<int>(window, "processRowHeight") * 3, "A five-entry ranking with one available process must release unused rows.");
                Check(((List<ProcessSample>)GetField(window, "topProcesses")).Count == 1, "The compact preview must display the one actual process.");
                Save(window, Path.Combine(output, "fixture-overlay-compact.png"));
                window.UpdateSnapshot(Fixture(0), false); Settle(window);
                Check(window.Height <= oneProcessHeight && ((List<ProcessSample>)GetField(window, "topProcesses")).Count == 0, "An empty ranking must reserve only one status line, not five process rows.");
                Check(changes == 0 && settings.OverlayWidth == 0 && settings.OverlayHeight == 0, "Content-driven compact sizing must not silently persist manual dimensions.");

                window.UpdateSnapshot(Fixture(5), false); Settle(window);
                Check(window.ClientSize == fullAutomaticSize, "More real ranking rows must expand automatic sizing again.");
                Check(window.ResizeEdgeAt(new Point(1, window.Height / 2)) == 1 && window.ResizeEdgeAt(new Point(window.Width - 2, window.Height / 2)) == 2, "Both horizontal edges must expose resize grips.");
                Check(window.ResizeEdgeAt(new Point(window.Width / 2, 1)) == 4 && window.ResizeEdgeAt(new Point(window.Width / 2, window.Height - 2)) == 8, "Both vertical edges must expose resize grips.");

                Point metric = MetricPoint(window, "download");
                window.TickHover(window.PointToScreen(metric), 1000); window.TickHover(window.PointToScreen(metric), 1350);
                Check(window.DetailsVisible, "The preview must exercise a live hover detail before resizing.");
                Point grip = new Point(window.Width - 6, window.Height - 6), start = window.PointToScreen(grip);
                Check(window.BeginResize(grip, start), "The unlocked bottom-right grip must start a manual resize.");
                Check(!window.DetailsVisible, "Beginning a resize must immediately close an existing metric detail.");
                window.ContinueResize(new Point(start.X - window.Width, start.Y - window.Height)); Settle(window);
                Check(window.Width < fullAutomaticSize.Width && window.Height < fullAutomaticSize.Height, "Dragging inward must actually shrink both dimensions.");
                Check(Field<int>(window, "viewportHeight") == window.ClientSize.Height - Field<int>(window, "headerHeight") - Field<int>(window, "footerHeight"), "The resized content viewport must follow the actual client height.");
                Check(Field<int>(window, "contentHeight") > Field<int>(window, "viewportHeight"), "The shortened preview must genuinely overflow and offer scrolling.");
                using (Graphics graphics = window.CreateGraphics())
                {
                    RectangleF region = window.Region.GetBounds(graphics);
                    Check(Math.Abs(region.Width - window.Width) <= 1 && Math.Abs(region.Height - window.Height) <= 1, "The rounded clickable region must shrink with the visible window.");
                }
                window.TickHover(window.PointToScreen(new Point(window.Width / 2, Field<int>(window, "headerHeight") + 1)), 2000);
                window.TickHover(window.PointToScreen(new Point(window.Width / 2, Field<int>(window, "headerHeight") + 1)), 2350);
                Check(!window.DetailsVisible && changes == 0, "An active resize must suppress hover and defer persistence until completion.");
                window.FinishResize(); Settle(window);
                Check(changes == 1 && settings.OverlayWidth > 0 && settings.OverlayHeight > 0, "Completing one resize must persist both dimensions exactly once.");
                Size manualSize = window.ClientSize;
                Check(Math.Abs(settings.OverlayWidth * dpiScale - window.Width) <= 1 && Math.Abs(settings.OverlayHeight * dpiScale - window.Height) <= 1, "Manual dimensions must be persisted in 96-DPI logical units.");
                window.FinishResize(); window.ApplySettings(); StopTimers(window); Settle(window);
                Check(changes == 1 && window.ClientSize == manualSize, "The parent settings refresh must not reset or re-save a completed manual resize.");

                int header = Field<int>(window, "headerHeight");
                InvokeMouse(window, "OnMouseWheel", new MouseEventArgs(MouseButtons.None, 0, window.Width / 2, header + 2, -120));
                int offset = Field<int>(window, "contentOffset");
                Check(offset > 0 && offset <= Field<int>(window, "contentHeight") - Field<int>(window, "viewportHeight"), "The manually shortened window must scroll within its new viewport limits.");
                Save(window, Path.Combine(output, "fixture-overlay-resized-overflow.png"));

                settings.OverlayLocked = true; window.ApplySettings(); StopTimers(window); Settle(window);
                Rectangle lockedBounds = window.Bounds;
                Point lockedGrip = new Point(window.Width - 2, window.Height / 2);
                Check(window.ResizeEdgeAt(lockedGrip) == 0 && !window.BeginResize(lockedGrip, window.PointToScreen(lockedGrip)), "Locking the window must disable edge resize gestures.");
                window.ContinueResize(new Point(work.Right, work.Bottom)); window.FinishResize();
                window.TickHover(window.PointToScreen(new Point(window.Width / 2, header + 1)), 3000); window.TickHover(window.PointToScreen(new Point(window.Width / 2, header + 1)), 3350);
                Check(window.Bounds == lockedBounds && changes == 1 && !window.DetailsVisible, "A locked window must retain its dimensions and suppress details.");

                settings.OverlayLocked = false; window.ApplySettings(); StopTimers(window);
                window.RestoreAutomaticSize(); StopTimers(window); Settle(window);
                Check(settings.OverlayWidth == 0 && settings.OverlayHeight == 0 && changes == 2, "Restoring automatic size must clear both saved dimensions in one update.");
                Check(window.ClientSize == fullAutomaticSize && Field<int>(window, "contentOffset") == 0, "Restoring automatic size must fit the content again without stale scrolling or blank rows.");
                Point edge = window.PointToScreen(new Point(1, Field<int>(window, "headerHeight") + 1));
                window.TickHover(edge, 4000); window.TickHover(edge, 4350);
                Check(!window.DetailsVisible, "Resting on a resize border must not open a metric detail.");
                Save(window, Path.Combine(output, "fixture-overlay-restored.png")); window.Hide();
            }
        }

        static Snapshot Fixture(int processes)
        {
            var sample = new Snapshot {
                Time = new DateTime(2026, 11, 20, 12, 0, 0), CpuAvailable = true, CpuPercent = 18.4,
                MemoryTotal = 16L * 1024 * 1024 * 1024, MemoryUsed = 8L * 1024 * 1024 * 1024, MemoryPercent = 50,
                RatesWarmedUp = true, NetworkReceiveBytes = 128 * 1024 * 1024, NetworkSendBytes = 4 * 1024 * 1024, ProcessCount = processes
            };
            for (int index = 0; index < processes; index++) sample.Processes.Add(new ProcessSample {
                Id = 200 + index, Name = "Fixture Program " + (index + 1), CpuAvailable = true, CpuPercent = 15 - index,
                MemoryAvailable = true, MemoryBytes = (128L + index) * 1024 * 1024
            });
            return sample;
        }
        static Point MetricPoint(FloatingWindow window, string key)
        {
            for (int y = 0; y < window.Height; y++) { Point candidate = new Point(window.Width / 2, y); if (window.MetricAt(candidate) == key) return new Point(candidate.X, y + 1); }
            throw new InvalidOperationException("Synthetic metric is not visible: " + key);
        }
        static object GetField(object owner, string name) { return owner.GetType().GetField(name, PrivateInstance).GetValue(owner); }
        static T Field<T>(object owner, string name) { return (T)GetField(owner, name); }
        static void InvokeMouse(FloatingWindow window, string method, MouseEventArgs value) { typeof(FloatingWindow).GetMethod(method, PrivateInstance).Invoke(window, new object[] { value }); }
        static Button Button(Control root, string name) { return Descendants(root).OfType<Button>().Single(x => x.Name == name); }
        static IEnumerable<Control> Descendants(Control root) { foreach (Control child in root.Controls) { yield return child; foreach (Control nested in Descendants(child)) yield return nested; } }
        static void StopTimers(FloatingWindow window) { foreach (FieldInfo field in typeof(FloatingWindow).GetFields(PrivateInstance)) { var timer = field.GetValue(window) as System.Windows.Forms.Timer; if (timer != null) timer.Stop(); } }
        static void Settle(Form form) { form.PerformLayout(); Application.DoEvents(); form.Refresh(); Application.DoEvents(); }
        static void Save(Form form, string file) { using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size)); image.Save(file, ImageFormat.Png); } Check(new FileInfo(file).Length > 1024, "Synthetic resize screenshot was empty."); Console.WriteLine("SHOT SYNTHETIC " + Path.GetFileName(file)); }
        static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
