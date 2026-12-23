# AutoCAD 通用大样图库管理器 (`CTLIB`)

一款轻量、零外部依赖、直接运行在 AutoCAD 内的通用大样/节点图库管理插件，支持 **AutoCAD 2018 ~ 2026+（64位）**。

> 原生内置于 [CAD-TOOLS](https://github.com/jjcool12358/CAD-TOOLS) 工具合集，现拆分为独立开源插件仓库，方便结构/建筑工程师单独安装、团队分享与二次定制。

---

## 核心特性

- **全版本 AutoCAD 兼容**：同一份插件包内置 `.NET 4.8`（AutoCAD 2018~2024）与 `.NET 8`（AutoCAD 2025~2026+）双编译产物，按需自动加载，零启动拖慢。
- **真彩色高保真预览**：优先调用 AutoCAD 原生离屏图形系统真彩色渲染缩略图（完整保留图层色、线宽、标注、字体与块参照），并自动缓存到本机以实现秒开。
- **单件入库 & 智能批量拆分入库**：
  - **单件入库**：框选图元并指定基点（回车默认包围盒左下角），自动递归提取大样标题并弹窗确认分类（同名可选覆盖或自动 `_2`）。
  - **批量拆分入库**：框选整张大样总图，自动按图块/封闭图框/散线间距聚类拆分并编号，支持直接在 CAD 画面拖动范围框夹点微调后「重新识别」，表格每行均可单独改名与指定目标分类。
  - **导出保真**：统一导出为 **AutoCAD 2018 DWG**，基点归零且完整保留原图图层、线型、文字与标注样式，绝不修改原图纸。
- **实时预览放置（Jig）**：双击缩略图或点「插入到 CAD」，窗口自动后置切回 CAD 绘图区，随鼠标实时预览放置（支持 `[比例(S)/旋转90°(R)]`）；默认自动炸开为独立图元（单步 `Ctrl+Z` 可撤回），也可勾选「以块插入」。
- **适用条件记录与双击编辑**：支持为每个大样填写「适用条件」（双击进入编辑态），数据统一保存在根目录 `index.json`，保持子文件夹干净纯 DWG。
- **院标库维护模式 + 版本号标识**：
  - 「内置院标库」默认锁定只读防误改；输入维护口令（默认 `88888888`，定位为团队防误改锁）即可在界面中直接增删改移内置大样与编辑适用条件，并支持修改院标版本号与日期。
- **团队分享（ZIP 一键导出/导入）**：支持将「我的图库」全部分类、DWG 与适用条件一键打包为 `.zip` 发给同事，对方一键导入即可保留分类与适用条件。

---

## 快速安装（推荐）

1. 前往右侧 **[Releases](https://github.com/jjcool12358/AutoCAD-Detail-Library/releases)** 下载最新版 `AutoCAD-Detail-Library-v1.0.0.zip` 并解压到任意文件夹。
2. 关闭正在运行的 AutoCAD，双击运行解压目录中的 **`一键安装.bat`**（无需管理员权限，自动安装到 `%APPDATA%\Autodesk\ApplicationPlugins\CadDetailLibrary.bundle`）。
3. 打开 AutoCAD，在命令行输入 **`CTLIB`** 即可打开图库管理器。
4. 如需卸载，关闭 AutoCAD 后双击 **`一键卸载.bat`** 即可。

---

## 数据存储说明（便携式设计）

- **内置院标库**：`CadDetailLibrary.bundle\Contents\Windows\Library\Builtin\`
- **我的图库（默认）**：`CadDetailLibrary.bundle\Contents\Windows\Library\User\`（若插件安装目录只读，自动回退至 `%APPDATA%\CadDetailLibrary\Library`；也可在界面点击「图库路径...」随时切换为本地目录或局域网共享目录）。

---

## 从源码构建

需要 .NET 8 SDK，以及本机安装的 AutoCAD（可通过 `-p:AutoCadDir=...` 指定 SDK 路径）：

```powershell
# 编译 net48 + net8.0-windows 双目标
dotnet build src\CadDetailLibrary\CadDetailLibrary.csproj -c Release

# 运行单元测试
dotnet test tests\CadDetailLibrary.Tests\CadDetailLibrary.Tests.csproj -c Release

# 一键打包发布压缩包到 dist\
.\scripts\build-release.ps1
```

---

## 开源协议

基于 [MIT License](LICENSE) 开源，欢迎 Star、Fork 与提交 Issue / PR。
