using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace ElevationScale.Core.Library
{
    /// <summary>EL-02-D/E 定义库状态。</summary>
    public enum LibraryState { Missing, Corrupt, ReadOnly, Writable }

    /// <summary>文件访问抽象：ORD 侧实现可加入 ProjectWise 签出判断（EL-02-E）。</summary>
    public interface ILibraryFileAccess
    {
        bool IsDirectory(string path);
        bool Exists(string path);
        bool IsWritable(string path);
        string ReadAllText(string path);
        void WriteAllTextAtomic(string path, string text);
    }

    public sealed class LocalFileAccess : ILibraryFileAccess
    {
        public bool IsDirectory(string p) => Directory.Exists(p);
        public bool Exists(string p) => File.Exists(p);
        public bool IsWritable(string p)
        {
            if ((File.GetAttributes(p) & FileAttributes.ReadOnly) != 0) return false;
            try { using (File.Open(p, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) return true; }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException) { return false; }
        }
        public string ReadAllText(string p) => File.ReadAllText(p);
        public void WriteAllTextAtomic(string p, string text)
        {
            var tmp = p + ".tmp"; File.WriteAllText(tmp, text, new System.Text.UTF8Encoding(false));
            if (File.Exists(p)) File.Replace(tmp, p, null); else File.Move(tmp, p);
        }
    }

    /// <summary>XML 定义库（EL-02）。仅保存三级定义；二级分类为固定结构、无 DefinitionID；二级临时参数不写入。</summary>
    public sealed class DefinitionLibrary
    {
        public const string ConfigVariable = "CIMROADS_ELEVATION_SCALEBAR_DEFFILE";
        public const string RootName = "ElevationScaleLibrary";
        public static readonly string[] CategoryNames = { "样式01", "样式02", "样式03", "样式04", "样式05" };

        public string Path { get; private set; }
        public LibraryState State { get; private set; }
        public string StateMessageId { get; private set; }     // V-60 / V-64 / V-65 / null
        public List<RulerDefinition> Definitions { get; } = new List<RulerDefinition>();
        public bool IsEmpty => Definitions.Count == 0;
        readonly ILibraryFileAccess _fs;

        DefinitionLibrary(ILibraryFileAccess fs) { _fs = fs; }

        /// <summary>EL-02-D：变量未定义 / 目录 / 不存在 → V-60；无法解析或结构损坏 → V-64，不修复、不覆盖原文件。</summary>
        public static DefinitionLibrary Open(string path, ILibraryFileAccess fs = null)
        {
            var lib = new DefinitionLibrary(fs ?? new LocalFileAccess()) { Path = path };
            if (string.IsNullOrWhiteSpace(path) || lib._fs.IsDirectory(path) || !lib._fs.Exists(path))
            { lib.State = LibraryState.Missing; lib.StateMessageId = "V-60"; return lib; }
            try
            {
                var doc = XDocument.Parse(lib._fs.ReadAllText(path));
                lib.Definitions.AddRange(ParseDocument(doc, strictStructure: true));
            }
            catch (Exception)
            { lib.Definitions.Clear(); lib.State = LibraryState.Corrupt; lib.StateMessageId = "V-64"; return lib; }
            bool w = lib._fs.IsWritable(path);
            lib.State = w ? LibraryState.Writable : LibraryState.ReadOnly;
            lib.StateMessageId = w ? null : "V-65";
            return lib;
        }

        /// <summary>
        /// 严格模式：根节点正确；分类只能是 5 个固定分类且不重复；定义参数可解析；同库 ID 不重复（EL-06）。
        /// 缺少的固定分类视为空分类（按分类或单个定义导出的文件即如此），保存时补齐为完整结构。
        /// </summary>
        public static List<RulerDefinition> ParseDocument(XDocument doc, bool strictStructure)
        {
            var root = doc.Root;
            if (root == null || root.Name.LocalName != RootName) throw new FormatException("根节点缺失");
            var cats = root.Elements("Category").ToList();
            if (strictStructure)
            {
                var names = cats.Select(c => (string)c.Attribute("name")).ToList();
                if (names.Any(n => !CategoryNames.Contains(n)) || names.Distinct().Count() != names.Count)
                    throw new FormatException("固定分类结构损坏");
            }
            var defs = new List<RulerDefinition>(); var ids = new HashSet<string>();
            foreach (var c in cats)
            {
                int style = Array.IndexOf(CategoryNames, (string)c.Attribute("name")) + 1;   // 0 = 非样式01～05（T1-IE-03）
                foreach (var e in c.Elements("Definition"))
                {
                    var d = DefinitionXml.Read(e); d.StyleNo = style;
                    if (strictStructure && !string.IsNullOrEmpty(d.DefinitionId) && !ids.Add(d.DefinitionId)) throw new FormatException("DefinitionID 重复");
                    defs.Add(d);
                }
            }
            return defs;
        }

        public static XDocument BuildDocument(IEnumerable<RulerDefinition> defs, IEnumerable<int> categories = null)
        {
            var cats = (categories ?? Enumerable.Range(1, 5)).ToList();
            var root = new XElement(RootName, new XAttribute("version", "1"));
            foreach (int s in cats)
                root.Add(new XElement("Category", new XAttribute("name", CategoryNames[s - 1]),
                    defs.Where(d => d.StyleNo == s).OrderBy(d => d.Name, StringComparer.Ordinal).Select(DefinitionXml.Write)));
            return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        }

        public static string NewLibraryXml() => BuildDocument(new RulerDefinition[0]).ToString();

        /// <summary>EL-02-E R4：写入前再查一次可写性；失败返回 V-63，内存中的修改保留供用户导出。</summary>
        public string Save()
        {
            if (State == LibraryState.Missing || State == LibraryState.Corrupt) return StateMessageId;
            if (!_fs.IsWritable(Path)) { State = LibraryState.ReadOnly; return "V-63"; }
            try { _fs.WriteAllTextAtomic(Path, BuildDocument(Definitions).ToString()); return null; }
            catch (Exception) { return "V-63"; }
        }

        public RulerDefinition FindById(string id) => Definitions.FirstOrDefault(d => d.DefinitionId == id);
        public RulerDefinition FindByName(int style, string name) =>
            Definitions.FirstOrDefault(d => d.StyleNo == style && string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
        public IEnumerable<string> NamesIn(int style) => Definitions.Where(d => d.StyleNo == style).Select(d => d.Name);

        /// <summary>T1-IE-01：导出范围按选中节点——定义 / 分类 / 全部。</summary>
        public string Export(string definitionId = null, int? style = null)
        {
            if (definitionId != null) { var d = FindById(definitionId); return BuildDocument(new[] { d }, new[] { d.StyleNo }).ToString(); }
            if (style.HasValue) return BuildDocument(Definitions.Where(d => d.StyleNo == style.Value), new[] { style.Value }).ToString();
            return BuildDocument(Definitions).ToString();
        }
    }

    /// <summary>EL-02-D/E 按工具及模式判定可用性。</summary>
    public enum Availability { Available, Disabled, ReadOnlyBrowse, NoWriteOnly }

    public static class LibraryGate
    {
        public static bool RequiresLibrary(int tool, string mode = null) =>
            tool != 6 && tool != 7 && tool != 8 && (tool != 4 || mode == "in" || mode == "cp");

        static (Availability Availability, string MessageId) R(Availability a, string m) => (a, m);   // C# 7.3：避免无类型元组字面量出现在 ?: 两侧

        /// <param name="tool">1～8</param><param name="mode">Tool 4："in" 独立入库、"cp" 构造参数调整；其他模式不依赖定义库。</param>
        public static (Availability Availability, string MessageId) Check(DefinitionLibrary lib, int tool, string mode = null)
        {
            if (!RequiresLibrary(tool, mode)) return R(Availability.Available, null);
            var s = lib.State;
            if (tool == 4)
            {
                bool w = s == LibraryState.Writable;
                if (mode == "in") return w ? R(Availability.Available, null) : R(Availability.Disabled, s == LibraryState.ReadOnly ? "V-65" : lib.StateMessageId);
                return w ? R(Availability.Available, null) : R(Availability.NoWriteOnly, s == LibraryState.ReadOnly ? null : lib.StateMessageId);
            }
            if (tool == 1)
            {
                if (s == LibraryState.Missing || s == LibraryState.Corrupt) return R(Availability.Disabled, lib.StateMessageId);
                return s == LibraryState.ReadOnly ? R(Availability.ReadOnlyBrowse, null) : R(Availability.Available, null);
            }
            // Tool 2 / 3 / 5
            if (s == LibraryState.Missing || s == LibraryState.Corrupt) return R(Availability.Disabled, lib.StateMessageId);
            return lib.IsEmpty ? R(Availability.Disabled, "V-61") : R(Availability.Available, null);
        }
    }

    /// <summary>单个定义的 XML 读写与规范化比较键（IE-34-H）。</summary>
    public static class DefinitionXml
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string N(double v) => Math.Round(v, 6).ToString("0.######", Inv);

        public static XElement Write(RulerDefinition d) => new XElement("Definition",
            new XAttribute("id", d.DefinitionId ?? ""), new XAttribute("name", d.Name),
            new XAttribute("derived", d.IsSystemDerivedName ? "1" : "0"), new XAttribute("baseName", d.OriginalBaseName ?? ""),
            new XElement("ElevationStep", N(d.ElevationStep)), new XElement("LeftWidth", N(d.LeftWidth)), new XElement("RightWidth", N(d.RightWidth)),
            new XElement("ElementTemplate", d.ElementTemplate ?? ""), new XElement("Ticks", d.Ticks), new XElement("TickMultiple", d.TickMultiple),
            new XElement("LeftTickLength", N(d.LeftTickLength)), new XElement("RightTickLength", N(d.RightTickLength)),
            new XElement("Labels", d.Labels), new XElement("LabelMultiple", d.LabelMultiple), new XElement("LabelDistance", N(d.LabelDistance)),
            new XElement("Decimals", d.Decimals), new XElement("TextStyle", d.TextStyle ?? ""), new XElement("TextHeightMm", N(d.TextHeightMm)),
            new XElement("Justification", d.Justification));

        public static RulerDefinition Read(XElement e)
        {
            Func<string, string> s = n => (string)e.Element(n) ?? throw new FormatException("缺少参数 " + n);
            Func<string, double> f = n => double.Parse(s(n), NumberStyles.Float, Inv);
            Func<string, int> i = n => int.Parse(s(n), Inv);
            return new RulerDefinition
            {
                DefinitionId = NormalizeGuid((string)e.Attribute("id")), Name = (string)e.Attribute("name") ?? throw new FormatException("缺少名称"),
                IsSystemDerivedName = (string)e.Attribute("derived") == "1", OriginalBaseName = (string)e.Attribute("baseName") ?? "",
                ElevationStep = f("ElevationStep"), LeftWidth = f("LeftWidth"), RightWidth = f("RightWidth"),
                ElementTemplate = (string)e.Element("ElementTemplate") ?? "",
                Ticks = (SideOption)Enum.Parse(typeof(SideOption), s("Ticks")), TickMultiple = i("TickMultiple"),
                LeftTickLength = f("LeftTickLength"), RightTickLength = f("RightTickLength"),
                Labels = (SideOption)Enum.Parse(typeof(SideOption), s("Labels")), LabelMultiple = i("LabelMultiple"), LabelDistance = f("LabelDistance"),
                Decimals = i("Decimals"), TextStyle = s("TextStyle"), TextHeightMm = f("TextHeightMm"),
                Justification = (TextJust)Enum.Parse(typeof(TextJust), s("Justification")),
            };
        }

        /// <summary>IE-34-C：小写、无花括号；非法返回 null。</summary>
        public static string NormalizeGuid(string g) =>
            !string.IsNullOrWhiteSpace(g) && Guid.TryParse(g, out var v) ? v.ToString("D") : null;

        /// <summary>IE-34-H 规范化参数序列（3.2 表固定顺序；灰显参数保留原值并纳入比较；不含名称、ID、派生来源）。</summary>
        public static string ParamKey(RulerDefinition d) => string.Join("|", new[]
        {
            N(d.ElevationStep), N(d.LeftWidth), N(d.RightWidth), d.ElementTemplate ?? "", ((int)d.Ticks).ToString(Inv), d.TickMultiple.ToString(Inv),
            N(d.LeftTickLength), N(d.RightTickLength), ((int)d.Labels).ToString(Inv), d.LabelMultiple.ToString(Inv), N(d.LabelDistance),
            d.Decimals.ToString(Inv), d.TextStyle ?? "", N(d.TextHeightMm), ((int)d.Justification).ToString(Inv)
        });

        /// <summary>IE-34-E 业务去重键：分类 + 名称（忽略大小写）+ 全部参数。</summary>
        public static string BusinessKey(RulerDefinition d) => d.StyleNo + "\u0001" + d.Name.ToLowerInvariant() + "\u0001" + ParamKey(d);
    }
}
