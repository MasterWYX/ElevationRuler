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
        readonly PreviewLayer _selected = new PreviewLayer(), _result = new PreviewLayer();
        int _revision;

        void Changed()
        {
            _revision++;
            Remember();
            Preview.Clear();
        }

        protected override IReadOnlyList<OptionGroup> ArrowOptions()
        {
            var axes = _ctrl.AvailableAxisOptions;
            return new[]
            {
                new OptionGroup { Title = "旋转方向", Labels = axes, Current = Math.Max(0, Array.IndexOf(axes, _ctrl.AxisMode)), Apply = i => { _ctrl.SetAxisMode(axes[i]); Changed(); BuildPanel(); } },
                new OptionGroup { Title = "对齐方式", Labels = AnchorLabels, Current = (int)_ctrl.AnchorMode, Apply = i => { _ctrl.AnchorMode = (Anchor)i; Changed(); BuildPanel(); } },
                new OptionGroup { Title = "切换方向", Labels = new[] { "否", "是" }, Current = _ctrl.SwitchDirection ? 1 : 0, Apply = i => { _ctrl.SwitchDirection = i == 1; Changed(); BuildPanel(); } },
            };
        }

        protected override bool CanBoxSelect => _ctrl?.Stage == "S1";
        protected override bool IsManualLocateStage => _ctrl?.Stage == "S1";

        protected override bool ValidateManualLocate(Element el, DgnModelRef rootModelRef, out string reason)
        {
            reason = null;
            if (_ctrl?.Stage != "S1") return true;
            var snap = OrthoGeometry.ReadInputSnapshot(el, rootModelRef, checkCivil: false);
            if (snap == null)
            {
                reason = Tool7Controller.RejectMessages["V-21-1"].CursorTip;
                return false;
            }
            if (_ctrl.Selected.Any(x => x.Id == snap.Id))
                return true;
            var (accepted, errCode) = _ctrl.ValidateCandidate(snap);
            if (accepted) return true;
            reason = errCode != null && Tool7Controller.RejectMessages.TryGetValue(errCode, out var pair)
                ? pair.CursorTip
                : (snap.IsRulerMember ? "该元素属于高程标尺" : "不支持的元素类型");
            return false;
        }

        protected override void OnBox(BoxSelector box, Viewport vp)
        {
            var dm = Session.Instance.GetActiveDgnModel();
            var members = new Dictionary<IntPtr, HashSet<long>>();
            var items = new List<OrthoInputItem>();
            foreach (var (el, mr) in BoxFilter.Elements(box, vp).ToList())
            {
                var key = el.DgnModel.GetNative();
                if (!members.TryGetValue(key, out var set)) members[key] = set = RulerIndex.LocalMembers(el.DgnModel);
                var s = OrthoGeometry.ReadInputSnapshot(el, mr, set);
                if (s == null) continue;
                if (s.SubElements.Count > 0 && !box.AcceptsPolyline(RulerFrame.ToView(s.SubElements.SelectMany(x => x), vp, dm))) continue;
                items.Add(s);
                if (!_sourceMap.ContainsKey(s.Id)) _sourceMap[s.Id] = (el, mr);
            }
            _ctrl.BoxSelect(items);
            _revision++;
            Host.Prompt(_ctrl.CurrentCursorPrompt());
        }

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
            SessionMemory.Instance.Set(dgn, "t7", "tpl", _ctrl.ElementTemplate);
        }

        void BuildPanel()
        {
            var panel = new ToolSettingsPanel();
            panel.AddCombo("旋转方向", _ctrl.AvailableAxisOptions, _ctrl.AxisMode, v =>
            {
                _ctrl.SetAxisMode(v);
                Changed();
            });

            panel.AddCombo("对齐方式", AnchorLabels, AnchorLabels[(int)_ctrl.AnchorMode], v =>
            {
                _ctrl.AnchorMode = (Anchor)Math.Max(0, Array.IndexOf(AnchorLabels, v));
                Changed();
            });

            panel.AddCheck("切换方向", _ctrl.SwitchDirection, b =>
            {
                _ctrl.SwitchDirection = b;
                Changed();
            });

            panel.AddCheck("保留原始元素", _ctrl.KeepOriginal, b => { _ctrl.KeepOriginal = b; Remember(); });

            var tplPicker = new TemplateTreePicker();
            tplPicker.LoadCatalog(ElementTemplateService.ReadCatalog);
            tplPicker.SelectedPath = _ctrl.ElementTemplate;
            tplPicker.SelectedPathChanged += (s, e) => Guarded(() => { _ctrl.ElementTemplate = tplPicker.SelectedPath; Remember(); });
            panel.AddCustom("元素模板", tplPicker);

            OpenSettingsPanel("线元正交转换", panel);
        }

        protected override bool OnData(DgnButtonEvent ev)
        {
            _revision++;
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
                    Host.Prompt(_ctrl.CurrentCursorPrompt());
                }
                return true;
            }

            var hit = Pick(ev, resolveRuler: false);
            if (!hit.IsBlank)
            {
                var snap = OrthoGeometry.ReadInputSnapshot(hit.Element, hit.RootModelRef);
                if (snap != null)
                {
                    if (_ctrl.ToggleCandidate(snap))
                        _sourceMap[snap.Id] = (hit.Element, hit.RootModelRef);
                    else
                        _sourceMap.Remove(snap.Id);
                }
                Host.Prompt(_ctrl.CurrentCursorPrompt());
            }
            return true;
        }

        protected override bool OnReset(DgnButtonEvent ev)
        {
            _revision++;
            Preview.Clear();
            if (_ctrl.HandleReset())
            {
                ExitTool();
                return true;
            }
            Host.Prompt(_ctrl.CurrentCursorPrompt());
            return true;
        }

        protected override void HandleActiveModelSwitched()
        {
            if (_ctrl == null) return;
            _sourceMap.Clear();
            Preview.Clear();
            _ctrl.Start();
            _revision++;
            BuildPanel();
        }

        protected override void HandleUndoRedoCompleted()
        {
            _revision++;
            _ctrl?.OnUndoRedoDetectedInPreview();
            Preview.Clear();
        }

        protected override void OnDynamics(DgnButtonEvent ev)
        {
            if (_ctrl == null || _ctrl.Selected.Count == 0) return;
            _selected.Draw(_revision.ToString(), () => Preview.Polylines(_ctrl.Selected.SelectMany(s => s.SubElements), 7, 3));
            if (_ctrl.Stage != "S2") return;
            // 箭头为屏幕固定尺寸，缩放跨档时重建；其余情况直接重绘。
            _result.Draw(_revision + "|" + Preview.ScaleKey(_ctrl.Selected[0].SubElements[0][0]),
                () => _ctrl.BuildPreview().SelectMany(x => Preview.OrthoResult(x.Result)));
        }
    }
}
