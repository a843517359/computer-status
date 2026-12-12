# 第三方许可与源码

青衡通过独立的原始 DLL 调用以下开源库，没有修改这些库。可以用 ABI 兼容版本替换独立 DLL。第三方组件继续遵循各自的许可证，项目根目录的 LICENSE 只适用于青衡自身代码。

| 组件 | 版本 | 许可证 | 版权与源码 |
| --- | --- | --- | --- |
| LibreHardwareMonitorLib | 0.9.6 | MPL-2.0；部分内嵌代码另有许可 | LibreHardwareMonitor；[准确版本源码](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/3d331e3370efb858411f19511373eff65a218701) |
| DiskInfoToolkit | 1.1.2 | MPL-2.0 | Florian K.；[准确版本源码](https://github.com/Blacktempel/DiskInfoToolkit/tree/25319eae5781e75bcf141e844ceab2afe94d40ea) |
| RAMSPDToolkit-NDD | 1.4.2 | MPL-2.0 | Florian K.；[准确版本源码](https://github.com/Blacktempel/RAMSPDToolkit/tree/3b47b960e0830fef344624ad5e389675d5f0a1ce) |
| BlackSharp.Core | 1.0.7 | MPL-2.0 | Florian K.；[准确版本源码](https://github.com/Blacktempel/BlackSharp/tree/c70b735c6cec123ee8a046ac4a0bc6c606f52cf0) |
| HidSharp | 2.6.4 | Apache-2.0 | Copyright 2010-2025 James F. Bellinger；[官方 2.6.4 源码与示例包](https://software.seekye.com/files/oss/hidsharp/HIDSharp264.zip)、[官方源码仓库](https://github.com/SeekHisKingdom/HIDSharp) |
| System.Management | 10.0.2 | MIT | © Microsoft Corporation；[源码](https://github.com/dotnet/dotnet/tree/44525024595742ebe09023abe709df51de65009b)；运行时使用 Windows .NET Framework 自带程序集 |
| System.Memory | 4.6.3 | MIT | © Microsoft Corporation；[源码](https://github.com/dotnet/maintenance-packages/tree/f62ca0009b038cab4725a720f386623a969d73ad) |
| System.Buffers | 4.6.1 | MIT | © Microsoft Corporation；[源码](https://github.com/dotnet/maintenance-packages/tree/6b84308c9ad012f53240d72c1d716d7e42546483) |
| System.Numerics.Vectors | 4.6.1 | MIT | © Microsoft Corporation；[源码](https://github.com/dotnet/maintenance-packages/tree/6b84308c9ad012f53240d72c1d716d7e42546483) |
| System.Runtime.CompilerServices.Unsafe | 6.1.2 | MIT | © Microsoft Corporation；[源码](https://github.com/dotnet/maintenance-packages/tree/f62ca0009b038cab4725a720f386623a969d73ad) |
| System.Threading.AccessControl | 10.0.3 | MIT | © Microsoft Corporation；[源码](https://github.com/dotnet/dotnet/tree/c2435c3e0f46de784341ac3ed62863ce77e117b4) |
| System.Security.AccessControl | 6.0.0 | MIT | © Microsoft Corporation；[源码](https://github.com/dotnet/runtime/tree/4822e3c3aa77eb82b2fb33c9321f923cf11ddde6) |
| System.Security.Principal.Windows | 5.0.0 | MIT | © Microsoft Corporation；[源码](https://github.com/dotnet/runtime/tree/cf258a14b70ad9069470a108f13765e0e5988f51) |

本目录包含：

- `MPL-2.0.txt`：LibreHardwareMonitor 准确版本附带的 Mozilla Public License 2.0 全文。
- `LibreHardwareMonitor-THIRD-PARTY-NOTICES.txt`：准确版本的完整上游第三方通知，包含 PawnIO.Modules 的 LGPL-2.1 全文及其他上游通知。该通知不能省略。
- `LibreHardwareMonitor-README.md`：准确版本的上游使用说明与许可说明。
- `HidSharp-LICENSE.txt` 与 `HidSharp-NOTICE.txt`：Apache 许可全文与上游版权通知。
- `MIT-Microsoft.txt`：Microsoft NuGet 包原带的 MIT 许可与版权通知。
- 各组件的 `.nuspec`：原包发布元数据，保留上游版权、原始许可声明、源码 commit 和依赖声明。

上表源码链接提供生成这些未修改库的上游 Source Code Form。分发二进制时应保留本目录、`../sensors-lock.json` 和这些源码链接；不要将这些依赖标为青衡自己的 MIT 代码。硬件内核访问驱动的独立安装与其许可证不属于本目录 DLL 恢复步骤。
