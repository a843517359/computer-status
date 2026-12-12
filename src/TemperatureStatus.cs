namespace QingMonitor
{
    internal enum TemperatureState
    {
        Missing, Available, Disabled, Waiting, Expired, NeedsDriver, NeedsAdministrator
    }

    // Paint and hover code only inspect the snapshot. Hardware access checks
    // run with the sensor batch, or while the user has the support dialog open.
    internal static class TemperatureStatus
    {
        public static TemperatureState CpuAccess(bool installed, bool administrator)
        {
            if (!installed) return TemperatureState.NeedsDriver;
            return administrator ? TemperatureState.Missing : TemperatureState.NeedsAdministrator;
        }

        public static TemperatureState Resolve(bool gpu, Snapshot sample, Settings settings, string reading)
        {
            if (settings != null && !settings.EnableSensors) return TemperatureState.Disabled;
            if (sample == null || sample.TemperaturePending) return TemperatureState.Waiting;
            if (reading != "—") return TemperatureState.Available;
            if (sample.ExpiredTemperatures != null && sample.ExpiredTemperatures.Exists(
                x => SensorClassification.IsTemperature(x, gpu) && (!gpu || GpuSelection.Matches(x, settings))))
                return TemperatureState.Expired;
            return gpu ? TemperatureState.Missing : sample.CpuTemperatureAccess;
        }

        public static string Caption(TemperatureState state)
        {
            switch (state)
            {
                case TemperatureState.Disabled: return "采集已关";
                case TemperatureState.Waiting: return "待采样";
                case TemperatureState.Expired: return "已过期";
                case TemperatureState.NeedsDriver: return "缺驱动";
                case TemperatureState.NeedsAdministrator: return "需管理员";
                default: return "无读数";
            }
        }

        public static string Display(string key, Snapshot sample, Settings settings)
        {
            string reading = OverlayMetrics.Value(key, sample, settings);
            TemperatureState state = Resolve(key == "gpuTemp", sample, settings, reading);
            return state == TemperatureState.Available ? reading : Caption(state);
        }

        public static string Explain(TemperatureState state, bool gpu, Settings settings)
        {
            switch (state)
            {
                case TemperatureState.Disabled: return "开启内置硬件温度采集后即可开始读取。";
                case TemperatureState.Waiting: return "正在等待首次硬件读数。";
                case TemperatureState.Expired: return "上次读数已失效，正在等待新样本。";
                case TemperatureState.NeedsDriver: return "未检测到 PawnIO，请安装 CPU 温度支持。";
                case TemperatureState.NeedsAdministrator: return "PawnIO 已安装，请选择“管理员模式重启”。";
                case TemperatureState.Available: return "已取得有效温度。";
                default:
                    if (!gpu) return "未取得有效温度，请在“系统与传感器”查看采集提示。";
                    return GpuSelection.IsPinned(settings)
                        ? "所选显卡没有返回核心或热点温度，请检查悬浮窗的显卡选择。"
                        : "未取得核心或热点温度，请检查显卡驱动和设备支持。";
            }
        }
    }
}
