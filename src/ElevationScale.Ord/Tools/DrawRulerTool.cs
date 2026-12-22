using System;
using System.Globalization;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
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
        readonly PreviewLayer _ruler = new PreviewLayer(), _origin = new PreviewLayer();

        string[] AxisLabels => Host.Is3D(Host.ActiveModel) ? new[] { "自动", "X", "Y", "Z" } : new[] { "自动", "X", "Y" };

        void SetAxis(string v)
        {
            _ctrl.SetAxisMode(v, Host.Is3D(Host.ActiveModel));
            Remember();
            Host.Prompt(_ctrl.CurrentCursorPrompt());
        }

        protected override System.Collections.Generic.IReadOnlyList<OptionGroup> ArrowOptions() => new[]
        {
            new OptionGroup
            {
                Title = "轴向", Labels = AxisLabels, Current = Math.Max(0, Array.IndexOf(AxisLabels, _ctrl.AxisMode)),
                Apply = i => { SetAxis(AxisLabels[i]); BuildPanel(); },
            },
        };

        protected override void OnEndKey()
        {
            if (_ctrl?.IsLengthLocked != true) return;
            _ctrl.UnlockByEndKey();
            Remember();
            BuildPanel();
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
            defPicker.SelectedDefinitionChanged += (s, e) => { _ctrl.Definition = defPicker.SelectedDefinition; Remember(); };
            panel.AddCustom("高程标尺定义", defPicker);

            panel.AddCombo("轴向", AxisLabels, _ctrl.AxisMode, SetAxis);

            _e0Box = panel.AddNumber("基准高程(m)", () => _ctrl.BaseElevation, v => { _ctrl.BaseElevation = v; Remember(); });
            panel.AddNumber("竖向放大倍数", () => _ctrl.VerticalScale, v => { _ctrl.VerticalScale = v; Remember(); }, mustBePositive: true);
            panel.AddLockedNumber(
                "长度(m)",
                () => _ctrl.LockedLengthValue,
                v => { _ctrl.SubmitLengthInput(v, Host.UorMeters(Host.ActiveModel)); Remember(); },
                () => _ctrl.IsLengthLocked,
                b => { _ctrl.SetLengthLocked(b); Remember(); },
                Formulas.MinLength,
                Host.UorMeters(Host.ActiveModel),
                "V-154");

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
                    if (_ctrl.PickElevationFromStrings(TextReader.Read(hit.Element)) && _e0Box != null)
                    {
                        _e0Box.Text = _ctrl.BaseElevation.ToString("0.000", CultureInfo.InvariantCulture);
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

            Host.Prompt(_ctrl.CurrentCursorPrompt(pt));
            return true;
        }

        protected override bool OnReset(DgnButtonEvent ev)
        {
            if (_ctrl.HandleRightReset())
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
            _ctrl.OnActiveModelChanged();
            BuildPanel();
            Host.Prompt(_ctrl.CurrentCursorPrompt());
        }

        protected override void OnDynamics(DgnButtonEvent ev)
        {
            if (_ctrl == null || _ctrl.Stage != "S3" || _ctrl.FirstPoint == null || _ctrl.Definition == null) return;
            var dm = Session.Instance.GetActiveDgnModel();
            if (dm == null) return;
            var mouse = RulerElementBuilder.Meters(dm, ev.Point);
            var (axis, sign, len, p2) = _ctrl.ComputePreviewState(mouse);
            if (Formulas.MeetsMinLength(len, Host.UorMeters(Host.ActiveModel)))
            {
                var inst = RulerFactory.Create(_ctrl.Definition, axis, sign > 0 ? _ctrl.FirstPoint : p2, sign > 0 ? p2 : _ctrl.FirstPoint,
                    _ctrl.FirstPoint[(int)axis], _ctrl.BaseElevation, _ctrl.VerticalScale, 0, SourceTool.Tool3, BaseMode.Draw, "preview");
                // 长度变化不足 1 mm 时沿用上一帧图元
                _ruler.Draw($"{axis}|{inst.CMin:F3}|{inst.CMax:F3}|{_ctrl.BaseElevation:R}|{_ctrl.VerticalScale:R}|{_ctrl.Definition.DefinitionId}|{string.Join(",", inst.Start)}|{Preview.DetailKey(inst)}",
                    () => Preview.RulerElements(inst));
            }
            _origin.Draw(string.Join(",", _ctrl.FirstPoint) + Preview.ScaleKey(_ctrl.FirstPoint), () => Preview.CrossMarkers(new[] { _ctrl.FirstPoint }, 4, 2, 7));
            Preview.Redraw(new[] { Preview.Leader(mouse, axis, _ctrl.FirstPoint) }); // T3-11：4 号色 1 号线型 0 号线宽
            Host.Prompt(_ctrl.CurrentCursorPrompt(mouse));
        }
    }
}
