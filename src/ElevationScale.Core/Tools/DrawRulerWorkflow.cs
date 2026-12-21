using System;
using System.Collections.Generic;
using System.Globalization;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;

namespace ElevationScale.Core.Tools
{
    /// <summary>
    /// Tool 3 绘制高程标尺完整控制器（第 7 章 T3-01～T3-16、T3-AUTO-01～05、ENTER-01、F-23）：
    /// - S1：输入或拾取基准高程（文字/Cell/标尺标注），左键空白确认进入 S2，右键退出；
    /// - S2：左键放置第一点，右键返回 S1；
    /// - S3：实时计算自动/指定轴向与长度（含锁定长度下轴向与方向仍随鼠标矢量，鼠标重合第一点沿用最后有效轴向与方向），
    ///       切换活动 Model 时取消第一点退回 S2，左键校验文件可写/UOR/定义/最小长度后创建单条撤销单元并返回 S2。
    /// </summary>
    public sealed class Tool3Controller
    {
        readonly IDgnHost _host;
        readonly RulerService _service;

        public RulerDefinition Definition { get; set; }
        public string AxisMode { get; private set; } = FirstUseDefaults.Tool3Axis;
        public double BaseElevation { get; set; } = FirstUseDefaults.BaseElevation;
        public double VerticalScale { get; set; } = FirstUseDefaults.VerticalScale;
        public double LockedLengthValue { get; private set; } = 5.0;
        public bool IsLengthLocked { get; private set; }

        public string Stage { get; private set; } = "S1";
        public double[] FirstPoint { get; private set; }
        public string FirstPointModel { get; private set; }

        Axis _lastValidAxis = Axis.Y;
        int _lastValidSign = 1;
        bool _hasValidDirection;

        public Tool3Controller(IDgnHost host, RulerService service = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _service = service ?? new RulerService(host);
        }

        public void SetAxisMode(string mode, bool is3D)
        {
            string m = string.IsNullOrEmpty(mode) ? "自动" : mode;
            if (!is3D && m == "Z") m = "Y"; // T3-06：2D 下记忆的 Z 改为 Y，保留其他参数
            AxisMode = m;
            if (Stage == "S3")
            {
                FirstPoint = null;
                Stage = "S2";
            }
        }

        public bool SubmitLengthInput(double value, double uorMeters)
        {
            if (!Formulas.MeetsMinLength(value, uorMeters))
            {
                _host.Status(Messages.Format("V-154"));
                return false;
            }
            LockedLengthValue = value;
            IsLengthLocked = true; // T3-12 / ENTER-01：Enter 提交长度自动勾选锁定
            return true;
        }

        public void SetLengthLocked(bool locked) => IsLengthLocked = locked;
        public void UnlockByEndKey() => IsLengthLocked = false;

        /// <summary>T3-09：S3 阶段切换到其他 Model 时取消第一点及预览，返回 S2，保留界面参数并复查 2D/3D 轴向。</summary>
        public void OnActiveModelChanged()
        {
            SetAxisMode(AxisMode, _host.Is3D(_host.ActiveModel));
            if (Stage == "S3")
            {
                FirstPoint = null;
                FirstPointModel = null;
                Stage = "S2";
            }
        }

        public bool PickElevationFromStrings(IEnumerable<string> texts)
        {
            if (Stage != "S1" && Stage != "S2") return false;
            var val = ElevationPick.Extract(texts);
            if (val.HasValue)
            {
                BaseElevation = val.Value;
                _host.Status(Messages.Format("V-14", new Dictionary<string, object> { ["值"] = val.Value.ToString("0.###", CultureInfo.InvariantCulture) }));
                return true;
            }
            _host.Status(Messages.Format("V-40"));
            return false;
        }

        public bool ClickBlankInS1()
        {
            if (Stage != "S1") return false;
            if (Definition == null)
            {
                _host.Status(Messages.Format("V-155"));
                return false;
            }
            Stage = "S2";
            return true;
        }

        public bool PlaceFirstPoint(double[] pt)
        {
            if (Stage != "S2") return false;
            if (!_host.CanWrite(_host.ActiveModel, out var writeErr))
            {
                _host.Status(Messages.Format(writeErr));
                return false;
            }
            if (_host.UorMeters(_host.ActiveModel) > 0.005 + 1e-12)
            {
                _host.Status(Messages.Format("V-38a"));
                return false;
            }
            if (Definition == null)
            {
                _host.Status(Messages.Format("V-155"));
                return false;
            }
            FirstPoint = (double[])pt.Clone();
            FirstPointModel = _host.ActiveModel;
            _hasValidDirection = false;
            Stage = "S3";
            return true;
        }

        /// <summary>T3-AUTO-01～05 &amp; T3-12：计算当前动态轴向、方向符号与标尺长度。</summary>
        public (Axis Axis, int Sign, double Length, double[] SecondPoint) ComputePreviewState(double[] cursorPt)
        {
            if (FirstPoint == null) return (Axis.Y, 1, 0, new double[3]);
            bool is3D = _host.Is3D(_host.ActiveModel);
            double dx = cursorPt[0] - FirstPoint[0];
            double dy = cursorPt[1] - FirstPoint[1];
            double dz = is3D ? cursorPt[2] - FirstPoint[2] : 0;

            Axis resolvedAxis;
            if (AxisMode == "自动")
            {
                var auto = AutoAxis.Resolve(dx, dy, dz, is3D);
                resolvedAxis = auto ?? (_hasValidDirection ? _lastValidAxis : Axis.Y);
            }
            else
            {
                resolvedAxis = (Axis)Enum.Parse(typeof(Axis), AxisMode);
                if (!is3D && resolvedAxis == Axis.Z) resolvedAxis = Axis.Y;
            }

            double[] d = { dx, dy, dz };
            double proj = d[(int)resolvedAxis];
            int sign;
            if (Math.Abs(proj) > 1e-12)
            {
                sign = proj > 0 ? 1 : -1;
                _lastValidAxis = resolvedAxis;
                _lastValidSign = sign;
                _hasValidDirection = true;
            }
            else
            {
                sign = _hasValidDirection ? _lastValidSign : 1; // T3-AUTO-04 / T3-12：尚无有效方向时采用正方向
            }

            double length = IsLengthLocked ? LockedLengthValue : Math.Abs(proj);
            var p2 = (double[])FirstPoint.Clone();
            p2[(int)resolvedAxis] += sign * length;
            return (resolvedAxis, sign, length, p2);
        }

        public RulerInstance PlaceSecondPoint(double[] cursorPt)
        {
            if (Stage != "S3" || FirstPoint == null) return null;
            if (FirstPointModel != _host.ActiveModel)
            {
                OnActiveModelChanged();
                return null;
            }
            if (!_host.CanWrite(_host.ActiveModel, out var writeErr))
            {
                _host.Status(Messages.Format(writeErr));
                return null;
            }
            double uor = _host.UorMeters(_host.ActiveModel);
            if (uor > 0.005 + 1e-12)
            {
                _host.Status(Messages.Format("V-38a"));
                return null;
            }
            if (Definition == null)
            {
                _host.Status(Messages.Format("V-155"));
                return null;
            }

            var (axis, sign, len, p2) = ComputePreviewState(cursorPt);
            if (!Formulas.MeetsMinLength(len, uor))
            {
                _host.Status(Messages.Format("V-154"));
                return null;
            }

            var req = new RulerService.CreateRequest
            {
                Model = _host.ActiveModel,
                Definition = Definition,
                Axis = axis,
                Start = sign > 0 ? (double[])FirstPoint.Clone() : p2,
                End = sign > 0 ? p2 : (double[])FirstPoint.Clone(),
                C0 = FirstPoint[(int)axis], // F-23：c0 = 第一点实际轴向坐标
                E0 = BaseElevation,
                K = VerticalScale,
                Offset = 0,                 // T3-08：偏移记为 0
                Source = SourceTool.Tool3,
                Mode = BaseMode.Draw,
            };

            _service.Create(new[] { req }, out var made);
            FirstPoint = null;
            Stage = "S2"; // T3-05：完成后回到放置第一点阶段并保留参数
            if (made.Count == 1)
            {
                _host.Status(Messages.Format("V-153", new Dictionary<string, object> { ["名称"] = made[0].GroupName }));
                return made[0];
            }
            return null;
        }

        public bool HandleRightReset()
        {
            if (Stage == "S3") { FirstPoint = null; Stage = "S2"; return false; }
            if (Stage == "S2") { Stage = "S1"; return false; }
            Stage = "EXIT";
            return true;
        }

        public string CurrentCursorPrompt(double[] cursorPt = null)
        {
            if (Stage == "S1") return Messages.Format("V-150");
            if (Stage == "S2") return Messages.Format("V-151");
            if (Stage == "S3")
            {
                var (axis, _, len, _) = ComputePreviewState(cursorPt ?? FirstPoint ?? new double[3]);
                return Messages.Format("V-152", new Dictionary<string, object>
                {
                    ["L"] = len.ToString("0.000", CultureInfo.InvariantCulture),
                    ["轴"] = axis.ToString(),
                });
            }
            return "";
        }
    }
}
