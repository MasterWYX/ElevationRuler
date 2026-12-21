using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Library;
using ElevationScale.Core.Tools;
using ElevationScale.Ord.Host;
using ElevationScale.Ord.Templates;
using ElevationScale.Ord.UI;
using ElevationScale.UI;

namespace ElevationScale.Ord.Tools
{
    public sealed class EditRulerTool : FlowToolBase
    {
        static readonly Dictionary<string, string> CodeToLabel = new Dictionary<string, string>
        {
            ["se"] = "缩短/延长",
            ["br"] = "打断",
            ["in"] = "高程标尺入库",
            ["cp"] = "标尺构造参数调整",
            ["np"] = "标尺非构造参数调整",
            ["od"] = "仅标注奇数高程",
        };
        static readonly Dictionary<string, string> LabelToCode = CodeToLabel.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);

        readonly string _initialMode;
        Tool4Controller _ctrl;
        TextBox _npE0Box;

        public EditRulerTool(string mode = "se") { _initialMode = mode ?? "se"; }

        protected override void OnToolStart()
        {
            _ctrl = new Tool4Controller(Host, Service);
            string dgn = Host.DgnKey;
            string mode = CodeToLabel.ContainsKey(_initialMode) ? _initialMode : "se";
            var lib = LibraryProvider.Current;

            if (mode == "in" && lib.State != LibraryState.Writable)
            {
                Host.Status(Messages.Format(lib.State == LibraryState.ReadOnly ? "V-65" : lib.StateMessageId));
                mode = "se";
            }

            _ctrl.BatchStyleScope = SessionMemory.Instance.Get(dgn, "t4", "batch", false);
            _ctrl.LengthMode = SessionMemory.Instance.Get(dgn, "t4", "lenMode", Tool4Ops.LengthMode.Delta);
            _ctrl.MovingEndIsMax = SessionMemory.Instance.Get(dgn, "t4", "moveMax", true);
            _ctrl.InboundScope = SessionMemory.Instance.Get(dgn, "t4", "inScope", RangeScopeKind.Selection);
            SessionSettingsStore.LoadModelSelection(dgn, "t4", _ctrl.ModelSelection);

            _ctrl.Start(mode, Host.EnumerateModelDescriptors(), lib, SelectionSetReader.Rulers(Host));
            Remember();
            RebuildPanel();
            UpdateCursorPrompt();
        }

        void Remember()
        {
            string dgn = Host.DgnKey;
            SessionMemory.Instance.Set(dgn, "t4", "modeCode", _ctrl.Mode);
            SessionMemory.Instance.Set(dgn, "t4", "batch", _ctrl.BatchStyleScope);
            SessionMemory.Instance.Set(dgn, "t4", "lenMode", _ctrl.LengthMode);
            SessionMemory.Instance.Set(dgn, "t4", "moveMax", _ctrl.MovingEndIsMax);
            SessionMemory.Instance.Set(dgn, "t4", "inScope", _ctrl.InboundScope);
            SessionSettingsStore.SaveModelSelection(dgn, "t4", _ctrl.ModelSelection);
        }

        void RebuildPanel()
        {
            var lib = LibraryProvider.Current;
            var panel = new ToolSettingsPanel();

            var modeItems = Tool4Controller.EditModeNames.ToList();
            panel.AddCombo("编辑模式", modeItems, CodeToLabel[_ctrl.Mode], selected =>
            {
                string nextCode = LabelToCode[selected];
                if (nextCode == _ctrl.Mode) return;
                if (nextCode == "in" && lib.State != LibraryState.Writable)
                {
                    Host.Status(Messages.Format(lib.State == LibraryState.ReadOnly ? "V-65" : lib.StateMessageId));
                    RebuildPanel();
                    return;
                }
                _ctrl.Start(nextCode, Host.EnumerateModelDescriptors(), LibraryProvider.Current);
                Remember();
                RebuildPanel();
                UpdateCursorPrompt();
            });

            if (_ctrl.Mode == "se")
            {
                panel.AddCombo("修改范围", new[] { "选择集", "选择集对应的标尺样式" },
                    _ctrl.BatchStyleScope ? "选择集对应的标尺样式" : "选择集",
                    v => { _ctrl.BatchStyleScope = v == "选择集对应的标尺样式"; Remember(); RebuildPanel(); });
                if (_ctrl.ShowsModelSelection) AddModelButton(panel);
                if (_ctrl.BatchStyleScope)
                {
                    panel.AddCombo("移动端", new[] { "大坐标端", "小坐标端" }, _ctrl.MovingEndIsMax ? "大坐标端" : "小坐标端",
                        v => { _ctrl.MovingEndIsMax = v == "大坐标端"; Remember(); });
                }
                panel.AddCombo("长度方式", new[] { "增量", "固定长度" },
                    _ctrl.LengthMode == Tool4Ops.LengthMode.Fixed ? "固定长度" : "增量",
                    v => { _ctrl.LengthMode = v == "固定长度" ? Tool4Ops.LengthMode.Fixed : Tool4Ops.LengthMode.Delta; Remember(); });
                panel.AddLockedNumber(
                    _ctrl.LengthMode == Tool4Ops.LengthMode.Fixed ? "长度(m)" : "增量(m)",
                    () => _ctrl.NumericValue,
                    v => _ctrl.NumericValue = v,
                    () => _ctrl.IsNumericLocked,
                    b => _ctrl.IsNumericLocked = b,
                    minLength: _ctrl.LengthMode == Tool4Ops.LengthMode.Fixed ? Formulas.MinLength : -1e9,
                    uorTolerance: Host.UorMeters(Host.ActiveModel),
                    minErrorMessageId: "V-75");
            }
            else if (_ctrl.Mode == "od")
            {
                panel.AddCombo("修改范围", new[] { "选择集", "选择集对应的标尺样式" },
                    _ctrl.BatchStyleScope ? "选择集对应的标尺样式" : "选择集",
                    v => { _ctrl.BatchStyleScope = v == "选择集对应的标尺样式"; Remember(); RebuildPanel(); });
                if (_ctrl.ShowsModelSelection) AddModelButton(panel);
            }
            else if (_ctrl.Mode == "in")
            {
                var scopeNames = new[] { "选择集", "选择集对应的标尺样式", "所有高程标尺" };
                panel.AddCombo("入库范围", scopeNames, scopeNames[(int)_ctrl.InboundScope], v =>
                {
                    _ctrl.InboundScope = (RangeScopeKind)Array.IndexOf(scopeNames, v);
                    _ctrl.Start("in", Host.EnumerateModelDescriptors(), LibraryProvider.Current);
                    Remember();
                    RebuildPanel();
                    UpdateCursorPrompt();
                });
                if (_ctrl.ShowsModelSelection) AddModelButton(panel);
            }
            else if (_ctrl.Mode == "cp")
            {
                bool canWriteLib = lib.State == LibraryState.Writable;
                TextBox nameBox = null;
                var toLibCb = panel.AddCheck("编辑后的标尺样式入库", _ctrl.ToLibrary && canWriteLib, b =>
                {
                    _ctrl.ToLibrary = b;
                    if (nameBox != null) nameBox.Enabled = b && canWriteLib;
                }, enabled: canWriteLib);
                nameBox = panel.AddText("新标尺名称", _ctrl.NewDefinitionName, txt => _ctrl.NewDefinitionName = txt ?? "",
                    enabled: canWriteLib && toLibCb.Checked, definitionName: true);
            }
            else if (_ctrl.Mode == "np")
            {
                bool en = _ctrl.NpFieldsEnabled;
                _npE0Box = panel.AddNumber("基准高程(m)", () => _ctrl.NpBaseElevation, v => _ctrl.NpBaseElevation = v, enabled: en);
                panel.AddNumber("竖向放大倍数", () => _ctrl.NpVerticalScale, v => _ctrl.NpVerticalScale = v, mustBePositive: true, enabled: en);
                panel.AddNumber("偏移距离(m)", () => _ctrl.NpOffset, v => _ctrl.NpOffset = v, enabled: en);
            }

            OpenSettingsPanel("编辑高程标尺", panel);
        }

        void AddModelButton(ToolSettingsPanel panel)
        {
            panel.AddModelSelectButton(
                () => $"{_ctrl.ModelSelection.EffectiveModels(Host.EnumerateModelDescriptors()).Count} 个 Model",
                () =>
                {
                    var models = Host.EnumerateModelDescriptors();
                    using (var dlg = new ModelSelectDialog(models, _ctrl.ModelSelection, Host.Status))
                    {
                        dlg.SelectionChanged += (s, e) =>
                        {
                            Remember();
                            if (_ctrl.Mode == "in" && _ctrl.InboundScope == RangeScopeKind.AllRulers)
                                _ctrl.RefreshInboundStatus(models);
                        };
                        dlg.ShowDialog();
                    }
                });
        }

        double ProjectCoord(DgnButtonEvent ev, RulerRecord r)
        {
            var dm = OrdHost.ResolveModel(r.Model);
            var m = RulerElementBuilder.Meters(dm, ev.Point);
            return m[(int)r.Instance.Axis];
        }

        protected override bool OnDataButton(DgnButtonEvent ev)
        {
            var models = Host.EnumerateModelDescriptors();
            var hit = Pick(ev);
            var lib = LibraryProvider.Current;

            if (_ctrl.Mode == "in" && _ctrl.InboundScope == RangeScopeKind.AllRulers)
            {
                _ctrl.ExecuteInbound(models, lib);
                UpdateCursorPrompt();
                return true;
            }

            if (_ctrl.Stage == "S1")
            {
                bool ok = _ctrl.PickRulerInS1(hit.Ruler, lib);
                if (ok)
                {
                    Preview.Highlight(_ctrl.SelectedRulers);
                    if (_ctrl.Mode == "np" || _ctrl.Mode == "cp") RebuildPanel();
                }
            }
            else if (_ctrl.Mode == "se")
            {
                if (_ctrl.BatchStyleScope && _ctrl.Stage == "S2")
                {
                    if (_ctrl.ExecuteBatchOrNormalSe(models)) Preview.Clear();
                }
                else if (_ctrl.Stage == "S2")
                {
                    if (hit.Ruler != null) _ctrl.PickMovableEndInSeS2(hit.Ruler, ProjectCoord(ev, hit.Ruler));
                    else Host.Status(Messages.Format("V-74"));
                }
                else if (_ctrl.Stage == "S3")
                {
                    double? c = _ctrl.ExampleRuler != null ? ProjectCoord(ev, _ctrl.ExampleRuler) : (double?)null;
                    if (_ctrl.ExecuteBatchOrNormalSe(models, c)) Preview.Clear();
                }
            }
            else if (_ctrl.Mode == "br")
            {
                if (_ctrl.Stage == "S2" || _ctrl.Stage == "S3")
                {
                    if (_ctrl.ExampleRuler != null)
                        _ctrl.PickBreakPoint(ProjectCoord(ev, _ctrl.ExampleRuler));
                }
                else if (_ctrl.Stage == "S4")
                {
                    _ctrl.ExecuteBreak();
                    Preview.Clear();
                }
            }
            else if (_ctrl.Mode == "in" && _ctrl.Stage == "S2")
            {
                _ctrl.ExecuteInbound(models, lib);
                Preview.Clear();
            }
            else if (_ctrl.Mode == "od" && _ctrl.Stage == "S2")
            {
                if (_ctrl.ExecuteOddToggle(models)) Preview.Clear();
            }
            else if (_ctrl.Mode == "np" && _ctrl.Stage == "S2")
            {
                if (hit.IsBlank)
                {
                    _ctrl.ConfirmNonConstruct();
                    Preview.Clear();
                    RebuildPanel();
                }
                else if (hit.IsTextLike)
                {
                    var v = ElevationPick.Extract(TextReader.Read(hit.Element));
                    if (v.HasValue)
                    {
                        _ctrl.NpBaseElevation = v.Value;
                        if (_npE0Box != null) _npE0Box.Text = v.Value.ToString("0.000", CultureInfo.InvariantCulture);
                        Host.Status(Messages.Format("V-14", new Dictionary<string, object> { ["值"] = v.Value.ToString("0.###", CultureInfo.InvariantCulture) }));
                    }
                    else Host.Status(Messages.Format("V-40"));
                }
                else Host.Status(Messages.Format("V-41"));
            }
            else if (_ctrl.Mode == "cp" && _ctrl.Stage == "S2")
            {
                if (_ctrl.ValidateConstructS2ToDialog(lib) && _ctrl.ExampleRuler != null)
                {
                    string displayName = _ctrl.ToLibrary ? _ctrl.NewDefinitionName : _ctrl.ExampleRuler.Instance.Snapshot.Name;
                    using (var dlg = new ManagerForm(
                        lib,
                        ManagerForm.Mode.ConstructAdjust,
                        adjust: _ctrl.ExampleRuler.Instance.Snapshot,
                        adjustName: displayName,
                        adjustInstanceK: _ctrl.ExampleRuler.Instance.K,
                        dgnKey: Host.DgnKey,
                        templateCatalogLoader: ElementTemplateService.ReadCatalog,
                        textStyles: HostTextStyleCatalog.ReadAll(),
                        resolveTypeface: HostTextStyleCatalog.PreviewFont,
                        statusSink: Host.Status))
                    {
                        if (dlg.ShowDialog() == DialogResult.OK)
                            _ctrl.ConfirmConstructDialog(dlg.EditedDefinition, lib);
                        else
                            _ctrl.CancelConstructDialog(); // 取消返回 S1，不退出工具
                    }
                    Preview.Clear();
                    RebuildPanel();
                }
            }

            UpdateCursorPrompt();
            return true;
        }

        protected override bool OnResetButton(DgnButtonEvent ev)
        {
            var models = Host.EnumerateModelDescriptors();
            if (_ctrl.Mode == "in" && _ctrl.InboundScope == RangeScopeKind.AllRulers)
            {
                ExitTool();
                return true;
            }
            if (_ctrl.Stage == "S1")
            {
                if (_ctrl.Mode == "br" || _ctrl.Mode == "cp" || _ctrl.Mode == "np")
                {
                    ExitTool();
                    return true;
                }
                if (!_ctrl.ConfirmSelectionToS2(models))
                {
                    if (_ctrl.Stage == "EXIT") ExitTool();
                    return true;
                }
            }
            else if (_ctrl.Stage == "S2")
            {
                _ctrl.SelectedRulers.Clear();
                _ctrl.Start(_ctrl.Mode, models, LibraryProvider.Current);
                Preview.Clear();
                if (_ctrl.Mode == "np") RebuildPanel();
            }
            else if (_ctrl.Stage == "S3" && _ctrl.Mode == "se")
            {
                // 返回 S2 重新选可移动端
                _ctrl.ConfirmSelectionToS2(models);
            }
            else if (_ctrl.Mode == "br" && (_ctrl.Stage == "S3" || _ctrl.Stage == "S4"))
            {
                _ctrl.Start("br", models, LibraryProvider.Current, _ctrl.ExampleRuler != null ? new[] { _ctrl.ExampleRuler } : null);
            }

            UpdateCursorPrompt();
            return true;
        }

        protected override void OnDynamicFrame(DgnButtonEvent ev)
        {
            if (_ctrl?.ExampleRuler == null) return;
            var r = _ctrl.ExampleRuler;

            if (_ctrl.Mode == "se" && !_ctrl.BatchStyleScope && _ctrl.Stage == "S3")
            {
                double val = _ctrl.IsNumericLocked
                    ? _ctrl.NumericValue
                    : (_ctrl.LengthMode == Tool4Ops.LengthMode.Fixed
                        ? Math.Abs(ProjectCoord(ev, r) - (_ctrl.MovingEndIsMax ? r.Instance.CMin : r.Instance.CMax))
                        : (ProjectCoord(ev, r) - (_ctrl.MovingEndIsMax ? r.Instance.CMax : r.Instance.CMin)) * (_ctrl.MovingEndIsMax ? 1 : -1));
                var res = Tool4Ops.ShortenExtend(r.Instance, _ctrl.MovingEndIsMax, _ctrl.LengthMode, val, Host.UorMeters(r.Model));
                if (res.Result != null)
                {
                    Preview.Instance(res.Result, hideOriginal: r.Instance);
                    foreach (var other in _ctrl.SelectedRulers.Where(x => x != r))
                        Preview.CenterlineShift(other.Instance, res.Result.Length - r.Instance.Length, _ctrl.MovingEndIsMax);
                    Preview.CursorText(Messages.Format("V-72", new Dictionary<string, object>
                    {
                        ["L"] = res.Result.Length.ToString("0.000", CultureInfo.InvariantCulture),
                        ["d"] = (res.Result.Length - r.Instance.Length).ToString("0.000", CultureInfo.InvariantCulture),
                    }));
                }
                Preview.Leader(ev, r.Instance);
            }
            else if (_ctrl.Mode == "br" && (_ctrl.Stage == "S2" || _ctrl.Stage == "S3"))
            {
                Preview.Leader(ev, r.Instance);
                if (_ctrl.Stage == "S3" && _ctrl.BreakPoint1.HasValue)
                {
                    var b = Tool4Ops.Break(r.Instance, _ctrl.BreakPoint1.Value, ProjectCoord(ev, r), Host.UorMeters(r.Model), "preview");
                    if (b.Result != null)
                    {
                        Preview.Instance(b.Result, hideOriginal: r.Instance);
                        Preview.Instance(b.Second, null, append: true);
                        Preview.CursorText(Messages.Format("V-81", new Dictionary<string, object>
                        {
                            ["L1"] = b.Result.Length.ToString("0.000", CultureInfo.InvariantCulture),
                            ["L2"] = b.Second.Length.ToString("0.000", CultureInfo.InvariantCulture),
                        }));
                    }
                }
            }
            else if (_ctrl.Mode == "np" && _ctrl.Stage == "S2")
            {
                var res = Tool4Ops.NonConstruct(r.Instance, _ctrl.NpBaseElevation, _ctrl.NpVerticalScale, _ctrl.NpOffset);
                if (res.Result != null) Preview.Instance(res.Result, hideOriginal: r.Instance);
                Preview.Centerline(r.Instance);
            }
        }

        void UpdateCursorPrompt()
        {
            if (_ctrl == null) return;
            string id = null;
            if (_ctrl.Mode == "se") id = _ctrl.Stage == "S1" ? "V-70" : _ctrl.Stage == "S2" ? (_ctrl.BatchStyleScope ? "V-77" : "V-71") : "V-72";
            else if (_ctrl.Mode == "br") id = _ctrl.Stage == "S1" ? "V-86" : _ctrl.Stage == "S2" ? "V-80" : _ctrl.Stage == "S3" ? "V-81" : "V-82";
            else if (_ctrl.Mode == "in") id = _ctrl.InboundScope == RangeScopeKind.AllRulers ? "V-92-ALL" : _ctrl.Stage == "S1" ? "V-90" : "V-91";
            else if (_ctrl.Mode == "cp") id = _ctrl.Stage == "S1" ? "V-86" : "V-100";
            else if (_ctrl.Mode == "np") id = _ctrl.Stage == "S1" ? "V-86" : "V-181";
            else if (_ctrl.Mode == "od") id = _ctrl.Stage == "S1" ? "V-70" : "V-161";

            if (id != null && Messages.All.ContainsKey(id))
                Host.Prompt(Messages.Format(id));
        }
    }
}
