using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.GeometryNET;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Tools;
using ElevationScale.Ord.Host;
using ElevationScale.Ord.UI;
using ElevationScale.UI;

namespace ElevationScale.Ord.Tools
{
    public sealed class LineToRulerTool : FlowToolBase
    {
        static readonly string[] ModeLabels = { "按选择集", "按图层", "选择集对应的图层" };
        static readonly string[] BaseLabels = { "逐线取小坐标端", "整组取小坐标端", "逐线取大坐标端", "整组取大坐标端" };

        Tool2Controller _ctrl;
        TextBox _e0Box;
        readonly PreviewLayer _lines = new PreviewLayer(), _crosses = new PreviewLayer(), _rulers = new PreviewLayer();
        int _revision;   // 候选、参数或阶段变化后递增，使各预览层重建

        protected override void OnToolStart()
        {
            _ctrl = new Tool2Controller(Host, Service);
            string dgn = Host.DgnKey;
            var lib = LibraryProvider.Current;

            _ctrl.Definition = SessionSettingsStore.ResolveDefaultOrRememberedDefinition(dgn, "t2", lib, Host.Status);
            string modeStr = SessionMemory.Instance.Get(dgn, "t2", "mode", ModeLabels[0]);
            var mode = ParseMode(modeStr);
            _ctrl.BaseMode = SessionMemory.Instance.Get(dgn, "t2", "baseMode", BaseMode.MinGroup);
            _ctrl.BaseElevation = SessionMemory.Instance.Get(dgn, "t2", "e0", FirstUseDefaults.BaseElevation);
            _ctrl.VerticalScale = SessionMemory.Instance.Get(dgn, "t2", "k", FirstUseDefaults.VerticalScale);
            _ctrl.Offset = SessionMemory.Instance.Get(dgn, "t2", "off", FirstUseDefaults.Offset);
            _ctrl.KeepOriginal = SessionMemory.Instance.Get(dgn, "t2", "keep", FirstUseDefaults.Tool2KeepOriginal);
            _ctrl.LayerFilter = SessionMemory.Instance.Get(dgn, "t2", "lf", "");
            _ctrl.SelectedLayer = SessionMemory.Instance.Get(dgn, "t2", "layer", "");
            SessionSettingsStore.LoadModelSelection(dgn, "t2", _ctrl.ModelSelection);
            if (mode != _ctrl.Mode) _ctrl.Start(mode, Host.EnumerateModelDescriptors(), null);

            RebuildSettingsUi(restartCollection: true);
        }

        void Remember()
        {
            string dgn = Host.DgnKey;
            SessionSettingsStore.RememberDefinition(dgn, "t2", _ctrl.Definition);
            SessionMemory.Instance.Set(dgn, "t2", "mode", FormatMode(_ctrl.Mode));
            SessionMemory.Instance.Set(dgn, "t2", "baseMode", _ctrl.BaseMode);
            SessionMemory.Instance.Set(dgn, "t2", "e0", _ctrl.BaseElevation);
            SessionMemory.Instance.Set(dgn, "t2", "k", _ctrl.VerticalScale);
            SessionMemory.Instance.Set(dgn, "t2", "off", _ctrl.Offset);
            SessionMemory.Instance.Set(dgn, "t2", "keep", _ctrl.KeepOriginal);
            SessionMemory.Instance.Set(dgn, "t2", "lf", _ctrl.LayerFilter);
            SessionMemory.Instance.Set(dgn, "t2", "layer", _ctrl.SelectedLayer);
            SessionSettingsStore.SaveModelSelection(dgn, "t2", _ctrl.ModelSelection);
        }

        void RebuildSettingsUi(bool restartCollection)
        {
            var models = Host.EnumerateModelDescriptors();
            var lib = LibraryProvider.Current;

            if (_ctrl.Mode == ConvertModeKind.ByLayer)
            {
                var layers = _ctrl.AvailableLayers(models, DgnLineCollector.GetUsedLayersWithRefs);
                if (!string.IsNullOrEmpty(_ctrl.SelectedLayer) && !layers.Contains(_ctrl.SelectedLayer, StringComparer.OrdinalIgnoreCase))
                    _ctrl.SelectedLayer = ""; // MS-04-C 记忆图层已不存在置空
                if (string.IsNullOrEmpty(_ctrl.SelectedLayer) && layers.Count > 0)
                    _ctrl.SelectedLayer = layers[0];
            }

            if (restartCollection)
            {
                var initial = CollectInitialLines(models);
                _ctrl.Start(_ctrl.Mode, models, initial);
            }

            var panel = new ToolSettingsPanel();
            var defPicker = new DefinitionTreePicker();
            defPicker.LoadDefinitions(lib.Definitions);
            defPicker.SelectedDefinition = _ctrl.Definition;
            defPicker.SelectedDefinitionChanged += (s, e) =>
            {
                _ctrl.Definition = defPicker.SelectedDefinition;
                _ctrl.OnResultParameterChanged();
                Remember();
                RefreshPromptAndAxisMenu();
            };
            panel.AddCustom("高程标尺定义", defPicker);

            panel.AddCombo("转换模式", ModeLabels, FormatMode(_ctrl.Mode), v =>
            {
                SetMode(v);
            });

            if (_ctrl.Mode == ConvertModeKind.ByLayer)
            {
                var allLayers = _ctrl.AvailableLayers(models, DgnLineCollector.GetUsedLayersWithRefs);
                ComboBox layerCombo = null;
                panel.AddText("图层过滤器", _ctrl.LayerFilter, txt =>
                {
                    _ctrl.LayerFilter = txt ?? "";
                    Remember();
                    if (layerCombo != null)
                    {
                        var vis = _ctrl.AvailableLayers(Host.EnumerateModelDescriptors(), DgnLineCollector.GetUsedLayersWithRefs);
                        layerCombo.Items.Clear();
                        foreach (var l in vis) layerCombo.Items.Add(l);
                        if (!string.IsNullOrEmpty(_ctrl.SelectedLayer) && layerCombo.Items.Contains(_ctrl.SelectedLayer))
                            layerCombo.SelectedItem = _ctrl.SelectedLayer;
                    }
                });
                layerCombo = panel.AddCombo("图层", allLayers.Count > 0 ? allLayers : new List<string> { "（无匹配图层）" },
                    string.IsNullOrEmpty(_ctrl.SelectedLayer) ? "（无匹配图层）" : _ctrl.SelectedLayer,
                    v =>
                    {
                        if (v == "（无匹配图层）") return;
                        _ctrl.SelectedLayer = v;
                        Remember();
                        _ctrl.Start(_ctrl.Mode, Host.EnumerateModelDescriptors(), CollectInitialLines(Host.EnumerateModelDescriptors()));
                        RefreshPromptAndAxisMenu();
                    });
            }

            if (_ctrl.Mode != ConvertModeKind.BySelection)
            {
                panel.AddModelSelectButton(
                    () => $"{_ctrl.ModelSelection.EffectiveModels(Host.EnumerateModelDescriptors()).Count} 个 Model",
                    () =>
                    {
                        var curModels = Host.EnumerateModelDescriptors();
                        using (var dlg = new ModelSelectDialog(curModels, _ctrl.ModelSelection, Host.Status))
                        {
                            dlg.SelectionChanged += (a, b) =>
                            {
                                Remember();
                                _ctrl.RefreshAfterDisplayChange(curModels, CollectAutoSnapshot(curModels));
                                int n = _ctrl.EffectiveTargetModels(curModels).Count(m => _ctrl.ValidCandidatesInModel(m, _ctrl.LockedAxis).Any());
                                int cnt = _ctrl.EffectiveTargetModels(curModels).Sum(m => _ctrl.ValidCandidatesInModel(m, _ctrl.LockedAxis).Count());
                                Host.Status(Messages.Format("V-37", new Dictionary<string, object> { ["N"] = n, ["M"] = cnt }));
                            };
                            dlg.ShowDialog();
                        }
                    });
            }

            panel.AddCombo("高程基准点", BaseLabels, FormatBase(_ctrl.BaseMode), SetBase);

            _e0Box = panel.AddNumber("基准高程(m)", () => _ctrl.BaseElevation, v =>
            {
                _ctrl.BaseElevation = v;
                _ctrl.OnResultParameterChanged();
                Remember();
                RefreshPromptAndAxisMenu();
            });

            panel.AddNumber("竖向放大倍数", () => _ctrl.VerticalScale, v =>
            {
                _ctrl.VerticalScale = v;
                _ctrl.OnResultParameterChanged();
                Remember();
                RefreshPromptAndAxisMenu();
            }, mustBePositive: true);

            panel.AddNumber("偏移距离(m)", () => _ctrl.Offset, v =>
            {
                _ctrl.Offset = v;
                _ctrl.OnResultParameterChanged();
                Remember();
                RefreshPromptAndAxisMenu();
            });

            panel.AddCheck("保留原始图元", _ctrl.KeepOriginal, b => { _ctrl.KeepOriginal = b; Remember(); });

            OpenSettingsPanel("线转高程标尺", panel);
            RefreshPromptAndAxisMenu();
        }

        List<LineCandidate> CollectInitialLines(IReadOnlyList<ModelDescriptor> models)
        {
            if (_ctrl.Mode == ConvertModeKind.BySelection)
                return DgnLineCollector.FromPreselection(models);
            if (_ctrl.Mode == ConvertModeKind.BySelectionLayers)
            {
                var pre = DgnLineCollector.FromPreselection(models);
                var layers = new HashSet<string>(pre.Select(p => p.LayerName), StringComparer.OrdinalIgnoreCase);
                return pre.Concat(DgnLineCollector.CollectInModels(_ctrl.EffectiveTargetModels(models), models, layers)).ToList();
            }
            if (!string.IsNullOrEmpty(_ctrl.SelectedLayer))
                return DgnLineCollector.CollectInModels(_ctrl.EffectiveTargetModels(models), models, new HashSet<string>(new[] { _ctrl.SelectedLayer }, StringComparer.OrdinalIgnoreCase));
            return new List<LineCandidate>();
        }

        List<LineCandidate> CollectAutoSnapshot(IReadOnlyList<ModelDescriptor> models)
        {
            if (_ctrl.Mode == ConvertModeKind.ByLayer && !string.IsNullOrEmpty(_ctrl.SelectedLayer))
                return DgnLineCollector.CollectInModels(_ctrl.EffectiveTargetModels(models), models, new HashSet<string>(new[] { _ctrl.SelectedLayer }, StringComparer.OrdinalIgnoreCase));
            return null;
        }

        protected override bool CanBoxSelect => _ctrl?.Stage == "SEL";

        protected override void OnBox(BoxSelector box, Viewport vp)
        {
            var models = Host.EnumerateModelDescriptors();
            _ctrl.BoxSelectInSelectionStage(DgnLineCollector.CollectInBox(models, box, vp), models);
            RefreshPromptAndAxisMenu();
        }

        protected override IReadOnlyList<OptionGroup> ArrowOptions()
        {
            var basis = new OptionGroup
            {
                Title = "高程基准点", Labels = BaseLabels, Current = Array.IndexOf(BaseLabels, FormatBase(_ctrl.BaseMode)),
                Apply = i => { SetBase(BaseLabels[i]); RebuildSettingsUi(restartCollection: false); },
            };
            if (_ctrl.Stage == "S4" || _ctrl.Stage == "S5") return new[] { basis };
            return new[]
            {
                new OptionGroup { Title = "转换模式", Labels = ModeLabels, Current = Array.IndexOf(ModeLabels, FormatMode(_ctrl.Mode)), Apply = i => SetMode(ModeLabels[i]) },
                basis,
            };
        }

        void SetMode(string label)
        {
            var next = ParseMode(label);
            if (next == _ctrl.Mode) return;
            _ctrl.Start(next, Host.EnumerateModelDescriptors(), null);
            Remember();
            RebuildSettingsUi(restartCollection: true);
        }

        void SetBase(string label)
        {
            _ctrl.BaseMode = ParseBase(label);
            _ctrl.OnResultParameterChanged();
            Remember();
            RefreshPromptAndAxisMenu();
        }

        protected override bool OnData(DgnButtonEvent ev)
        {
            var models = Host.EnumerateModelDescriptors();
            var hit = Pick(ev, resolveRuler: false);

            if (_ctrl.Stage == "SEL")
            {
                if (!hit.IsBlank)
                {
                    var cand = DgnLineCollector.FromPickedElement(hit.Element, hit.RootModelRef, models);
                    _ctrl.ClickLineInSelectionStage(cand, models);
                }
            }
            else if (_ctrl.Stage == "AXIS")
            {
                _ctrl.ConfirmAxisFromMenu(models);
            }
            else if (_ctrl.Stage == "S4")
            {
                if (hit.IsBlank)
                {
                    _ctrl.ConfirmBaseElevationToPreview(models);
                }
                else if (hit.IsTextLike)
                {
                    var v = ElevationPick.Extract(TextReader.Read(hit.Element));
                    if (v.HasValue)
                    {
                        _ctrl.BaseElevation = v.Value;
                        if (_e0Box != null) _e0Box.Text = v.Value.ToString("0.000", CultureInfo.InvariantCulture);
                        Remember();
                        Host.Status(Messages.Format("V-14", new Dictionary<string, object> { ["值"] = v.Value.ToString("0.###", CultureInfo.InvariantCulture) }));
                    }
                    else Host.Status(Messages.Format("V-40"));
                }
                else
                {
                    Host.Status(Messages.Format("V-41"));
                }
            }
            else if (_ctrl.Stage == "S5")
            {
                _ctrl.Execute(models);
                if (_ctrl.Stage == "EXIT") { ExitTool(); return true; }
            }

            RefreshPromptAndAxisMenu();
            return true;
        }

        protected override bool OnReset(DgnButtonEvent ev)
        {
            if (_ctrl.HandleRightReset(Host.EnumerateModelDescriptors()))
            {
                ExitTool();
                return true;
            }
            RefreshPromptAndAxisMenu();
            return true;
        }

        protected override bool OnStageKey(Keys key)
        {
            if (_ctrl?.Stage != "AXIS") return false;
            if (key == Keys.Enter)
            {
                _ctrl.ConfirmAxisFromMenu(Host.EnumerateModelDescriptors());
                RefreshPromptAndAxisMenu();
                return true;
            }
            int delta = key == Keys.Up || key == Keys.Left ? -1 : 1;
            _ctrl.CycleAxisOption(delta);
            RefreshPromptAndAxisMenu();
            return true;
        }

        protected override void HandleActiveModelSwitched()
        {
            if (_ctrl == null) return;
            if (_ctrl.Stage == "S5")
                _ctrl.EmitPreviewStatus(Host.EnumerateModelDescriptors());
            RefreshPromptAndAxisMenu();
        }

        protected override void HandleDisplayStateChanged()
        {
            if (_ctrl == null) return;
            var models = Host.EnumerateModelDescriptors();
            _ctrl.RefreshAfterDisplayChange(models, CollectAutoSnapshot(models));
            if (_ctrl.Stage == "S5") _ctrl.EmitPreviewStatus(models);
            RefreshPromptAndAxisMenu();
        }

        protected override void OnDynamics(DgnButtonEvent ev)
        {
            if (_ctrl == null) return;
            string active = Host.ActiveModel, rev = _revision + "|" + active;
            _lines.Draw(rev, () => Preview.Candidates(_ctrl.Candidates.Where(c => c.TargetModel == active)));

            if (_ctrl.Stage == "S4")
            {
                var first = _ctrl.Candidates.FirstOrDefault(c => c.TargetModel == active);
                if (first != null)
                    _crosses.Draw(rev + "|" + Preview.ScaleKey(first.StartPt), () => Preview.CrossMarkers(_ctrl.GetBaseCrossMarkerPoints(active)));
            }
            else if (_ctrl.Stage == "S5" && _ctrl.LockedAxis.HasValue && _ctrl.Definition != null)
            {
                try
                {
                    if (_previewRevision != _revision) { _preview = BuildPreviewInstances(active); _previewRevision = _revision; }
                    if (_preview.Count > 0)
                        _rulers.Draw(rev + "|" + Preview.DetailKey(_preview[0]), () =>
                        {
                            var els = Preview.RulerElements(_preview, out bool simplified);
                            if (simplified) CursorHud.Notify(Preview.SimplifiedNotice);
                            return els;
                        });
                }
                catch (Exception)
                {
                    // T2-PREV-08C 异常兜底：清除预览、返回 S4 并提示 V-03
                    Preview.Clear();
                    _ctrl.OnResultParameterChanged();
                    RefreshPromptAndAxisMenu();
                    Host.Status(Messages.Format("V-03"));
                }
            }
        }

        List<RulerInstance> _preview = new List<RulerInstance>();
        int _previewRevision = -1;

        List<RulerInstance> BuildPreviewInstances(string active)
        {
            bool isGroup = _ctrl.BaseMode == BaseMode.MinGroup || _ctrl.BaseMode == BaseMode.MaxGroup;
            bool useMax = _ctrl.BaseMode == BaseMode.MaxGroup || _ctrl.BaseMode == BaseMode.MaxPerLine;
            double? gb = isGroup ? _ctrl.ComputeGroupBase(active) : null;
            var axis = _ctrl.LockedAxis.Value;
            int ax = (int)axis;
            return _ctrl.GetPreviewCandidates(active).Select(c =>
            {
                var (s, e) = LineToRuler.Centerline(c.StartPt, c.EndPt, axis);
                double c0 = isGroup && gb.HasValue ? gb.Value : LineToRuler.PerLineBase(c.StartPt[ax], c.EndPt[ax], useMax);
                return RulerFactory.Create(_ctrl.Definition, axis, s, e, c0, _ctrl.BaseElevation, _ctrl.VerticalScale, _ctrl.Offset,
                    SourceTool.Tool2, _ctrl.BaseMode, "preview");
            }).ToList();
        }

        void RefreshPromptAndAxisMenu()
        {
            if (_ctrl == null) return;
            _revision++;
            Host.Prompt(_ctrl.CurrentCursorPrompt());
            if (_ctrl.Stage == "AXIS" && _ctrl.AxisOptions.Count > 0)
            {
                var active = new[] { Host.ActiveModel };
                CursorHud.SetOptions(new OptionGroup
                {
                    Title = "统一轴向",
                    Labels = _ctrl.AxisOptions.Select(a => $"{a} 轴（{_ctrl.ValidCandidates(active, a).Count()} 条）").ToList(),
                }, _ctrl.AxisOptionIndex);
            }
            else CancelOptions();
        }
        static ConvertModeKind ParseMode(string s) => s == ModeLabels[1] ? ConvertModeKind.ByLayer : s == ModeLabels[2] ? ConvertModeKind.BySelectionLayers : ConvertModeKind.BySelection;
        static string FormatMode(ConvertModeKind m) => m == ConvertModeKind.ByLayer ? ModeLabels[1] : m == ConvertModeKind.BySelectionLayers ? ModeLabels[2] : ModeLabels[0];
        static BaseMode ParseBase(string s) => s == BaseLabels[0] ? BaseMode.MinPerLine : s == BaseLabels[2] ? BaseMode.MaxPerLine : s == BaseLabels[3] ? BaseMode.MaxGroup : BaseMode.MinGroup;
        static string FormatBase(BaseMode m) => m == BaseMode.MinPerLine ? BaseLabels[0] : m == BaseMode.MaxPerLine ? BaseLabels[2] : m == BaseMode.MaxGroup ? BaseLabels[3] : BaseLabels[1];
    }

    internal static class BoxFilter
    {
        /// <summary>活动 Model 及已显示参考中范围落在框内的图元。</summary>
        public static IEnumerable<(Element Element, DgnModelRef ModelRef)> Elements(BoxSelector box, Viewport vp)
        {
            var root = Session.Instance.GetActiveDgnModel();
            return root == null ? Enumerable.Empty<(Element, DgnModelRef)>() : Elements(root, root, DTransform3d.Identity, box, vp, new HashSet<IntPtr>());
        }

        static IEnumerable<(Element, DgnModelRef)> Elements(DgnModel root, DgnModelRef mr, DTransform3d tf, BoxSelector box, Viewport vp, HashSet<IntPtr> visited)
        {
            if (mr == null || !visited.Add(mr.GetNative())) yield break;
            var dm = mr.GetDgnModel();
            if (dm != null)
            {
                var levels = dm.GetLevelCache();
                foreach (Element el in dm.GetGraphicElements())
                {
                    if (el == null || el.IsDeleted || el.IsInvisible) continue;
                    var lv = levels.GetLevel(el.LevelId);
                    if (lv == null || !lv.Display || lv.Frozen || !MayAccept(el, tf, box, vp)) continue;
                    yield return (el, mr);
                }
            }
            var atts = mr.GetDgnAttachments();
            if (atts == null) yield break;
            foreach (DgnAttachment att in atts)
            {
                if (att == null || !att.IsDisplayed || att.IsMissingFile || att.IsMissingModel) continue;
                att.GetTransformToParent(out DTransform3d child, !root.Is3d);
                foreach (var x in Elements(root, att, DTransform3d.Multiply(tf, child), box, vp, visited)) yield return x;
            }
        }

        public static bool MayAccept(Element el, DTransform3d toRoot, BoxSelector box, Viewport vp)
        {
            if (!(el is DisplayableElement d) || d.CalcElementRange(out DRange3d r) != StatusInt.Success) return false;
            var c = new DPoint3d[8];
            for (int i = 0; i < 8; i++)
                toRoot.Multiply(out c[i], new DPoint3d((i & 1) == 0 ? r.Low.X : r.High.X, (i & 2) == 0 ? r.Low.Y : r.High.Y, (i & 4) == 0 ? r.Low.Z : r.High.Z));
            var v = vp.ActiveToView(c);
            return box.MayAccept(v.Min(p => p.X), v.Min(p => p.Y), v.Max(p => p.X), v.Max(p => p.Y));
        }
    }

    /// <summary>DGN / 参考线元收集器（含嵌套参考变换、图层名称与 Civil 识别）。</summary>
    internal static class DgnLineCollector
    {
        public static IEnumerable<string> GetUsedLayersWithRefs(string modelName)
        {
            var dm = OrdHost.ResolveModel(modelName);
            if (dm == null) return Enumerable.Empty<string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectModelUsedLayers(dm, names, new HashSet<IntPtr>());
            return names;
        }

        static void CollectModelUsedLayers(DgnModelRef modelRef, HashSet<string> names, HashSet<IntPtr> visited)
        {
            if (modelRef == null || !visited.Add(modelRef.GetNative())) return;
            var dm = modelRef.GetDgnModel();
            if (dm != null)
            {
                var cache = dm.GetLevelCache();
                foreach (Element el in dm.GetGraphicElements())
                {
                    if (el == null || el.IsDeleted) continue;
                    var lh = cache.GetLevel(el.LevelId);
                    if (lh != null && !string.IsNullOrEmpty(lh.Name)) names.Add(lh.Name);
                }
            }
            try
            {
                foreach (DgnAttachment att in modelRef.GetDgnAttachments())
                {
                    if (att != null && att.IsDisplayed && !att.IsMissingFile && !att.IsMissingModel)
                        CollectModelUsedLayers(att, names, visited);
                }
            }
            catch (Exception) { }
        }

        public static List<LineCandidate> FromPreselection(IReadOnlyList<ModelDescriptor> models)
        {
            var res = new List<LineCandidate>();
            var batch = new Dictionary<IntPtr, HashSet<long>>();
            foreach (var (el, mr) in SelectionSetReader.RawElements())
            {
                var dm = el.DgnModel;
                if (dm == null) continue;
                if (!batch.TryGetValue(dm.GetNative(), out var members))
                    batch.Add(dm.GetNative(), members = RulerIndex.LocalMembers(dm));
                var c = FromPickedElement(el, mr, models, members);
                if (c != null) res.Add(c);
            }
            return res;
        }

        public static List<LineCandidate> CollectInModels(IEnumerable<string> targetModels, IReadOnlyList<ModelDescriptor> allModels, HashSet<string> targetLayers)
        {
            var res = new List<LineCandidate>();
            foreach (var mName in targetModels)
            {
                var dm = OrdHost.ResolveModel(mName);
                if (dm == null) continue;
                int modelId = allModels.FirstOrDefault(x => x.Name == mName)?.InternalId ?? 1;
                CollectInModelRef(dm, dm, mName, modelId, DTransform3d.Identity, "", "", targetLayers, res, new HashSet<IntPtr>());
            }
            return res;
        }

        /// <summary>框选：先用图元范围筛掉框外对象，再对剩余对象提取几何并按实际线段判定。</summary>
        public static List<LineCandidate> CollectInBox(IReadOnlyList<ModelDescriptor> allModels, BoxSelector box, Viewport vp)
        {
            var root = Session.Instance.GetActiveDgnModel();
            var res = new List<LineCandidate>();
            if (root == null) return res;
            int id = allModels.FirstOrDefault(x => x.Name == root.ModelName)?.InternalId ?? 1;
            CollectInModelRef(root, root, root.ModelName, id, DTransform3d.Identity, "", "", null, res, new HashSet<IntPtr>(),
                (el, tf) => BoxFilter.MayAccept(el, tf, box, vp));
            return res.Where(c => c.SubElements.Count == 0 ||
                box.AcceptsPolyline(RulerFrame.ToView(c.SubElements.SelectMany(s => s), vp, root))).ToList();
        }

        static void CollectInModelRef(
            DgnModel targetRoot,
            DgnModelRef currentRef,
            string targetModelName,
            int targetModelId,
            DTransform3d toRootUor,
            string attPath,
            string attDisplay,
            HashSet<string> targetLayers,
            List<LineCandidate> output,
            HashSet<IntPtr> visited,
            Func<Element, DTransform3d, bool> filter = null)
        {
            if (currentRef == null || !visited.Add(currentRef.GetNative())) return;
            var dm = currentRef.GetDgnModel();
            if (dm != null)
            {
                var cache = dm.GetLevelCache();
                var rulerMembers = RulerIndex.LocalMembers(dm);
                foreach (Element el in dm.GetGraphicElements())
                {
                    if (el == null || el.IsDeleted || el.IsInvisible) continue;
                    var lh = cache.GetLevel(el.LevelId);
                    if (lh == null || !lh.Display || lh.Frozen) continue;
                    if (targetLayers != null && !targetLayers.Contains(lh.Name)) continue;
                    if (filter != null && !filter(el, toRootUor)) continue;
                    var c = BuildCandidate(el, targetRoot, targetModelName, targetModelId, toRootUor, attPath, attDisplay, lh.Name, rulerMembers);
                    if (c != null) output.Add(c);
                }
            }

            try
            {
                foreach (DgnAttachment att in currentRef.GetDgnAttachments())
                {
                    if (att == null || !att.IsDisplayed || att.IsMissingFile || att.IsMissingModel) continue;
                    att.GetTransformToParent(out DTransform3d childToParent, !targetRoot.Is3d);
                    var combined = DTransform3d.Multiply(toRootUor, childToParent);
                    string nextPath = string.IsNullOrEmpty(attPath)
                        ? ElementIdUtil.ToLong(att.GetElementId()).ToString(CultureInfo.InvariantCulture)
                        : attPath + "/" + ElementIdUtil.ToLong(att.GetElementId()).ToString(CultureInfo.InvariantCulture);
                    string disp = string.IsNullOrEmpty(attDisplay) ? (att.AttachFileName ?? att.LogicalName ?? "Ref") : attDisplay;
                    CollectInModelRef(targetRoot, att, targetModelName, targetModelId, combined, nextPath, disp, targetLayers, output, visited, filter);
                }
            }
            catch (Exception) { }
        }

        public static LineCandidate FromPickedElement(Element el, DgnModelRef hitModelRef, IReadOnlyList<ModelDescriptor> allModels, HashSet<long> members = null)
        {
            if (el == null) return null;
            var activeModel = Session.Instance.GetActiveDgnModel();
            if (activeModel == null) return null;

            bool isRef = hitModelRef is DgnAttachment || (el.DgnModelRef != null && el.DgnModelRef.IsDgnAttachment);
            string targetModelName = isRef ? activeModel.ModelName : (el.DgnModel?.ModelName ?? activeModel.ModelName);
            var targetRoot = OrdHost.ResolveModel(targetModelName);
            int targetModelId = allModels.FirstOrDefault(x => x.Name == targetModelName)?.InternalId ?? 1;

            DTransform3d tf = DTransform3d.Identity;
            string attKey = "", attDisp = "";
            if (isRef)
            {
                var att = hitModelRef as DgnAttachment ?? el.DgnModelRef as DgnAttachment;
                if (att == null || att.IsMissingFile || att.IsMissingModel) return null;
                tf = OrthoGeometry.GetAttachmentTransformToRoot(att, !targetRoot.Is3d);
                attKey = OrthoGeometry.AttachmentPath(att);
                attDisp = att.AttachFileName ?? att.LogicalName ?? "Ref";
            }

            string layerName = el.DgnModel?.GetLevelCache().GetLevel(el.LevelId)?.Name ?? "Default";
            return BuildCandidate(el, targetRoot, targetModelName, targetModelId, tf, attKey, attDisp, layerName,
                members ?? RulerIndex.LocalMembers(el.DgnModel));
        }

        static LineCandidate BuildCandidate(
            Element el,
            DgnModel targetRoot,
            string targetModelName,
            int targetModelId,
            DTransform3d toRootUor,
            string attPath,
            string attDisplay,
            string layerName, HashSet<long> rulerMembers)
        {
            bool isRuler = RulerIndex.IsMember(el, rulerMembers);
            string srcFile = el.DgnModel?.GetDgnFile()?.GetFileName() ?? "";
            string srcModel = el.DgnModel?.ModelName ?? "";
            long eid = ElementIdUtil.ToLong(el.ElementId);

            var c = new LineCandidate
            {
                TargetModel = targetModelName,
                TargetModelId = targetModelId,
                AttachmentPathKey = attPath ?? "",
                AttachmentDisplayName = attDisplay ?? "",
                SourceIdentityKey = $"{srcFile.ToUpperInvariant()}|{srcModel}|{eid}",
                SourceElementId = eid,
                LayerName = layerName,
                IsRulerMember = isRuler,
                IsCivil = OrthoGeometry.IsCivilElement(el),
                IsLocked = el.IsEffectivelyLocked(true, true),
            };
            if (isRuler) return c;

            try
            {
                var subs = OrthoGeometry.TryExtractLinearSubElements(el, targetRoot, toRootUor, out bool supported);
                c.IsSupportedType = supported;
                if (subs != null) c.SubElements = subs;
            }
            catch (Exception)
            {
                c.GeometryCorrupt = true;
                c.IsSupportedType = false;
            }
            return c;
        }
    }
}
