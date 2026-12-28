# ElevationRuler — 高程标尺功能模块（V1.4.3 / v159）

当前交付：[PRD](./docs/高程标尺模块_PRD_开发基线_V1.4.3.docx) · [开发交付清单](./docs/高程标尺模块_开发交付清单_V1.4.3.docx) · [验收用例](./docs/高程标尺模块_验收用例执行表_V1.4.3.xlsx) · [追溯矩阵](./docs/高程标尺模块_追溯矩阵_V1.4.3.csv) · [交互原型](./docs/高程标尺模块_交互原型_V1.4.3.html) · [完成度与性能报告](./docs/各工具完成度报告_V1.4.3.md)。

**从这里开始：[使用说明：安装、第一次转换和八个工具](./docs/使用说明_V1.4.3.md)**。目前为试用版，未通过完整发布验收，请使用图纸副本。模板失效时禁止回退，重复实例暂隔离。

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
1. `dotnet test`（`net8.0` 119 项 + `net48` 163 项 = **282 次测试执行**）；
2. 默认只构建 **ORDUC 2025**（工程标识 `ORDCN2025`），输出到 `dist\ORDCN2025`。`dist` 仅保留中国版。需要兼容性验证时在 PowerShell 中执行 `.\build.ps1 -Hosts ORDCN2025,ORD2026,MS2026`，其他宿主输出到 `bin\compat\<HostFlavor>`。均为 `Release | x64`，不分发 Bentley 宿主 DLL。

项目复盘：[高程标尺经验教训与可复用规则](./docs/高程标尺经验教训与可复用规则.md)。

运行独立 Python 参照测试与静态检查：

```powershell
pytest verify
python verify/static_check.py
```

## 3. 部署与键入命令

1. 配置变量（`DEP-01` / `EL-02`）：优先读取 `CIMROADS_ELEVATION_SCALEBAR_DEFFILE`。若未配置，插件会自动使用并初始化默认库：`%USERPROFILE%\\Documents\\ElevationRuler\\ElevationScaleLibrary.xml`（首次自动创建）。
   - 如需团队共享库，仍建议显式配置 `CIMROADS_ELEVATION_SCALEBAR_DEFFILE` 指向共享 XML 的完整路径（含 `.xml` 文件名）。
   - 管理器左下在“导出”右侧提供齿轮入口（悬停提示“高程标尺库文件存储路径”）；点击后弹出路径对话框，使用单行只读路径显示 + `...` 按钮选择 XML 库文件路径，路径文本支持复制。确定后所选文件写入用户级配置变量 `CIMROADS_ELEVATION_SCALEBAR_DEFFILE`：当前会话全部工具立即改用该库、管理器按新库重新打开，并写入用户配置文件，重启后仍然有效（T1-17 / TECH-23）。文件不存在（V-60）或结构损坏（V-64）时不采用。
   - 定义库文件可以只含部分固定分类：管理器按分类、按单个定义导出的文件可直接作为定义库，缺少的分类视为空分类，保存时补齐。分类重复、出现其他分类、无法解析仍判为损坏（V-64）。
   - 管理器执行“导入/导出”前，若存在未保存的三级定义修改，会先提示是否保存。
   - `V-60`：在 ORD 配置变量对话框检查展开值。该变量不是开关，不能填 `1`、目录或不存在的文件。若在外部修改了个人配置，先保存工作并重新启动 ORD，使新值生效。
   - `V-61`：库中没有可用定义，可先用 `ELEVSCALE MANAGER` 创建。`V-64`：库结构损坏，应先备份并核对原文件，不要覆盖。
2. 在对应宿主中加载插件。**需要一项配置：把三个 DLL 所在的文件夹加入 `MS_ADDINPATH`**（ORD：文件 > 设置 > 配置 > 配置变量，或由管理员写入配置文件），保存后完整退出并重启 ORD，然后键入：
   ```text
   MDL LOAD ElevationScale.Ord.dll
   ```
   - 只给完整路径不行。在 ORD 中国版 2025 上实测：搜索路径上没有该文件夹时，`MDL LOAD "<完整路径>"` 与 MDL 对话框浏览所用的 `MDL DLOGLOAD "<完整路径>"` 都不会加载插件。
   - 宿主按**名称**在 `MS_ADDINPATH` 中查找，命令里给的路径不起作用：若搜索路径上有另一份同名 DLL（例如旧版本），即使键入的是新版本的完整路径，加载的也是搜索路径上的那一份。因此 `MS_ADDINPATH` 中只保留一个高程标尺目录，并以目标进程的 `ELEVSCALE CHECK` 输出确认实际加载的三个程序集路径。
   - 定义库变量不必配置（见第 1 条）。文件夹名可以含中文和空格。三个 DLL（Ord、Core、UI）必须同在一个文件夹。
   - 每次启动 ORD 都要重新 `MDL LOAD`；如需随图纸自动加载，可在同一处配置 `MS_DGNAPPS > ElevationScale.Ord`（宿主的通用机制，本插件未按这种方式验证）。
   - 工具只提供键入命令（见第 4 条），没有功能区按钮。
   - ORDUC 2025 用 `dist\ORDCN2025`。`bin\compat` 下的其他宿主构建不用于 ORDUC。上述加载行为只在 ORD 中国版 2025 上验证过。本机构建及压缩包不随 Git 分发。
   - 验证方法与日志：`verify/DeployProbe`（不引用插件程序集的探针）配合 `run-isolated.ps1 -PluginDir <文件夹> -NoLibraryVariable -CleanAddinPath [-PluginOnAddinPath]`，结果见 `verify/evidence/v156/deploy/`。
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

### 删除后右键退出崩溃修复

2026-12-23 的转储确认：`FlowToolBase.OnResetButton` 在派生工具调用 `ExitTool()` 后仍同步定位光标，进入 `DgnView2!DgnElementSetTool::_SetLocateCursor` 时发生 `0xC0000005` 空指针读取。公共工具基类现于清理开始标记退出，阻止后续定位、HUD、动态帧和延迟刷新，并撤销待执行的 Esc 退出定时器；原生定位状态由宿主工具基类清理，不再在退出过程中手动切换。

宿主回归脚本仅在隔离 DGN 副本中运行：`verify/HostHarness/tool-exit.txt` 覆盖八工具退出，`delete-reset.txt` 覆盖实际删除及退出。`civil-convert.txt` 核对 Civil 原线及普通线，`civil-delete-guard.txt` 验证删除瞬间重新检查真实规则。`np-nine.txt` 核对小坐标端实际为 9.000 时的显示和提交。`scope-marks.txt`、`sync-replace-marks.txt`、`selection-marks.txt` 检查参与范围和临时图元。

脚本用 `verify/HostHarness/run-isolated.ps1 -Script <脚本> -Stage <暂存目录> [-Dgn <图纸>]` 运行：暂存目录放入待测三个插件 DLL 与 `ERHarness.dll`。运行器为测试进程指定暂存目录下独立的偏好根目录，并在其中放置一份配置，使验收器随图纸自动加载、定义库变量指向库的副本；插件按暂存目录完整路径加载，脚本末尾断言实际加载的三个程序集确实来自暂存目录。用户的图纸、定义库、偏好文件与 `Personal.ucf` 都不被写入（宿主仍会读取用户的 `Personal.ucf`，其位置无法另指；验证“写入用户配置”时，验收器先把插件的写入改指到暂存文件，改指不成立即中止）。`frames` 只用于不需要鼠标坐标的动态分支；`move` 向本测试进程的已确认视口投递鼠标移动消息，不移动系统鼠标。崩溃修复专项已有 **43 项宿主断言**，不代表整套 PRD 验收通过。

### 按图层模式崩溃修复（v156）

Tool 2 列举图层时需要先确认句柄有效（`Host/Levels.cs`），避免在无效句柄上读取 `LevelHandle.Name` 引发原生访问冲突。`verify/HostHarness/layer-mode-levels.txt` 在图纸副本上验证转换模式切换、框选和点选。

### 三维 Model 中的 Civil 判定（v156）

回归中发现：三维 Model 里的普通线、普通复合链带有 `ReadOnly*_Presentation` 呈现类（只因是三维图元），原判定把它当作土木规则，导致取消“保留原始图元”时普通线不被删除；Civil 原线本身始终受保护。判定现集中在 `ElevationScale.Core/Tools/CivilRule.cs`：有 `*Rule_Presentation` 规则类，或 `ReadOnly` 呈现类与土木几何模型类同时存在，才算带规则。Civil 相关宿主脚本改在图纸副本内新建的专用二维、三维 Model 中运行（`civil-rule` / `civil-rule-3d` / `civil-convert` / `civil-convert-3d` / `civil-delete-guard`），不再取决于用户图纸当前活动的 Model。

### 共享单元、gcd 图层与整组基准崩溃修复（v157）

2026-12-26 的三次 v156 转储均为未处理的托管异常：按图层自动纳入的共享单元、标签、文字等没有直线几何，而整组基准、基准十字、人工排除直接读取其端点。现端点读取先检查几何；没有端点的对象不参与基准计算，人工排除按来源标识记录，候选成员与无效数量规则未改变。交互工具增加统一异常边界：异常时报告消息中心、清除预览并退出当前工具，不让异常逸出回调；不是吞掉错误继续执行，也不能拦截宿主原生访问冲突。

`shared-cell.txt` 在 `elevation ruler.dgn` 的副本、`Default-1` Model、`gcd` 图层（下拉显示 `GCD`）上完成选择、轴向确认、预览、排除共享单元及实际转换，30/30：977 个候选中 975 个没有直线几何；所选 X 轴下 1 条有效线转成完整标尺，486 个共享单元、486 个标签、3 个文字保留。`invalid-candidates.txt` 17/17、`tool-fault.txt` 13/13；连同 15 份原有回归共 **303 项宿主断言通过，0 失败、0 异常**。三份新脚本在 v156 上重跑均出现异常，原始失败日志保留。

以上为历史测试，不计入本版通过数。当前 GCD 样图已有标尺，使用 `shared-cell-existing-rulers.txt` 进行同图对照。

### 所有范围的参与标记

手选与范围带入的标尺均显示 **5 号色、2 号线型、3 号线宽逻辑中心线**；手选另保留 **7 号色外框**。完整实时预览示例不重复画线。缩短或延长画结果位置，其他画原位。只显示活动 Model，显示上限 2500，不限制执行数量。

### 管理器右栏边框被裁切（v159）

右栏宽度原先写死，标签宽度却随系统界面字体变化：字体稍宽时输入框越出右边界，右侧边框被裁掉并压住分组框线。右栏现按“最宽标签 + 输入框最小宽度”确定宽度（`ParamPanel.RequiredWidth`）。屏幕高度不足时参数区原先被直接截断且没有滚动条，现出现滚动条并另留其宽度。

`verify/HostHarness/manager-layout.txt` 在宿主内检查 16 个输入框都在各自单元格内；`verify/LayoutProbe` 按界面字体与 DPI 渲染管理器并逐像素检查分组框线（96 以外的 DPI 为模拟）。结果见 [v159 验证清单](./verify/evidence/v159/manifest.json)。未在 1920×1080 实体显示器上目视确认。

## 4. 完成度与验证证据报告

[V1.4.3 各工具完成度报告](./docs/各工具完成度报告_V1.4.3.md) · [v158 验证清单](./verify/evidence/v158/manifest.json)。ORDUC 2025 五组专项 105/105，不等于全量验收。旧版交付资料不再作为当前使用依据。v159 只改管理器布局，五组专项未重跑。
