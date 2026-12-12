# 青衡第三方组件

青衡自行编写的代码为 MIT；以下原样动态链接的第三方库、独立命令行工具和附带的独立安装器遵守各自许可证，不适用青衡的 MIT 授权。

- **LibreHardwareMonitorLib 0.9.6**：MPL-2.0；net472 / win-x64。源码对应 commit `3d331e3370efb858411f19511373eff65a218701`：[对应源码](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/3d331e3370efb858411f19511373eff65a218701)。DLL 未作修改。原许可证、版权与包含 PawnIO.Modules 等在内的完整上游第三方声明在 `licenses/` 中。
- **DiskInfoToolkit、RAMSPDToolkit-NDD、BlackSharp.Core、HidSharp 与 Microsoft 支持程序集**：版本、原始包 URL、包哈希、运行库哈希及源码 commit 见 `sensors-lock.json`；版权、原始 nuspec 和许可证见 `licenses/README.md` 与相邻文件。系统自带 System.Management 不随软件复制。
- **PawnIO 2.2.0 安装器**：独立的官方签名发行版；GPL-2.0-or-later 与 IOCTL 模块例外，详见 `PawnIO-NOTICE.txt` 及[官方许可](https://github.com/namazso/PawnIO#license)。仅作为独立安装包存于 `hardware/`，不会在普通启动时自动运行。安装前校验固定 SHA256。
- **smartmontools 7.5 / smartctl r5714（Windows x64）**：GPL-2.0-or-later；从[官方签名 Windows 发行包](https://github.com/smartmontools/smartmontools/releases/tag/RELEASE_7_5)原样提取，使用独立进程与 JSON 输出，不链接进青衡。执行文件 SHA256 与原包附带的 `checksums64.txt` 核对；全部随包文件及对应源码哈希见 `smartmontools-lock.json`。版权、许可和上游构建说明在 `tools/smartmontools/AUTHORS.txt`、`COPYING.txt`、`INSTALL.txt`、`SOURCE-NOTICE.txt`；对应完整官方源码随包包含于 `tools/smartmontools/source/smartmontools-7.5.tar.gz`。未修改 smartctl 或 drivedb.h，不安装 smartd 服务。分发时保留这些文件及源码。

官方 NuGet 原始包下载位置与 SHA256 均锁定在清单中。`restore-sensors.ps1` 支持恢复这些精确版本，`restore-smartmontools.ps1` 恢复固定版本的独立硬盘工具与对应源码；源码仓库的 `vendor/licenses/README.md` 列出各 DLL 来源。没有重新许可、修改或混淆第三方组件。分发时请保留 `sensors/`、`licenses/`、`hardware/`、`tools/`、锁文件及本声明。
