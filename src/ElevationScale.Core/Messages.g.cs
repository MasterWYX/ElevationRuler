// 自动生成：由 PRD V1.4 第 5.12 / 7.1 / 8 / 9 / 10 / 11 章提示文案表抽取，共 150 条（V-131-L～F 为确认框版式说明，不属于文案，未收录）。请勿手改，改 PRD 后重新生成。
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ElevationScale.Core
{
    public enum MessageChannel { StatusBar, Cursor, MessageWindow, Dialog, Other }
    public sealed class MessageDef { public string Id, Text, Ref; public MessageChannel Channel; }

    public static class Messages
    {
        public static readonly IReadOnlyDictionary<string, MessageDef> All = new Dictionary<string, MessageDef>
        {
            ["V-01"] = new MessageDef { Id = "V-01", Channel = MessageChannel.StatusBar, Text = "当前 Model 中无有效线元", Ref = "T2-MODEL-05-A" },
            ["V-02"] = new MessageDef { Id = "V-02", Channel = MessageChannel.StatusBar, Text = "整组基准坐标已更新", Ref = "T2-BASE-03" },
            ["V-03"] = new MessageDef { Id = "V-03", Channel = MessageChannel.StatusBar, Text = "高程标尺预览生成失败", Ref = "T2-PREV-08C" },
            ["V-04"] = new MessageDef { Id = "V-04", Channel = MessageChannel.StatusBar, Text = "当前预览：{Model名称}｜执行范围：{N} 个 Model，共 {M} 条线元｜左键确认转换", Ref = "T2-MODEL-11" },
            ["V-05"] = new MessageDef { Id = "V-05", Channel = MessageChannel.Other, Text = "参考文件线元不支持删除，原线元将保留", Ref = "T2-EXEC-06-C/D" },
            ["V-06"] = new MessageDef { Id = "V-06", Channel = MessageChannel.StatusBar, Text = "无匹配图层", Ref = "LY-08" },
            ["V-10a"] = new MessageDef { Id = "V-10a", Channel = MessageChannel.Cursor, Text = "选择线元，右键完成选择", Ref = "按选择集模式" },
            ["V-10b"] = new MessageDef { Id = "V-10b", Channel = MessageChannel.Cursor, Text = "左键单击添加或移除线元，右键完成选择", Ref = "按图层 / 选择集对应的图层" },
            ["V-11"] = new MessageDef { Id = "V-11", Channel = MessageChannel.Cursor, Text = "↑↓/←→ 切换轴向，左键确认，右键返回", Ref = "T2-AXIS-04" },
            ["V-12"] = new MessageDef { Id = "V-12", Channel = MessageChannel.Cursor, Text = "输入基准高程或拾取高程文字，左键点击空白处确认高程，右键返回", Ref = "S4" },
            ["V-13"] = new MessageDef { Id = "V-13", Channel = MessageChannel.Cursor, Text = "按图层 / 选择集对应的图层：左键确认转换，右键返回修改；按选择集：左键确认执行转换，右键返回修改参数", Ref = "S5" },
            ["V-14"] = new MessageDef { Id = "V-14", Channel = MessageChannel.StatusBar, Text = "已拾取高程 {值}", Ref = "T2-INPUT-11" },
            ["V-20"] = new MessageDef { Id = "V-20", Channel = MessageChannel.StatusBar, Text = "线元轴向与当前统一轴向（{轴}）不一致，无法加入", Ref = "T2-AXIS-03" },
            ["V-21-1"] = new MessageDef { Id = "V-21-1", Channel = MessageChannel.Other, Text = "不支持的元素类型 / 请选择直线、共线线串或共线复杂链", Ref = "13.11 节" },
            ["V-21-2"] = new MessageDef { Id = "V-21-2", Channel = MessageChannel.Other, Text = "非共线线元 / 内部顶点至首尾基准线的垂距超过 5 mm", Ref = "13.11 节" },
            ["V-21-3"] = new MessageDef { Id = "V-21-3", Channel = MessageChannel.Other, Text = "存在极短子段 / Line、Segment 或最小 Line 子图元长度必须大于 T_base", Ref = "13.11 节" },
            ["V-21-4"] = new MessageDef { Id = "V-21-4", Channel = MessageChannel.Other, Text = "复杂链存在断口 / Complex Chain 相邻子图元端点 Gap 超过 T_base", Ref = "13.11 节" },
            ["V-21-5"] = new MessageDef { Id = "V-21-5", Channel = MessageChannel.Other, Text = "线元存在折返 / 子段沿整体方向的投影长度必须大于 T_base", Ref = "13.11 节" },
            ["V-21-6"] = new MessageDef { Id = "V-21-6", Channel = MessageChannel.Other, Text = "截断后线段过短 / 裁剪后的线段长度不大于 T_base，不参与转换", Ref = "T2-MODEL-14" },
            ["V-21-7"] = new MessageDef { Id = "V-21-7", Channel = MessageChannel.Other, Text = "线元不平行于坐标轴 / 线元方向与 X/Y/Z 轴的偏差超过 5 mm", Ref = "T2-SEL-06" },
            ["V-21-8"] = new MessageDef { Id = "V-21-8", Channel = MessageChannel.Other, Text = "该元素属于高程标尺 / 该元素属于高程标尺，不能转换", Ref = "T2-SEL-09" },
            ["V-22"] = new MessageDef { Id = "V-22", Channel = MessageChannel.StatusBar, Text = "未找到有效线元，请重新选择", Ref = "T2-SEL-05" },
            ["V-23"] = new MessageDef { Id = "V-23", Channel = MessageChannel.StatusBar, Text = "该线元位于未勾选的 Model 中，无法加入", Ref = "T2-MODEL-00" },
            ["V-24a"] = new MessageDef { Id = "V-24a", Channel = MessageChannel.StatusBar, Text = "已加入 1 条线元（共 {M} 条）", Ref = "T2-SEL-04" },
            ["V-24b"] = new MessageDef { Id = "V-24b", Channel = MessageChannel.StatusBar, Text = "已排除 1 条线元（共 {M} 条）", Ref = "T2-SEL-04" },
            ["V-25"] = new MessageDef { Id = "V-25", Channel = MessageChannel.StatusBar, Text = "{K} 条线元已移出候选集合（{原因}）", Ref = "T2-MODEL-20 / 多种原因在消息窗口分别报告原因及数量。" },
            ["V-30"] = new MessageDef { Id = "V-30", Channel = MessageChannel.StatusBar, Text = "当前活动 Model 不在执行范围内，请在“Model选择”中勾选或切换 Model", Ref = "MS-05" },
            ["V-31"] = new MessageDef { Id = "V-31", Channel = MessageChannel.StatusBar, Text = "当前活动 Model 无有效线元，无法确认轴向", Ref = "MS-05" },
            ["V-32"] = new MessageDef { Id = "V-32", Channel = MessageChannel.StatusBar, Text = "至少保留一个 Model", Ref = "MS-06" },
            ["V-33"] = new MessageDef { Id = "V-33", Channel = MessageChannel.Other, Text = "统一轴向为 Z，2D Model 不可选", Ref = "MS-11" },
            ["V-34a"] = new MessageDef { Id = "V-34a", Channel = MessageChannel.StatusBar, Text = "当前 Model 不在执行范围内，无法预览或确认", Ref = "T2-MODEL-05-C" },
            ["V-34b"] = new MessageDef { Id = "V-34b", Channel = MessageChannel.StatusBar, Text = "当前 Model 无有效线元，请切换至含有效线元的目标 Model", Ref = "T2-MODEL-05-C" },
            ["V-35"] = new MessageDef { Id = "V-35", Channel = MessageChannel.StatusBar, Text = "其他 {k} 个目标 Model 无有效线元，执行时将跳过", Ref = "T2-MODEL-05-B" },
            ["V-36"] = new MessageDef { Id = "V-36", Channel = MessageChannel.MessageWindow, Text = "[{Model}] 统一轴向为 Z，2D Model 已从执行范围中排除", Ref = "MS-11" },
            ["V-37"] = new MessageDef { Id = "V-37", Channel = MessageChannel.StatusBar, Text = "执行范围已更新：{N} 个 Model，共 {M} 条线元", Ref = "MS-08" },
            ["V-38a"] = new MessageDef { Id = "V-38a", Channel = MessageChannel.StatusBar, Text = "当前 Model 一个 UOR 对应的实际距离大于 5 mm，无法创建高程标尺", Ref = "T2-SEL-07 R2" },
            ["V-38b"] = new MessageDef { Id = "V-38b", Channel = MessageChannel.MessageWindow, Text = "[{Model}] 跳过：一个 UOR 对应的实际距离大于 5 mm", Ref = "T2-SEL-07 R3" },
            ["V-40"] = new MessageDef { Id = "V-40", Channel = MessageChannel.StatusBar, Text = "文字中未找到唯一有效数字，保留原高程值", Ref = "T2-INPUT-11" },
            ["V-41"] = new MessageDef { Id = "V-41", Channel = MessageChannel.StatusBar, Text = "请选择文字或包含文字的 Cell", Ref = "T2-INPUT-11" },
            ["V-42"] = new MessageDef { Id = "V-42", Channel = MessageChannel.StatusBar, Text = "输入无效，已保留上次有效值 {值}", Ref = "T2-INPUT-10" },
            ["V-43"] = new MessageDef { Id = "V-43", Channel = MessageChannel.StatusBar, Text = "竖向放大倍数须大于 0", Ref = "5.1" },
            ["V-44"] = new MessageDef { Id = "V-44", Channel = MessageChannel.StatusBar, Text = "无法进入预览：{原因}（无有效线元 / 基准高程未确认 / 标尺定义无效 / 参数无效）", Ref = "T2-PREV-08B" },
            ["V-50"] = new MessageDef { Id = "V-50", Channel = MessageChannel.StatusBar, Text = "正在生成高程标尺，Esc 中断", Ref = "T2-EXEC-03" },
            ["V-50a"] = new MessageDef { Id = "V-50a", Channel = MessageChannel.StatusBar, Text = "正在生成高程标尺 {i}/{总数}，Esc 中断", Ref = "超过500条时使用；TX-07" },
            ["V-51"] = new MessageDef { Id = "V-51", Channel = MessageChannel.StatusBar, Text = "已中断，本次转换已全部撤销", Ref = "T2-EXEC-03" },
            ["V-52"] = new MessageDef { Id = "V-52", Channel = MessageChannel.StatusBar, Text = "转换完成：成功 {a}，失败 {b}，跳过 {c}；原线元处理降级 {d} 条（附加统计），详见消息窗口", Ref = "T2-EXEC-09" },
            ["V-53"] = new MessageDef { Id = "V-53", Channel = MessageChannel.StatusBar, Text = "当前文件不可写，无法创建高程标尺", Ref = "T2-EXEC-08" },
            ["V-54"] = new MessageDef { Id = "V-54", Channel = MessageChannel.StatusBar, Text = "当前编辑上下文不允许向目标 Model 写入", Ref = "T2-EXEC-08" },
            ["V-55"] = new MessageDef { Id = "V-55", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {n} 条原线元已保留（{原因}）", Ref = "T2-EXEC-06-B/E/F；区分人工排除或依赖未完成的保护性保留与实际删除失败；按源身份去重，不误报删除失败。" },
            ["V-56"] = new MessageDef { Id = "V-56", Channel = MessageChannel.MessageWindow, Text = "[{Model}] 跳过：无有效线元", Ref = "MS-13" },
            ["V-57"] = new MessageDef { Id = "V-57", Channel = MessageChannel.MessageWindow, Text = "[{Model}] 未能读取视图设置，可见性按 Model 自身设置判定", Ref = "MS-15-C" },
            ["V-58"] = new MessageDef { Id = "V-58", Channel = MessageChannel.StatusBar, Text = "上次使用的标尺定义“{旧名称}”已不存在，已改用“{新名称}”", Ref = "MS-04-C" },
            ["V-59a"] = new MessageDef { Id = "V-59a", Channel = MessageChannel.StatusBar, Text = "裁剪范围已变化，{N} 条源线元对应的裁剪段已排除，请重新选择需要转换的线元", Ref = "T2-MODEL-12-E" },
            ["V-59b"] = new MessageDef { Id = "V-59b", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {附件名称} / {ElementID}：无法可靠恢复原裁剪段排除记录，已排除该源线元对应的全部裁剪段", Ref = "T2-MODEL-12-E" },
            ["V-59c"] = new MessageDef { Id = "V-59c", Channel = MessageChannel.StatusBar, Text = "标尺预览已生成，部分或全部预览因图层显示设置不可见", Ref = "T2-MODEL-05-E" },
            ["V-60"] = new MessageDef { Id = "V-60", Channel = MessageChannel.StatusBar, Text = "未找到高程标尺定义库，请检查配置变量 CIMROADS_ELEVATION_SCALEBAR_DEFFILE", Ref = "EL-02-D" },
            ["V-61"] = new MessageDef { Id = "V-61", Channel = MessageChannel.StatusBar, Text = "定义库中没有可用的高程标尺定义", Ref = "EL-02-D" },
            ["V-62"] = new MessageDef { Id = "V-62", Channel = MessageChannel.MessageWindow, Text = "[{Model}] 元素模板“{名称}”缺失，已按当前活动图层创建", Ref = "IE-33" },
            ["V-63"] = new MessageDef { Id = "V-63", Channel = MessageChannel.StatusBar, Text = "定义库写入失败（{原因}），修改未保存", Ref = "EL-02-E R4" },
            ["V-64"] = new MessageDef { Id = "V-64", Channel = MessageChannel.StatusBar, Text = "高程标尺定义库结构损坏，请检查定义库文件。", Ref = "EL-02-D / T4-CP-12" },
            ["V-65"] = new MessageDef { Id = "V-65", Channel = MessageChannel.StatusBar, Text = "高程标尺定义库为只读，入库功能不可用", Ref = "T4-IN-06" },
            ["V-150"] = new MessageDef { Id = "V-150", Channel = MessageChannel.Cursor, Text = "输入基准高程或拾取高程文字，左键点击空白处确认高程，右键退出", Ref = "S1" },
            ["V-151"] = new MessageDef { Id = "V-151", Channel = MessageChannel.Cursor, Text = "左键放置第一点（基准点），右键返回确认基准高程", Ref = "S2" },
            ["V-152"] = new MessageDef { Id = "V-152", Channel = MessageChannel.Cursor, Text = "长度 {L} m（{轴} 轴），左键放置第二点，右键返回重新放置第一点", Ref = "S3" },
            ["V-153"] = new MessageDef { Id = "V-153", Channel = MessageChannel.StatusBar, Text = "已创建高程标尺 {名称}", Ref = "执行后" },
            ["V-154"] = new MessageDef { Id = "V-154", Channel = MessageChannel.StatusBar, Text = "标尺长度须≥0.1 m", Ref = "T3-12 / T4-GEN-07 / 沿用 V-75。" },
            ["V-155"] = new MessageDef { Id = "V-155", Channel = MessageChannel.StatusBar, Text = "请先选择高程标尺定义", Ref = "T3-10" },
            ["V-70"] = new MessageDef { Id = "V-70", Channel = MessageChannel.Cursor, Text = "选择高程标尺，右键完成选择", Ref = "缩短/延长 S1（普通、批量、再次启动）" },
            ["V-71"] = new MessageDef { Id = "V-71", Channel = MessageChannel.Cursor, Text = "选择示例高程标尺可移动端，右键返回", Ref = "缩短/延长普通 S2" },
            ["V-72"] = new MessageDef { Id = "V-72", Channel = MessageChannel.Cursor, Text = "长度 {L} m（ΔL {d} m），左键确认，右键返回", Ref = "缩短/延长普通 S3" },
            ["V-73"] = new MessageDef { Id = "V-73", Channel = MessageChannel.StatusBar, Text = "该元素不是可编辑的高程标尺：{原因}（参考文件 / 已锁定 / 不完整 / 非本模块创建）", Ref = "T4-GEN-01 / T4-BR-10" },
            ["V-74"] = new MessageDef { Id = "V-74", Channel = MessageChannel.StatusBar, Text = "请点击已选标尺的可移动端", Ref = "S2 点击空白、未选标尺、其他元素，或距两端等距" },
            ["V-75"] = new MessageDef { Id = "V-75", Channel = MessageChannel.StatusBar, Text = "标尺长度须≥0.1 m", Ref = "T4-GEN-07" },
            ["V-76"] = new MessageDef { Id = "V-76", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 跳过：长度 {L} m 不满足最小长度要求", Ref = "T4-GEN-10" },
            ["V-77"] = new MessageDef { Id = "V-77", Channel = MessageChannel.StatusBar, Text = "将调整 {N} 个 Model 中的 {M} 条标尺，左键确认执行", Ref = "批量 S2" },
            ["V-78"] = new MessageDef { Id = "V-78", Channel = MessageChannel.StatusBar, Text = "调整完成：成功 {a}，无变化 {b}，失败 {c}，跳过 {d}，详见消息窗口", Ref = "执行后" },
            ["V-79"] = new MessageDef { Id = "V-79", Channel = MessageChannel.StatusBar, Text = "当前 Model 未勾选，示例标尺不参与调整", Ref = "T4-SE-16" },
            ["V-80"] = new MessageDef { Id = "V-80", Channel = MessageChannel.Cursor, Text = "左键拾取打断起点，右键返回", Ref = "打断 S2" },
            ["V-81"] = new MessageDef { Id = "V-81", Channel = MessageChannel.Cursor, Text = "左键拾取打断终点（两段长度 {L1} m / {L2} m），右键返回", Ref = "打断 S3" },
            ["V-82"] = new MessageDef { Id = "V-82", Channel = MessageChannel.Cursor, Text = "左键确认打断，右键返回", Ref = "打断 S4" },
            ["V-84"] = new MessageDef { Id = "V-84", Channel = MessageChannel.StatusBar, Text = "打断点超出标尺范围", Ref = "T4-BR-09" },
            ["V-85"] = new MessageDef { Id = "V-85", Channel = MessageChannel.StatusBar, Text = "打断后的每段须≥0.1 m", Ref = "T4-BR-03" },
            ["V-86"] = new MessageDef { Id = "V-86", Channel = MessageChannel.Cursor, Text = "左键拾取高程标尺，右键退出", Ref = "打断 S1；标尺构造参数调整 S1；标尺非构造参数调整 S1" },
            ["V-87"] = new MessageDef { Id = "V-87", Channel = MessageChannel.StatusBar, Text = "请选择示例高程标尺", Ref = "T4-SE-15" },
            ["V-88"] = new MessageDef { Id = "V-88", Channel = MessageChannel.Other, Text = "该标尺标注均为偶数高程，未执行", Ref = "T4-OD-03" },
            ["V-160"] = new MessageDef { Id = "V-160", Channel = MessageChannel.StatusBar, Text = "样式02～05 的左右标尺宽度不能同时为 0", Ref = "T1-11 / SG-24" },
            ["V-161"] = new MessageDef { Id = "V-161", Channel = MessageChannel.StatusBar, Text = "将处理 {N} 个 Model 中的 {M} 条高程标尺，左键确认执行，右键返回", Ref = "T4-OD-09" },
            ["V-162"] = new MessageDef { Id = "V-162", Channel = MessageChannel.StatusBar, Text = "奇数标注处理完成：开启 {a}，恢复 {b}，跳过 {c}，失败 {d}，详见消息窗口", Ref = "T4-OD-09" },
            ["V-163"] = new MessageDef { Id = "V-163", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 无高程标注，已跳过", Ref = "T4-OD-09" },
            ["V-164"] = new MessageDef { Id = "V-164", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 奇数标注处理失败：{原因}，原状态已恢复", Ref = "T4-OD-09" },
            ["V-165"] = new MessageDef { Id = "V-165", Channel = MessageChannel.StatusBar, Text = "所选样式在已勾选的 Model 中没有可处理的高程标尺，请调整 Model选择或重新选择示例", Ref = "FLOW-ALL-10；Tool 4 缩短/延长、仅标注奇数高程的选择集对应样式范围" },
            ["V-90"] = new MessageDef { Id = "V-90", Channel = MessageChannel.Cursor, Text = "选择要入库的高程标尺，右键完成选择", Ref = "入库 S1" },
            ["V-91"] = new MessageDef { Id = "V-91", Channel = MessageChannel.Cursor, Text = "左键确认入库，右键返回", Ref = "仅选择集及选择集对应样式的入库 S2；所有高程标尺范围仅采用 V-92-ALL 的操作语义，右键退出。" },
            ["V-92"] = new MessageDef { Id = "V-92", Channel = MessageChannel.StatusBar, Text = "将入库 {M} 条标尺（{K} 个定义），左键确认", Ref = "入库 S2" },
            ["V-92-ALL"] = new MessageDef { Id = "V-92-ALL", Channel = MessageChannel.StatusBar, Text = "将入库 {N} 个 Model 中的 {M} 条标尺（{K} 个定义），左键确认执行，右键退出", Ref = "所有高程标尺范围" },
            ["V-108"] = new MessageDef { Id = "V-108", Channel = MessageChannel.StatusBar, Text = "没有可入库的高程标尺", Ref = "FLOW-ALL-10" },
            ["V-93"] = new MessageDef { Id = "V-93", Channel = MessageChannel.StatusBar, Text = "入库完成：新增定义 {a}，已有相同定义 {b}，改名导入 {c}，失败 {d}，详见消息窗口。", Ref = "入库执行后" },
            ["V-94"] = new MessageDef { Id = "V-94", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} → {分类}/{定义名称}：新增 / 已存在相同定义，跳过 / 同名参数不同，已改名导入", Ref = "定义入库明细；按去重后的定义计数，不作为实例关联成功的依据。实例关联结果另按 V-97～99 报告。 / 仅为来源明细，同一去重定义可关联多个来源；不重复累计定义结果。" },
            ["V-95"] = new MessageDef { Id = "V-95", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 入库失败：{分类} 中“{基础名称}”的自动后缀已达上限", Ref = "IE-12 / F-14" },
            ["V-96"] = new MessageDef { Id = "V-96", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 为参考文件标尺，已成功写入定义或匹配已有相同定义，标尺本身未修改", Ref = "T4-IN-05；V-98 的参考文件专用文案，二者择一报告同一实例，不重复计数。" },
            ["V-109"] = new MessageDef { Id = "V-109", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 对应定义入库失败，原标尺未修改：{原因}", Ref = "TX-05-C；计入未修改，不计更新失败。" },
            ["V-97"] = new MessageDef { Id = "V-97", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 已更新定义关联", Ref = "TX-05" },
            ["V-98"] = new MessageDef { Id = "V-98", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 已提取定义入库，原标尺未修改：{原因}", Ref = "TX-05-A/B" },
            ["V-99"] = new MessageDef { Id = "V-99", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 定义关联更新失败，原标尺保持不变", Ref = "TX-05" },
            ["V-100"] = new MessageDef { Id = "V-100", Channel = MessageChannel.Cursor, Text = "确认新标尺名称，左键进入参数编辑，右键返回", Ref = "构造参数 S2" },
            ["V-101"] = new MessageDef { Id = "V-101", Channel = MessageChannel.StatusBar, Text = "名称“{名称}”在 {分类} 中已存在，请修改", Ref = "T4-CP-03" },
            ["V-102"] = new MessageDef { Id = "V-102", Channel = MessageChannel.StatusBar, Text = "名称不合规：{原因}", Ref = "IE-NAME" },
            ["V-104"] = new MessageDef { Id = "V-104", Channel = MessageChannel.StatusBar, Text = "已更新标尺 {标尺名称}，并入库为 {分类}/{定义名称}；未入库时：已更新标尺 {标尺名称}（未入库）", Ref = "构造参数执行后" },
            ["V-105"] = new MessageDef { Id = "V-105", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 的修改未入库，后续同步将以库中定义覆盖", Ref = "T4-CP-04" },
            ["V-106"] = new MessageDef { Id = "V-106", Channel = MessageChannel.StatusBar, Text = "标尺调整失败，原标尺已恢复", Ref = "TX-04-A" },
            ["V-107"] = new MessageDef { Id = "V-107", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 调整失败：{原因}；新定义“{分类}/{新定义名称}”已入库，原标尺未修改", Ref = "TX-04-A：XML成功且DGN失败" },
            ["V-110"] = new MessageDef { Id = "V-110", Channel = MessageChannel.Cursor, Text = "选择要同步的高程标尺，右键完成选择", Ref = "同步 S1" },
            ["V-111a"] = new MessageDef { Id = "V-111a", Channel = MessageChannel.Cursor, Text = "选择要替代为“{目标定义}”的高程标尺，右键完成选择", Ref = "替代 S1（已选目标定义）" },
            ["V-111b"] = new MessageDef { Id = "V-111b", Channel = MessageChannel.Cursor, Text = "选择要替代的高程标尺，右键完成选择", Ref = "替代 S1（未选目标定义，状态栏同时显示 V-121）" },
            ["V-112"] = new MessageDef { Id = "V-112", Channel = MessageChannel.StatusBar, Text = "将同步 {M} 条标尺，左键确认执行，右键返回", Ref = "同步 S2（选择集）" },
            ["V-113"] = new MessageDef { Id = "V-113", Channel = MessageChannel.StatusBar, Text = "将同步 {N} 个 Model 中的 {M} 条标尺，左键确认执行，右键返回", Ref = "同步 S2（选择集对应的标尺样式）" },
            ["V-114"] = new MessageDef { Id = "V-114", Channel = MessageChannel.StatusBar, Text = "同步完成：更新 {a}，无变化 {b}，跳过 {c}，失败 {d}，详见消息窗口", Ref = "同步执行后" },
            ["V-115"] = new MessageDef { Id = "V-115", Channel = MessageChannel.StatusBar, Text = "其中 {k} 条标尺含未入库修改，执行后将被覆盖", Ref = "T5-11" },
            ["V-116"] = new MessageDef { Id = "V-116", Channel = MessageChannel.StatusBar, Text = "将 {M} 条标尺替代为“{分类}/{目标定义}”（其中 {k} 条含未入库修改，执行后将被覆盖），左键确认执行，右键返回", Ref = "替代 S2 / k=0 省略括号；不单独显示 V-115 覆盖本提示；不增加弹窗。失败或跳过保留原标记。" },
            ["V-117"] = new MessageDef { Id = "V-117", Channel = MessageChannel.StatusBar, Text = "替代完成：成功 {a}，无变化 {b}，跳过 {c}，失败 {d}，详见消息窗口", Ref = "替代执行后" },
            ["V-118"] = new MessageDef { Id = "V-118", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 跳过：库中定义不存在", Ref = "T5-02 / T1-03" },
            ["V-119"] = new MessageDef { Id = "V-119", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 跳过：{原因}（参考文件 / 已锁定 / 不完整）", Ref = "T5-02" },
            ["V-120"] = new MessageDef { Id = "V-120", Channel = MessageChannel.MessageWindow, Text = "[{Model}] 已清除 {k} 条标尺的“仅标注奇数高程”状态", Ref = "T5-05" },
            ["V-121"] = new MessageDef { Id = "V-121", Channel = MessageChannel.StatusBar, Text = "请先选择替代的目标定义", Ref = "T5-16" },
            ["V-122"] = new MessageDef { Id = "V-122", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 与目标定义相同，已按同步处理", Ref = "T5-10" },
            ["V-123"] = new MessageDef { Id = "V-123", Channel = MessageChannel.StatusBar, Text = "已从预选择集中排除 {k} 条不符合本次操作资格的高程标尺", Ref = "T5-18/19、T6-06、T8-02；I-5-A 不计标尺数。" },
            ["V-124"] = new MessageDef { Id = "V-124", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 已按名称匹配到 {分类}/{定义名称}", Ref = "T5-21" },
            ["V-125"] = new MessageDef { Id = "V-125", Channel = MessageChannel.StatusBar, Text = "其中 {k} 条标尺将按分类及名称匹配定义", Ref = "仅同步确认前，k>0；存在 V-115 或 V-125 任一警告时统一使用 V-126，保留范围、数量和操作提示；无警告时使用 V-112、V-113 或 V-113-ALL。" },
            ["V-126"] = new MessageDef { Id = "V-126", Channel = MessageChannel.StatusBar, Text = "将同步 {N} 个 Model 中的 {M} 条标尺（含未入库修改 {a} 条，按分类及名称匹配定义 {b} 条），左键确认执行，右键返回。 / 任一数量为0时省略对应项，均为0时省略括号；两类数量可重叠。所有高程标尺模式末尾改为“右键退出”。", Ref = "同步确认阶段，V-115/125 组合提示，不增加弹窗" },
            ["V-113-ALL"] = new MessageDef { Id = "V-113-ALL", Channel = MessageChannel.StatusBar, Text = "将同步 {N} 个 Model 中的 {M} 条标尺，左键确认执行，右键退出", Ref = "所有高程标尺范围；有警告时按 V-126" },
            ["V-127"] = new MessageDef { Id = "V-127", Channel = MessageChannel.StatusBar, Text = "没有可同步的高程标尺", Ref = "FLOW-ALL-10" },
            ["V-128"] = new MessageDef { Id = "V-128", Channel = MessageChannel.StatusBar, Text = "所选样式在已勾选的 Model 中没有可替代的高程标尺，请调整 Model选择或重新选择示例", Ref = "FLOW-ALL-10；Tool 5 替代的选择集对应样式范围" },
            ["V-130"] = new MessageDef { Id = "V-130", Channel = MessageChannel.Cursor, Text = "选择要删除的高程标尺，右键完成选择", Ref = "S1" },
            ["V-131"] = new MessageDef { Id = "V-131", Channel = MessageChannel.Dialog, Text = "是否删除选中的高程标尺？将删除 {N} 个 Model 中的 {M} 条高程标尺（其中 {H} 条当前不可见）。H=0 时省略括号内容，N、M、H 按 F-29 动态计算。", Ref = "确认框（版式见 10.4）" },
            ["V-132"] = new MessageDef { Id = "V-132", Channel = MessageChannel.StatusBar, Text = "删除完成：删除 {a}，跳过 {c}，失败 {d}，保留中心线 {e} 条，详见消息窗口；未勾选“保留标尺中心线”时省略“保留中心线 {e} 条”", Ref = "执行后" },
            ["V-133"] = new MessageDef { Id = "V-133", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 跳过：{原因}（参考文件 / 已锁定 / 实例数据损坏 / 不完整（未勾选删除不完整的标尺））", Ref = "T6-04 / T6-11" },
            ["V-134"] = new MessageDef { Id = "V-134", Channel = MessageChannel.StatusBar, Text = "没有可删除的高程标尺", Ref = "对应工具各范围无基础资格对象或扩展执行集合为空；结构不完整复选框例外按 FLOW-ALL-10。" },
            ["V-135"] = new MessageDef { Id = "V-135", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 已删除（不完整：{情形}）", Ref = "T6-04-B" },
            ["V-136"] = new MessageDef { Id = "V-136", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 删除失败：{原因}，原标尺已恢复", Ref = "TX-08" },
            ["V-137"] = new MessageDef { Id = "V-137", Channel = MessageChannel.StatusBar, Text = "将删除 {N} 个 Model 中的 {M} 条高程标尺，左键确认范围，右键退出", Ref = "所有高程标尺范围，弹窗前" },
            ["V-140"] = new MessageDef { Id = "V-140", Channel = MessageChannel.Cursor, Text = "选择要打散的高程标尺，右键完成选择", Ref = "S1" },
            ["V-141"] = new MessageDef { Id = "V-141", Channel = MessageChannel.Dialog, Text = "是否打散选中的高程标尺？将打散 {N} 个 Model 中的 {M} 条高程标尺（其中 {H} 条当前不可见）。H=0 时省略括号内容，N、M、H 按 F-29 动态计算。版式同 V-131：Model / 不可打散的标尺（参考文件/已锁定/数据损坏）/ 打散数量；复选框“打散不完整的标尺”；按钮“确认打散”“取消打散”，默认焦点“取消打散”。", Ref = "确认框" },
            ["V-142"] = new MessageDef { Id = "V-142", Channel = MessageChannel.StatusBar, Text = "打散完成：打散 {a}，跳过 {c}，失败 {d}，详见消息窗口", Ref = "执行后" },
            ["V-143"] = new MessageDef { Id = "V-143", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 跳过：{原因}（参考文件 / 已锁定 / 实例数据损坏 / 不完整（未勾选打散不完整的标尺））", Ref = "T8-03" },
            ["V-144"] = new MessageDef { Id = "V-144", Channel = MessageChannel.StatusBar, Text = "没有可打散的高程标尺", Ref = "对应工具各范围无基础资格对象或扩展执行集合为空；结构不完整复选框例外按 FLOW-ALL-10。" },
            ["V-145"] = new MessageDef { Id = "V-145", Channel = MessageChannel.MessageWindow, Text = "[{Model}] {标尺名称} 打散失败：{原因}，原标尺已恢复", Ref = "TX-08" },
            ["V-146"] = new MessageDef { Id = "V-146", Channel = MessageChannel.StatusBar, Text = "将打散 {N} 个 Model 中的 {M} 条高程标尺，左键确认范围，右键退出", Ref = "所有高程标尺范围，弹窗前" },
            ["V-181"] = new MessageDef { Id = "V-181", Channel = MessageChannel.Cursor, Text = "修改基准高程、竖向放大倍数或偏移距离，左键点击空白处确认，右键返回", Ref = "T4-NP-03" },
            ["V-182"] = new MessageDef { Id = "V-182", Channel = MessageChannel.StatusBar, Text = "已更新标尺 {标尺名称}：基准高程 {E0} m，竖向放大倍数 {K}，偏移距离 {d} m", Ref = "T4-NP-04" },
            ["V-183"] = new MessageDef { Id = "V-183", Channel = MessageChannel.StatusBar, Text = "参数未修改，标尺无变化", Ref = "T4-NP-04" },
        };

        static readonly HashSet<string> EnumeratedReasons = new HashSet<string> { "V-44", "V-73", "V-119", "V-133", "V-143" };

        /// <summary>PRD 文案表把原因的全部取值列在括号里供查阅；界面只显示实际原因。</summary>
        static string RuntimeText(string id)
        {
            var t = All[id].Text;
            if (EnumeratedReasons.Contains(id)) return t.Substring(0, t.IndexOf("{原因}", System.StringComparison.Ordinal) + 4);
            if (id.StartsWith("V-21-", System.StringComparison.Ordinal))
            {
                int cut = t.IndexOf(" / ", System.StringComparison.Ordinal);
                if (cut > 0) return t.Substring(0, cut) + "：" + t.Substring(cut + 3);
            }
            return t;
        }

        /// <summary>按命名占位符 {名称} 填充；未提供的占位符原样保留，便于测试发现遗漏。</summary>
        public static string Format(string id, IDictionary<string, object> args = null)
        {
            var t = RuntimeText(id);
            if (args == null) return t;
            return Regex.Replace(t, @"\{([^{}]+)\}", m => args.TryGetValue(m.Groups[1].Value, out var v) ? System.Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : m.Value);
        }
    }
}
