# 电脑状态监测开源项目调研与实现取舍

核查日期：2026-10-22。目标环境：Windows 本地电脑。目标是在较低常驻开销下，覆盖日常资源状态、异常定位和常用管理入口。本文只使用官方仓库、项目文档和 Microsoft API 文档；许可证以链接的仓库文件为准，后续版本可能改变。

## 结论

本项目选用 **C# / Windows .NET Framework / 原生 WinForms / Windows 系统 API**。基础采集不引入第三方包，不需要 Python、Node.js、浏览器内核、云端服务或数据库。这里的“无依赖”指无第三方运行时和组件依赖；程序仍需要 Windows 提供的 .NET Framework 与系统组件。

下表记录基础版本的功能与工程取舍，psutil 是调研对象，不是本项目依赖。后续 1.3 已按固定版本集成 LibreHardwareMonitorLib，1.5 按文末调研集成独立 smartctl 工具；当前组件、版权与源码分发方式以 `THIRD_PARTY_NOTICES.md` 为准。外部只读 LibreHardwareMonitor WMI 通道仍可兼容，其版本限制见后文，不能把它描述为当前所有 LibreHardwareMonitor 版本均支持的接口。

## 六个项目对比

| 项目及官方仓库 | 定位与 Windows 支持 | 官方许可证 | 借鉴点与边界 |
| --- | --- | --- | --- |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 提供 Windows 图形应用及 .NET 硬件采集库，涵盖主板、CPU、GPU、磁盘等设备的温度、风扇、负载、时钟与电压 | [MPL-2.0](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/master/LICENSE)，部分组件另有条款 | 适合补充硬件传感器。官方说明部分传感器需要管理员，不同主板实现存在差异；接口存在版本变化，不能保证所有设备提供所有数据。 |
| [TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor) | Windows 网速、CPU、内存悬浮窗与任务栏监测，带历史流量、插件和硬件监测选项 | [Anti-996 1.0](https://github.com/zhongyang219/TrafficMonitor/blob/master/LICENSE)，[中文许可](https://github.com/zhongyang219/TrafficMonitor/blob/master/LICENSE_CN) | 借鉴紧凑常驻显示、Lite 版本与硬件扩展分离。官方 FAQ 说明传感器功能可能增加 CPU / 内存消耗，并有设备兼容性问题。此许可证不是 MIT 或 GPL。 |
| [Glances](https://github.com/nicolargo/glances) | Python 跨平台监测器，含终端、Web、导出和远程模式；官方提供 Windows 安装说明 | [LGPL-3.0](https://github.com/nicolargo/glances/blob/develop/COPYING) | 借鉴指标分区、阈值、进程与网络概览。Windows 需要 Python，终端使用 windows-curses，Web 模式另有依赖；不是本项目选用的部署形态。 |
| [bottom](https://github.com/ClementTsang/bottom) | Rust 终端资源与进程监测器；官方支持 Windows x86 / x64 | [MIT](https://github.com/ClementTsang/bottom/blob/main/LICENSE) | 借鉴趋势图、进程搜索排序、固定历史窗口和可调刷新。它是终端界面，跨平台功能也不代表每个平台都有相同传感器覆盖。 |
| [System Informer](https://github.com/winsiderss/systeminformer) | Windows 10+ 资源、进程、网络、服务与调试管理工具 | [MIT](https://github.com/winsiderss/systeminformer/blob/master/LICENSE.txt) | 借鉴资源占用定位、网络连接、磁盘访问、服务查看与管理入口。完整内核、调试与诊断功能超出轻量常驻工具所需。当前仓库许可证应直接核实，不能套用旧 Process Hacker 的许可印象。 |
| [psutil](https://github.com/giampaolo/psutil) | Python 系统与进程采集库，支持 Windows，提供 CPU、内存、磁盘、网络、进程、电池等接口 | [BSD-3-Clause](https://github.com/giampaolo/psutil/blob/master/LICENSE) | 适合 Python 原型与跨平台采集，但本项目直接使用 Windows / .NET API。官方温度接口仅支持 Linux / FreeBSD，风扇接口仅支持 Linux；不能用其跨平台标签推断 Windows 温度能力。 |

## 传感器能力核查

**CPU 使用率与 CPU 温度是两种不同的数据来源。** 基础系统资源可以通过 Windows API 获取；CPU 核心温度、主板风扇和电压等则受硬件、驱动、固件及权限影响。缺失值应显示“未提供”“接口不可用”或“权限不足”，不能填入估算值，也不能把其他 ACPI 温区直接标为 CPU 核心温度。

- LibreHardwareMonitor 的 [README](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor#readme) 列出支持的硬件类别，并说明部分传感器需要管理员权限。读取不到数据不等于电脑损坏。
- LibreHardwareMonitor 仓库保留的 [WMI 测试示例](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/master/LibreHardwareMonitor.Windows.Forms/TestScripts/basicwmi.py) 使用 `root\LibreHardwareMonitor` 命名空间，并要求监测程序已经运行。但官方维护者在 [issue #2143](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/issues/2143) 明确解释：WMI 在切换 .NET 10 时移除，建议集成库或使用 HTTP 端点。**本项目的 WMI 读取只兼容实际提供该接口的版本 / 构建，安装最新版并不保证可用。** 该 issue 已关闭不能解读为 WMI 已修复。
- 同一官方 issue 给出 `/metrics` 与 `/data.json` HTTP 接口。本项目已实现可选的固定本机 `http://127.0.0.1:8085/data.json` 读取，优先解析 `Type` 与 `RawValue`，兼容旧的 `Value` 单位文本，再回退旧版 WMI。仅连接用户主动启用的本机服务，限制响应大小、请求超时且不跟随重定向；本项目不自动启动外部服务器。
- [TrafficMonitor 官方 FAQ](https://github.com/zhongyang219/TrafficMonitor/blob/master/Help_en-us.md) 说明硬件监测依赖 LibreHardwareMonitor，且并非所有设备都能准确监测。其 README 的版本对比表与说明文字存在细节差异，不应据此承诺 Lite 版在所有发布版本中的 GPU / 磁盘能力。
- [Glances 传感器文档](https://glances.readthedocs.io/en/latest/aoa/sensors.html) 标注 Linux 可用，不能据总体 Windows 支持推断温度插件可用。
- [bottom 温度组件文档](https://bottom.pages.dev/nightly/usage/widgets/temperature-table/) 提及 Linux / Windows GPU 温度能力；这不等同于通用 CPU / 主板温度覆盖。
- [psutil 官方传感器 API](https://psutil.io/api/#sensors) 将温度、风扇和电池的平台支持分别列出：温度为 Linux / FreeBSD，风扇为 Linux，电池包含 Windows。

## 本项目的实现取舍

### 原生桌面与系统采集

选择 WinForms 是为了复用 Windows 现有桌面与运行环境，减少打包和常驻组件数量。使用 .NET Framework 自带类库与 Win32 API 采集基础指标；不为日常资源概览引入内核驱动或完整的调试器框架。这是工程选择，不能单凭技术栈就宣称资源占用一定低于其他项目，仍需本机实测。

可以直接核查的系统采集依据包括：

| 数据类别 | 官方 API 依据 | 实现时应注意的含义 |
| --- | --- | --- |
| CPU 负载 | [GetSystemTimes](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes) | 使用两次累计时间差计算；内核时间已包含空闲时间。超过 64 个处理器的系统存在处理器组限制，不能无条件宣传全机器覆盖。 |
| 进程快照 | [NtQuerySystemInformation](https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-ntquerysysteminformation) 的 SystemProcessInformation | 一次读取进程 CPU、工作集、线程数与启动时间，复用缓冲区减少分配；系统接口布局可能变化，因此限制 Win64 并保留托管兼容采集。 |
| 物理内存 | [GlobalMemoryStatusEx](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-globalmemorystatusex) | 分清物理内存、可用量及虚拟 / 提交相关数据；瞬时数值会变化。 |
| Windows 性能计数器 | [PerformanceCounter](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.performancecounter?view=netframework-4.8.1) | 适合补充吞吐与负载；首次采样、计数器不可用与本地化名称需要正确处理。 |
| 网卡配置与流量 | [NetworkInterface](https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.networkinterface?view=netframework-4.8.1) | 接口字节计数差除以实际经过时间得到速率；排除回环及重复聚合，区别链路带宽与实时传输速度。 |

### 轻量化策略

基础资源、进程、慢速系统信息和可选传感器使用不同采样节奏。CPU / 内存 / 网速适合短周期，静态硬件信息、服务、自启项与传感器不应全部每秒扫描。保留固定长度趋势缓存，避免无限增长；复用采集对象，释放进程、WMI 与性能计数器资源；后台采集不阻塞界面，对超时与权限错误分别降级。

默认普通权限运行。传感器失败不应使基础监测停止；程序不自动提权、下载驱动、安装服务或修改固件设置。可选硬件通道增加的外部进程开销，应与主程序开销分别说明。

### 监测与管理范围

优先覆盖 CPU、内存、磁盘空间 / 吞吐、网卡速率、进程占用、电池 / 电源、运行时长和系统概况；用进程搜索排序、服务 / 自启查看、系统工具快捷入口协助定位异常。涉及结束进程等会改变系统状态的操作应由用户明确触发，并清晰展示对象。

不把“全面管理”解释为默认修改系统：不自动杀进程，不清空工作集假装释放内存，不自动禁用服务，不调整风扇、超频或电压。磁盘空间与磁盘健康也应区分，普通占用率不能证明 SMART / NVMe 健康状态。

### 验证标准

功能验证应使用真实系统数据，并覆盖断网、多个网卡、进程退出、性能计数器不可用、普通权限、无电池和无传感器提供程序等情况。分别记录启动后的空闲资源、刷新时开销、托盘状态开销与可选外部传感器程序开销。

本文没有提供任何项目间的 CPU / 内存实测排名。最终可执行文件体积、工作集、CPU 占用、采样耗时及稳定性，应以实际生成版本在本机测试的结果为准。

## 复用与许可边界

初始基础版只参考公开功能与 API，没有捆绑第三方二进制。1.3 为直接采集硬件温度，改为原样动态链接 LibreHardwareMonitorLib 0.9.6 及其固定版本依赖，并附带独立的 PawnIO 2.2.0 签名安装器。MPL、LGPL 模块声明、HidSharp 与支持程序集许可、PawnIO GPL 与例外分别保留在 `licenses/`、`PawnIO-NOTICE.txt`；完整说明与对应源码链接见 `THIRD_PARTY_NOTICES.md` 和 `sensors-lock.json`。青衡的 MIT 许可不覆盖这些第三方文件。

## 1.4 按程序网络用量

采用 Windows 内置 ETW SystemTraceProvider 的 TCP / UDP 数据事件，无新增第三方运行库。PID 与字节数读取事件负载，结合进程创建时间避免 PID 复用误归属；不使用 EventHeader.ProcessId，也不把通用进程 I/O 当作网络流量。排除重传、ACK / copy 等非目标事件及回环地址；网卡统计和进程数据事件的口径可能不同。会话名与 GUID 为本实例唯一，正常退出 / 锁定 / 隐藏 / 暂停后仅停止自己的会话；后续软件更新使用退出通知让采集器先完成释放。

协议结构与生命周期依据：[SystemTraceProvider 会话](https://learn.microsoft.com/en-us/windows/win32/etw/configuring-and-starting-a-systemtraceprovider-session)、[TCP IPv4 数据事件](https://learn.microsoft.com/en-us/windows/win32/etw/tcpip-typegroup1)、[TCP IPv4 发送](https://learn.microsoft.com/en-us/windows/win32/etw/tcpip-sendipv4)、[TCP IPv6 数据事件](https://learn.microsoft.com/en-us/windows/win32/etw/tcpip-typegroup3)、[UDP IPv4](https://learn.microsoft.com/en-us/windows/win32/etw/udpip-typegroup1)、[UDP IPv6](https://learn.microsoft.com/en-us/windows/win32/etw/udpip-typegroup2)、[ETW 消费端与时间戳](https://learn.microsoft.com/en-us/windows/win32/api/evntrace/ns-evntrace-event_trace_logfilew)；并与微软 [PerfView KernelTraceEventParser](https://github.com/microsoft/perfview/blob/main/src/TraceEvent/Parsers/KernelTraceEventParser.cs) 交叉核对事件 GUID 与现代版本 PID / size 前缀。

---

# 硬盘检测集成调研

调研日期为 2026-10-24。仅参考项目维护者的仓库、文档和本次下载的官方 7.5 源码包。

## 选择结论

选用 **smartmontools 7.5 的 smartctl**，通过独立子进程读取 JSON，在青衡内展示结果。官方版本支持 Windows、ATA/SATA、SCSI/SAS 与 NVMe；7.5 增加了通用寿命消耗 / 可用备用空间 JSON 字段，并修复单命名空间 NVMe 自检。只随包分发需要的 CLI 和驱动数据库，不安装 smartd 服务。版本与文件哈希固定，保留 GPL-2.0-or-later 许可并随包附对应完整源代码。[官方仓库](https://github.com/smartmontools/smartmontools)、[7.5 发行说明](https://github.com/smartmontools/smartmontools/releases/tag/RELEASE_7_5)。

| 候选 | 能力与集成方式 | 本项目判断 |
| --- | --- | --- |
| smartmontools / smartctl | 原生 CLI、JSON、SMART 与设备后台自检；GPL-2.0-or-later | 直接适合现有 WinForms 界面，按需运行即可 |
| CrystalDiskInfo | Windows 完整 GUI，ATA/SATA 及部分 USB、RAID、NVMe；MIT。官方 `/CopyExit` 导出文本 | 可作为兼容性参考；移植 C++/MFC 后端或解析界面报告比 JSON 增加维护工作 |
| GSmartControl | smartctl 的 GUI，支持设备信息和自检；GPL-3.0，GTK / gtkmm | 需要的能力仍由 smartctl 提供，嵌入整套 GUI 和运行库重复 |
| Microsoft DiskSpd | 存储负载与性能测试；MIT | 适合跑分，不能替代 SMART 健康读取，本次不集成 |

对比来源：[CrystalDiskInfo README](https://github.com/hiyohiyo/CrystalDiskInfo/blob/master/README.md)、[官方命令行参数](https://crystalmark.info/en/software/crystaldiskinfo/crystaldiskinfo-advanced-features/)、[MIT 许可](https://crystalmark.info/en/software/crystaldiskinfo/crystaldiskinfo-license/)、[GSmartControl](https://gsmartcontrol.shaduri.dev/)、[运行依赖](https://gsmartcontrol.shaduri.dev/software-requirements)、[DiskSpd](https://github.com/microsoft/diskspd)。

## 实施边界

提供手动扫描、健康与温度、寿命消耗、累计读写、通电时间、错误 / 自检记录；缺失值保持未知，不能用 WMI 的 OK 替代 SMART 通过，也不能把寿命消耗当作故障倒计时。短 / 长后台自检须用户选择磁盘并显式启动，提供中止和刷新结果。不要自动开启 SMART、运行修复 / 写入扫描、安装常驻服务或进入 captive 模式。

Windows 权限需按实际设备判断：7.5 手册明确，使用系统 stornvme.sys 驱动的 NVMe `-x` 查询可不要求管理员，而自检等状态改变需要管理员；其他控制器、ATA 和 USB 桥可能需要权限或无法透传。不要在读取前统一拦截普通用户模式。权限不足时清楚显示原因，保留其他磁盘的成功数据。

设备发现可用 `--scan` / `--scan-open`；后者还打开并探测设备，可能唤醒休眠盘。查询使用发现的设备类型和路径，固定允许的命令参数。按需查询无需高频接入每两秒采集。自检用 `-t short` / `-t long`，中止用 `-X`，不加 `-C` 或 `-t force`；设备 / 桥接芯片不支持时显示实际错误，不宣称全盘兼容。[官方手册](https://github.com/smartmontools/smartmontools/blob/RELEASE_7_5/smartmontools/smartctl.8.in)；具体 7.5 语义以 `vendor/downloads/smartmontools-7.5.tar.gz` 内 `smartctl.8.in` 为准。

## 解析核对提示

- smartctl 的退出码是位掩码：打开 / 命令错误与磁盘失败、历史错误可以组合；不能将任何非零退出都当作无法读取而丢掉 JSON。
- ATA 自检支持：`ata_smart_data.capabilities.self_tests_supported`；NVMe：`nvme_optional_admin_commands.self_test`。
- ATA 状态：`ata_smart_data.self_test.status`；NVMe 状态：`nvme_self_test_log.current_self_test_operation` 与 `current_self_test_completion_percent`。
- 7.5 通用字段：`endurance_used.current_percent`、`spare_available.current_percent` / `threshold_percent`。ATA 厂商原始值不作通用寿命公式。
- `-j=v` 可提供超出安全整数范围计数的 `_s` 字符串；NVMe 128 位累计量应保留精度。
- `-n standby` 仅适用于 ATA / SCSI；默认低功耗退出码 2 与打开失败混淆，可显式指定独立状态，且自动设备探测仍可能唤醒设备。

以上字段已按官方 7.5 包内 `ataprint.cpp`、`nvmeprint.cpp` 与 `smartctl.8.in` 核对。没有安装程序、实际启动自检或请求管理员权限。
