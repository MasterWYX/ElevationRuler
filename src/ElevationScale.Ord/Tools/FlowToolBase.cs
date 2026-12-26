using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.GeometryNET;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Tools;
using ElevationScale.Ord.Host;
using ElevationScale.UI;

namespace ElevationScale.Ord.Tools
{
    /// <summary>
    /// 宿主交互工具基类（基于 DgnElementSetTool）：
    /// - 统一分发左键（OnData）、右键（OnReset）、动态绘制（OnDynamics）、框选（OnBox）与键盘 Esc / End / 方向键 / 数字直输 / Enter；
    /// - 手动拾取图元阶段自动启用原生定位与 OnPostLocate 校验，对不支持图元显示禁选标识；
    /// - 支持土木精确绘图（Civil AccuDraw）风格的鼠标旁动态数值显示、键盘直输回车锁定与方向键即时切换；
    /// - 退出、切换工具或关闭文件时在 OnCleanup 中彻底清理临时显示与 Tool Settings 面板（T2-UI-02）。
    /// </summary>
    public abstract class FlowToolBase : DgnElementSetTool
    {
        protected sealed class CivilHudRow
        {
            public string Label;
            public double CurrentValue;
            public string ValueFormat = "0.000";
            public string UnitSuffix = "m";
            public bool ShowPlusSign;
            public bool ShowLockBox;
            public bool IsLocked;
            public bool CanSwitchMode;
            public Action<int> SwitchMode;
            public Func<double, bool> CommitValue;
        }

        protected OrdHost Host => OrdHost.Instance;
        protected RulerService Service { get; } = new RulerService(OrdHost.Instance);

        KeyboardHook _keyHook;
        ToolSettingsPanel _activeSettingsPanel;
        DPoint3d? _lastCursorUor;
        string _hudInputBuffer = "";
        string _lastHudSchemaKey;
        int _activeHudRowIndex;
        bool _rawLocatePass;
        bool _locateStateInitialized;
        bool _lastLocateEnabled;
        bool _isCleanedUp;
        bool _faulted;
        Timer _exitTimer;

        protected FlowToolBase() : base(0, 0) { }

        // ---------------- 异常边界 ----------------
        // 工具回调（鼠标、键盘、定时器、面板事件）里未处理的托管异常会使宿主进程直接退出，用户未保存的工作随之丢失。
        // 所有回调经由下面的入口执行：出现异常时在消息中心报告、清除预览并退出当前工具，宿主继续运行。
        // 本入口只兜底托管异常；宿主内部的访问冲突无法在这里拦截，仍须在源头避免。

        /// <summary>工具是否已因内部错误而停止响应（等待退出）。</summary>
        protected bool IsStopped => _isCleanedUp || _faulted;

        protected void Guarded(Action body)
        {
            if (IsStopped) return;
            try { body(); }
            catch (Exception ex) { Fail(ex); }
        }

        protected T Guarded<T>(Func<T> body, T onFault)
        {
            if (IsStopped) return onFault;
            try { return body(); }
            catch (Exception ex) { Fail(ex); return onFault; }
        }

        void Fail(Exception ex)
        {
            if (_faulted) return;
            _faulted = true;
            var root = ex.GetBaseException();
            try
            {
                Host.Message($"高程标尺：{GetType().Name} 发生内部错误，已退出当前工具。{root.GetType().Name}: {root.Message}{Environment.NewLine}{root.StackTrace}");
                Host.Status("高程标尺：工具发生内部错误，已退出当前工具（详情见消息中心）");
            }
            catch (Exception) { }
            try { ClearTransients(); } catch (Exception) { }
            BeginInvokeToolExit();
        }

        protected override bool NeedAcceptPoint() => false;
        protected override bool WantDynamics() => true;
        protected override bool IsModifyOriginal() => false;
        protected override bool WantAutoLocate() => IsManualLocateStage && !_boxStart.HasValue;
        protected override bool WantAccuSnap() => !IsManualLocateStage;
        public override StatusInt OnElementModify(Element element) => StatusInt.Error;
        protected override RefLocateOption GetReferenceLocateOptions() => RefLocateOption.Normal | RefLocateOption.SelfAttachment;

        /// <summary>当前阶段是否处于手动点选图元状态（启用定位光标并对不支持图元显示禁选标识）。</summary>
        protected virtual bool IsManualLocateStage => false;

        /// <summary>手动点选阶段校验光标下图元是否可接受；返回 false 时显示原生禁选标识及原因。</summary>
        protected virtual bool ValidateManualLocate(Element el, DgnModelRef rootModelRef, out string reason)
        {
            reason = null;
            return true;
        }

        protected static bool ValidateElevationTextElement(Element el, out string reason)
        {
            bool textLike = TextQuery.GetAsTextQuery(el) != null || el is CellHeaderElement || el is SharedCellElement;
            if (!textLike)
            {
                reason = Messages.Format("V-41");
                return false;
            }
            if (!ElevationPick.Extract(TextReader.Read(el)).HasValue)
            {
                reason = Messages.Format("V-40");
                return false;
            }
            reason = null;
            return true;
        }

        protected sealed override bool OnPostLocate(HitPath path, out string cantAcceptReason)
        {
            cantAcceptReason = string.Empty;
            if (path == null) return false;
            if (_rawLocatePass) return true;
            if (!IsManualLocateStage) return base.OnPostLocate(path, out cantAcceptReason);
            var el = path.GetHeadElement() ?? path.GetCursorElement();
            if (el == null) return false;
            try
            {
                if (ValidateManualLocate(el, path.GetRoot(), out string reason))
                    return true;
                cantAcceptReason = string.IsNullOrEmpty(reason) ? "不支持的图元" : reason;
                return false;
            }
            catch (Exception)
            {
                cantAcceptReason = "不支持的图元";
                return false;
            }
        }

        protected void SyncLocateState(bool force = false)
        {
            if (_isCleanedUp) return;
            bool locate = IsManualLocateStage && !_boxStart.HasValue;
            if (!force && _locateStateInitialized && locate == _lastLocateEnabled) return;
            _locateStateInitialized = true;
            _lastLocateEnabled = locate;
            try
            {
                if (locate)
                {
                    BeginPickElements();
                    BeginDynamics();
                    SetLocateCriteria();
                    SetLocateCursor(true);
                    AccuSnap.LocateEnabled = true;
                    AccuSnap.SnapEnabled = false;
                }
                else
                {
                    AccuSnap.LocateEnabled = false;
                    AccuSnap.SnapEnabled = true;
                    SetLocateCursor(false);
                    BeginDynamics();
                }
            }
            catch (Exception) { }
        }

        /// <summary>当前阶段关联的土木精确绘图式鼠标跟随参数行集合；返回空或 null 表示当前阶段不显示参数表。</summary>
        protected virtual IReadOnlyList<CivilHudRow> BuildCivilHudRows(DPoint3d? cursorUor) => null;

        protected void RefreshCivilHud(DPoint3d? cursorUor = null)
        {
            if (_isCleanedUp) return;
            if (cursorUor.HasValue) _lastCursorUor = cursorUor;
            var rows = BuildCivilHudRows(_lastCursorUor);
            if (rows == null || rows.Count == 0)
            {
                _hudInputBuffer = "";
                _lastHudSchemaKey = null;
                _activeHudRowIndex = 0;
                CursorHud.SetFields(null);
                return;
            }

            string schemaKey = string.Join("|", rows.Select(r => r.Label));
            if (_lastHudSchemaKey != schemaKey)
            {
                _hudInputBuffer = "";
                if (_lastHudSchemaKey == null || rows.Count != _lastHudSchemaKey.Split('|').Length)
                    _activeHudRowIndex = 0;
                _lastHudSchemaKey = schemaKey;
            }
            if (_activeHudRowIndex < 0 || _activeHudRowIndex >= rows.Count)
                _activeHudRowIndex = 0;

            var fields = new List<HudField>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                bool isActive = i == _activeHudRowIndex && r.CommitValue != null;
                string valText;
                if (isActive && _hudInputBuffer.Length > 0)
                {
                    valText = _hudInputBuffer + "|";
                }
                else
                {
                    string num = r.CurrentValue.ToString(r.ValueFormat ?? "0.000", CultureInfo.InvariantCulture);
                    if (r.ShowPlusSign && r.CurrentValue > 0) num = "+" + num;
                    valText = num + (r.UnitSuffix ?? "");
                }
                fields.Add(new HudField
                {
                    Label = r.Label,
                    ValueText = valText,
                    ShowLockBox = r.ShowLockBox,
                    IsLocked = r.IsLocked,
                    IsEditable = isActive,
                    CanSwitchMode = r.CanSwitchMode,
                });
            }
            CursorHud.SetFields(fields);
        }

        protected void SyncInteractionUi(DPoint3d? cursorUor = null)
        {
            if (_isCleanedUp) return;
            SyncLocateState();
            RefreshCivilHud(cursorUor);
        }

        protected override void OnPostInstall()
        {
            HostTextStyleCatalog.ResetPreviewStyles();
            Guarded(OnToolStart);
            if (_isCleanedUp) return;
            // 预选对象已读入工具并由工具自行标示；在调用 base.OnPostInstall 前清空原生选择集，确保工具进入 SOURCE_Pick 以支持自动定位与禁选标识。
            if (SelectionSetManager.IsActive()) SelectionSetManager.EmptyAll();
            base.OnPostInstall();
            if (IsStopped) return;
            _keyHook = new KeyboardHook(key => Guarded(() => OnViewportKeyDown(key), false));
            ElevationScaleAddin.ActiveModelSwitched += OnActiveModelSwitched;
            ElevationScaleAddin.UndoRedoCompleted += OnUndoRedoCompleted;
            ElevationScaleAddin.DisplayStateChanged += QueueDisplayRefresh;
            _displayTimer.Tick += RunDisplayRefresh;
            Guarded(() => { SyncLocateState(force: true); RefreshCivilHud(); });
        }

        void OnActiveModelSwitched() => Guarded(HandleActiveModelSwitched);
        void OnUndoRedoCompleted() => Guarded(HandleUndoRedoCompleted);

        protected override void OnRestartTool() { } // 工具执行后按 FLOW-ALL-03 保持激活，退出仅由显式 ExitTool 触发

        // 缩放、平移会连续触发视图组事件；合并到停顿后处理一次，避免每一步都重新收集线元。
        readonly Timer _displayTimer = new Timer { Interval = 300 };
        void QueueDisplayRefresh()
        {
            if (_isCleanedUp) return;
            _displayTimer.Stop();
            _displayTimer.Start();
        }
        void RunDisplayRefresh(object sender, EventArgs e)
        {
            if (IsStopped) return;
            _displayTimer.Stop();
            OrdHost.Touch();
            Guarded(HandleDisplayStateChanged);
        }

        protected virtual void OnToolStart() { }
        protected virtual bool OnData(DgnButtonEvent ev) => true;
        protected virtual bool OnReset(DgnButtonEvent ev) => true;
        protected virtual void OnDynamics(DgnButtonEvent ev) { }

        // ---------------- 方向键选项 ----------------
        readonly OptionCursor _options = new OptionCursor();

        /// <summary>当前阶段可用方向键切换的参数；返回空表示方向键不处理。</summary>
        protected virtual IReadOnlyList<OptionGroup> ArrowOptions() => Array.Empty<OptionGroup>();
        protected virtual void OnEndKey() { }

        void ShowOptions() => CursorHud.SetOptions(_options.Active, _options.Index);

        protected void CancelOptions()
        {
            _options.Cancel();
            CursorHud.SetOptions(null, 0);
        }

        // ---------------- 框选 ----------------
        DPoint3d? _boxStart;

        /// <summary>当前阶段是否接受框选：按住左键拖动，或按住 Shift 依次点两个对角。</summary>
        protected virtual bool CanBoxSelect => false;
        protected virtual void OnBox(BoxSelector box, Viewport vp) { }

        void FinishBox(DgnButtonEvent ev)
        {
            var start = _boxStart.Value;
            _boxStart = null;
            var vp = ev.Viewport ?? Session.GetActiveViewport();
            if (vp == null) { SyncLocateState(); return; }
            var v = vp.ActiveToView(new[] { start, ev.Point });
            OnBox(new BoxSelector(v[0].X, v[0].Y, v[1].X, v[1].Y), vp);
            SyncInteractionUi(ev.Point);
        }

        protected override bool OnModelStartDrag(DgnButtonEvent ev)
        {
            if (IsStopped) return true;
            if (!CanBoxSelect || _options.Pending) return base.OnModelStartDrag(ev);
            _boxStart = ev.Point;
            Guarded(() => SyncLocateState());
            return true;
        }

        protected override bool OnModelEndDrag(DgnButtonEvent ev)
        {
            if (IsStopped) return true;
            if (!_boxStart.HasValue) return base.OnModelEndDrag(ev);
            Guarded(() => FinishBox(ev));
            return true;
        }

        void ReleasePanelTextFocusIfAny()
        {
            var f = GetFocus();
            if (f == IntPtr.Zero) return;
            var c = Control.FromChildHandle(f);
            if (c is TextBoxBase && _activeSettingsPanel != null && !_activeSettingsPanel.IsDisposed)
                _activeSettingsPanel.Table.Focus();
        }

        protected sealed override bool OnDataButton(DgnButtonEvent ev) => Guarded(() => HandleDataButton(ev), true);

        bool HandleDataButton(DgnButtonEvent ev)
        {
            _lastCursorUor = ev.Point;
            _hudInputBuffer = "";
            ReleasePanelTextFocusIfAny();
            if (_options.Pending) { AcceptOptions(); SyncInteractionUi(ev.Point); return true; }
            if (_boxStart.HasValue) { FinishBox(ev); return true; }
            if (CanBoxSelect && (Control.ModifierKeys & Keys.Shift) != 0)
            {
                _boxStart = ev.Point;
                SyncLocateState();
                Host.Status("框选：移动到对角点后单击左键，右键取消");
                return true;
            }
            bool res = OnData(ev);
            if (!IsStopped) SyncInteractionUi(ev.Point);
            return res;
        }

        protected sealed override bool OnResetButton(DgnButtonEvent ev) => Guarded(() => HandleResetButton(ev), true);

        bool HandleResetButton(DgnButtonEvent ev)
        {
            _lastCursorUor = ev.Point;
            _hudInputBuffer = "";
            ReleasePanelTextFocusIfAny();
            if (_options.Pending) { CancelOptions(); RefreshCivilHud(ev.Point); return true; }
            if (_boxStart.HasValue) { _boxStart = null; Preview.Clear(); SyncLocateState(); return true; }
            bool res = OnReset(ev);
            // ExitTool synchronously runs OnCleanup and releases the native tool.
            if (!IsStopped) SyncInteractionUi(ev.Point);
            return res;
        }

        protected sealed override void OnDynamicFrame(DgnButtonEvent ev) => Guarded(() => HandleDynamicFrame(ev));

        void HandleDynamicFrame(DgnButtonEvent ev)
        {
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            if (ev != null) _lastCursorUor = ev.Point;
            OnDynamics(ev);
            if (IsStopped) return;
            RefreshCivilHud(ev?.Point);
            if (_boxStart.HasValue && ev?.Viewport != null)
                Preview.Redraw(Preview.Box(_boxStart.Value, ev.Point, ev.Viewport).ToList());
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            FrameCount++; FrameTotalMs += ms; FrameMaxMs = Math.Max(FrameMaxMs, ms);
        }

        /// <summary>动态帧耗时统计，供验收脚本读取。</summary>
        public static int FrameCount;
        public static double FrameTotalMs, FrameMaxMs;

        void AcceptOptions()
        {
            _options.Accept();
            CursorHud.SetOptions(null, 0);
        }
        protected virtual void HandleActiveModelSwitched() { }
        protected virtual void HandleUndoRedoCompleted() { }
        protected virtual void HandleDisplayStateChanged() { }
        /// <summary>阶段自身占用方向键时返回 true（如线转标尺的轴向确认）。</summary>
        protected virtual bool OnStageKey(Keys key) => false;

        bool OnViewportKeyDown(Keys key)
        {
            if (_isCleanedUp) return false;
            if (SearchPicker.Active != null) return SearchPicker.Active.HandleHostKey(key);
            // T2-UI-03：若焦点在输入框或打开的下拉菜单/模态对话框中，交由控件自身处理
            if (IsEditing(GetFocus())) return false;

            var hudRows = BuildCivilHudRows(_lastCursorUor);
            CivilHudRow activeRow = null;
            if (hudRows != null && hudRows.Count > 0)
            {
                if (_activeHudRowIndex < 0 || _activeHudRowIndex >= hudRows.Count) _activeHudRowIndex = 0;
                activeRow = hudRows[_activeHudRowIndex];
            }

            if (key == Keys.Escape)
            {
                if (_hudInputBuffer.Length > 0)
                {
                    _hudInputBuffer = "";
                    RefreshCivilHud();
                    return true;
                }
                if (_options.Pending)
                {
                    CancelOptions();
                    return true;
                }
                Host.CancelFlag = true;
                BeginInvokeToolExit();
                return true;
            }

            if (key == Keys.End)
            {
                _hudInputBuffer = "";
                OnEndKey();
                RefreshCivilHud();
                return true;
            }

            if (key == Keys.Tab && hudRows != null && hudRows.Count > 1 && !_options.Pending)
            {
                CommitBufferedIfValid(activeRow);
                bool shift = (Control.ModifierKeys & Keys.Shift) != 0;
                _activeHudRowIndex = (_activeHudRowIndex + (shift ? -1 : 1) + hudRows.Count) % hudRows.Count;
                RefreshCivilHud();
                return true;
            }

            if (activeRow?.CommitValue != null && !_options.Pending)
            {
                if (key == Keys.Back && _hudInputBuffer.Length > 0)
                {
                    _hudInputBuffer = _hudInputBuffer.Substring(0, _hudInputBuffer.Length - 1);
                    RefreshCivilHud();
                    return true;
                }
                if (TryMapNumericKey(key, out char ch))
                {
                    if (ch == '-' || ch == '+')
                    {
                        if (_hudInputBuffer.Length == 0 || _hudInputBuffer == "-" || _hudInputBuffer == "+")
                            _hudInputBuffer = ch.ToString();
                    }
                    else if (ch == '.')
                    {
                        if (_hudInputBuffer.IndexOf('.') < 0)
                        {
                            _hudInputBuffer = _hudInputBuffer.Length == 0 ? "0."
                                : (_hudInputBuffer == "-" || _hudInputBuffer == "+") ? _hudInputBuffer + "0."
                                : _hudInputBuffer + ".";
                        }
                    }
                    else if (_hudInputBuffer.Length < 16)
                    {
                        _hudInputBuffer += ch;
                    }
                    RefreshCivilHud();
                    return true;
                }
            }

            bool arrow = key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right;
            if (!arrow && key != Keys.Enter) return false;

            if (OnStageKey(key))
            {
                _hudInputBuffer = "";
                SyncInteractionUi();
                return true;
            }

            if (key == Keys.Enter)
            {
                if (_options.Pending)
                {
                    AcceptOptions();
                    SyncInteractionUi();
                    return true;
                }
                if (activeRow?.CommitValue != null)
                {
                    if (_hudInputBuffer.Length > 0)
                    {
                        string raw = _hudInputBuffer;
                        _hudInputBuffer = "";
                        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double val)
                            && !double.IsNaN(val) && !double.IsInfinity(val))
                        {
                            activeRow.CommitValue(val);
                        }
                        else
                        {
                            Host.Status(Messages.Format("V-42", new Dictionary<string, object>
                            {
                                ["值"] = activeRow.CurrentValue.ToString(activeRow.ValueFormat ?? "0.000", CultureInfo.InvariantCulture)
                            }));
                        }
                        SyncInteractionUi();
                        return true;
                    }
                    if (activeRow.ShowLockBox)
                    {
                        activeRow.CommitValue(activeRow.CurrentValue);
                        SyncInteractionUi();
                        return true;
                    }
                }
                return false;
            }

            // 方向键处理：多参数行时上下键切换当前活动行；单行带模式切换时直接切换模式
            int dirDelta = key == Keys.Up || key == Keys.Left ? -1 : 1;
            if (!_options.Pending && hudRows != null && hudRows.Count > 1 && (key == Keys.Up || key == Keys.Down))
            {
                CommitBufferedIfValid(activeRow);
                _activeHudRowIndex = (_activeHudRowIndex + (key == Keys.Up ? -1 : 1) + hudRows.Count) % hudRows.Count;
                RefreshCivilHud();
                return true;
            }

            _hudInputBuffer = "";
            if (!_options.Pending && activeRow?.CanSwitchMode == true && activeRow.SwitchMode != null)
            {
                activeRow.SwitchMode(dirDelta);
                SyncInteractionUi();
                return true;
            }

            bool horizontal = key == Keys.Left || key == Keys.Right;
            bool moved = _options.Move(ArrowOptions(), horizontal, dirDelta);
            ShowOptions();
            return moved;
        }

        void CommitBufferedIfValid(CivilHudRow row)
        {
            if (_hudInputBuffer.Length == 0) return;
            string raw = _hudInputBuffer;
            _hudInputBuffer = "";
            if (row?.CommitValue != null
                && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double val)
                && !double.IsNaN(val) && !double.IsInfinity(val))
            {
                row.CommitValue(val);
            }
        }

        static bool TryMapNumericKey(Keys key, out char ch)
        {
            ch = '\0';
            var mods = Control.ModifierKeys;
            if ((mods & (Keys.Control | Keys.Alt)) != 0) return false;
            bool shift = (mods & Keys.Shift) != 0;
            if (!shift && key >= Keys.D0 && key <= Keys.D9) { ch = (char)('0' + (key - Keys.D0)); return true; }
            if (key >= Keys.NumPad0 && key <= Keys.NumPad9) { ch = (char)('0' + (key - Keys.NumPad0)); return true; }
            if (key == Keys.Subtract || (!shift && key == Keys.OemMinus)) { ch = '-'; return true; }
            if (key == Keys.Add || (shift && key == Keys.Oemplus)) { ch = '+'; return true; }
            if (key == Keys.Decimal || (!shift && key == Keys.OemPeriod)) { ch = '.'; return true; }
            return false;
        }

        /// <summary>
        /// 焦点是否在输入控件上。当光标位于绘图视口上方时，仅激活的输入框、展开的下拉列表或模态对话框保留按键焦点。
        /// </summary>
        static bool IsEditing(IntPtr focus)
        {
            if (Form.ActiveForm != null && Form.ActiveForm.Modal) return true;
            if (focus == IntPtr.Zero || CursorHud.IsViewportWindow(focus)) return false;
            bool overViewport = CursorHud.IsCursorOverViewport();
            for (var c = Control.FromChildHandle(focus); c != null; c = c.Parent)
            {
                if (c is ToolStripDropDown) return true;
                if (c is ComboBox cb && cb.DroppedDown) return true;
                if (c is TextBoxBase) return true;
                if (!overViewport && (c is ComboBox || c is ToolSettingsPanel)) return true;
                if (c is Form f && f.GetType().Assembly == typeof(CursorHud).Assembly && !(f is CursorHud))
                    return true;
            }
            var name = new System.Text.StringBuilder(32);
            GetClassName(focus, name, name.Capacity);
            if (name.ToString().IndexOf("edit", StringComparison.OrdinalIgnoreCase) >= 0)
                return !overViewport;
            return false;
        }

        void BeginInvokeToolExit()
        {
            if (_isCleanedUp || _exitTimer != null) return;
            _exitTimer = new Timer { Interval = 15 };
            _exitTimer.Tick += (s, e) =>
            {
                if (_isCleanedUp) return;
                _exitTimer.Stop();
                _exitTimer.Dispose();
                _exitTimer = null;
                ClearTransients();
                ExitTool();
            };
            _exitTimer.Start();
        }

        public sealed class HitInfo
        {
            public Element Element;
            public DgnModelRef RootModelRef;
            public RulerRecord Ruler;
            public bool IsTextLike;
            /// <summary>未命中任何图元。点在标尺内部空白处时仍会给出 Ruler。</summary>
            public bool IsBlank => Element == null;
        }

        protected HitInfo Pick(DgnButtonEvent ev, bool resolveRuler = true)
        {
            var path = DoLocate(ev, true, 0);
            if (path == null && IsManualLocateStage)
            {
                _rawLocatePass = true;
                try { path = DoLocate(ev, true, 0); }
                finally { _rawLocatePass = false; }
            }
            var el = path?.GetHeadElement() ?? path?.GetCursorElement();
            // 标尺内部未填充的格子没有图元可命中，按标尺范围识别，避免把正常标尺报成“非本模块创建”。
            if (el == null) return new HitInfo { Ruler = resolveRuler ? RulerIndex.HitTest(Host, ev) : null };
            var ruler = !resolveRuler || path.GetRoot() is DgnAttachment ? null : RulerIndex.Find(Host, el);
            bool textLike = TextQuery.GetAsTextQuery(el) != null || el is CellHeaderElement || el is SharedCellElement;
            return new HitInfo
            {
                Element = el,
                RootModelRef = path.GetRoot(),
                Ruler = ruler,
                IsTextLike = textLike,
            };
        }

        protected ToolSettingsPanel ActiveSettingsPanel => _activeSettingsPanel;

        protected void OpenSettingsPanel(string title, ToolSettingsPanel panel)
        {
            _activeSettingsPanel = panel;
            panel.StatusSink = Host.Status;
            panel.CallbackRunner = Guarded;
            HostToolSettingsAdapter.Open(title, panel);
        }

        protected override void OnCleanup()
        {
            _isCleanedUp = true;
            _exitTimer?.Dispose();
            _exitTimer = null;
            ElevationScaleAddin.ActiveModelSwitched -= OnActiveModelSwitched;
            ElevationScaleAddin.UndoRedoCompleted -= OnUndoRedoCompleted;
            ElevationScaleAddin.DisplayStateChanged -= QueueDisplayRefresh;
            _displayTimer.Dispose();
            _keyHook?.Dispose();
            _keyHook = null;
            _activeSettingsPanel = null;
            _hudInputBuffer = "";
            ClearTransients();
            CancelOptions();
            _boxStart = null;
            CursorHud.Clear();
            HostToolSettingsAdapter.CloseCurrent();
            base.OnCleanup();
        }

        protected virtual void ClearTransients() => Preview.Clear();

        [DllImport("user32.dll")] static extern IntPtr GetFocus();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);

        sealed class KeyboardHook : IDisposable
        {
            const int WH_KEYBOARD = 2;
            readonly Func<Keys, bool> _onKeyDown;
            readonly HookProc _proc;
            IntPtr _hook;

            public KeyboardHook(Func<Keys, bool> onKeyDown)
            {
                _onKeyDown = onKeyDown;
                _proc = Callback;
                try { _hook = SetWindowsHookEx(WH_KEYBOARD, _proc, IntPtr.Zero, GetCurrentThreadId()); }
                catch (Exception) { }
            }

            IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
            {
                if (code >= 0)
                {
                    bool isKeyUp = (lParam.ToInt64() & 0x80000000L) != 0;
                    if (!isKeyUp && _onKeyDown((Keys)wParam.ToInt32()))
                        return new IntPtr(1);
                }
                return CallNextHookEx(_hook, code, wParam, lParam);
            }

            public void Dispose()
            {
                if (_hook == IntPtr.Zero) return;
                try { UnhookWindowsHookEx(_hook); } catch (Exception) { }
                _hook = IntPtr.Zero;
            }

            delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
            [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
            [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
            [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
            [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        }
    }

    internal static class RulerIndex
    {
        static List<RulerRecord> _rulers;
        static Dictionary<long, RulerRecord> _members;
        static IntPtr _model;
        static int _version = -1;

        /// <summary>活动 Model 的标尺；图形内容未变化时复用，避免每次点击都遍历全部 Named Group。</summary>
        public static List<RulerRecord> Current(OrdHost host)
        {
            var dm = OrdHost.ResolveModel(host.ActiveModel);
            if (dm == null) return new List<RulerRecord>();
            if (_rulers != null && _model == dm.GetNative() && _version == OrdHost.ContentVersion) return _rulers;
            var list = new List<RulerRecord>();
            var members = new Dictionary<long, RulerRecord>();
            foreach (var r in host.EnumerateRulers(dm.ModelName))
            {
                if (r.Facts.InReferenceFile) continue;
                list.Add(r);
                foreach (var id in r.Facts.CurrentGroupMembers)
                    if (!r.Facts.ReferenceMembers.Contains(id) && !members.ContainsKey(id)) members.Add(id, r);
            }
            _members = members;
            _model = dm.GetNative();
            _version = OrdHost.ContentVersion;
            return _rulers = list;
        }

        public static RulerRecord Find(OrdHost host, Element el)
        {
            var dm = el?.DgnModel;
            if (dm == null || el.DgnModelRef?.IsDgnAttachment == true ||
                dm.GetNative() != OrdHost.ResolveModel(host.ActiveModel)?.GetNative()) return null;
            Current(host);
            for (var cur = el; cur != null; cur = cur.ParentElement)
                if (_members.TryGetValue(ElementIdUtil.ToLong(cur.ElementId), out var hit)) return hit;
            return null;
        }

        /// <summary>光标位于标尺主体范围内时返回该标尺；重叠时取离中心线最近的一条。</summary>
        public static RulerRecord HitTest(OrdHost host, DgnButtonEvent ev)
        {
            var vp = ev.Viewport;
            var dm = OrdHost.ResolveModel(host.ActiveModel);
            if (vp == null || dm == null) return null;
            var p = vp.ActiveToView(new[] { ev.Point })[0];
            RulerRecord best = null;
            double bestDist = double.MaxValue;
            foreach (var r in Current(host))
            {
                if (r.Instance == null) continue;
                var c = RulerFrame.ToView(RulerFrame.Corners(r.Instance, 4 * Preview.MetersPerPixel(r.Instance.Start)), vp, dm);
                if (!Contains(c, p.X, p.Y)) continue;
                double mx = c.Average(q => q.X), my = c.Average(q => q.Y);
                double ux = c[1].X - c[0].X, uy = c[1].Y - c[0].Y, len = Math.Sqrt(ux * ux + uy * uy);
                double dist = len < 1e-9 ? 0 : Math.Abs((p.X - mx) * uy - (p.Y - my) * ux) / len;
                if (dist < bestDist) { bestDist = dist; best = r; }
            }
            return best;
        }

        static bool Contains(List<(double X, double Y)> c, double x, double y)
        {
            bool inside = false;
            for (int i = 0, j = c.Count - 1; i < c.Count; j = i++)
                if (c[i].Y > y != c[j].Y > y && x < (c[j].X - c[i].X) * (y - c[i].Y) / (c[j].Y - c[i].Y) + c[i].X) inside = !inside;
            return inside;
        }

        public static List<RulerRecord> InBox(OrdHost host, BoxSelector box, Viewport vp)
        {
            var dm = OrdHost.ResolveModel(host.ActiveModel);
            return Current(host).Where(r => r.Instance != null &&
                box.AcceptsPolyline(RulerFrame.ToView(RulerFrame.Corners(r.Instance, 0, close: true), vp, dm))).ToList();
        }

        /// <summary>把框内标尺并入选择，返回状态栏文案；只加入，不移出。</summary>
        public static string AddFromBox(OrdHost host, BoxSelector box, Viewport vp, List<RulerRecord> selected, Func<RulerRecord, bool> eligible)
        {
            int added = 0, rejected = 0;
            foreach (var r in InBox(host, box, vp))
            {
                if (!eligible(r)) { rejected++; continue; }
                if (selected.Any(r.SameLocalInstance)) continue;
                selected.Add(r);
                added++;
            }
            return $"框选加入 {added} 条标尺" + (rejected > 0 ? $"，{rejected} 条不符合资格未加入" : "") + $"（共 {selected.Count} 条）";
        }
        static readonly Dictionary<IntPtr, (int Version, HashSet<long> Members)> _localMemberCache =
            new Dictionary<IntPtr, (int, HashSet<long>)>();

        public static HashSet<long> LocalMembers(DgnModel dm)
        {
            if (dm == null) return new HashSet<long>();
            var key = dm.GetNative();
            int ver = OrdHost.ContentVersion;
            if (_localMemberCache.TryGetValue(key, out var entry) && entry.Version == ver)
                return entry.Members;
            var set = new HashSet<long>(NamedGroupStore.ModuleGroups(dm)
                .SelectMany(g => NamedGroupStore.GetMemberDetails(g, dm))
                .Where(m => !m.IsReference).Select(m => m.ElementId));
            _localMemberCache[key] = (ver, set);
            return set;
        }

        public static bool IsMember(Element el, HashSet<long> members)
        {
            for (var cur = el; cur != null; cur = cur.ParentElement)
                if (members.Contains(ElementIdUtil.ToLong(cur.ElementId))) return true;
            return false;
        }
    }
}
