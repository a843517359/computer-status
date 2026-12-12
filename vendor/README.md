# 内置硬件传感器依赖

此目录提供青衡的本地传感器库。采集直接调用 LibreHardwareMonitorLib，不需要另开 LibreHardwareMonitor 窗口、Web Server 或监听端口。

- 目标平台：Windows x64 / .NET Framework 4.7.2。
- 运行时：`runtime/` 中 12 个原始托管 DLL，合计 2.88 MiB。
- `packages/` 是开发用的 13 个官方 NuGet 下载缓存，不随免安装程序分发。
- `hardware/PawnIO_setup.exe` 是构建完整包所需的官方安装器。恢复脚本只下载并核验文件，安装驱动需要用户另行操作。
- `sensors-lock.json` 固定包版本、官方下载 URL、包及 DLL 的 SHA256、依赖组、程序集标识、版权、许可证和源码链接。
- `licenses/` 保存第三方许可全文、上游通知与发布包原始 nuspec。

从项目根目录恢复并验证：

```powershell
./restore-sensors.ps1             # 缺少缓存时从固定的官方地址下载；只解包，不运行第三方程序
./restore-sensors.ps1 -Offline    # 使用本地缓存还原，不访问网络
./restore-sensors.ps1 -Offline -VerifyOnly
```

已有下载包与锁中哈希不符时立即失败。默认恢复可用经过校验的包修复缺失或损坏的输出 DLL。`-VerifyOnly` 只验证，不写入文件。恢复脚本不安装驱动、服务、计划任务或任何安装器。

运行时选取的是 `runtimes/win-x64/lib/net472/LibreHardwareMonitorLib.dll`，没有使用 `ref/` 里的编译引用 DLL。其他库使用兼容的 net472、net462、net461 或 net35 资产。System.Management 10.0.2 的 net462 资产是 `_._`，因此由 Windows .NET Framework 提供 System.Management 程序集；不能复制其 netstandard2.0 占位实现。BlackSharp.Core 固定 1.0.7，满足两个上游包的最低版本要求。

CPU 寄存器与主板温度的可用性还取决于上游支持的硬件、权限与 PawnIO 驱动；GPU 温度也取决于显卡驱动提供的接口。打包这些 DLL 不意味着所有传感器在所有电脑上都可读取。

第三方分发与源码信息见 [licenses/README.md](licenses/README.md)。青衡自身的许可证不替代这些依赖的许可证。
