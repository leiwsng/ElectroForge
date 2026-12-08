# 第三方许可与来源

ElectroForge 自有工程格式、代码、符号绘制、图标与文本工具条、文档、样例和测试采用 [MIT 许可](LICENSE)。

| 部件及版权 | 版本或源码基准 | 许可与使用范围 |
| --- | --- | --- |
| ngspice，© 1985–2018 Regents of the University of California and others，© 2026 ngspice team 等 | 官方 Windows x64 47，镜像 `a80f6e3e95d51534905b1f23410a951802666656`。官方 `ngspice-47_64.7z` 的 SHA-256 是 `59225971bd68cdd1199443649aa4615a9e6d684933f205ab49006a3942518f5a`。 | 主体 Modified BSD。使用原版控制台程序、代码模型、初始化脚本及运行库。未修改上游文件。原 `COPYING` 与 `AUTHORS` 位于 `solver`。 [官方二进制和源码归档](https://sourceforge.net/projects/ngspice/files/ng-spice-rework/47/) [镜像源码与许可](https://github.com/imr/ngspice/blob/a80f6e3e95d51534905b1f23410a951802666656/COPYING) |
| Helix Toolkit WPF，© 2022 Helix Toolkit 贡献者 | 2.27.3，`fdb7a83872c7a4353ac4a13b903739c5ca1d1a48`，nupkg SHA-256 `7aa1ec52e860b2d4c2967924e570676cf8e29662b3a860a609e4b46711eb1d7f` | MIT。原 WPF DLL、LICENSE、AUTHORS，原文件未改。使用三维几何、相机控制和 OBJ/STL 解析。 [固定标签](https://github.com/helix-toolkit/helix-toolkit/tree/v2.27.3) |
| MCP TypeScript SDK，© 2024 Anthropic, PBC | npm 1.32.2，包元数据 gitHead `3b73021a0a2272c0c04c3917bcdb03398b3ec63f` | MIT。调用原 SDK 的 stdio 与服务器接口，ElectroForge 工具为自有代码。成品提供程序和依赖锁，不内置 node_modules。 [源码](https://github.com/modelcontextprotocol/typescript-sdk) [指定 npm 版本](https://www.npmjs.com/package/@modelcontextprotocol/sdk/v/1.32.2) |
| Zod，© 2025 Colin McDonnell | npm 4.3.6，包元数据 gitHead `ca3c8629c0c2715571f70b44c2433cad3db7fe4e` | MIT。MCP 工具参数校验，未修改。可选依赖的精确版本、完整性和各项许可见锁文件，各包保留其原许可证。 [源码](https://github.com/colinhacks/zod) [指定 npm 版本](https://www.npmjs.com/package/zod/v/4.3.6) |
| Windows .NET Framework、Microsoft YaHei UI、Segoe UI，Microsoft Corporation | 系统 WinForms/WPF 及 `Microsoft.VisualBasic.FileIO.TextFieldParser` | 使用系统安装的 GUI、CSV 解析器和字体，安装包中无字体或 Framework 文件。 |

## ngspice 47 Windows 原包的运行库

以下文件来自同一 ngspice 47 包，未修改。对应版本的上游许可文本随 `licenses` 目录交付。

| 文件 | 二进制来源、版权与许可 |
| --- | --- |
| `samplerate.dll` | 二进制自报 libsamplerate 0.2.2，© 2002–2008 Erik de Castro Lopo。BSD-2-Clause。SHA-256 `2e24802f94b584173de7358a5f26d3147226f417dcebeb69bee98994022483ce`。 [源码与许可](https://github.com/libsndfile/libsamplerate/tree/0.2.2) |
| `sndfile.dll` | libsndfile 1.2.2，© 1999–2012 Erik de Castro Lopo 等，LGPL-2.1-or-later。SHA-256 `4e3bd2de8e1485110eaebef8e1239471f73d608773831c323bf528e05645655e`。二进制也含 FLAC 1.4.2、Opus 1.4、Vorbis 1.3.7 的版本字符串，涉及 Xiph.Org Foundation 等的 BSD 系列许可。 [libsndfile 源码](https://github.com/libsndfile/libsndfile/tree/1.2.2) [FLAC](https://github.com/xiph/flac/tree/1.4.2) [Opus](https://github.com/xiph/opus/tree/v1.4) [Vorbis](https://github.com/xiph/vorbis/tree/v1.3.7) |
| `libomp140.x86_64.dll` | 来自 ngspice 47 原包，PE 声明 LLVM、产品版本 5.0。SHA-256 `644c49149f8a5d9275a83e9331a0adbd14620f930190e985d30b842107123597`。随附 LLVM OpenMP 5.0 上游 NCSA/MIT 许可。原包未标明该 DLL 的具体重编译提交。 [OpenMP 5.0 源码树](https://github.com/llvm-mirror/openmp/tree/release_50) |

`COPYING` 列出的适用条目包括 LGPL 的 KLU 与 numparam，以及 XSPICE 的 GPLv2 或更新版本的表模型。成品携带原版 `table.cm`。MPL 等其他条目以原清单和实际构建为准。另行再分发时，按实际二进制随附通知和相应的完整对应源码，或提供许可证允许且能兑现的取得方式。对于适用的 LGPL 组合，保障替换、重新链接及调试修改的权利，并按相应版本提供需要的源码、构建材料或对象文件。进程边界不能代替许可判断。源码链接标识对应的上游版本，本机交付尚未复现原 Windows 包的全部构建配置及音频运行库的传递组成。涉及 AGPL 的上游如将来采用，还须核对交互网络服务的源码义务。 [ngspice 许可全文](https://github.com/imr/ngspice/blob/a80f6e3e95d51534905b1f23410a951802666656/COPYING)

## 模型与资产

- 标准无源件与电压源使用 SPICE 基础模型。LED、光控、温控与等效风扇是 ElectroForge 示例的通用参数组合，来源和假设见 [架构](docs/ARCHITECTURE.md)。
- 三维设备块、连线及内置仿真专用符号由代码生成。
- `monitor.csv` 是 ElectroForge 自建的合成测量示例。用户选择的照片、固件和 OBJ/STL 仅保留本地引用。
- KiCad 官方符号库由 KiCad 社区维护。本发行在 `kicad-symbols-9.0.0` 目录随附 9.0.0 标签下未经修改的 Device、Diode、Simulation_SPICE 和 Switch 四个库，以及同版本的原始 LICENSE.md。库文件适用 CC BY-SA 4.0 与 KiCad 库例外条款。电路编辑器读取图形与引脚并映射到 ElectroForge 求解模型，工程保留库标识。 [9.0.0 源码与许可](https://gitlab.com/kicad/libraries/kicad-symbols/-/tree/9.0.0)
