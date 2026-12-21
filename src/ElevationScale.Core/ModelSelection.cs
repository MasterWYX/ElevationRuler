using System;
using System.Collections.Generic;
using System.Linq;

namespace ElevationScale.Core
{
    public enum DgnModelKind { Design, Drawing, Sheet }

    /// <summary>MS-09：Model 描述（内部 ID、显示序号、名称、类型、2D/3D）。</summary>
    public sealed class ModelDescriptor
    {
        public int InternalId;
        public int DisplayIndex;
        public string Name;
        public DgnModelKind Kind = DgnModelKind.Design;
        public bool Is3D = true;
    }

    /// <summary>第 4 章公共组件“Model 选择”状态机与规则（MS-00～MS-13）。</summary>
    public sealed class ModelSelectionState
    {
        public static readonly string[] ScopeFilters = { "所有Model", "Design Model", "Drawing Model", "Sheet Model" };

        readonly HashSet<int> _userCheckedIds = new HashSet<int>();
        string _scopeFilter = ScopeFilters[0];
        bool _zAxisLocked;

        public string ScopeFilter
        {
            get => _scopeFilter;
            set => _scopeFilter = ScopeFilters.Contains(value) ? value : ScopeFilters[0];
        }

        public bool ZAxisLocked => _zAxisLocked;

        /// <summary>MS-04 / MS-04-C：初始化或恢复记忆勾选；若已删导致无勾选，退回仅勾选活动 Model。</summary>
        public void Initialize(IEnumerable<ModelDescriptor> models, string activeModelName, IEnumerable<int> rememberedIds = null)
        {
            var list = (models ?? Enumerable.Empty<ModelDescriptor>()).ToList();
            _userCheckedIds.Clear();
            if (rememberedIds != null)
            {
                var valid = new HashSet<int>(list.Select(m => m.InternalId));
                foreach (var id in rememberedIds)
                    if (valid.Contains(id)) _userCheckedIds.Add(id);
            }
            if (_userCheckedIds.Count == 0)
            {
                var act = list.FirstOrDefault(m => string.Equals(m.Name, activeModelName, StringComparison.Ordinal))
                       ?? list.FirstOrDefault();
                if (act != null) _userCheckedIds.Add(act.InternalId);
            }
        }

        public IReadOnlyCollection<int> RememberedIds => _userCheckedIds.ToList();

        /// <summary>MS-02：“Model范围”下拉仅过滤列表显示。</summary>
        public List<ModelDescriptor> VisibleModels(IEnumerable<ModelDescriptor> all)
        {
            var list = (all ?? Enumerable.Empty<ModelDescriptor>()).OrderBy(m => m.DisplayIndex).ToList();
            switch (_scopeFilter)
            {
                case "Design Model": return list.Where(m => m.Kind == DgnModelKind.Design).ToList();
                case "Drawing Model": return list.Where(m => m.Kind == DgnModelKind.Drawing).ToList();
                case "Sheet Model": return list.Where(m => m.Kind == DgnModelKind.Sheet).ToList();
                default: return list;
            }
        }

        /// <summary>MS-11：Z 轴锁定时 2D Model 灰显不可选。</summary>
        public bool IsRowDisabled(ModelDescriptor m) => _zAxisLocked && !m.Is3D;

        public bool IsChecked(ModelDescriptor m) => !IsRowDisabled(m) && _userCheckedIds.Contains(m.InternalId);

        /// <summary>MS-02 / MS-11：生效范围 = 已勾选 ∩ 当前过滤可见 ∩ 未因 Z 轴排除。</summary>
        public List<ModelDescriptor> EffectiveModels(IEnumerable<ModelDescriptor> all) =>
            VisibleModels(all).Where(IsChecked).ToList();

        public List<string> EffectiveModelNames(IEnumerable<ModelDescriptor> all) =>
            EffectiveModels(all).Select(m => m.Name).ToList();

        /// <summary>MS-06：切换单行勾选；取消最后一个生效 Model 时保留并返回 V-32。</summary>
        public string SetChecked(IEnumerable<ModelDescriptor> all, int internalId, bool check)
        {
            var list = all.ToList();
            var target = list.FirstOrDefault(m => m.InternalId == internalId);
            if (target == null || IsRowDisabled(target)) return null;
            if (check) { _userCheckedIds.Add(internalId); return null; }

            if (_userCheckedIds.Contains(internalId))
            {
                _userCheckedIds.Remove(internalId);
                if (EffectiveModels(list).Count == 0)
                {
                    _userCheckedIds.Add(internalId);
                    return "V-32";
                }
            }
            return null;
        }

        /// <summary>MS-03 / MS-06：全选、取消全选、反选仅作用于当前过滤结果中的可选行；若导致零生效则保留至少一项并返回 V-32。</summary>
        public string ApplyBatch(IEnumerable<ModelDescriptor> all, string op)
        {
            var list = all.ToList();
            var vis = VisibleModels(list).Where(m => !IsRowDisabled(m)).ToList();
            if (vis.Count == 0) return null;
            var snapshot = new HashSet<int>(_userCheckedIds);

            if (op == "all")
            {
                foreach (var m in vis) _userCheckedIds.Add(m.InternalId);
                return null;
            }
            if (op == "none")
            {
                foreach (var m in vis) _userCheckedIds.Remove(m.InternalId);
                if (EffectiveModels(list).Count == 0)
                {
                    _userCheckedIds.Add(vis[0].InternalId);
                    return "V-32";
                }
                return null;
            }
            if (op == "invert")
            {
                foreach (var m in vis)
                {
                    if (_userCheckedIds.Contains(m.InternalId)) _userCheckedIds.Remove(m.InternalId);
                    else _userCheckedIds.Add(m.InternalId);
                }
                if (EffectiveModels(list).Count == 0)
                {
                    _userCheckedIds.Clear();
                    foreach (var id in snapshot) _userCheckedIds.Add(id);
                    return "V-32";
                }
            }
            return null;
        }

        /// <summary>MS-11：锁定 Z 轴时将已勾选 2D Model 排除并返回需输出 V-36 的 Model 名列表；解锁时恢复用户保存勾选。</summary>
        public List<string> SetZAxisLock(IEnumerable<ModelDescriptor> all, bool locked)
        {
            var excluded = new List<string>();
            _zAxisLocked = locked;
            if (locked && all != null)
            {
                foreach (var m in all)
                    if (!m.Is3D && _userCheckedIds.Contains(m.InternalId))
                        excluded.Add(m.Name);
            }
            return excluded;
        }
    }
}
