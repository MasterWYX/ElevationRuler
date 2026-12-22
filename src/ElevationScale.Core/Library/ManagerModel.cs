using System;
using System.Collections.Generic;
using System.Linq;

namespace ElevationScale.Core.Library
{
    /// <summary>
    /// Tool 1 管理器的界面无关状态（T1-01～T1-05-D）：二级临时参数、二级新建名称建议、三级定义暂存（*）、
    /// 新建 / 复制 / 重命名 / 删除 / 保存 / 导入导出、搜索过滤。
    /// </summary>
    public sealed class ManagerModel
    {
        readonly DefinitionLibrary _lib;
        readonly Func<string> _newGuid;
        public readonly Dictionary<int, RulerDefinition> Secondary = new Dictionary<int, RulerDefinition>();   // 二级临时参数（不写 XML）
        readonly Dictionary<int, string> _secondarySuggestBase = new Dictionary<int, string>();                // 二级新建名称建议基础名（TC-T1-06）
        public readonly List<RulerDefinition> Working;                                                         // 三级定义工作副本
        public readonly HashSet<string> Dirty = new HashSet<string>();                                         // 显示“*”
        readonly HashSet<string> _deleted = new HashSet<string>();
        public bool ReadOnly => _lib.State == LibraryState.ReadOnly;
        public DefinitionLibrary Library => _lib;

        public ManagerModel(DefinitionLibrary lib, Func<string> newGuid = null)
        {
            _lib = lib ?? throw new ArgumentNullException(nameof(lib));
            _newGuid = newGuid ?? (() => Guid.NewGuid().ToString("D"));
            Working = lib.Definitions.Select(d => d.Clone()).ToList();
            for (int s = 1; s <= 5; s++)
            {
                Secondary[s] = SystemDefault(s);   // 每次打开按系统默认（T1-02-A）
                _secondarySuggestBase[s] = "1m";
            }
        }

        /// <summary>3.2 首次初始化默认值。</summary>
        public static RulerDefinition SystemDefault(int style) => new RulerDefinition { StyleNo = style, Name = "" };

        public bool HasUnsaved => Dirty.Count > 0 || _deleted.Count > 0;
        public IEnumerable<RulerDefinition> In(int style) => Working.Where(d => d.StyleNo == style).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// TC-T1-06 / T1-02-A / IE-NAME：成功新建三级定义后再次选中所属二级节点时，按上次基础名建议“基础名_1、基础名_2…”，不叠加 _1_1。
        /// </summary>
        public string SuggestSecondaryName(int style)
        {
            if (!_secondarySuggestBase.TryGetValue(style, out var baseName) || string.IsNullOrEmpty(baseName))
                return "";
            var existing = new HashSet<string>(In(style).Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
            if (!existing.Contains(baseName)) return baseName;
            for (int i = 1; i <= 9999; i++)
            {
                string suffix = "_" + i;
                string prefix = baseName.Length + suffix.Length > Naming.MaxNameLength
                    ? baseName.Substring(0, Naming.MaxNameLength - suffix.Length)
                    : baseName;
                string cand = prefix + suffix;
                if (!existing.Contains(cand)) return cand;
            }
            return Naming.Derive(baseName, existing) ?? "";
        }

        /// <summary>IE-NAME + 分类内查重（忽略大小写，含暂存修改）。返回 null 表示通过，否则为文案编号。</summary>
        public string CheckName(int style, string name, string exceptId = null)
        {
            if (!Naming.IsValidName(name)) return "V-102";
            return Working.Any(d => d.StyleNo == style && d.DefinitionId != exceptId && string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) ? "V-101" : null;
        }

        string NewId()
        {
            var occ = new HashSet<string>(Working.Select(d => d.DefinitionId).Concat(_lib.Definitions.Select(d => d.DefinitionId)).Concat(_deleted).Where(x => x != null));
            string g;
            do g = DefinitionXml.NormalizeGuid(_newGuid());
            while (g == null || occ.Contains(g));
            return g;
        }

        /// <summary>T1-02 / 02-A / 02-B：按所属二级当前参数新建，未修改默认参数也可新建。</summary>
        public (RulerDefinition Def, string Error) New(int style, string name)
        {
            if (ReadOnly) return (null, "V-65");
            var err = CheckName(style, name);
            if (err != null) return (null, err);
            var d = Secondary[style].Clone();
            d.StyleNo = style;
            d.Name = name;
            d.IsSystemDerivedName = false;
            d.OriginalBaseName = "";
            var issues = DefinitionValidator.Validate(d);
            if (issues.Count > 0) return (null, issues[0].Code);
            d.DefinitionId = NewId();
            Working.Add(d);
            Dirty.Add(d.DefinitionId);
            UpdateSecondarySuggestBase(style, name);
            return (d, null);
        }

        void UpdateSecondarySuggestBase(int style, string createdName)
        {
            string prev = _secondarySuggestBase.TryGetValue(style, out var b) ? b : "";
            if (!string.IsNullOrEmpty(prev))
            {
                string prefix = prev + "_";
                if (createdName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    string tail = createdName.Substring(prefix.Length);
                    if (tail.Length > 0 && tail.All(char.IsDigit))
                        return; // 采用建议名称（如 桥梁_1、桥梁_2）新建时，保持基础名“桥梁”，不叠加 _1_1
                }
            }
            _secondarySuggestBase[style] = createdName;
        }

        /// <summary>T1-02-C 复制：按 IE-12 自动加后缀；派生名不叠加后缀（IE-NAME）。</summary>
        public (RulerDefinition Def, string Error) Copy(string id)
        {
            if (ReadOnly) return (null, "V-65");
            var src = Working.First(d => d.DefinitionId == id);
            string baseName = src.IsSystemDerivedName && !string.IsNullOrEmpty(src.OriginalBaseName) ? src.OriginalBaseName : src.Name;
            var n = Naming.Derive(baseName, In(src.StyleNo).Select(d => d.Name));
            if (n == null) return (null, "V-95");
            var c = src.Clone();
            c.Name = n;
            c.IsSystemDerivedName = true;
            c.OriginalBaseName = baseName;
            c.DefinitionId = NewId();
            Working.Add(c);
            Dirty.Add(c.DefinitionId);
            return (c, null);
        }

        /// <summary>重命名（树内或右侧名称框）：暂存并以“*”标记；手动重命名清除派生来源标记（IE-NAME）。</summary>
        public string Rename(string id, string name)
        {
            if (ReadOnly) return "V-65";
            var d = Working.First(x => x.DefinitionId == id);
            if (d.Name == name) return null;
            var err = CheckName(d.StyleNo, name, id);
            if (err != null) return err;
            d.Name = name;
            d.IsSystemDerivedName = false;
            d.OriginalBaseName = "";
            Dirty.Add(id);
            return null;
        }

        public void Edit(string id, Action<RulerDefinition> change)
        {
            if (ReadOnly) return;
            var d = Working.First(x => x.DefinitionId == id);
            change?.Invoke(d);
            Dirty.Add(id);
        }

        /// <summary>IE-22 放弃未保存的三级修改，保留五种二级菜单临时参数。</summary>
        public void DiscardUnsaved()
        {
            Working.Clear();
            Working.AddRange(_lib.Definitions.Select(d => d.Clone()));
            Dirty.Clear();
            _deleted.Clear();
        }

        /// <summary>多选删除（T1-02-C）：一次删除全部选中节点，暂存至保存。</summary>
        public int Delete(IEnumerable<string> ids)
        {
            if (ReadOnly) return 0;
            int n = 0;
            foreach (var id in ids.ToList())
            {
                var d = Working.FirstOrDefault(x => x.DefinitionId == id);
                if (d == null) continue;
                Working.Remove(d);
                Dirty.Remove(id);
                if (_lib.FindById(id) != null) _deleted.Add(id);
                n++;
            }
            return n;
        }

        /// <summary>保存全部三级修改；任一定义校验失败不写入（返回首个错误）。成功后清除“*”。</summary>
        public string Save()
        {
            if (ReadOnly) return "V-65";
            foreach (var d in Working.Where(x => Dirty.Contains(x.DefinitionId)))
            {
                var issues = DefinitionValidator.Validate(d);
                if (issues.Count > 0) return issues[0].Code;
                if (CheckName(d.StyleNo, d.Name, d.DefinitionId) != null) return "V-101";
            }
            var backup = _lib.Definitions.Select(x => x.Clone()).ToList();
            _lib.Definitions.Clear();
            _lib.Definitions.AddRange(Working.Select(x => x.Clone()));
            var err = _lib.Save();
            if (err != null)
            {
                _lib.Definitions.Clear();
                _lib.Definitions.AddRange(backup);
                return err; // 写入失败保留界面修改（EL-02-E R4）
            }
            Dirty.Clear();
            _deleted.Clear();
            return null;
        }

        /// <summary>
        /// T1-IE-01 / IE-01 / EL-02-E R4：按选中节点导出（三级单定义 / 二级整分类 / 根节点全部），不含二级临时参数。
        /// 基于当前工作集导出，保证写入 XML 失败后用户仍可导出界面修改（TC-EL-06）。
        /// </summary>
        public string ExportWorking(string definitionId = null, int? style = null)
        {
            if (definitionId != null)
            {
                var d = Working.First(x => x.DefinitionId == definitionId);
                return DefinitionLibrary.BuildDocument(new[] { d }, new[] { d.StyleNo }).ToString();
            }
            if (style.HasValue)
                return DefinitionLibrary.BuildDocument(Working.Where(d => d.StyleNo == style.Value), new[] { style.Value }).ToString();
            return DefinitionLibrary.BuildDocument(Working).ToString();
        }

        /// <summary>
        /// IE-22 / T1-IE-02～05：导入定义集合（来自 XML 或 DGN 快照），写入当前 XML，刷新三级工作列表并保留五种二级临时参数。
        /// </summary>
        public (List<ImportItem> Items, string Error) Import(IEnumerable<RulerDefinition> sources)
        {
            if (ReadOnly) return (new List<ImportItem>(), "V-65");
            var backup = _lib.Definitions.Select(x => x.Clone()).ToList();
            var items = DefinitionImporter.Merge(_lib, sources, _newGuid);
            var err = _lib.Save();
            if (err != null)
            {
                _lib.Definitions.Clear();
                _lib.Definitions.AddRange(backup);
                return (items, err);
            }
            Working.Clear();
            Working.AddRange(_lib.Definitions.Select(d => d.Clone()));
            Dirty.Clear();
            _deleted.Clear();
            return (items, null);
        }

        /// <summary>T1-IE-04：按分类汇总导入报告（新增、跳过、改名导入、无法导入，以及缺失元素模板与文字样式）。</summary>
        public static string FormatImportReport(
            IReadOnlyList<ImportItem> items,
            Func<string, bool> templateExists = null,
            Func<string, bool> textStyleExists = null)
        {
            var lines = new List<string>();
            int totalAdd = items.Count(i => i.Outcome == ImportOutcome.Added);
            int totalSkip = items.Count(i => i.Outcome == ImportOutcome.Existing);
            int totalRen = items.Count(i => i.Outcome == ImportOutcome.Renamed);
            int totalBad = items.Count(i => i.Outcome == ImportOutcome.UnknownCategory || i.Outcome == ImportOutcome.Invalid || i.Outcome == ImportOutcome.SuffixExhausted);
            lines.Add($"导入完成：新增 {totalAdd}，跳过（同名且参数一致）{totalSkip}，改名导入 {totalRen}，无法导入 {totalBad}");

            for (int s = 1; s <= 5; s++)
            {
                var catItems = items.Where(i => i.Source != null && i.Source.StyleNo == s).ToList();
                if (catItems.Count == 0) continue;
                int a = catItems.Count(i => i.Outcome == ImportOutcome.Added);
                int sk = catItems.Count(i => i.Outcome == ImportOutcome.Existing);
                int rn = catItems.Count(i => i.Outcome == ImportOutcome.Renamed);
                int bd = catItems.Count - a - sk - rn;
                lines.Add($"[{DefinitionLibrary.CategoryNames[s - 1]}] 新增 {a}，跳过 {sk}，改名导入 {rn}，无法导入 {bd}");
            }
            foreach (var bad in items.Where(i => i.Outcome == ImportOutcome.UnknownCategory))
                lines.Add($"[非法分类] 无法导入“{bad.Source?.Name}”：二级分类不属于样式01～样式05");

            if (templateExists != null)
            {
                var missTpl = items.Where(i => i.Result != null && !string.IsNullOrEmpty(i.Result.ElementTemplate) && !templateExists(i.Result.ElementTemplate))
                                   .Select(i => i.Result.ElementTemplate).Distinct(StringComparer.Ordinal).ToList();
                if (missTpl.Count > 0) lines.Add("缺失元素模板：" + string.Join("、", missTpl));
            }
            if (textStyleExists != null)
            {
                var missTs = items.Where(i => i.Result != null && !string.IsNullOrEmpty(i.Result.TextStyle) && !textStyleExists(i.Result.TextStyle))
                                  .Select(i => i.Result.TextStyle).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (missTs.Count > 0) lines.Add("缺失文字样式：" + string.Join("、", missTs));
            }
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>T1-05-D：按三级名称模糊匹配（SRCH-01）；返回各分类可见的三级定义。空串返回全部。</summary>
        public Dictionary<int, List<RulerDefinition>> Filter(string text)
        {
            var r = new Dictionary<int, List<RulerDefinition>>();
            var found = new HashSet<RulerDefinition>(FuzzySearch.Filter(Enumerable.Range(1, 5).SelectMany(In), d => d.Name, text));
            for (int s = 1; s <= 5; s++)
            {
                var list = In(s).Where(found.Contains).ToList();
                if (string.IsNullOrEmpty(text) || list.Count > 0) r[s] = list;
            }
            return r;
        }
    }
}
