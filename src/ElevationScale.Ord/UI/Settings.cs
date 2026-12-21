using System;
using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Library;
using ElevationScale.Core.Tools;
using ElevationScale.Ord.Host;
using ElevationScale.Ord.Tools;

namespace ElevationScale.Ord.UI
{
    /// <summary>MS-04-B / MS-04-C-T：8 个工具按 DGN 会话隔离的参数记忆管理。</summary>
    public static class SessionSettingsStore
    {
        public static RulerDefinition ResolveDefaultOrRememberedDefinition(string dgn, string toolKey, DefinitionLibrary lib, Action<string> statusSink)
        {
            if (lib == null || lib.Definitions.Count == 0) return null;
            string savedId = SessionMemory.Instance.Get<string>(dgn, toolKey, "defId", null);
            string savedName = SessionMemory.Instance.Get<string>(dgn, toolKey, "defName", null);
            if (!string.IsNullOrEmpty(savedId))
            {
                var found = lib.FindById(savedId);
                if (found != null) return found;
                // MS-04-C / MS-04-E：记忆定义已删除 → 改用列表首项并提示 V-58
                var fallback = FirstOrderedDefinition(lib);
                if (fallback != null)
                {
                    statusSink?.Invoke(Messages.Format("V-58", new Dictionary<string, object>
                    {
                        ["旧名称"] = savedName ?? savedId,
                        ["新名称"] = fallback.Name,
                    }));
                    RememberDefinition(dgn, toolKey, fallback);
                }
                return fallback;
            }
            var first = FirstOrderedDefinition(lib);
            RememberDefinition(dgn, toolKey, first);
            return first;
        }

        public static void RememberDefinition(string dgn, string toolKey, RulerDefinition def)
        {
            SessionMemory.Instance.Set(dgn, toolKey, "defId", def?.DefinitionId);
            SessionMemory.Instance.Set(dgn, toolKey, "defName", def?.Name);
        }

        static RulerDefinition FirstOrderedDefinition(DefinitionLibrary lib)
        {
            for (int s = 1; s <= 5; s++)
            {
                var d = lib.Definitions.Where(x => x.StyleNo == s).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (d != null) return d;
            }
            return lib.Definitions.FirstOrDefault();
        }

        public static void LoadModelSelection(string dgn, string toolKey, ModelSelectionState state)
        {
            var models = OrdHost.Instance.EnumerateModelDescriptors();
            var remembered = SessionMemory.Instance.Get<List<int>>(dgn, toolKey, "models", null);
            state.ScopeFilter = SessionMemory.Instance.Get(dgn, toolKey, "modelScope", ModelSelectionState.ScopeFilters[0]);
            state.Initialize(models, OrdHost.Instance.ActiveModel, remembered);
        }

        public static void SaveModelSelection(string dgn, string toolKey, ModelSelectionState state)
        {
            SessionMemory.Instance.Set(dgn, toolKey, "models", state.RememberedIds.ToList());
            SessionMemory.Instance.Set(dgn, toolKey, "modelScope", state.ScopeFilter);
        }
    }
}
