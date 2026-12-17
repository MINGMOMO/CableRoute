# CableRoute · 电缆敷设

Cable tray routing and cable quantity takeoff for Autodesk Revit 2020.

从 Revit 模型读取桥架与连接件，按设备起终点查找敷设路径，计算长度并在模型中显示路线。可用工作台批量算量，也可点选设备检查单条路线。算量前请检查桥架连通性，复核实际施工余量。

## 编译与测试

在 Windows 上安装 Visual Studio 2022 Build Tools（.NET 桌面构建工具和 .NET Framework 4.8 开发包）。插件需要本机 Revit 2020 提供的 RevitAPI.dll 和 RevitAPIUI.dll。仓库不分发 Autodesk 程序集。

在仓库根目录打开 Developer PowerShell，执行以下命令。前两步只测试核心逻辑，无需启动 Revit。

~~~powershell
msbuild Tests\CableRoute.Tests.csproj /p:Configuration=Release
.\Tests\bin\Release\CableRoute.Tests.exe
msbuild CableRoute.csproj /p:Configuration=Release
~~~

默认查找系统 Program Files 下的 Autodesk\Revit 2020。自定义安装目录可在最后一条命令中追加参数，例如 `/p:RevitApiDir=D:\Revit2020\`，保留末尾反斜杠。

## 安装与使用

1. 关闭 Revit。若已安装 CableRoute，请先备份原插件并避免重复注册同一 AddInId。
2. 将 CableRoute.addin 放到 `%APPDATA%\Autodesk\Revit\Addins\2020\`，在该目录创建 CableRoute 子目录，将 bin\Release\CableRoute.dll 放入其中。
3. 打开含桥架的项目副本，进入 **RevitHarness → 电缆敷设**，使用点选快速算量检查起终点和路径。检查后可清除路径示意。

Core 包含路径计算、长度和台账逻辑，Revit 负责模型交互，UI 包含工作台界面，Tests 提供自动化测试。提交问题时请用脱敏的最小示例说明桥架连接、期望路径与实际结果。

## License

[MIT](LICENSE)
