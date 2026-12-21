using System;
using System.Collections.Generic;
using System.Linq;

namespace ElevationScale.Core.Library
{
    public enum ImportOutcome { Added, Existing, Renamed, UnknownCategory, Invalid, SuffixExhausted }

    public sealed class ImportItem
    {
        public RulerDefinition Source;            // 去重后的代表快照
        public List<RulerDefinition> Duplicates = new List<RulerDefinition>();   // 同业务键的全部来源（含 Source）
        public ImportOutcome Outcome;
        public RulerDefinition Result;            // Added/Existing/Renamed 时为库中定义
        public string Reason;
    }

    /// <summary>Tool 1 导入（T1-IE-02～05）与 Tool 4 独立入库（T4-IN-01～04）共用：IE-09 / IE-12 / IE-34。</summary>
    public static class DefinitionImporter
    {
        /// <param name="newGuid">IE-34-D 生成新 GUID；测试可注入确定性生成器。</param>
        public static List<ImportItem> Merge(DefinitionLibrary lib, IEnumerable<RulerDefinition> sources, Func<string> newGuid = null)
        {
            newGuid = newGuid ?? (() => Guid.NewGuid().ToString("D"));
            var items = new List<ImportItem>();
            // T1-IE-03：分类非样式01～05 → 无法导入；参数校验失败 → 无效
            var valid = new List<RulerDefinition>();
            foreach (var s in sources)
            {
                if (s.StyleNo < 1 || s.StyleNo > 5) { items.Add(new ImportItem { Source = s, Outcome = ImportOutcome.UnknownCategory, Reason = "T1-IE-03" }); continue; }
                var issues = DefinitionValidator.Validate(s);
                if (issues.Count > 0) { items.Add(new ImportItem { Source = s, Outcome = ImportOutcome.Invalid, Reason = string.Join("；", issues) }); continue; }
                valid.Add(s);
            }
            // IE-34-H：先业务去重，再按 (样式, 名称小写 ordinal, 参数序列) 升序
            var groups = valid.GroupBy(DefinitionXml.BusinessKey)
                .Select(g => new ImportItem { Source = g.First(), Duplicates = g.ToList() })
                .OrderBy(i => i.Source.StyleNo).ThenBy(i => i.Source.Name.ToLowerInvariant(), StringComparer.Ordinal)
                .ThenBy(i => DefinitionXml.ParamKey(i.Source), StringComparer.Ordinal).ToList();

            var occupied = new HashSet<string>(lib.Definitions.Select(d => d.DefinitionId).Where(x => x != null));   // IE-34-I
            foreach (var it in groups)
            {
                var s = it.Source;
                var same = lib.FindByName(s.StyleNo, s.Name);
                if (same != null && DefinitionXml.ParamKey(same) == DefinitionXml.ParamKey(s))
                { it.Outcome = ImportOutcome.Existing; it.Result = same; items.Add(it); continue; }   // IE-09 / IE-34-A

                var d = s.Clone();
                if (same != null)
                {
                    // IE-NAME：系统派生名再次派生时不叠加后缀，以原始基础名称派生
                    string baseName = s.IsSystemDerivedName && !string.IsNullOrEmpty(s.OriginalBaseName) ? s.OriginalBaseName : s.Name;
                    var n = Naming.Derive(baseName, lib.NamesIn(s.StyleNo));
                    if (n == null) { it.Outcome = ImportOutcome.SuffixExhausted; it.Reason = "V-95"; items.Add(it); continue; }
                    d.Name = n; d.IsSystemDerivedName = true; d.OriginalBaseName = baseName; it.Outcome = ImportOutcome.Renamed;
                }
                else it.Outcome = ImportOutcome.Added;

                // IE-34-B/C/D：合法且未占用的来源 GUID，规范化后按字符序取第一个；否则新 GUID
                var g = Naming.PickInheritedGuid(it.Duplicates.Select(x => x.DefinitionId).Where(x => x != null), occupied);
                if (g == null) { do g = DefinitionXml.NormalizeGuid(newGuid()); while (g == null || occupied.Contains(g)); }
                occupied.Add(g); d.DefinitionId = g;
                lib.Definitions.Add(d); it.Result = d; items.Add(it);
            }
            return items;
        }
    }
}
