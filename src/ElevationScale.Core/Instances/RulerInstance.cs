using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using ElevationScale.Core.Library;

namespace ElevationScale.Core.Instances
{
    public enum SourceTool { Tool2 = 2, Tool3 = 3 }
    /// <summary>基准模式：Tool 2 取小/大坐标端、逐线/整组；Tool 3 为“绘制”。</summary>
    public enum BaseMode { MinPerLine, MaxPerLine, MinGroup, MaxGroup, Draw }

    public sealed class MemberRecord
    {
        public long ElementId; public MemberRole Role;
        public MemberRecord(long id, MemberRole role) { ElementId = id; Role = role; }
    }

    /// <summary>EL-03 实例构造参数清单 + B-01 InstanceID。存储技术由宿主决定（见 ORD 层 InstanceStore）。</summary>
    public sealed class RulerInstance
    {
        public string InstanceId;
        public SourceTool Source;
        public Axis Axis;
        public BaseMode BaseMode;
        public double C0, E0, K = 1, Offset;
        public double[] Start = new double[3], End = new double[3];    // 逻辑中心线（EL-08），已含偏移后的实际位置
        public string DefinitionId;
        public RulerDefinition Snapshot;                               // 定义快照（含所属分类 StyleNo、名称、派生来源）
        public bool OddOnly;                                           // T4-GEN-03
        public bool HasUnsavedEdits;                                   // T5-11
        public List<MemberRecord> Members = new List<MemberRecord>();
        public string GroupName;                                       // 仅显示，不用于推断定义（EL-03）

        public double CMin => Math.Min(Start[(int)Axis], End[(int)Axis]);
        public double CMax => Math.Max(Start[(int)Axis], End[(int)Axis]);
        public double Length => CMax - CMin;

        public RulerPlacement Placement => new RulerPlacement { CMin = CMin, CMax = CMax, C0 = C0, E0 = E0, K = K, OddOnly = OddOnly };

        public RulerInstance Clone()
        {
            var c = (RulerInstance)MemberwiseClone();
            c.Start = (double[])Start.Clone(); c.End = (double[])End.Clone();
            c.Snapshot = Snapshot?.Clone(); c.Members = Members.Select(m => new MemberRecord(m.ElementId, m.Role)).ToList();
            return c;
        }

        /// <summary>按轴向坐标设置中心线范围（保持非轴向分量不变）。</summary>
        public void SetRange(double cA, double cB)
        {
            int a = (int)Axis; Start[a] = cA; End[a] = cB;
        }
    }

    /// <summary>实例数据序列化（XML 字符串，宿主写入 Named Group 的 XAttribute）。解析结果区分 I-5-A / I-5-B。</summary>
    public static class InstanceCodec
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public const int Version = 1;
        static string R(double v) => v.ToString("R", Inv);
        static string P(double[] p) => string.Join(",", p.Select(R));

        public static string Encode(RulerInstance i) => new XElement("ESInstance",
            new XAttribute("v", Version), new XAttribute("id", i.InstanceId ?? ""), new XAttribute("src", (int)i.Source),
            new XAttribute("axis", i.Axis), new XAttribute("base", i.BaseMode),
            new XAttribute("c0", R(i.C0)), new XAttribute("e0", R(i.E0)), new XAttribute("k", R(i.K)), new XAttribute("d", R(i.Offset)),
            new XAttribute("s", P(i.Start)), new XAttribute("e", P(i.End)), new XAttribute("def", i.DefinitionId ?? ""),
            new XAttribute("odd", i.OddOnly ? 1 : 0), new XAttribute("dirty", i.HasUnsavedEdits ? 1 : 0),
            new XElement("Snapshot", new XAttribute("style", i.Snapshot.StyleNo), DefinitionXml.Write(i.Snapshot)),
            new XElement("Members", i.Members.Select(m => new XElement("M", new XAttribute("id", m.ElementId), new XAttribute("r", m.Role))))
        ).ToString(SaveOptions.DisableFormatting);

        public enum DecodeStatus { Ok, IdentityUnreliable /*I-5-A*/, SnapshotOnly /*I-5-B*/, SnapshotBroken /*I-5-B 但快照不可用*/ }

        public sealed class DecodeResult
        {
            public DecodeStatus Status; public RulerInstance Instance; public RulerDefinition Snapshot; public string Reason;
        }

        /// <summary>
        /// 身份可靠 = 根节点为 ESInstance 且 InstanceID 为合法 GUID（I-5-A 判定）。
        /// 快照可提取 = 快照完整可读且通过 T1-PAR 校验（TX-05-B）。其余字段损坏 → I-5-B。
        /// </summary>
        public static DecodeResult Decode(string text)
        {
            XElement x;
            try { x = XElement.Parse(text); } catch (Exception) { return new DecodeResult { Status = DecodeStatus.IdentityUnreliable, Reason = "实例数据无法解析" }; }
            if (x.Name.LocalName != "ESInstance" || DefinitionXml.NormalizeGuid((string)x.Attribute("id")) == null)
                return new DecodeResult { Status = DecodeStatus.IdentityUnreliable, Reason = "InstanceID 缺失或非法" };

            RulerDefinition snap = null; string snapErr = null;
            try
            {
                var s = x.Element("Snapshot"); snap = DefinitionXml.Read(s.Element("Definition"));
                snap.StyleNo = int.Parse((string)s.Attribute("style"), Inv);
                var iss = DefinitionValidator.Validate(snap); if (iss.Count > 0) snapErr = "定义快照校验失败：" + string.Join("；", iss);
            }
            catch (Exception ex) { snapErr = "定义快照缺失或损坏：" + ex.Message; snap = null; }

            try
            {
                var i = new RulerInstance
                {
                    InstanceId = DefinitionXml.NormalizeGuid((string)x.Attribute("id")),
                    Source = (SourceTool)int.Parse((string)x.Attribute("src"), Inv),
                    Axis = (Axis)Enum.Parse(typeof(Axis), (string)x.Attribute("axis")),
                    BaseMode = (BaseMode)Enum.Parse(typeof(BaseMode), (string)x.Attribute("base")),
                    C0 = D(x, "c0"), E0 = D(x, "e0"), K = D(x, "k"), Offset = D(x, "d"),
                    Start = Pt(x, "s"), End = Pt(x, "e"),
                    DefinitionId = DefinitionXml.NormalizeGuid((string)x.Attribute("def")) ?? throw new FormatException("DefinitionID 损坏"),
                    OddOnly = (string)x.Attribute("odd") == "1", HasUnsavedEdits = (string)x.Attribute("dirty") == "1",
                    Snapshot = snap,
                    Members = x.Element("Members").Elements("M").Select(m => new MemberRecord(long.Parse((string)m.Attribute("id"), Inv),
                                  (MemberRole)Enum.Parse(typeof(MemberRole), (string)m.Attribute("r")))).ToList(),
                };
                if (i.K <= 0 || double.IsNaN(i.K)) throw new FormatException("K 损坏");
                if (i.Length <= 0) throw new FormatException("逻辑中心线损坏");
                if (snap == null || snapErr != null) return new DecodeResult { Status = DecodeStatus.SnapshotBroken, Instance = null, Reason = snapErr };
                return new DecodeResult { Status = DecodeStatus.Ok, Instance = i, Snapshot = snap };
            }
            catch (Exception ex)
            {
                return new DecodeResult { Status = snapErr == null ? DecodeStatus.SnapshotOnly : DecodeStatus.SnapshotBroken,
                                          Snapshot = snapErr == null ? snap : null, Reason = "实例数据损坏：" + ex.Message };
            }
        }

        static double D(XElement x, string n)
        {
            var v = double.Parse((string)x.Attribute(n) ?? throw new FormatException(n), NumberStyles.Float, Inv);
            if (double.IsNaN(v) || double.IsInfinity(v)) throw new FormatException(n); return v;
        }
        static double[] Pt(XElement x, string n)
        {
            var p = ((string)x.Attribute(n) ?? throw new FormatException(n)).Split(',').Select(s => double.Parse(s, NumberStyles.Float, Inv)).ToArray();
            if (p.Length != 3) throw new FormatException(n); return p;
        }
    }
}
