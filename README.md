# Kismet Studio

在 Windows 上阅读已编译的 Unreal Engine 蓝图。沿着执行线和数据线追踪函数，展开单个事件，或从蓝图调用点跳到 Win64 原生实现，核对伪代码、汇编与寄存器变化。

[下载 Windows x64 版](https://github.com/CCB-TEAM/KismetStudio/releases/latest) · [使用指南](docs/guide.md) · [命令行导出](docs/guide.md#兼容文件与命令行) · [从源码构建](#从源码构建)

## 读一张蓝图

下面的 `IsMyCard` 有两个分支。沿白色执行线看，两条路径都写入 `Yes`，然后到达同一个返回节点。沿红色数据线看，返回值取决于实际走过的分支。遇到这种情况，还原图会保留两处赋值。如果返回前只有一次明确的输出赋值，查看器会把数据线直接接到返回引脚。

![IsMyCard 的入口、两条执行路径、布尔返回值和右侧类默认值面板](docs/screenshots/blueprint.jpg)

- **还原图与展开图**　切换视图，对照编译器临时变量、结构体构造、枚举分支和循环。单击节点可追溯脚本偏移。
- **统一事件图**　从 `ExecuteUbergraph` 的分派入口追踪各个事件。双击事件入口，单独阅读该事件的可达分支。
- **跨资产导航**　添加参考文件夹或 Pak 后，查看器会按声明所属类和父类查找目标。需要对照多个函数时，可以分别打开标签页。

## 从调用点进入原生函数

配置参考 EXE 和原生 jmap 后，选中有原生声明的蓝图调用节点，按 **F12**。也可以从左侧 **C++ 函数** 按类名、函数名或地址搜索。

![GetVisualFidelity 的伪代码、对应汇编和第 4 步的寄存器变化](docs/screenshots/native-vm.jpg)

图中选中了 `rsp -= 0x20`。下方显示同一地址的汇编，右侧显示这一步前后的栈指针和标志位。按住 **Ctrl** 单击带下划线的调用目标可以继续追踪，按 **Alt + ←** 返回调用点。

切换到 **控制流** 可以查看静态基本块。**VM 控制流** 在图上标出给定输入下走过的路径。虚线表示本次模拟没有走过该分支。模拟器在本地解释 B2R2 LowUIR，遇到未知条件、调用边界或预算上限会停下，不启动参考程序。

## 第一次打开

1. 从 [Releases](https://github.com/CCB-TEAM/KismetStudio/releases) 下载名称以 `win-x64.zip` 结尾的压缩包，完整解压，运行 `KismetStudio.exe`。发行包自带 .NET 运行时。
2. 在工程设置中按需添加下表中的文件。点击 **进入工程** 后，从左侧选择函数或事件。按 **F** 看全图，按 **Home** 回到入口。
3. 按 **Ctrl + S** 保存 `.k2project` 工程。要保留手工调整的布局，使用 **导出图** 保存 `.k2graph` 快照。

| 想查看的内容 | 需要准备的文件 |
| --- | --- |
| 蓝图函数与事件 | `.uasset` 和它配套的 `.uexp` 等文件。使用无版本属性时，还需要同一构建的主 jmap |
| 其他蓝图中的声明 | 可选的参考目录或 `.pak`，建议从 Content 目录开始 |
| Win64 原生函数 | AMD64 EXE 和匹配该 EXE 构建的原生 jmap。原生映射留空时跟随主映射 |
| 已保存的图 | 直接打开 `.k2graph`，无需原工程 |

截图使用本地工程演示。发行包不附带游戏资产、映射、项目文件或密钥。请仅使用有权分析的文件。还原布局和伪代码用于阅读与定位，不能恢复编译前的编辑器坐标，也不保证导出的 C++ 可以编译。查看器不会写回 UE 资产。

## 从源码构建

使用 Windows x64、Git 和 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10)。在仓库根目录打开 PowerShell，运行以下命令。

~~~powershell
.\scripts\fetch-deps.ps1
dotnet build .\KismetStudio.csproj -c Release -p:CUE4PARSE_SKIP_NATIVE=true
~~~

脚本将两个依赖的固定版本放入 `artifacts/deps`。已有本地检出时也可跳过脚本，通过 `-p:CueRoot=...` 指向 CUE4Parse 仓库根目录，通过 `-p:PsychRoot=...` 指向 Psychokinesis 的 `src` 目录。

| 组件 | 用途 |
| --- | --- |
| [CUE4Parse](https://github.com/FabianFG/CUE4Parse/tree/a098f0b6f87372e95d42701216159961eb691948) | 反序列化资产、属性和 Kismet 字节码 |
| [Nodify](https://github.com/miroiu/nodify) · WPF | 绘制蓝图、连线与编辑器画布 |
| [Psychokinesis](https://github.com/vekolyram/Psychokinesis/tree/44b9a1adb1f404b7b69b8a04f7b6f7a2b974e781) · [B2R2](https://github.com/B2R2-org/B2R2) | 解码指令、还原原生函数和模拟单函数路径 |

更多细节见[使用指南](docs/guide.md)，包括版本匹配、输出参数、模拟边界和命令行导出参数。
