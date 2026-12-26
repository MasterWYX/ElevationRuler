using System;
using System.Globalization;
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
    public sealed class DrawRulerTool : FlowToolBase
    {
        Tool3Controller _ctrl;
        TextBox _e0Box;
        CheckBox _lenLockBox;
        TextBox _lenBox;
        PreviewBox _defPreview;
        readonly PreviewLayer _ruler = new PreviewLayer(), _origin = new PreviewLayer();

        string[] AxisLabels => Host.Is3D(Host.ActiveModel) ? new[] { "自动", "X", "Y", "Z" } : new[] { "自动", "X", "Y" };

        protected override bool IsManualLocateStage => _ctrl?.Stage == "S1";

        protected override bool ValidateManualLocate(Element el, DgnModelRef rootModelRef, out string reason)
        {
            reason = null;
            if (_ctrl?.Stage != "S1") return true;
            return ValidateElevationTextElement(el, out reason);
        }

        ComboBox _axisCombo;

        void SetAxis(string v)
        {
            _ctrl.SetAxisMode(v, Host.Is3D(Host.ActiveModel));
            Remember();
            ActiveSettingsPanel?.SetSilentCombo(_axisCombo, _ctrl.AxisMode);
            UpdateDrawPrompt();
            SyncInteractionUi();
        }

        void UpdateDrawPrompt(double[] mouse = null)
        {
            if (_ctrl == null) return;
            if (_ctrl.Stage == "S3" && _ctrl.FirstPoint != null)
            {
                var (axis, _, _, _) = _ctrl.ComputePreviewState(mouse ?? _ctrl.FirstPoint);
                Host.Prompt($"左键放置第二点（{axis} 轴），右键返回重新放置第一点");
                return;
            }
            Host.Prompt(_ctrl.CurrentCursorPrompt(mouse));
        }

        protected override System.Collections.Generic.IReadOnlyList<OptionGroup> ArrowOptions() => new[]
        {
            new OptionGroup
            {
                Title = "轴向", Labels = AxisLabels, Current = Math.Max(0, Array.IndexOf(AxisLabels, _ctrl.AxisMode)),
                Apply = i => SetAxis(AxisLabels[i]),
            },
        };

        protected override System.Collections.Generic.IReadOnlyList<CivilHudRow> BuildCivilHudRows(DPoint3d? cursorUor)
        {
            if (_ctrl == null) return null;
            var dm = Session.Instance.GetActiveDgnModel();
            if (_ctrl.Stage == "S3" && _ctrl.FirstPoint != null && dm != null)
            {
                var mouse = cursorUor.HasValue ? RulerElementBuilder.Meters(dm, cursorUor.Value) : _ctrl.FirstPoint;
                var (_, _, len, _) = _ctrl.ComputePreviewState(mouse);
                return new[]
                {
                    new CivilHudRow
                    {
                        Label = "长度",
                        CurrentValue = len,
                        ShowLockBox = true,
                        IsLocked = _ctrl.IsLengthLocked,
                        CommitValue = v =>
                        {
                            if (!_ctrl.SubmitLengthInput(v, Host.UorMeters(Host.ActiveModel)))
                                return false;
                            Remember();
                            ActiveSettingsPanel?.SetSilentText(_lenBox, _ctrl.LockedLengthValue.ToString("0.000", CultureInfo.InvariantCulture));
                            ActiveSettingsPanel?.SetSilentChecked(_lenLockBox, true);
                            return true;
                        },
                    },
                };
            }

            return new[]
            {
                new CivilHudRow
                {
                    Label = "基准高程",
                    CurrentValue = _ctrl.BaseElevation,
                    CommitValue = v =>
                    {
                        _ctrl.BaseElevation = v;
                        ActiveSettingsPanel?.SetSilentText(_e0Box, v.ToString("0.000", CultureInfo.InvariantCulture));
                        Remember();
                        Host.Status($"基准高程已设为 {v.ToString("0.###", CultureInfo.InvariantCulture)}m");
                        return true;
                    },
                },
            };
        }

        protected override void OnEndKey()
        {
            if (_ctrl?.IsLengthLocked != true) return;
            _ctrl.UnlockByEndKey();
            Remember();
            ActiveSettingsPanel?.SetSilentChecked(_lenLockBox, false);
            Host.Status("已解除长度锁定，恢复跟随鼠标");
        }

        protected override void OnToolStart()
        {
            _ctrl = new Tool3Controller(Host, Service);
            string dgn = Host.DgnKey;
            bool is3D = Host.Is3D(Host.ActiveModel);
            var lib = LibraryProvider.Current;

            _ctrl.Definition = SessionSettingsStore.ResolveDefaultOrRememberedDefinition(dgn, "t3", lib, Host.Status);
            _ctrl.SetAxisMode(SessionMemory.Instance.Get(dgn, "t3", "axis", FirstUseDefaults.Tool3Axis), is3D);
            _ctrl.BaseElevation = SessionMemory.Instance.Get(dgn, "t3", "e0", FirstUseDefaults.BaseElevation);
            _ctrl.VerticalScale = SessionMemory.Instance.Get(dgn, "t3", "k", FirstUseDefaults.VerticalScale);
            double savedLen = SessionMemory.Instance.Get(dgn, "t3", "len", 5.0);
            bool savedLock = SessionMemory.Instance.Get(dgn, "t3", "lock", false);
            _ctrl.SubmitLengthInput(Math.Max(Formulas.MinLength, savedLen), Host.UorMeters(Host.ActiveModel));
            _ctrl.SetLengthLocked(savedLock);

            BuildPanel();
            Host.Prompt(_ctrl.CurrentCursorPrompt());
        }

        void Remember()
        {
            string dgn = Host.DgnKey;
            SessionSettingsStore.RememberDefinition(dgn, "t3", _ctrl.Definition);
            SessionMemory.Instance.Set(dgn, "t3", "axis", _ctrl.AxisMode);
            SessionMemory.Instance.Set(dgn, "t3", "e0", _ctrl.BaseElevation);
            SessionMemory.Instance.Set(dgn, "t3", "k", _ctrl.VerticalScale);
            SessionMemory.Instance.Set(dgn, "t3", "len", _ctrl.LockedLengthValue);
            SessionMemory.Instance.Set(dgn, "t3", "lock", _ctrl.IsLengthLocked);
        }

        void BuildPanel()
        {
            var lib = LibraryProvider.Current;
            var panel = new ToolSettingsPanel();

            var defPicker = new DefinitionTreePicker();
            defPicker.LoadDefinitions(lib.Definitions);
            defPicker.SelectedDefinition = _ctrl.Definition;
            defPicker.SelectedDefinitionChanged += (s, e) => Guarded(() =>
            {
                _ctrl.Definition = defPicker.SelectedDefinition;
                _defPreview?.Show(_ctrl.Definition, _ctrl.VerticalScale);
                Remember();
            });
            panel.AddCustom("高程标尺定义", defPicker);

            _axisCombo = panel.AddCombo("轴向", AxisLabels, _ctrl.AxisMode, SetAxis);

            _e0Box = panel.AddNumber("基准高程(m)", () => _ctrl.BaseElevation, v => { _ctrl.BaseElevation = v; Remember(); RefreshCivilHud(); });
            panel.AddNumber("竖向放大倍数", () => _ctrl.VerticalScale, v => { _ctrl.VerticalScale = v; _defPreview?.Show(_ctrl.Definition, _ctrl.VerticalScale); Remember(); }, mustBePositive: true);
            (_lenLockBox, _lenBox) = panel.AddLockedNumber(
                "长度(m)",
                () => _ctrl.LockedLengthValue,
                v => { _ctrl.SubmitLengthInput(v, Host.UorMeters(Host.ActiveModel)); Remember(); RefreshCivilHud(); },
                () => _ctrl.IsLengthLocked,
                b => { _ctrl.SetLengthLocked(b); Remember(); RefreshCivilHud(); },
                Formulas.MinLength,
                Host.UorMeters(Host.ActiveModel),
                "V-154");

            _defPreview = new PreviewBox
            {
                Height = 140,
                AccessibleName = "高程标尺预览",
            };
            _defPreview.Show(_ctrl.Definition, _ctrl.VerticalScale);
            panel.AddPreview(_defPreview);

            OpenSettingsPanel("绘制高程标尺", panel);
        }

        protected override bool OnData(DgnButtonEvent ev)
        {
            var hit = Pick(ev, resolveRuler: false);
            var dm = Session.Instance.GetActiveDgnModel();
            if (dm == null) return true;
            var pt = RulerElementBuilder.Meters(dm, ev.Point); // T3-03：ev.Point 已含 AccuDraw / ACS 当前深度

            if (_ctrl.Stage == "S1")
            {
                if (hit.IsBlank) _ctrl.ClickBlankInS1();
                else if (hit.IsTextLike)
                {
                    if (_ctrl.PickElevationFromStrings(TextReader.Read(hit.Element)))
                    {
                        ActiveSettingsPanel?.SetSilentText(_e0Box, _ctrl.BaseElevation.ToString("0.000", CultureInfo.InvariantCulture));
                        Remember();
                    }
                }
                else Host.Status(Messages.Format("V-41"));
            }
            else if (_ctrl.Stage == "S2")
            {
                _ctrl.PlaceFirstPoint(pt);
            }
            else if (_ctrl.Stage == "S3")
            {
                _ctrl.PlaceSecondPoint(pt);
            }

            UpdateDrawPrompt(pt);
            return true;
        }

        protected override bool OnReset(DgnButtonEvent ev)
        {
            if (_ctrl.HandleRightReset())
            {
                ExitTool();
                return true;
            }
            UpdateDrawPrompt();
            return true;
        }

        protected override void HandleActiveModelSwitched()
        {
            if (_ctrl == null) return;
            _ctrl.OnActiveModelChanged();
            BuildPanel();
            UpdateDrawPrompt();
            SyncInteractionUi();
        }

        protected override void OnDynamics(DgnButtonEvent ev)
        {
            if (_ctrl == null || _ctrl.Stage != "S3" || _ctrl.FirstPoint == null || _ctrl.Definition == null) return;
            var dm = Session.Instance.GetActiveDgnModel();
            if (dm == null) return;
            var mouse = RulerElementBuilder.Meters(dm, ev.Point);
            var (axis, sign, len, p2) = _ctrl.ComputePreviewState(mouse);
            if (!_ctrl.IsLengthLocked)
                ActiveSettingsPanel?.SetSilentText(_lenBox, len.ToString("0.000", CultureInfo.InvariantCulture));
            if (Formulas.MeetsMinLength(len, Host.UorMeters(Host.ActiveModel)))
            {
                var inst = RulerFactory.Create(_ctrl.Definition, axis, sign > 0 ? _ctrl.FirstPoint : p2, sign > 0 ? p2 : _ctrl.FirstPoint,
                    _ctrl.FirstPoint[(int)axis], _ctrl.BaseElevation, _ctrl.VerticalScale, 0, SourceTool.Tool3, BaseMode.Draw, "preview");
                // 长度变化不足 1 mm 时沿用上一帧图元
                _ruler.Draw($"{axis}|{inst.CMin:F3}|{inst.CMax:F3}|{_ctrl.BaseElevation:R}|{_ctrl.VerticalScale:R}|{_ctrl.Definition.DefinitionId}|{string.Join(",", inst.Start)}|{Preview.DetailKey(inst)}",
                    () => Preview.RulerElements(inst));
            }
            _origin.Draw(string.Join(",", _ctrl.FirstPoint) + Preview.ScaleKey(_ctrl.FirstPoint), () => Preview.CrossMarkers(new[] { _ctrl.FirstPoint }, 4, 2, 7));
            Preview.Redraw(new[] { Preview.Leader(mouse, axis, _ctrl.FirstPoint) });
            UpdateDrawPrompt(mouse);
        }
    }
}
