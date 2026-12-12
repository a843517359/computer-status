using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace QingMonitor
{
    public static class SensorSupport
    {
        public const string DriverSha256 = "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032";
        public static readonly string InstallerPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hardware", "PawnIO_setup.exe");

        public static bool IsAdministrator { get { return EmbeddedSensorReader.IsAdministrator; } }
        public static bool PawnIoInstalled { get { return EmbeddedSensorReader.PawnIoInstalled; } }

        public static void VerifyInstaller()
        {
            if (!File.Exists(InstallerPath))
                throw new FileNotFoundException("温度驱动安装包缺失，请使用包含 hardware 文件夹的完整青衡压缩包。", InstallerPath);
            string actual;
            using (SHA256 algorithm = SHA256.Create())
            using (FileStream stream = new FileStream(InstallerPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                actual = BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            if (!string.Equals(actual, DriverSha256, StringComparison.Ordinal))
                throw new InvalidDataException("温度驱动安装包校验不通过，已停止启动。请重新解压完整青衡压缩包。");
        }
    }

    public sealed class SensorSupportDialog : Form
    {
        readonly Font bodyFont, headingFont;
        readonly Action restartAsAdmin, enableSensors;
        readonly Settings settings;
        readonly Label mode, cpuLabel, gpuLabel, reasons, guidance, actionStatus;
        readonly Button installButton, restartButton;
        readonly bool administrator = SensorSupport.IsAdministrator;
        bool installerStarted, paused;

        public SensorSupportDialog(Snapshot snapshot, Action restartAsAdmin)
            : this(snapshot, new Settings { EnableSensors = snapshot == null || !snapshot.TemperatureDisabled }, restartAsAdmin, null) { }

        public SensorSupportDialog(Snapshot snapshot, Settings settings, Action restartAsAdmin, Action enableSensors)
        {
            this.settings = settings;
            this.enableSensors = enableSensors;
            this.restartAsAdmin = restartAsAdmin;
            bodyFont = Theme.Font(9F);
            headingFont = Theme.Font(16F, FontStyle.Bold);
            Font = bodyFont;
            Text = "青衡 · 硬件温度支持";
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(500, 354);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(22, 18, 22, 16) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 35, 32, 48, 77, 42, 46 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(layout);

            var title = TextLabel("硬件温度", Theme.Text);
            title.Font = headingFont;
            layout.Controls.Add(title, 0, 0);
            mode = TextLabel("", Theme.Muted);
            layout.Controls.Add(mode, 0, 1);

            var readings = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, BackColor = Theme.Surface2, Padding = new Padding(12, 0, 8, 0) };
            readings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            readings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            cpuLabel = TextLabel("", Theme.Text);
            gpuLabel = TextLabel("", Theme.Text);
            cpuLabel.Name = "cpuReading";
            gpuLabel.Name = "gpuReading";
            readings.Controls.Add(cpuLabel, 0, 0);
            readings.Controls.Add(gpuLabel, 1, 0);
            layout.Controls.Add(readings, 0, 2);

            reasons = TextLabel("", Theme.Text);
            layout.Controls.Add(reasons, 0, 3);
            guidance = TextLabel("", Theme.Muted);
            guidance.TextAlign = ContentAlignment.TopLeft;
            layout.Controls.Add(guidance, 0, 4);
            actionStatus = TextLabel("", Theme.Muted);
            actionStatus.TextAlign = ContentAlignment.TopLeft;
            layout.Controls.Add(actionStatus, 0, 5);

            var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            var primary = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            installButton = MakeButton("", "installSensorSupport", true);
            installButton.Click += InstallDriver;
            restartButton = MakeButton("管理员模式重启", "restartAsAdmin", true);
            restartButton.Click += Restart;
            primary.Controls.Add(installButton);
            primary.Controls.Add(restartButton);
            actions.Controls.Add(primary, 0, 0);
            layout.Controls.Add(actions, 0, 6);

            var close = MakeButton("关闭", "closeSensorSupport", false);
            close.Margin = new Padding(0, 0, 0, 4);
            close.DialogResult = DialogResult.Cancel;
            actions.Controls.Add(close, 1, 0);
            CancelButton = close;
            UpdateSnapshot(snapshot, false);
        }

        public void UpdateSnapshot(Snapshot snapshot, bool isPaused)
        {
            if (IsDisposed || Disposing) return;
            paused = isPaused;
            bool installed = SensorSupport.PawnIoInstalled;
            string time = snapshot == null ? "等待采样" : "采样于 " + snapshot.Time.ToString("HH:mm:ss");
            mode.Text = (administrator ? "管理员模式" : "普通模式") + (installed ? "   ·   PawnIO 已安装" : "   ·   未检测到 PawnIO")
                + (paused ? "   ·   已暂停" : "   ·   " + time);
            string cpu = OverlayMetrics.Value("cpuTemp", snapshot, settings);
            string gpu = OverlayMetrics.Value("gpuTemp", snapshot, settings);
            TemperatureState cpuState = TemperatureStatus.Resolve(false, snapshot, settings, cpu);
            TemperatureState gpuState = TemperatureStatus.Resolve(true, snapshot, settings, gpu);
            // An installer can finish while the most recent batch is still cached.
            if (cpuState == TemperatureState.NeedsDriver || cpuState == TemperatureState.NeedsAdministrator || cpuState == TemperatureState.Missing)
                cpuState = TemperatureStatus.CpuAccess(installed, administrator);
            ShowReading(cpuLabel, "CPU", cpuState, cpu);
            ShowReading(gpuLabel, "GPU", gpuState, gpu);
            reasons.Text = cpuState == gpuState && (cpuState == TemperatureState.Disabled || cpuState == TemperatureState.Waiting)
                ? TemperatureStatus.Explain(cpuState, false, settings)
                : "CPU   " + TemperatureStatus.Explain(cpuState, false, settings)
                    + "\nGPU   " + TemperatureStatus.Explain(gpuState, true, settings);
            guidance.Text = GpuSelection.IsPinned(settings) ? "监测显卡   " + GpuSelection.Model(settings)
                : "内置采集优先显示 CPU 封装温度和 GPU 核心温度。";
            bool off = !settings.EnableSensors;
            bool driverAction = cpuState == TemperatureState.NeedsDriver || cpuState == TemperatureState.Missing;
            bool canInstall = File.Exists(SensorSupport.InstallerPath);
            installButton.Text = off ? "开启温度采集" : installed ? "修复温度驱动" : "安装 CPU 温度支持";
            installButton.Visible = off ? enableSensors != null : driverAction && canInstall && !installerStarted;
            restartButton.Visible = !off && !administrator && installed && restartAsAdmin != null && cpuState != TemperatureState.Waiting;
            if (actionStatus.ForeColor == Theme.Muted)
            {
                if (paused) actionStatus.Text = "监测已暂停，继续监测后会刷新读数。";
                else if (driverAction && !canInstall) actionStatus.Text = "请从完整包恢复 hardware 文件夹中的安装程序。";
                else if (driverAction || cpuState == TemperatureState.NeedsAdministrator)
                    actionStatus.Text = "安装驱动或以管理员模式重启青衡时，Windows 会请求授权。";
                else actionStatus.Text = off ? "开启后会同时读取 CPU 和 GPU 的温度。" : "可在“系统与传感器”中查看每项读数的来源和时间。";
            }
        }

        static void ShowReading(Label label, string name, TemperatureState state, string reading)
        {
            bool ready = state == TemperatureState.Available;
            label.Text = name + "   " + (ready ? reading : TemperatureStatus.Caption(state));
            label.ForeColor = ready ? Theme.Accent : Theme.Orange;
        }

        private void InstallDriver(object sender, EventArgs e)
        {
            if (!settings.EnableSensors)
            {
                if (enableSensors != null) enableSensors();
                UpdateSnapshot(null, paused);
                return;
            }
            try
            {
                SensorSupport.VerifyInstaller();
                using (Process process = Process.Start(new ProcessStartInfo
                {
                    FileName = SensorSupport.InstallerPath,
                    Arguments = "-install",
                    Verb = "runas",
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(SensorSupport.InstallerPath)
                }))
                {
                    if (process == null) throw new InvalidOperationException("未能打开温度驱动安装向导，请稍后重试。");
                }
                actionStatus.Text = "已打开安装向导。完成安装后，请点击“管理员模式重启”；若向导要求重启电脑，请按提示操作。";
                actionStatus.ForeColor = Theme.Accent;
                installerStarted = true;
                installButton.Enabled = false;
            }
            catch (Win32Exception ex)
            {
                ShowActionError(ex.NativeErrorCode == 1223 ? "已取消管理员授权，尚未打开安装向导。可随时再次点击安装。" : "无法打开安装向导：" + ex.Message);
            }
            catch (Exception ex) { ShowActionError(ex.Message); }
        }

        private void Restart(object sender, EventArgs e)
        {
            try
            {
                if (restartAsAdmin != null) restartAsAdmin();
                Close();
            }
            catch (Win32Exception ex)
            {
                ShowActionError(ex.NativeErrorCode == 1223 ? "已取消管理员授权，青衡继续在当前模式运行。" : "无法在管理员模式重启：" + ex.Message);
            }
            catch (Exception ex) { ShowActionError("无法重启：" + ex.Message); }
        }

        private void ShowActionError(string message)
        {
            actionStatus.Text = message;
            actionStatus.ForeColor = Theme.Orange;
        }

        private static Label TextLabel(string text, Color color)
        {
            return new Label { Text = text, ForeColor = color, BackColor = Color.Transparent, Dock = DockStyle.Fill, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
        }

        private static Button MakeButton(string text, string name, bool primary)
        {
            var button = new Button { Name = name, Text = text, Dock = DockStyle.Fill, Height = 34, FlatStyle = FlatStyle.Flat, BackColor = primary ? Theme.Accent : Theme.Surface2, ForeColor = primary ? Theme.Bg : Theme.Text, Margin = new Padding(0, 0, 8, 4), UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderSize = primary ? 0 : 1;
            button.FlatAppearance.BorderColor = Theme.Border;
            return button;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { bodyFont.Dispose(); headingFont.Dispose(); }
        }
    }
}
