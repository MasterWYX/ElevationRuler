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
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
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
        CheckBox _seLockBox;
        TextBox _seValBox;
        TextBox _npE0Box;
        TextBox _npKBox;
        TextBox _npOffBox;
        List<RulerRecord> _initialPreselection = new List<RulerRecord>();
        readonly SelectionFrames _frames = new SelectionFrames();
        readonly ScopeCenterlines _scopeMarks = new ScopeCenterlines();
        readonly PreviewLayer _still = new PreviewLayer(), _concealed = new PreviewLayer();

        public EditRulerTool(string mode = "se") { _initialMode = mode ?? "se"; }

        protected override bool IsManualLocateStage
        {
            get
            {
                if (_ctrl == null) return false;
                if (_ctrl.Mode == "in" && _ctrl.InboundScope == RangeScopeKind.AllRulers) return false;
                if (_ctrl.Stage == "S1") return true;
                if (_ctrl.Mode == "se" && !_ctrl.BatchStyleScope && _ctrl.Stage == "S2") return true;
                if (_ctrl.Mode == "np" && _ctrl.Stage == "S2") return true;
                return false;
            }
        }

        protected override bool ValidateManualLocate(Element el, DgnModelRef rootModelRef, out string reason)
        {
            reason = null;
            if (_ctrl == null) return true;
            if (_ctrl.Mode == "np" && _ctrl.Stage == "S2")
                return ValidateElevationTextElement(el, out reason);

            bool isRef = rootModelRef is DgnAttachment;
            var r = isRef ? null : RulerIndex.Find(Host, el);

            if (_ctrl.Mode == "se" && !_ctrl.BatchStyleScope && _ctrl.Stage == "S2")
            {
                if (r != null && _ctrl.SelectedRulers.Any(r.SameLocalInstance))
                    return true;
                reason = Messages.Format("V-74");
                return false;
            }

            if (_ctrl.Stage == "S1")
            {
                if (_ctrl.Mode == "in")
                {
                    bool ok = _ctrl.InboundScope == RangeScopeKind.SelectionStyle
                        ? r != null && Tool4Controller.CanExtractSnapshotForInbound(r) && r.Instance?.DefinitionId != null
                        : Tool4Controller.CanExtractSnapshotForInbound(r);
                    if (ok) return true;
                    reason = Messages.Format("V-73", new Dictionary<string, object>
                    {
                        ["原因"] = isRef ? "参考文件" : Tool4Controller.NonEditableReason(r)
                    });
                    return false;
                }

                if (r != null && r.Assessment.Editable && r.Model == Host.ActiveModel)
                    return true;
                reason = Messages.Format("V-73", new Dictionary<string, object>
                {
                    ["原因"] = isRef ? "参考文件" : Tool4Controller.NonEditableReason(r)
                });
                return false;
            }

            return true;
        }

        protected override IReadOnlyList<CivilHudRow> BuildCivilHudRows(DPoint3d? cursorUor)
        {
            if (_ctrl == null) return null;

            if (_ctrl.Mode == "se" && (_ctrl.Stage == "S2" || _ctrl.Stage == "S3"))
            {
                bool isFixed = _ctrl.LengthMode == Tool4Ops.LengthMode.Fixed;
                double currentVal = _ctrl.NumericValue;
                if (!_ctrl.BatchStyleScope && _ctrl.Stage == "S3" && !_ctrl.IsNumericLocked && cursorUor.HasValue && _ctrl.ExampleRuler?.Instance != null)
                {
                    var r = _ctrl.ExampleRuler;
                    var dm = OrdHost.ResolveModel(r.Model);
                    if (dm != null)
                    {
                        double c = RulerElementBuilder.Meters(dm, cursorUor.Value)[(int)r.Instance.Axis];
                        currentVal = isFixed
                            ? Math.Abs(c - (_ctrl.MovingEndIsMax ? r.Instance.CMin : r.Instance.CMax))
                            : (c - (_ctrl.MovingEndIsMax ? r.Instance.CMax : r.Instance.CMin)) * (_ctrl.MovingEndIsMax ? 1 : -1);
                    }
                }

                return new[]
                {
                    new CivilHudRow
                    {
                        Label = isFixed ? "固定长度" : "增量",
                        CurrentValue = currentVal,
                        ShowPlusSign = !isFixed,
                        ShowLockBox = true,
                        IsLocked = _ctrl.IsNumericLocked,
                        CanSwitchMode = true,
                        SwitchMode = _ =>
                        {
                            _ctrl.LengthMode = _ctrl.LengthMode == Tool4Ops.LengthMode.Fixed
                                ? Tool4Ops.LengthMode.Delta
                                : Tool4Ops.LengthMode.Fixed;
                            if (_ctrl.LengthMode == Tool4Ops.LengthMode.Fixed && _ctrl.NumericValue < Formulas.MinLength)
                                _ctrl.NumericValue = Math.Max(Formulas.MinLength, _ctrl.ExampleRuler?.Instance?.Length ?? 1.0);
                            Remember();
                            RebuildPanel();
                        },
                        CommitValue = v =>
                        {
                            double uor = Host.UorMeters(Host.ActiveModel);
                            if (_ctrl.LengthMode == Tool4Ops.LengthMode.Fixed && !Formulas.MeetsMinLength(v, uor))
                            {
                                Host.Status(Messages.Format("V-75"));
                                return false;
                            }
                            if (!_ctrl.BatchStyleScope && _ctrl.ExampleRuler?.Instance != null && _ctrl.LengthMode == Tool4Ops.LengthMode.Delta)
                            {
                                if (!Formulas.MeetsMinLength(_ctrl.ExampleRuler.Instance.Length + v, uor))
                                {
                                    Host.Status(Messages.Format("V-75"));
                                    return false;
                                }
                            }
                            _ctrl.NumericValue = v;
                            _ctrl.IsNumericLocked = true;
                            Remember();
                            ActiveSettingsPanel?.SetSilentText(_seValBox, F3(v));
                            ActiveSettingsPanel?.SetSilentChecked(_seLockBox, true);
                            return true;
                        },
                    },
                };
            }

            if (_ctrl.Mode == "np" && _ctrl.Stage == "S2" && _ctrl.ExampleRuler != null)
            {
                return new[]
                {
                    new CivilHudRow
                    {
                        Label = "基准高程",
                        CurrentValue = _ctrl.NpBaseElevation,
                        UnitSuffix = "m",
                        CommitValue = v =>
                        {
                            _ctrl.NpBaseElevation = v;
                            ActiveSettingsPanel?.SetSilentText(_npE0Box, F3(v));
                            Host.Status($"基准高程已设为 {v.ToString("0.###", CultureInfo.InvariantCulture)}m");
                            return true;
                        },
                    },
                    new CivilHudRow
                    {
                        Label = "竖向放大倍数",
                        CurrentValue = _ctrl.NpVerticalScale,
                        UnitSuffix = "",
                        CommitValue = v =>
                        {
                            if (v <= 0)
                            {
                                Host.Status(Messages.Format("V-43"));
                                return false;
                            }
                            _ctrl.NpVerticalScale = v;
                            ActiveSettingsPanel?.SetSilentText(_npKBox, F3(v));
                            Host.Status($"竖向放大倍数已设为 {v.ToString("0.###", CultureInfo.InvariantCulture)}");
                            return true;
                        },
                    },
                    new CivilHudRow
                    {
                        Label = "偏移距离",
                        CurrentValue = _ctrl.NpOffset,
                        UnitSuffix = "m",
                        CommitValue = v =>
                        {
                            _ctrl.NpOffset = v;
                            ActiveSettingsPanel?.SetSilentText(_npOffBox, F3(v));
                            Host.Status($"偏移距离已设为 {v.ToString("0.###", CultureInfo.InvariantCulture)}m");
                            return true;
                        },
                    },
                };
            }

            return null;
        }

        void LoadModeParameters(string mode)
        {
            string dgn = Host.DgnKey;
            if (mode == "se")
                _ctrl.BatchStyleScope = SessionMemory.Instance.Get(dgn, "t4", "se_batch", SessionMemory.Instance.Get(dgn, "t4", "batch", false));
            else if (mode == "od")
                _ctrl.BatchStyleScope = SessionMemory.Instance.Get(dgn, "t4", "od_batch", SessionMemory.Instance.Get(dgn, "t4", "batch", false));
            _ctrl.LengthMode = SessionMemory.Instance.Get(dgn, "t4", "lenMode", Tool4Ops.LengthMode.Delta);
            _ctrl.MovingEndIsMax = SessionMemory.Instance.Get(dgn, "t4", "moveMax", true);
            _ctrl.NumericValue = SessionMemory.Instance.Get(dgn, "t4", "se_val", 0.0);
            _ctrl.IsNumericLocked = SessionMemory.Instance.Get(dgn, "t4", "se_lock", false);
            _ctrl.InboundScope = SessionMemory.Instance.Get(dgn, "t4", "inScope", RangeScopeKind.Selection);
            _ctrl.ToLibrary = SessionMemory.Instance.Get(dgn, "t4", "cp_toLib", true);
            SessionSettingsStore.LoadModelSelection(dgn, "t4_" + mode, _ctrl.ModelSelection);
        }

        protected override void OnToolStart()
        {
            _ctrl = new Tool4Controller(Host, Service);
            string mode = CodeToLabel.ContainsKey(_initialMode) ? _initialMode : "se";
            var lib = LibraryProvider.Current;

            if (mode == "in" && lib.State != LibraryState.Writable)
            {
                Host.Status(Messages.Format(lib.State == LibraryState.ReadOnly ? "V-65" : lib.StateMessageId));
                mode = "se";
            }

            _initialPreselection = SelectionSetReader.Rulers(Host);
            LoadModeParameters(mode);

            _ctrl.Start(mode, Host.EnumerateModelDescriptors(), lib, _initialPreselection);
            Remember();
            RebuildPanel();
            UpdateCursorPrompt();
        }

        void Remember()
        {
            string dgn = Host.DgnKey;
            SessionMemory.Instance.Set(dgn, "t4", "modeCode", _ctrl.Mode);
            if (_ctrl.Mode == "se")
                SessionMemory.Instance.Set(dgn, "t4", "se_batch", _ctrl.BatchStyleScope);
            else if (_ctrl.Mode == "od")
                SessionMemory.Instance.Set(dgn, "t4", "od_batch", _ctrl.BatchStyleScope);
            SessionMemory.Instance.Set(dgn, "t4", "lenMode", _ctrl.LengthMode);
            SessionMemory.Instance.Set(dgn, "t4", "moveMax", _ctrl.MovingEndIsMax);
            SessionMemory.Instance.Set(dgn, "t4", "se_val", _ctrl.NumericValue);
            SessionMemory.Instance.Set(dgn, "t4", "se_lock", _ctrl.IsNumericLocked);
            SessionMemory.Instance.Set(dgn, "t4", "inScope", _ctrl.InboundScope);
            SessionMemory.Instance.Set(dgn, "t4", "cp_toLib", _ctrl.ToLibrary);
            SessionSettingsStore.SaveModelSelection(dgn, "t4_" + _ctrl.Mode, _ctrl.ModelSelection);
        }

        void RebuildPanel()
        {
            var lib = LibraryProvider.Current;
            var panel = new ToolSettingsPanel();
            _seLockBox = null;
            _seValBox = null;
            _npE0Box = _npKBox = _npOffBox = null;

            var modeItems = Tool4Controller.EditModeNames.ToList();
            panel.AddCombo("编辑模式", modeItems, CodeToLabel[_ctrl.Mode], SetMode);

            if (_ctrl.Mode == "se")
            {
                panel.AddCombo("修改范围", new[] { "选择集", "选择集对应的标尺样式" },
                    _ctrl.BatchStyleScope ? "选择集对应的标尺样式" : "选择集",
                    v =>
                    {
                        _ctrl.BatchStyleScope = v == "选择集对应的标尺样式";
                        if (_ctrl.Stage == "S3") _ctrl.ConfirmSelectionToS2(Host.EnumerateModelDescriptors());
                        Preview.Clear();
                        Remember();
                        RebuildPanel();
                        UpdateCursorPrompt();
                    });
                if (_ctrl.ShowsModelSelection) AddModelButton(panel);
                if (_ctrl.BatchStyleScope)
                {
                    panel.AddCombo("移动端", new[] { "大坐标端", "小坐标端" }, _ctrl.MovingEndIsMax ? "大坐标端" : "小坐标端",
                        v => { _ctrl.MovingEndIsMax = v == "大坐标端"; Remember(); });
                }
                panel.AddCombo("长度方式", new[] { "增量", "固定长度" },
                    _ctrl.LengthMode == Tool4Ops.LengthMode.Fixed ? "固定长度" : "增量",
                    v =>
                    {
                        _ctrl.LengthMode = v == "固定长度" ? Tool4Ops.LengthMode.Fixed : Tool4Ops.LengthMode.Delta;
                        if (_ctrl.LengthMode == Tool4Ops.LengthMode.Fixed && _ctrl.NumericValue < Formulas.MinLength)
                            _ctrl.NumericValue = Math.Max(Formulas.MinLength, _ctrl.ExampleRuler?.Instance?.Length ?? 1.0);
                        Remember();
                        RebuildPanel();
                        RefreshCivilHud();
                    });
                (_seLockBox, _seValBox) = panel.AddLockedNumber(
                    _ctrl.LengthMode == Tool4Ops.LengthMode.Fixed ? "长度(m)" : "增量(m)",
                    () => _ctrl.NumericValue,
                    v => { _ctrl.NumericValue = v; Remember(); RefreshCivilHud(); },
                    () => _ctrl.IsNumericLocked,
                    b => { _ctrl.IsNumericLocked = b; Remember(); RefreshCivilHud(); },
                    minLength: _ctrl.LengthMode == Tool4Ops.LengthMode.Fixed ? Formulas.MinLength : -1e9,
                    uorTolerance: Host.UorMeters(Host.ActiveModel),
                    minErrorMessageId: "V-75");
            }
            else if (_ctrl.Mode == "od")
            {
                panel.AddCombo("修改范围", new[] { "选择集", "选择集对应的标尺样式" },
                    _ctrl.BatchStyleScope ? "选择集对应的标尺样式" : "选择集",
                    v =>
                    {
                        _ctrl.BatchStyleScope = v == "选择集对应的标尺样式";
                        Remember();
                        RebuildPanel();
                        UpdateCursorPrompt();
                    });
                if (_ctrl.ShowsModelSelection) AddModelButton(panel);
            }
            else if (_ctrl.Mode == "in")
            {
                var scopeNames = new[] { "选择集", "选择集对应的标尺样式", "所有高程标尺" };
                panel.AddCombo("入库范围", scopeNames, scopeNames[(int)_ctrl.InboundScope], v =>
                {
                    var keep = _ctrl.SelectedRulers.Count > 0 ? _ctrl.SelectedRulers.ToList() : _initialPreselection;
                    _ctrl.InboundScope = (RangeScopeKind)Array.IndexOf(scopeNames, v);
                    _ctrl.Start("in", Host.EnumerateModelDescriptors(), LibraryProvider.Current, keep);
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
                    Remember();
                    UpdateCursorPrompt();
                }, enabled: canWriteLib);
                nameBox = panel.AddText("新标尺名称", _ctrl.NewDefinitionName, txt => _ctrl.NewDefinitionName = txt ?? "",
                    enabled: canWriteLib && toLibCb.Checked, definitionName: true);
            }
            else if (_ctrl.Mode == "np")
            {
                bool en = _ctrl.NpFieldsEnabled;
                _npE0Box = panel.AddNumber("基准高程(m)", () => _ctrl.NpBaseElevation, v => { _ctrl.NpBaseElevation = v; RefreshCivilHud(); }, enabled: en);
                _npKBox = panel.AddNumber("竖向放大倍数", () => _ctrl.NpVerticalScale, v => { _ctrl.NpVerticalScale = v; RefreshCivilHud(); }, mustBePositive: true, enabled: en);
                _npOffBox = panel.AddNumber("偏移距离(m)", () => _ctrl.NpOffset, v => { _ctrl.NpOffset = v; RefreshCivilHud(); }, enabled: en);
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
                    using (var dlg = new ModelSelectDialog(models, _ctrl.ModelSelection, Host.Status, panel))
                    {
                        dlg.SelectionChanged += (s, e) =>
                        {
                            Remember();
                            if (_ctrl.Mode == "in" && _ctrl.InboundScope == RangeScopeKind.AllRulers)
                                _ctrl.RefreshInboundStatus(models);
                        };
                        dlg.ShowBeside(panel);
                    }
                });
        }

        static readonly string[] ScopeLabels = { "选择集", "选择集对应的标尺样式" };
        static readonly string[] LengthLabels = { "增量", "固定长度" };

        void SetMode(string label)
        {
            string next = LabelToCode[label];
            if (next == _ctrl.Mode) return;
            var lib = LibraryProvider.Current;
            if (next == "in" && lib.State != LibraryState.Writable)
            {
                Host.Status(Messages.Format(lib.State == LibraryState.ReadOnly ? "V-65" : lib.StateMessageId));
                RebuildPanel();
                return;
            }
            var keep = _ctrl.SelectedRulers.Count > 0 ? _ctrl.SelectedRulers.ToList() : _initialPreselection;
            LoadModeParameters(next);
            _ctrl.Start(next, Host.EnumerateModelDescriptors(), lib, keep);
            Preview.Clear();
            Remember();
            RebuildPanel();
            UpdateCursorPrompt();
        }

        protected override IReadOnlyList<OptionGroup> ArrowOptions()
        {
            var list = new List<OptionGroup>();
            var length = new OptionGroup
            {
                Title = "长度方式", Labels = LengthLabels, Current = _ctrl.LengthMode == Tool4Ops.LengthMode.Fixed ? 1 : 0,
                Apply = i => { _ctrl.LengthMode = i == 1 ? Tool4Ops.LengthMode.Fixed : Tool4Ops.LengthMode.Delta; Remember(); RebuildPanel(); },
            };
            if (_ctrl.Stage != "S1" && _ctrl.Stage != "RANGE")
            {
                if (_ctrl.Mode == "se") list.Add(length);
                return list;
            }
            list.Add(new OptionGroup
            {
                Title = "编辑模式", Labels = Tool4Controller.EditModeNames,
                Current = Array.IndexOf(Tool4Controller.EditModeNames, CodeToLabel[_ctrl.Mode]), Apply = i => SetMode(Tool4Controller.EditModeNames[i]),
            });
            if (_ctrl.Mode == "se" || _ctrl.Mode == "od")
                list.Add(new OptionGroup
                {
                    Title = "修改范围", Labels = ScopeLabels, Current = _ctrl.BatchStyleScope ? 1 : 0,
                    Apply = i => { _ctrl.BatchStyleScope = i == 1; Remember(); RebuildPanel(); },
                });
            if (_ctrl.Mode == "se") list.Add(length);
            return list;
        }

        protected override void OnEndKey()
        {
            if (_ctrl?.IsNumericLocked != true) return;
            _ctrl.IsNumericLocked = false;
            Remember();
            ActiveSettingsPanel?.SetSilentChecked(_seLockBox, false);
            Host.Status("已解除长度锁定，恢复跟随鼠标");
        }

        protected override bool CanBoxSelect => _ctrl?.Stage == "S1" && (_ctrl.Mode == "se" || _ctrl.Mode == "od" || _ctrl.Mode == "in");

        protected override void OnBox(BoxSelector box, Viewport vp)
        {
            string text = RulerIndex.AddFromBox(Host, box, vp, _ctrl.SelectedRulers,
                r => _ctrl.Mode == "in" ? Tool4Controller.CanExtractSnapshotForInbound(r) : r.Assessment.Editable);
            _ctrl.SyncExampleToSelection();
            UpdateCursorPrompt();
            Host.Status(text);
        }

        double ProjectCoord(DgnButtonEvent ev, RulerRecord r)
        {
            var dm = OrdHost.ResolveModel(r.Model);
            var m = RulerElementBuilder.Meters(dm, ev.Point);
            return m[(int)r.Instance.Axis];
        }

        protected override bool OnData(DgnButtonEvent ev)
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
                if (hit.IsBlank && hit.Ruler == null) return true; // 点在空白处不是错误
                int before = _ctrl.SelectedRulers.Count;
                if (_ctrl.PickRulerInS1(hit.Ruler, lib))
                {
                    if (_ctrl.Mode == "np" || _ctrl.Mode == "cp") RebuildPanel();
                    if (_ctrl.Stage == "S1")
                    {
                        int n = _ctrl.SelectedRulers.Count;
                        UpdateCursorPrompt();
                        Host.Status($"{(n < before ? "已移除" : "已加入")} 1 条标尺（共 {n} 条）");
                        return true;
                    }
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
                        ActiveSettingsPanel?.SetSilentText(_npE0Box, F3(v.Value));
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

        protected override bool OnReset(DgnButtonEvent ev)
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
                // 返回上一阶段保留已选标尺；打断、参数调整为单选，返回后重新拾取。
                var keep = _ctrl.Mode == "se" || _ctrl.Mode == "od" || _ctrl.Mode == "in" ? _ctrl.SelectedRulers.ToList() : null;
                _ctrl.Start(_ctrl.Mode, models, LibraryProvider.Current, keep);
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

        static string F3(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);

        void Conceal(RulerInstance original) =>
            _concealed.Draw(original.InstanceId + "|" + OrdHost.ContentVersion, () => Preview.Conceal(original));

        void DrawLive(params Element[] elements) => Preview.Redraw(elements.Where(e => e != null).ToList());

        protected override void OnDynamics(DgnButtonEvent ev)
        {
            if (_ctrl == null) return;
            var r = _ctrl.ExampleRuler;
            bool live = (_ctrl.Mode == "se" && _ctrl.Stage == "S3") || (_ctrl.Mode == "br" && (_ctrl.Stage == "S3" || _ctrl.Stage == "S4"));
            _frames.Draw(live && r != null
                ? _ctrl.SelectedRulers.Where(x => !x.SameLocalInstance(r)).ToList()
                : _ctrl.SelectedRulers);
            if (_ctrl.Mode == "se" && !_ctrl.BatchStyleScope && _ctrl.Stage == "S3" && !_ctrl.IsNumericLocked && r?.Instance != null)
            {
                double c = ProjectCoord(ev, r);
                _ctrl.NumericValue = _ctrl.LengthMode == Tool4Ops.LengthMode.Fixed
                    ? Math.Abs(c - (_ctrl.MovingEndIsMax ? r.Instance.CMin : r.Instance.CMax))
                    : (c - (_ctrl.MovingEndIsMax ? r.Instance.CMax : r.Instance.CMin)) * (_ctrl.MovingEndIsMax ? 1 : -1);
                ActiveSettingsPanel?.SetSilentText(_seValBox, F3(_ctrl.NumericValue));
            }
            DrawScopeMarks(ev);
            if (r?.Instance == null || r.Model != Host.ActiveModel) return;
            var dm = OrdHost.ResolveModel(r.Model);

            if (_ctrl.Mode == "se" && !_ctrl.BatchStyleScope && _ctrl.Stage == "S3")
            {
                double val = _ctrl.NumericValue;
                var res = Tool4Ops.ShortenExtend(r.Instance, _ctrl.MovingEndIsMax, _ctrl.LengthMode, val, Host.UorMeters(r.Model));
                var liveElems = new List<Element>();
                if (res.Result != null)
                {
                    double dL = res.Result.Length - r.Instance.Length;
                    Conceal(r.Instance);
                    _still.Draw($"se|{F3(res.Result.CMin)}|{F3(res.Result.CMax)}|{Preview.DetailKey(res.Result)}", () => Preview.RulerElements(res.Result));
                    Host.Prompt(_ctrl.LengthMode == Tool4Ops.LengthMode.Fixed
                        ? $"增量 {(dL >= 0 ? "+" : "") + F3(dL)} m，左键确认，右键返回"
                        : $"长度 {F3(res.Result.Length)} m，左键确认，右键返回");
                }
                liveElems.Add(Preview.Leader(RulerElementBuilder.Meters(dm, ev.Point), r.Instance.Axis, r.Instance.Start));
                DrawLive(liveElems.ToArray());
            }
            else if (_ctrl.Mode == "se" && _ctrl.BatchStyleScope && _ctrl.Stage == "S2" && _ctrl.IsNumericLocked)
            {
                // T4-SE-15：批量模式只预览最后一次点选的示例标尺
                var res = Tool4Ops.ShortenExtend(r.Instance, _ctrl.MovingEndIsMax, _ctrl.LengthMode, _ctrl.NumericValue, Host.UorMeters(r.Model));
                if (res.Result != null) Conceal(r.Instance);
                if (res.Result != null)
                    _still.Draw($"batch|{F3(res.Result.CMin)}|{F3(res.Result.CMax)}|{Preview.DetailKey(res.Result)}", () => Preview.RulerElements(res.Result));
            }
            else if (_ctrl.Mode == "br" && _ctrl.Stage != "S1")
            {
                double? end = _ctrl.Stage == "S4" ? _ctrl.BreakPoint2 : _ctrl.Stage == "S3" ? ProjectCoord(ev, r) : (double?)null;
                if (_ctrl.Stage != "S4") DrawLive(Preview.Leader(RulerElementBuilder.Meters(dm, ev.Point), r.Instance.Axis, r.Instance.Start));
                if (!end.HasValue || !_ctrl.BreakPoint1.HasValue) return;
                var b = Tool4Ops.Break(r.Instance, _ctrl.BreakPoint1.Value, end.Value, Host.UorMeters(r.Model), "preview");
                if (b.Result == null) return;
                Conceal(r.Instance);
                _still.Draw($"br|{F3(b.Result.CMax)}|{F3(b.Second.CMin)}|{Preview.DetailKey(b.Result)}", () => Preview.RulerElements(b.Result, b.Second));
                if (_ctrl.Stage == "S3")
                    Host.Prompt(Messages.Format("V-81", new Dictionary<string, object> { ["L1"] = F3(b.Result.Length), ["L2"] = F3(b.Second.Length) }));
            }
            else if (_ctrl.Mode == "np" && _ctrl.Stage == "S2")
            {
                var res = Tool4Ops.NonConstruct(r.Instance, _ctrl.NpBaseElevation, _ctrl.NpVerticalScale, _ctrl.NpOffset);
                if (res.Result != null) Conceal(r.Instance);
                if (res.Result != null)
                    _still.Draw($"np|{_ctrl.NpBaseElevation:R}|{_ctrl.NpVerticalScale:R}|{_ctrl.NpOffset:R}|{Preview.DetailKey(res.Result)}", () => Preview.RulerElements(res.Result));
            }
        }
        /// <summary>
        /// MARK-01：所有范围的参与标尺均显示中心线，仅排除正在完整预览的示例。
        /// 缩短/延长在数值已确定时画在执行后的位置，其余情况画在原位。
        /// </summary>
        void DrawScopeMarks(DgnButtonEvent ev)
        {
            bool resize = _ctrl.Mode == "se" &&
                ((_ctrl.BatchStyleScope && _ctrl.Stage == "S2" && _ctrl.IsNumericLocked) || (!_ctrl.BatchStyleScope && _ctrl.Stage == "S3"));
            var example = _ctrl.ExampleRuler;
            double? breakEnd = _ctrl.Stage == "S4" ? _ctrl.BreakPoint2
                : _ctrl.Stage == "S3" && _ctrl.Mode == "br" && ev != null && example?.Instance != null ? ProjectCoord(ev, example) : (double?)null;
            bool fullPreview = example?.Instance != null &&
                ((resize && Tool4Ops.ShortenExtend(example.Instance, _ctrl.MovingEndIsMax, _ctrl.LengthMode, _ctrl.NumericValue, Host.UorMeters(example.Model)).Result != null) ||
                 (_ctrl.Mode == "br" && _ctrl.BreakPoint1.HasValue && breakEnd.HasValue &&
                  Tool4Ops.Break(example.Instance, _ctrl.BreakPoint1.Value, breakEnd.Value, Host.UorMeters(example.Model), "preview").Result != null) ||
                 (_ctrl.Mode == "np" && _ctrl.Stage == "S2" &&
                  Tool4Ops.NonConstruct(example.Instance, _ctrl.NpBaseElevation, _ctrl.NpVerticalScale, _ctrl.NpOffset).Result != null));
            string key = string.Join("|", _ctrl.Mode, _ctrl.Stage, _ctrl.InboundScope, Host.ActiveModel, OrdHost.ContentVersion,
                string.Join(",", _ctrl.SelectedRulers.Select(x => x.Instance?.InstanceId)),
                _ctrl.ModelSelection.ScopeFilter, string.Join(",", _ctrl.ModelSelection.RememberedIds),
                _ctrl.BatchStyleScope, fullPreview,
                resize ? $"{_ctrl.ExampleRuler?.Instance?.InstanceId}/{_ctrl.MovingEndIsMax}/{_ctrl.LengthMode}/{_ctrl.NumericValue:R}" : "");
            _scopeMarks.Draw(key, () =>
            {
                var targets = _ctrl.ResolveTargetRulers(Host.EnumerateModelDescriptors());
                var shown = fullPreview ? new[] { example } : null;
                var marked = RulerMarks.ScopeIncluded(targets, shown, Host.ActiveModel, out int omitted);
                var instances = marked.Select(x => resize ? _ctrl.ResizePreview(x, _ctrl.NumericValue) : x.Instance).ToList();
                return (instances, omitted);
            });
        }

        void UpdateCursorPrompt()
        {
            if (_ctrl == null) return;
            string id = null;
            if (_ctrl.Mode == "se") id = _ctrl.Stage == "S1" ? "V-70" : _ctrl.Stage == "S2" ? (_ctrl.BatchStyleScope ? "V-77" : "V-71") : "V-72";
            else if (_ctrl.Mode == "br") id = _ctrl.Stage == "S1" ? "V-86" : _ctrl.Stage == "S2" ? "V-80" : _ctrl.Stage == "S3" ? "V-81" : "V-82";
            else if (_ctrl.Mode == "in") id = _ctrl.InboundScope == RangeScopeKind.AllRulers ? "V-92-ALL" : _ctrl.Stage == "S1" ? "V-90" : "V-91";
            else if (_ctrl.Mode == "cp") id = _ctrl.Stage == "S1" ? "V-86" : (_ctrl.ToLibrary ? "V-100" : "CP-NO-LIB");
            else if (_ctrl.Mode == "np") id = _ctrl.Stage == "S1" ? "V-86" : "V-181";
            else if (_ctrl.Mode == "od") id = _ctrl.Stage == "S1" ? "V-70" : "V-161";

            // 含长度、数量占位符的提示在动态帧中填值；此处先给出不含数值的操作说明。
            if (id == "V-72") Host.Prompt("移动鼠标确定长度，左键确认，右键返回");
            else if (id == "V-81") Host.Prompt("左键拾取打断终点，右键返回");
            else if (id == "V-77" || id == "V-161") Host.Prompt("左键确认执行，右键返回");
            else if (id == "V-92-ALL") Host.Prompt("左键确认执行入库，右键退出");
            else if (id == "CP-NO-LIB") Host.Prompt("左键进入参数编辑，右键返回");
            else if (id == "V-181") Host.Prompt("");
            else if (id != null && Messages.All.ContainsKey(id)) Host.Prompt(Messages.Format(id));
            else Host.Prompt("");
            SyncInteractionUi();
        }
    }
}
