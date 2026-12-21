# ElevationRuler — 高程标尺功能模块（PRD 开发基线 V1.4）

> **未通过发布验收**。见[正式核查报告](./docs/验收核查报告_V1.4.md)。旧报告中的 100% 结论已撤回；模板失效时禁止回退，重复实例暂隔离，禁止用于生产图纸。

面向 Bentley **OpenRoads Designer 2026**、**OpenRoads Designer 中国版 2025（OpenRoadsUltimateChina）** 与 **MicroStation 2026** 的高程标尺及线元正交转换插件仓库。

## 1. 工程结构

| 路径 | 目标框架 | 职责说明 |
|---|---|---|
| `src/ElevationScale.Core` | `netstandard2.0` | 纯领域与工作流引擎：公式 `F-01～F-29`、五种标尺样式几何 `SG-00～SG-31`、定义库 XML 与确定性导入 `IE-01～IE-34`、命名与序号 `T2-EXEC-07`、完整性/刚体平移/复制识别 `INC / F-28 / B-03-A`、视口可见性 `VIS-01～06`、表驱动状态机 `flows.json`、150 条标准提示文案 `Messages.g.cs`、Tool 1～8 业务协调器 |
| `src/ElevationScale.UI` | `net48` (WinForms) | 无 Bentley 强耦合的可独立单测 WinForms 组件：元素模板结构树下拉 `TemplateTreePicker`（`TPL-01/02`）、标尺定义结构树下拉 `DefinitionTreePicker`、高程标尺管理器 `ManagerForm` / `ParamPanel` / `PreviewBox`、Model 选择公共对话框 `ModelSelectDialog`、删除/打散三列双行表头确认框 `RemovalConfirmDialog`、Tool Settings 面板与浮动轴向菜单 |
| `src/ElevationScale.Ord` | `net48` (`x64`) | Bentley 宿主插件层：元素模板宿主服务 `ElementTemplateService`（`ElementTemplateMgr` 目录读取与放置期复制应用）、原生 `ITxnManager` 跨 Model 单撤销单元与保存点 `NativeTxn`、`NamedGroup` / `ItemTypeLibrary` 实例与单调序号持久化 `Stores`、图元构建 `RulerElementBuilder`、Civil 识别与失败诊断单元 `OrthoGeometry`、8 个交互工具与键入命令 |
| `tests/ElevationScale.Core.Tests` | `net8.0;net48` | xUnit 自动化测试套件：覆盖公式、命名、定义库、元素模板与结构树、Model 选择、Tool 1～Tool 8 全链路控制器及 `net48` 真实 WinForms 控件/高 DPI 布局交互测试 |
| `verify/` | Python 3 + pytest | 独立参照实现交叉验证（119 项 pytest）、C# 静态与文案/状态机一致性检查（0 问题）及可执行构建/测试留证日志 |

## 2. 一键构建与测试

在仓库根目录执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

`build.ps1` 将依次执行：
1. `dotnet test`（`net8.0` 65 项 + `net48` 75 项 = **140 项测试执行**）；
2. 针对本机已安装的 **ORD2026**、**ORDCN2025**、**MS2026** 分别编译 `Release | x64` 插件并输出至 `dist\<HostFlavor>\`（Bentley 程序集均为 `Private=false`，绝不复制分发宿主 DLL）。

运行独立 Python 参照测试与静态检查：

```powershell
pytest verify
python verify/static_check.py
```

## 3. 部署与键入命令

1. 配置变量（`DEP-01` / `EL-02`）：将 `CIMROADS_ELEVATION_SCALEBAR_DEFFILE` 设为当前有效 XML 定义库的完整文件路径（含 `.xml` 文件名）。
   - `V-60`：在 ORD 配置变量对话框检查展开值。该变量不是开关，不能填 `1`、目录或不存在的文件。若在外部修改了个人配置，先保存工作并重新启动 ORD，使新值生效。
   - `V-61`：库中没有可用定义，可先用 `ELEVSCALE MANAGER` 创建。`V-64`：库结构损坏，应先备份并核对原文件，不要覆盖。
2. 在对应宿主中加载插件：
   ```text
   MDL LOAD "D:\WYX-AI Study\ElevationRuler\dist\ORD2026\ElevationScale.Ord.dll"
   ```
   ORD 中国版 2025 常规构建使用 `dist\ORDCN2025`，本轮复测使用 `dist\ORDCN2025-Recenter`。`MS_ADDINPATH` 中只保留一个高程标尺目录，确保 Ord、Core、UI 三个 DLL 同版。更新搜索路径后完整退出目标 ORD 进程再打开，键入 `MDL LOAD ElevationScale.Ord.dll`。MicroStation 2026 加载 `dist\MS2026\ElevationScale.Ord.dll`。
   若 `ELEVSCALE MANAGER` 可用而 `ELEVSCALE CHECK` 未知，先排查旧版命令表和同名 DLL；若两者都未知，先检查消息中心中的 `MDL LOAD` 结果。此时不应修改定义库变量。
3. 运行 `ELEVSCALE CHECK`，在消息中心检查实际加载的程序集路径和模块 ID、活动模型、UOR/m、定义库展开值和状态、模板目录数量及读取耗时。该命令不写 DGN，也不创建或修复 XML。
4. 8 个工具键入命令（`commands.xml`）：
   - **Tool 1 高程标尺管理器**：`ELEVSCALE MANAGER`
   - **Tool 2 线转高程标尺**：`ELEVSCALE LINE`
   - **Tool 3 绘制高程标尺**：`ELEVSCALE DRAW`
   - **Tool 4 编辑高程标尺**：`ELEVSCALE EDIT se`（缩短/延长）| `br`（打断）| `in`（高程标尺入库）| `cp`（标尺构造参数调整）| `np`（标尺非构造参数调整）| `od`（仅标注奇数高程）
   - **Tool 5 高程标尺同步 / 替代**：`ELEVSCALE SYNC` | `ELEVSCALE REPLACE`
   - **Tool 6 高程标尺删除**：`ELEVSCALE DELETE`
   - **Tool 7 线元正交转换**：`ELEVSCALE ORTHO`
   - **Tool 8 高程标尺打散**：`ELEVSCALE EXPLODE`

## 4. 完成度与验证证据报告

详见 [代码完成度报告_V1.4.md](./代码完成度报告_V1.4.md) 与 [追溯矩阵_V1.4.csv](./追溯矩阵_V1.4.csv)。
