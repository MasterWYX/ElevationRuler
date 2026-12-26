using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Tools;
using ElevationScale.Ord.Host;
using ElevationScale.Ord.Templates;
using ElevationScale.Ord.UI;
using ElevationScale.UI;

namespace ElevationScale.Ord.Tools
{
    /// <summary>
    /// 范围类工具宿主适配器：承载 Tool 5（同步 / 替代）、Tool 6（删除，含保留中心线及模板树）、Tool 8（打散）。
    /// </summary>
    public sealed class ScopeTool : FlowToolBase
    {
        string _key; // tool5_sync / tool5_replace / tool6 / tool8
        Tool5Controller _t5;
        Tool6And8Controller _t68;
        List<RulerRecord> _initialPreselection = new List<RulerRecord>();
        readonly SelectionFrames _frames = new SelectionFrames();
        readonly ScopeCenterlines _scopeMarks = new ScopeCenterlines();

        static readonly string[] AllScopes = { "选择集", "选择集对应的标尺样式", "所有高程标尺" };
        List<RulerRecord> Selected => IsTool5 ? _t5?.SelectedRulers : _t68?.SelectedRulers;
        string Stage => IsTool5 ? _t5?.Stage : _t68?.Stage;
        string[] ScopeLabels => IsTool5 && _t5.IsReplace ? AllScopes.Take(2).ToArray() : AllScopes;

        protected override bool IsManualLocateStage => Stage == "S1";

        protected override bool ValidateManualLocate(Element el, DgnModelRef rootModelRef, out string reason)
        {
            reason = null;
            if (Stage != "S1") return true;
            bool isRef = rootModelRef is DgnAttachment;
            var r = isRef ? null : RulerIndex.Find(Host, el);
            if (r != null && Eligible(r))
                return true;
            string why = isRef ? "参考文件" : Tool4Controller.NonEditableReason(r);
            reason = IsTool5
                ? Messages.Format("V-73", new Dictionary<string, object> { ["原因"] = why })
                : $"该标尺不可{(_t68.IsDelete ? "删除" : "打散")}：{why}";
            return false;
        }

        void SetScope(int index)
        {
            var models = Host.EnumerateModelDescriptors();
            var keep = Selected != null && Selected.Count > 0 ? Selected.ToList() : _initialPreselection;
            if (IsTool5)
            {
                _t5.Scope = (RangeScopeKind)index;
                Remember();
                _t5.Start(_t5.IsReplace, models, LibraryProvider.Current, _t5.ReplaceTarget?.DefinitionId, keep);
            }
            else
            {
                _t68.Scope = (RangeScopeKind)index;
                Remember();
                _t68.Start(models, keep);
            }
            Preview.Clear();
            RebuildPanel();
            RefreshPrompt();
        }

        void SetReplace(bool replace)
        {
            if (replace == _t5.IsReplace) return;
            var keep = _t5.SelectedRulers.Count > 0 ? _t5.SelectedRulers.ToList() : _initialPreselection;
            _key = replace ? "tool5_replace" : "tool5_sync";
            string dgn = Host.DgnKey;
            var models = Host.EnumerateModelDescriptors();
            _t5.Scope = SessionMemory.Instance.Get(dgn, _key, "scope", RangeScopeKind.Selection);
            SessionSettingsStore.LoadModelSelection(dgn, _key, _t5.ModelSelection);
            string remTargetId = SessionMemory.Instance.Get<string>(dgn, "tool5_replace", "targetDefId", null);
            _t5.Start(replace, models, LibraryProvider.Current, remTargetId, keep);
            Preview.Clear();
            RebuildPanel();
            RefreshPrompt();
        }

        protected override IReadOnlyList<OptionGroup> ArrowOptions()
        {
            if (Stage != "S1" && Stage != "RANGE") return Array.Empty<OptionGroup>();
            var scope = new OptionGroup
            {
                Title = IsTool5 ? (_t5.IsReplace ? "替代范围" : "同步范围") : _t68.IsDelete ? "删除范围" : "打散范围",
                Labels = ScopeLabels, Current = (int)(IsTool5 ? _t5.Scope : _t68.Scope), Apply = SetScope,
            };
            if (!IsTool5) return new[] { scope };
            return new[] { new OptionGroup { Title = "操作模式", Labels = new[] { "同步", "替代" }, Current = _t5.IsReplace ? 1 : 0, Apply = i => SetReplace(i == 1) }, scope };
        }

        bool Eligible(RulerRecord r) => r.Model == Host.ActiveModel && (IsTool5 ? r.Assessment.Editable : r.Assessment.DeleteEligible);

        protected override bool CanBoxSelect => Stage == "S1";

        protected override void OnBox(BoxSelector box, Viewport vp)
        {
            string text = RulerIndex.AddFromBox(Host, box, vp, Selected, Eligible);
            RefreshPrompt();
            Host.Status(text);
        }

        /// <summary>S1 点选：再次点击已选标尺则移出；点在空白处不提示错误。</summary>
        void PickInS1(DgnButtonEvent ev)
        {
            var hit = Pick(ev);
            if (hit.Ruler == null && hit.IsBlank) return;
            if (hit.Ruler == null || !Eligible(hit.Ruler))
            {
                Host.Status(IsTool5
                    ? Messages.Format("V-73", new Dictionary<string, object> { ["原因"] = Tool4Controller.NonEditableReason(hit.Ruler) })
                    : $"该标尺不可{(_t68.IsDelete ? "删除" : "打散")}：{Tool4Controller.NonEditableReason(hit.Ruler)}");
                return;
            }
            bool removed = Selected.RemoveAll(hit.Ruler.SameLocalInstance) > 0;
            if (!removed) Selected.Add(hit.Ruler);
            Host.Status($"{(removed ? "已移除" : "已加入")} 1 条标尺（共 {Selected.Count} 条）");
        }

        protected override void OnDynamics(DgnButtonEvent ev)
        {
            if (Selected != null) _frames.Draw(Selected);
            DrawScopeMarks();
        }

        /// <summary>MARK-01：所有范围的待处理标尺在活动 Model 中显示逻辑中心线，手选外框不替代中心线。</summary>
        void DrawScopeMarks()
        {
            var scope = IsTool5 ? _t5?.Scope : _t68?.Scope;
            if (scope == null || Selected == null) { _scopeMarks.Clear(); return; }
            var sel = IsTool5 ? _t5.ModelSelection : _t68.ModelSelection;
            string key = string.Join("|", _key, Stage, scope, Host.ActiveModel, OrdHost.ContentVersion,
                string.Join(",", Selected.Select(x => x.Instance?.InstanceId)),
                sel.ScopeFilter, string.Join(",", sel.RememberedIds), IsTool5 ? "" : _t68.IncludeIncomplete.ToString());
            _scopeMarks.Draw(key, () =>
            {
                var models = Host.EnumerateModelDescriptors();
                var targets = IsTool5 ? _t5.EditableExecutionSet(models) : _t68.ExecutionCandidates(models);
                var marked = RulerMarks.ScopeIncluded(targets, null, Host.ActiveModel, out int omitted);
                return (marked.Select(x => x.Instance).ToList(), omitted);
            });
        }

        public ScopeTool(string key) { _key = key; }

        bool IsTool5 => _key == "tool5_sync" || _key == "tool5_replace";

        protected override void OnToolStart()
        {
            string dgn = Host.DgnKey;
            var models = Host.EnumerateModelDescriptors();
            _initialPreselection = SelectionSetReader.Rulers(Host);

            if (IsTool5)
            {
                bool rep = _key == "tool5_replace";
                _t5 = new Tool5Controller(Host, Service);
                _t5.Scope = SessionMemory.Instance.Get(dgn, _key, "scope", RangeScopeKind.Selection);
                SessionSettingsStore.LoadModelSelection(dgn, _key, _t5.ModelSelection);
                string remTargetId = SessionMemory.Instance.Get<string>(dgn, "tool5_replace", "targetDefId", null);
                _t5.Start(rep, models, LibraryProvider.Current, remTargetId, _initialPreselection);
            }
            else
            {
                bool del = _key == "tool6";
                _t68 = new Tool6And8Controller(del, Host, Service);
                _t68.Scope = SessionMemory.Instance.Get(dgn, _key, "scope", RangeScopeKind.Selection);
                _t68.IncludeIncomplete = SessionMemory.Instance.Get(dgn, _key, "inclInc", FirstUseDefaults.DeleteIncomplete);
                if (del)
                {
                    _t68.KeepCenterline = SessionMemory.Instance.Get(dgn, _key, "keepCenter", FirstUseDefaults.Tool6KeepCenterline);
                    _t68.CenterlineTemplate = SessionMemory.Instance.Get(dgn, _key, "tpl", FirstUseDefaults.ElementTemplate);
                }
                SessionSettingsStore.LoadModelSelection(dgn, _key, _t68.ModelSelection);
                _t68.Start(models, _initialPreselection);
            }

            RebuildPanel();
            RefreshPrompt();
        }

        void Remember()
        {
            string dgn = Host.DgnKey;
            if (IsTool5)
            {
                SessionMemory.Instance.Set(dgn, _key, "scope", _t5.Scope);
                if (_t5.IsReplace)
                    SessionMemory.Instance.Set(dgn, "tool5_replace", "targetDefId", _t5.ReplaceTarget?.DefinitionId);
                SessionSettingsStore.SaveModelSelection(dgn, _key, _t5.ModelSelection);
            }
            else
            {
                SessionMemory.Instance.Set(dgn, _key, "scope", _t68.Scope);
                SessionMemory.Instance.Set(dgn, _key, "inclInc", _t68.IncludeIncomplete);
                if (_t68.IsDelete)
                {
                    SessionMemory.Instance.Set(dgn, _key, "keepCenter", _t68.KeepCenterline);
                    SessionMemory.Instance.Set(dgn, _key, "tpl", _t68.CenterlineTemplate);
                }
                SessionSettingsStore.SaveModelSelection(dgn, _key, _t68.ModelSelection);
            }
        }

        void RebuildPanel()
        {
            var panel = new ToolSettingsPanel();

            if (IsTool5)
            {
                panel.AddCombo("操作模式", new[] { "同步", "替代" }, _t5.IsReplace ? "替代" : "同步", v => SetReplace(v == "替代"));
                panel.AddCombo(_t5.IsReplace ? "替代范围" : "同步范围", ScopeLabels, ScopeLabels[(int)_t5.Scope], v => SetScope(Array.IndexOf(AllScopes, v)));

                if (_t5.ShowsModelSelection)
                {
                    panel.AddModelSelectButton(
                        () => $"{_t5.ModelSelection.EffectiveModels(Host.EnumerateModelDescriptors()).Count} 个 Model",
                        () =>
                        {
                            var models = Host.EnumerateModelDescriptors();
                            using (var dlg = new ModelSelectDialog(models, _t5.ModelSelection, Host.Status, panel))
                            {
                                dlg.SelectionChanged += (s, e) =>
                                {
                                    Remember();
                                    if (_t5.Scope == RangeScopeKind.AllRulers || _t5.Stage == "S2")
                                        _t5.EmitConfirmStatus(models, LibraryProvider.Current);
                                };
                                dlg.ShowBeside(panel);
                            }
                        });
                }

                if (_t5.ShowsTargetDefinition)
                {
                    var defPicker = new DefinitionTreePicker { AllowEmpty = true, EmptyText = "（请选择目标定义）" };
                    defPicker.LoadDefinitions(LibraryProvider.Current.Definitions);
                    defPicker.SelectedDefinition = _t5.ReplaceTarget;
                    var defPreview = new PreviewBox
                    {
                        Height = 140,
                        AccessibleName = "高程标尺预览",
                    };
                    defPreview.Show(_t5.ReplaceTarget);
                    defPicker.SelectedDefinitionChanged += (s, e) => Guarded(() =>
                    {
                        _t5.SetReplaceTarget(defPicker.SelectedDefinition, Host.EnumerateModelDescriptors(), LibraryProvider.Current);
                        defPreview.Show(_t5.ReplaceTarget);
                        Remember();
                        RefreshPrompt();
                    });
                    panel.AddCustom("高程标尺定义", defPicker);
                    panel.AddPreview(defPreview);
                }

                OpenSettingsPanel("高程标尺同步/替代", panel);
            }
            else
            {
                // T6-13 严格字段顺序：删除范围 →（模型选择）→ 保留标尺中心线 → 元素模板；Tool 8 不含后两项（T8-02）
                panel.AddCombo(_t68.IsDelete ? "删除范围" : "打散范围", AllScopes, AllScopes[(int)_t68.Scope], v => SetScope(Array.IndexOf(AllScopes, v)));

                if (_t68.ShowsModelSelection)
                {
                    panel.AddModelSelectButton(
                        () => $"{_t68.ModelSelection.EffectiveModels(Host.EnumerateModelDescriptors()).Count} 个 Model",
                        () =>
                        {
                            var models = Host.EnumerateModelDescriptors();
                            using (var dlg = new ModelSelectDialog(models, _t68.ModelSelection, Host.Status, panel))
                            {
                                dlg.SelectionChanged += (s, e) =>
                                {
                                    Remember();
                                    if (_t68.Scope == RangeScopeKind.AllRulers)
                                        _t68.EmitRangeStatus(models);
                                };
                                dlg.ShowBeside(panel);
                            }
                        });
                }

                if (_t68.ShowsCenterlineOptions)
                {
                    TemplateTreePicker tplPicker = null;
                    panel.AddCheck("保留标尺中心线", _t68.KeepCenterline, b =>
                    {
                        _t68.KeepCenterline = b;
                        if (tplPicker != null) tplPicker.Enabled = b;
                        Remember();
                    });
                    tplPicker = new TemplateTreePicker
                    {
                        Enabled = _t68.KeepCenterline,
                    };
                    tplPicker.LoadCatalog(ElementTemplateService.ReadCatalog);
                    tplPicker.SelectedPath = _t68.CenterlineTemplate;
                    tplPicker.SelectedPathChanged += (s, e) => Guarded(() => { _t68.CenterlineTemplate = tplPicker.SelectedPath; Remember(); });
                    panel.AddCustom("元素模板", tplPicker);
                }

                OpenSettingsPanel(_t68.IsDelete ? "高程标尺删除" : "高程标尺打散", panel);
            }
        }

        protected override bool OnData(DgnButtonEvent ev)
        {
            if (Stage == "S1")
            {
                PickInS1(ev);
                return true;
            }
            if (IsTool5)
            {
                if (_t5.Stage == "RANGE" || _t5.Stage == "S2")
                {
                    _t5.Execute(Host.EnumerateModelDescriptors(), LibraryProvider.Current);
                    Preview.Clear();
                }
            }
            else
            {
                if (_t68.Stage == "RANGE")
                {
                    OpenConfirmAndRunIfAccepted(Host.EnumerateModelDescriptors());
                    if (_t68.Stage == "EXIT") { ExitTool(); return true; }
                }
            }

            RefreshPrompt();
            return true;
        }

        protected override bool OnReset(DgnButtonEvent ev)
        {
            var models = Host.EnumerateModelDescriptors();
            if (IsTool5)
            {
                if (_t5.Stage == "RANGE") { ExitTool(); return true; }
                if (_t5.Stage == "S1")
                {
                    if (!_t5.FinishSelectionToS2(models, LibraryProvider.Current) && _t5.Stage == "EXIT")
                    { ExitTool(); return true; }
                }
                else if (_t5.Stage == "S2")
                {
                    _t5.Start(_t5.IsReplace, models, LibraryProvider.Current, _t5.ReplaceTarget?.DefinitionId, _t5.SelectedRulers.ToList());
                }
            }
            else
            {
                if (_t68.Stage == "RANGE") { ExitTool(); return true; }
                if (_t68.Stage == "S1")
                {
                    OpenConfirmAndRunIfAccepted(models);
                    if (_t68.Stage == "EXIT") { ExitTool(); return true; }
                }
            }

            RefreshPrompt();
            return true;
        }

        void OpenConfirmAndRunIfAccepted(IReadOnlyList<ModelDescriptor> models)
        {
            if (!_t68.RequestOpenConfirmDialog(models, out var cands)) return;

            // V-131-E：所有待处理标尺均画中心线；手动选中的另画外框。
            var eligible = cands.Where(r => r.Assessment.DeleteEligible).ToList();
            var manual = eligible.Where(r => Selected.Any(r.SameLocalInstance)).ToList();
            var included = RulerMarks.ScopeIncluded(eligible, null, Host.ActiveModel, out _);
            Preview.Redraw(Preview.RulerFrames(manual).Concat(Preview.Centerlines(included.Select(r => r.Instance))).ToList());
            using (var dlg = new RemovalConfirmDialog(
                _t68.IsDelete,
                cands,
                Host.ActiveModel,
                _t68.IncludeIncomplete,
                b => { _t68.IncludeIncomplete = b; Remember(); }))
            {
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    _t68.ConfirmAndExecute(models);
                    Preview.Clear();
                }
                else
                {
                    _t68.CancelConfirmDialog();
                    Preview.Clear();
                }
            }
        }

        void RefreshPrompt()
        {
            if (IsTool5)
            {
                string p = _t5.CurrentCursorPrompt();
                if (!string.IsNullOrEmpty(p)) Host.Prompt(p);
            }
            else if (_t68 != null)
            {
                Host.Prompt(_t68.CurrentCursorPrompt());
            }
            SyncInteractionUi();
        }
    }
}
