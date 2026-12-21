using System;
using System.Collections.Generic;
using System.Linq;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Tools;
using ElevationScale.Ord.Host;
using ElevationScale.Ord.Templates;
using ElevationScale.Ord.UI;
using ElevationScale.UI;

namespace ElevationScale.Ord.Tools
{
    public sealed class OrthoTool : FlowToolBase, IOrthoExecutionHost
    {
        static readonly string[] AnchorLabels = { "线元起点", "线元终点", "线元中点" };

        readonly Dictionary<string, (Element Element, DgnModelRef ModelRef)> _sourceMap =
            new Dictionary<string, (Element, DgnModelRef)>(StringComparer.Ordinal);
        Tool7Controller _ctrl;

        public bool IsActiveModel3D => Host.Is3D(Host.ActiveModel);
        public bool IsActiveModelWritable => Host.CanWrite(Host.ActiveModel, out _);
        public double ActiveUorMeters => Host.UorMeters(Host.ActiveModel);
        public bool TemplateExists(string path) => ElementTemplateService.Exists(path);
        public void BeginTransaction(string label) => Host.BeginTransaction(label);
        public void Commit() => Host.Commit();
        public void Rollback() => Host.Rollback();
        public void Status(string text) => Host.Status(text);
        public void Prompt(string text) => Host.Prompt(text);
        public void Message(string text) => Host.Message(text);

        public OrthoInputItem ReReadCurrent(OrthoInputItem snapshotAtSelect)
        {
            if (!_sourceMap.TryGetValue(snapshotAtSelect.Id, out var pair)) return null;
            var model = pair.Element?.DgnModel;
            if (model == null) return null;
            var freshEl = model.FindElementById(ElementIdUtil.FromLong(snapshotAtSelect.ElementId));
            if (freshEl == null || freshEl.IsDeleted) return null;
            _sourceMap[snapshotAtSelect.Id] = (freshEl, pair.ModelRef);
            return OrthoGeometry.ReadInputSnapshot(freshEl, pair.ModelRef);
        }

        public bool WriteOrthoResult(OrthoInputItem src, OrthoResult ortho, string elementTemplate)
        {
            _sourceMap.TryGetValue(src.Id, out var pair);
            return OrthoGeometry.WriteResult(pair.Element, src, ortho, elementTemplate, out _);
        }

        public bool TryDeleteSourceElement(OrthoInputItem src)
        {
            if (!_sourceMap.TryGetValue(src.Id, out var pair) || pair.Element == null) return false;
            var dm = pair.Element.DgnModel;
            var fresh = dm?.FindElementById(ElementIdUtil.FromLong(src.ElementId));
            if (fresh == null || fresh.IsDeleted) return true;
            if (fresh.IsEffectivelyLocked(true, true)) return false;
            return fresh.DeleteFromModel() == StatusInt.Success;
        }

        public bool CreateFailedDiagnosticCell(FailedCellSpec spec) =>
            OrthoGeometry.WriteFailedDiagnosticCell(spec);

        protected override void OnToolStart()
        {
            _ctrl = new Tool7Controller(this);
            _sourceMap.Clear();

            string dgn = Host.DgnKey;
            _ctrl.SetAxisMode(SessionMemory.Instance.Get(dgn, "t7", "axis", FirstUseDefaults.Tool7Axis));
            _ctrl.AnchorMode = SessionMemory.Instance.Get(dgn, "t7", "anchor", Anchor.Start);
            _ctrl.SwitchDirection = SessionMemory.Instance.Get(dgn, "t7", "switchDir", false);
            _ctrl.KeepOriginal = SessionMemory.Instance.Get(dgn, "t7", "keepOrig", true);
            _ctrl.TemplateFilter = SessionMemory.Instance.Get(dgn, "t7", "tplFilter", "");
            _ctrl.ElementTemplate = SessionMemory.Instance.Get(dgn, "t7", "tpl", FirstUseDefaults.ElementTemplate);

            var preSnaps = new List<OrthoInputItem>();
            var batch = new Dictionary<IntPtr, HashSet<long>>();
            foreach (var (el, mr) in SelectionSetReader.RawElements())
            {
                var dm = el.DgnModel;
                if (dm == null) continue;
                if (!batch.TryGetValue(dm.GetNative(), out var members))
                    batch.Add(dm.GetNative(), members = RulerIndex.LocalMembers(dm));
                var s = OrthoGeometry.ReadInputSnapshot(el, mr, members);
                if (s != null)
                {
                    _sourceMap[s.Id] = (el, mr);
                    preSnaps.Add(s);
                }
            }

            _ctrl.Start(preSnaps);
            BuildPanel();
        }

        void Remember()
        {
            string dgn = Host.DgnKey;
            SessionMemory.Instance.Set(dgn, "t7", "axis", _ctrl.AxisMode);
            SessionMemory.Instance.Set(dgn, "t7", "anchor", _ctrl.AnchorMode);
            SessionMemory.Instance.Set(dgn, "t7", "switchDir", _ctrl.SwitchDirection);
            SessionMemory.Instance.Set(dgn, "t7", "keepOrig", _ctrl.KeepOriginal);
            SessionMemory.Instance.Set(dgn, "t7", "tplFilter", _ctrl.TemplateFilter);
            SessionMemory.Instance.Set(dgn, "t7", "tpl", _ctrl.ElementTemplate);
        }

        void BuildPanel()
        {
            var panel = new ToolSettingsPanel();
            panel.AddCombo("旋转方向", _ctrl.AvailableAxisOptions, _ctrl.AxisMode, v =>
            {
                _ctrl.SetAxisMode(v);
                Remember();
                Preview.Clear();
            });

            panel.AddCombo("对齐方式", AnchorLabels, AnchorLabels[(int)_ctrl.AnchorMode], v =>
            {
                _ctrl.AnchorMode = (Anchor)Math.Max(0, Array.IndexOf(AnchorLabels, v));
                Remember();
                Preview.Clear();
            });

            panel.AddCheck("切换方向", _ctrl.SwitchDirection, b =>
            {
                _ctrl.SwitchDirection = b;
                Remember();
                Preview.Clear();
            });

            panel.AddCheck("保留原始元素", _ctrl.KeepOriginal, b => { _ctrl.KeepOriginal = b; Remember(); });

            TemplateTreePicker tplPicker = null;
            panel.AddText("元素模板过滤器", _ctrl.TemplateFilter, txt =>
            {
                _ctrl.TemplateFilter = txt ?? "";
                if (tplPicker != null) tplPicker.FilterText = _ctrl.TemplateFilter;
                Remember();
            });

            tplPicker = new TemplateTreePicker
            {
                EmptyText = TemplateCatalog.InheritSourceText, // TPL-01：不使用模板（继承源元素）
                FilterText = _ctrl.TemplateFilter,
            };
            tplPicker.LoadCatalog(ElementTemplateService.ReadCatalog);
            tplPicker.SelectedPath = _ctrl.ElementTemplate;
            tplPicker.SelectedPathChanged += (s, e) => { _ctrl.ElementTemplate = tplPicker.SelectedPath; Remember(); };
            panel.AddCustom("元素模板", tplPicker);

            OpenSettingsPanel("线元正交转换", panel);
        }

        protected override bool OnDataButton(DgnButtonEvent ev)
        {
            if (_ctrl.Stage == "S2")
            {
                OrthoBatchSummary res;
                try { res = _ctrl.Execute(); }
                catch (TemplateCatalogException ex)
                {
                    Host.Message($"无法验证元素模板“{_ctrl.ElementTemplate}”：{ex.Message}");
                    return true;
                }
                if (!res.GlobalBlocked)
                {
                    _sourceMap.Clear();
                    SelectionSetManager.EmptyAll();
                    Preview.Clear();
                }
                return true;
            }

            var hit = Pick(ev, resolveRuler: false);
            if (!hit.IsBlank)
            {
                var snap = OrthoGeometry.ReadInputSnapshot(hit.Element, hit.RootModelRef);
                if (snap != null && _ctrl.TryAcceptCandidate(snap))
                    _sourceMap[snap.Id] = (hit.Element, hit.RootModelRef);
            }
            return true;
        }

        protected override bool OnResetButton(DgnButtonEvent ev)
        {
            Preview.Clear();
            if (_ctrl.HandleReset())
            {
                ExitTool();
                return true;
            }
            return true;
        }

        protected override void HandleActiveModelSwitched()
        {
            if (_ctrl == null) return;
            _sourceMap.Clear();
            Preview.Clear();
            _ctrl.Start();
            BuildPanel();
        }

        protected override void HandleUndoRedoCompleted()
        {
            _ctrl?.OnUndoRedoDetectedInPreview();
            Preview.Clear();
        }

        protected override void OnDynamicFrame(DgnButtonEvent ev)
        {
            if (_ctrl == null || _ctrl.Stage != "S2") return;
            foreach (var (_, ortho, _) in _ctrl.BuildPreview())
            {
                Preview.OrthoResultWithHollowArrow(ortho);
            }
        }
    }
}
