using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ElevationScale.Core;

namespace ElevationScale.UI
{
    /// <summary>
    /// 右栏参数区（PRD 3.2 表）：
    /// - 联动灰显保留原值（T1-10）；
    /// - 标注位置切换默认对齐点（T1-13：右侧 → 左中，左侧 → 右中）；
    /// - 元素模板采用结构树下拉（TPL-01/02，默认空 = “激活样式”），不设“使用元素模板”开关（T1-14）；
    /// - 文字样式区分来源（当前 DGN / 参考 / DGNLib，T1-08）；
    /// - 支持任意数值输入以进行真实约束校验（如 0.3 高程增量、0 文字高度、双侧 0 宽度触发 V-160 并清除预览，T1-05）。
    /// </summary>
    public sealed class ParamPanel : TableLayoutPanel
    {
        const int EditorMinWidth = 98;
        public event Action Changed;
        public RulerDefinition Current { get; private set; }

        readonly TextBox _name = new TextBox();
        readonly TextBox _step = new TextBox();
        readonly TextBox _lw = new TextBox();
        readonly TextBox _rw = new TextBox();
        readonly TemplateTreePicker _tpl = new TemplateTreePicker { EmptyText = TemplateCatalog.ActiveStyleText };
        readonly ComboBox _ticks = SideCombo();
        readonly TextBox _tm = new TextBox();
        readonly TextBox _ltl = new TextBox();
        readonly TextBox _rtl = new TextBox();
        readonly ComboBox _labels = SideCombo();
        readonly TextBox _lm = new TextBox();
        readonly TextBox _dist = new TextBox();
        readonly ComboBox _dec = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly ListPicker _tstyle = new ListPicker();
        readonly List<Label> _sections = new List<Label>();
        readonly TextBox _th = new TextBox();
        readonly ComboBox _just = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly List<Control> _allEditors = new List<Control>();

        public IReadOnlyList<Control> AllEditors => _allEditors;

        List<TextStyleOption> _styleOptions = new List<TextStyleOption>();
        readonly Dictionary<string, string> _displayToStoredStyle = new Dictionary<string, string>(StringComparer.Ordinal);
        (string Display, string Stored) _styleAlias;
        bool _binding;
        bool _parseInvalid;
        public string InputIssue { get; private set; }

        /// <summary>新建草稿的文字样式：优先 3.2 表默认样式，目录中没有时取第一个可用样式，避免引用不存在的样式。</summary>
        public string DefaultTextStyleKey =>
            (_styleOptions.FirstOrDefault(o => o.StyleName == RulerDefinition.DefaultTextStyle) ?? _styleOptions.FirstOrDefault())?.StoredKey;
        public TemplateTreePicker TemplatePicker => _tpl;
        public ListPicker TextStyleCombo => _tstyle;
        public ComboBox TicksCombo => _ticks;
        public ComboBox LabelsCombo => _labels;
        public ComboBox JustificationCombo => _just;
        public TextBox NameBox => _name;
        public TextBox StepBox => _step;
        public TextBox LeftWidthBox => _lw;
        public TextBox RightWidthBox => _rw;
        public TextBox TickMultipleBox => _tm;
        public TextBox LeftTickLenBox => _ltl;
        public TextBox RightTickLenBox => _rtl;
        public TextBox LabelMultipleBox => _lm;
        public TextBox LabelDistanceBox => _dist;
        public ComboBox DecimalsCombo => _dec;
        public TextBox TextHeightBox => _th;
        public bool HasParseError => _parseInvalid;

        public ParamPanel(Func<List<string>> templateCatalogLoader = null, IEnumerable<TextStyleOption> textStyles = null)
        {
            ColumnCount = 2;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            int side = LogicalToDeviceUnits(6);
            Padding = new Padding(side, 0, side, 3);
            ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            _dec.Items.AddRange(new object[] { "0", "1", "2", "3" });
            foreach (TextJust j in Enum.GetValues(typeof(TextJust)))
                _just.Items.Add(JustText(j));

            AddSection("基本参数");
            AddRow("标尺名称", _name);
            AddRow("高程增量(m)", _step);
            AddRow("左侧标尺宽度(m)", _lw);
            AddRow("右侧标尺宽度(m)", _rw);
            AddRow("元素模板", _tpl);
            AddSection("刻度线");
            AddRow("添加刻度线", _ticks);
            AddRow("按高程增量倍数创建", _tm);
            AddRow("左侧刻度线长度(m)", _ltl);
            AddRow("右侧刻度线长度(m)", _rtl);
            AddSection("标注");
            AddRow("标注位置", _labels);
            AddRow("按高程增量倍数标注", _lm);
            AddRow("距标尺中线距离(m)", _dist);
            AddRow("小数位数", _dec);
            AddRow("文字样式", _tstyle);
            AddRow("文字高度(mm)", _th);
            AddRow("文字对齐点", _just);
            // 额外高度留在空白行，避免末行标签相对下拉框向下偏移。
            RowCount++;
            RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            if (templateCatalogLoader != null)
                _tpl.LoadCatalog(templateCatalogLoader);
            LoadTextStyles(textStyles);

            _labels.SelectedIndexChanged += (s, e) =>
            {
                if (_binding || Current == null) return;
                _binding = true;
                try { _just.SelectedIndex = (int)DefinitionValidator.DefaultJustFor((SideOption)_labels.SelectedIndex, (TextJust)_just.SelectedIndex); }
                finally { _binding = false; }
                PullAndNotify();
            };

            foreach (var tb in new[] { _name, _step, _lw, _rw, _tm, _ltl, _rtl, _lm, _dist, _th })
                tb.TextChanged += (s, e) => { if (!_binding && Current != null) PullAndNotify(); };
            _ticks.SelectedIndexChanged += (s, e) => { if (!_binding && Current != null) PullAndNotify(); };
            _dec.SelectedIndexChanged += (s, e) => { if (!_binding && Current != null) PullAndNotify(); };
            _just.SelectedIndexChanged += (s, e) => { if (!_binding && Current != null) PullAndNotify(); };
            _tstyle.SelectedIndexChanged += (s, e) => { if (!_binding && Current != null) PullAndNotify(); };
            _tpl.SelectedPathChanged += (s, e) => { if (!_binding && Current != null) PullAndNotify(); };
        }

        public void LoadTextStyles(IEnumerable<TextStyleOption> options)
        {
            _styleOptions = (options ?? new[] { new TextStyleOption { SourceKind = ResourceSourceKind.CurrentDgn, StyleName = RulerDefinition.DefaultTextStyle } }).ToList();
            var dupNames = new HashSet<string>(
                _styleOptions.GroupBy(o => o.StyleName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key),
                StringComparer.OrdinalIgnoreCase);
            _displayToStoredStyle.Clear();
            _tstyle.Items.Clear();
            foreach (var o in _styleOptions)
            {
                string disp = o.DisplayLabel(dupNames.Contains(o.StyleName));
                _displayToStoredStyle[disp] = o.StoredKey;
                _tstyle.Items.Add(disp);
            }
        }

        /// <summary>
        /// 不裁切任何输入框所需的最小宽度。标签宽度随界面字体变化，输入框有最小宽度，
        /// 宿主须按此值确定右栏宽度，否则输入框会越出右边界、右侧边框被裁掉。
        /// </summary>
        public int RequiredWidth
        {
            get
            {
                int labels = 0, editors = 0, headings = 0;
                foreach (Control c in Controls)
                {
                    int w = c.Margin.Horizontal + (c is Label ? c.PreferredSize.Width : c.MinimumSize.Width);
                    if (GetColumnSpan(c) > 1) headings = Math.Max(headings, w);
                    else if (GetColumn(c) == 0) labels = Math.Max(labels, w);
                    else editors = Math.Max(editors, w);
                }
                return Padding.Horizontal + Math.Max(headings, labels + editors);
            }
        }

        void AddSection(string title)
        {
            var heading = new Label { Text = title, AutoSize = true, ForeColor = Color.FromArgb(0, 73, 135),
                Margin = new Padding(2, _sections.Count == 0 ? 0 : 7, 0, 2) };
            _sections.Add(heading);
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(heading, 0, RowCount++);
            SetColumnSpan(heading, 2);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_sections == null || _sections.Count != 3) return;
            for (int i = 0; i < _sections.Count; i++)
            {
                var header = _sections[i];
                int top = header.Top + header.Height / 2;
                int bottom = i < 2 ? _sections[i + 1].Top - 3 : _just.Bottom + 4;
                if (bottom > top)
                    e.Graphics.DrawRectangle(SystemPens.ControlLight, 1, top, Math.Max(0, ClientSize.Width - 3), bottom - top);
            }
        }

        static ComboBox SideCombo()
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            c.Items.AddRange(new object[] { "无", "左侧", "右侧", "两侧" });
            return c;
        }

        public static string JustText(TextJust j) => new[] { "左上", "左中", "左下", "中上", "中中", "中下", "右上", "右中", "右下" }[(int)j];

        void AddRow(string label, Control c)
        {
            int row = RowCount++;
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var lbl = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 5, 3) };
            c.EnabledChanged += (s, e) => lbl.Enabled = c.Enabled;
            c.Dock = DockStyle.Fill;
            int minW = LogicalToDeviceUnits(EditorMinWidth);
            if (c.MinimumSize.Width < minW)
                c.MinimumSize = new Size(minW, c.MinimumSize.Height);
            c.Margin = new Padding(0, 2, 0, 2);
            _allEditors.Add(c);
            Controls.Add(lbl, 0, row);
            Controls.Add(c, 1, row);
        }

        public string NameText => _name.Text;

        public void Bind(RulerDefinition d, bool nameEditable, string overrideName = null)
        {
            if (d == null) { Clear(); return; }
            _binding = true;
            _parseInvalid = false;
            InputIssue = null;
            Enabled = true;
            Current = d;
            _name.Text = overrideName ?? d.Name ?? "";
            _name.Enabled = nameEditable;
            _step.Text = d.ElevationStep.ToString("R", CultureInfo.InvariantCulture);
            _lw.Text = d.LeftWidth.ToString("R", CultureInfo.InvariantCulture);
            _rw.Text = d.RightWidth.ToString("R", CultureInfo.InvariantCulture);
            _tpl.SelectedPath = d.ElementTemplate ?? "";
            _ticks.SelectedIndex = (int)d.Ticks;
            _tm.Text = d.TickMultiple.ToString(CultureInfo.InvariantCulture);
            _ltl.Text = d.LeftTickLength.ToString("R", CultureInfo.InvariantCulture);
            _rtl.Text = d.RightTickLength.ToString("R", CultureInfo.InvariantCulture);
            _labels.SelectedIndex = (int)d.Labels;
            _lm.Text = d.LabelMultiple.ToString(CultureInfo.InvariantCulture);
            _dist.Text = d.LabelDistance.ToString("R", CultureInfo.InvariantCulture);
            _dec.SelectedIndex = Math.Max(0, Math.Min(3, d.Decimals));

            var matchDisp = _displayToStoredStyle.FirstOrDefault(kv => string.Equals(kv.Value, d.TextStyle ?? "", StringComparison.OrdinalIgnoreCase)).Key;
            _styleAlias = default;
            if (matchDisp == null && TextStyleOption.ParseStoredKey(d.TextStyle).SourceFile.Length == 0)
            {
                // 定义只存短名时，参考或 DGNLib 中的同名样式同样可用；未改选时保留原引用。
                var other = _styleOptions.FirstOrDefault(o => string.Equals(o.StyleName, d.TextStyle, StringComparison.OrdinalIgnoreCase));
                matchDisp = _displayToStoredStyle.FirstOrDefault(kv => other != null && kv.Value == other.StoredKey).Key;
                if (matchDisp != null) _styleAlias = (matchDisp, d.TextStyle);
            }
            if (matchDisp == null)
            {
                matchDisp = (d.TextStyle ?? "") + "（未找到）";
                _displayToStoredStyle[matchDisp] = d.TextStyle ?? "";
                _tstyle.Items.Add(matchDisp);
            }
            _tstyle.SelectedItem = matchDisp;
            _th.Text = d.TextHeightMm.ToString("R", CultureInfo.InvariantCulture);
            _just.SelectedIndex = (int)d.Justification;
            _binding = false;
            ApplyGreyRules();
        }

        public void Clear()
        {
            _binding = true;
            Current = null;
            InputIssue = null;
            _parseInvalid = false;
            _name.Text = "";
            _binding = false;
            Enabled = false;
        }

        void PullAndNotify()
        {
            if (Current == null) return;
            var d = Current.Clone();
            bool bad = false;

            d.ElevationStep = ParseDouble(_step.Text, -1, ref bad);
            d.LeftWidth = ParseDouble(_lw.Text, -1, ref bad);
            d.RightWidth = ParseDouble(_rw.Text, -1, ref bad);
            d.ElementTemplate = _tpl.SelectedPath ?? "";
            d.Ticks = (SideOption)Math.Max(0, _ticks.SelectedIndex);
            ApplyGreyRules();
            if (_tm.Enabled) d.TickMultiple = ParsePositiveInt(_tm.Text, ref bad);
            if (_ltl.Enabled) d.LeftTickLength = ParseDouble(_ltl.Text, -1, ref bad);
            if (_rtl.Enabled) d.RightTickLength = ParseDouble(_rtl.Text, -1, ref bad);

            d.Labels = (SideOption)Math.Max(0, _labels.SelectedIndex);
            if (_lm.Enabled) d.LabelMultiple = ParsePositiveInt(_lm.Text, ref bad);
            if (_dist.Enabled) d.LabelDistance = ParseDouble(_dist.Text, -1, ref bad);
            if (_dec.Enabled && _dec.SelectedIndex >= 0) d.Decimals = _dec.SelectedIndex;
            if (_tstyle.Enabled)
                d.TextStyle = _styleAlias.Display != null && _styleAlias.Display == _tstyle.Text ? _styleAlias.Stored
                    : _displayToStoredStyle.TryGetValue(_tstyle.Text, out var stored) ? stored : _tstyle.Text.Trim();
            if (_th.Enabled) d.TextHeightMm = ParseDouble(_th.Text, -1, ref bad);
            if (_just.Enabled && _just.SelectedIndex >= 0) d.Justification = (TextJust)_just.SelectedIndex;

            var issue = DefinitionValidator.Validate(d).FirstOrDefault(x => x.Field != "标尺名称");
            _parseInvalid = bad || issue != null;
            InputIssue = issue == null ? null : issue.Code == "V-160" ? issue.Code : issue.Field + "：" + issue.Message;
            if (!_parseInvalid)
            {
                Current.ElevationStep = d.ElevationStep;
                Current.LeftWidth = d.LeftWidth;
                Current.RightWidth = d.RightWidth;
                Current.ElementTemplate = d.ElementTemplate;
                Current.Ticks = d.Ticks;
                Current.TickMultiple = d.TickMultiple;
                Current.LeftTickLength = d.LeftTickLength;
                Current.RightTickLength = d.RightTickLength;
                Current.Labels = d.Labels;
                Current.LabelMultiple = d.LabelMultiple;
                Current.LabelDistance = d.LabelDistance;
                Current.Decimals = d.Decimals;
                Current.TextStyle = d.TextStyle;
                Current.TextHeightMm = d.TextHeightMm;
                Current.Justification = d.Justification;
            }
            Changed?.Invoke();
        }

        static double ParseDouble(string s, double invalidSentinel, ref bool bad)
        {
            if (double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && !double.IsNaN(v) && !double.IsInfinity(v))
                return v;
            bad = true;
            return invalidSentinel;
        }

        static int ParsePositiveInt(string s, ref bool bad)
        {
            if (int.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= 1)
                return v;
            bad = true;
            return 0;
        }

        /// <summary>T1-10：刻度线与标注灰显联动，灰显时保留原参数值。</summary>
        void ApplyGreyRules()
        {
            var t = (SideOption)Math.Max(0, _ticks.SelectedIndex);
            var l = (SideOption)Math.Max(0, _labels.SelectedIndex);
            _tm.Enabled = t != SideOption.None;
            _ltl.Enabled = t == SideOption.Left || t == SideOption.Both;
            _rtl.Enabled = t == SideOption.Right || t == SideOption.Both;
            foreach (var c in new Control[] { _lm, _dist, _dec, _tstyle, _th, _just })
                c.Enabled = l != SideOption.None;
        }
    }

    public sealed class PreviewTypeface
    {
        public string Family;
        public string FontFile;

        public static string FindFontFile(string family, string searchPath)
        {
            if (string.IsNullOrWhiteSpace(family) || family.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return null;
            foreach (var entry in (searchPath ?? "").Split(';'))
            {
                string folder = entry.Trim().Trim('"');
                if (folder.Length == 0 || !Path.IsPathRooted(folder)) continue;
                foreach (var name in new[] { family, family.Replace(" ", "") }.Distinct())
                {
                    string file = Path.Combine(folder, name + ".ttf");
                    if (File.Exists(file)) return file;
                }
            }
            return null;
        }
        public FontStyle Style;
        public bool Overline;
        public string Warning;
        public Dictionary<char, PointF[][]> Strokes;
        public bool Outline;
    }

    /// <summary>
    /// 样式预览框（T1-05 / T1-05-B / T4-CP-08）：
    /// - 管理器正常模式 K = 1；Tool 4 构造参数调整对话框使用当前实例 K；
    /// - 整体外包范围（含外轮廓、块/线、刻度线、文字）在框内水平竖向居中、等比缩放；
    /// - 参数非法时立即清除预览，不保留旧图；极端参数启用渲染节流保护（TECH-21）。
    /// </summary>
    public sealed class PreviewBox : Panel, IMessageFilter
    {
        RulerDefinition _d;
        double _k = 1.0;
        string _styleKey;
        PreviewTypeface _face;
        PrivateFontCollection _privateFonts;

        FontFamily OpenFamily() => _privateFonts == null
            ? new FontFamily(_face.Family ?? Font.Name)
            : new FontFamily(_face.Family, _privateFonts);
        List<Member> _members;
        GraphicsPath _labels;
        double _left, _right, _top, _bottom;

        void ClearGeometry()
        {
            _labels?.Dispose();
            _labels = null;
            _members = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ClearGeometry();
                _privateFonts?.Dispose();
                _privateFonts = null;
            }
            base.Dispose(disposing);
        }
        public Func<string, PreviewTypeface> ResolveTypeface { get; set; }
        public Action<string> ReportStyleIssue { get; set; }
        public double Zoom { get; private set; } = 1;
        PointF _offset;
        bool _panning;
        Point _panStart;
        PointF _panOrigin;
        public bool HasValidPreview => _d != null;
        public double PreviewK => _k;
        public string TypefaceDescription { get; private set; }

        public PreviewBox()
        {
            DoubleBuffered = true;
            BorderStyle = BorderStyle.FixedSingle;
            BackColor = Color.White;
            Resize += (s, e) =>
            {
                _offset = PointF.Empty;
                Invalidate();
            };
            AccessibleName = "标尺预览（滚轮缩放，右键复位）";
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Application.AddMessageFilter(this);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            Application.RemoveMessageFilter(this);
            base.OnHandleDestroyed(e);
        }

        bool IMessageFilter.PreFilterMessage(ref Message m)
        {
            if (m.Msg != 0x020A || !Visible || !Enabled || !IsHandleCreated) return false;
            var form = FindForm();
            if (form == null || !form.ContainsFocus || Control.FromChildHandle(m.HWnd)?.FindForm() != form) return false;
            var point = PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
            if (!ClientRectangle.Contains(point)) return false;
            ZoomAt(point, unchecked((short)(m.WParam.ToInt64() >> 16)));
            return true;
        }

        public void ZoomAt(Point cursor, int delta)
        {
            double next = Math.Max(0.1, Math.Min(32, Zoom * Math.Pow(1.2, delta / 120.0)));
            float ratio = (float)(next / Zoom);
            float x = cursor.X - ClientSize.Width / 2f, y = cursor.Y - ClientSize.Height / 2f;
            _offset = new PointF(x + (_offset.X - x) * ratio, y + (_offset.Y - y) * ratio);
            Zoom = next;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            ZoomAt(e.Location, e.Delta);
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Middle)
            {
                _panning = true;
                _panStart = e.Location;
                _panOrigin = _offset;
                Cursor = Cursors.SizeAll;
                return;
            }
            if (e.Button == MouseButtons.Right)
            {
                Zoom = 1;
                _offset = PointF.Empty;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_panning)
            {
                _offset = new PointF(_panOrigin.X + (e.X - _panStart.X), _panOrigin.Y + (e.Y - _panStart.Y));
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Middle && _panning)
            {
                _panning = false;
                Cursor = Cursors.Default;
            }
            base.OnMouseUp(e);
        }

        public void Show(RulerDefinition d, double k = 1.0, bool hasParseError = false)
        {
            ClearGeometry();
            TypefaceDescription = "";
            _k = k > 0 && !double.IsInfinity(k) ? k : 1.0;
            if (d == null || hasParseError)
            {
                _d = null;
                Invalidate();
                return;
            }
            var check = d.Clone();
            if (string.IsNullOrEmpty(check.Name)) check.Name = "preview";
            _d = DefinitionValidator.Validate(check).Count == 0 ? check : null;
            if (_d != null && _d.Labels != SideOption.None && (_face == null || _styleKey != _d.TextStyle))
            {
                _styleKey = _d.TextStyle;
                _privateFonts?.Dispose();
                _privateFonts = null;
                try
                {
                    _face = ResolveTypeface?.Invoke(_styleKey) ?? new PreviewTypeface { Family = Font.Name };
                    if (_face.FontFile != null)
                    {
                        _privateFonts = new PrivateFontCollection();
                        _privateFonts.AddFontFile(_face.FontFile);
                    }
                    if (_face.Strokes == null)
                    {
                        using (var family = OpenFamily())
                        using (var test = new Font(family, 12, _face.Style, GraphicsUnit.Pixel))
                            _face.Family = test.Name;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                    ex is IOException || ex is UnauthorizedAccessException ||
                    ex is System.Runtime.InteropServices.ExternalException)
                {
                    _privateFonts?.Dispose();
                    _privateFonts = null;
                    _face = new PreviewTypeface { Family = Font.Name, Style = Font.Style,
                        Warning = $"文字样式“{_styleKey}”仅作近似预览：{ex.Message}" };
                }
                if (!string.IsNullOrEmpty(_face.Warning)) ReportStyleIssue?.Invoke(_face.Warning);
            }
            if (_d != null && _d.Labels != SideOption.None)
                TypefaceDescription = _face.Warning ?? $"预览：{_face.Family} · {_styleKey}";
            Invalidate();
        }

        static void AddNativeText(GraphicsPath path, string text, PreviewTypeface face)
        {
            var zero = face.Strokes['0'].SelectMany(p => p).ToArray();
            float height = zero.Max(p => p.Y) - zero.Min(p => p.Y);
            if (!(height > 0)) throw new InvalidOperationException("字体数字高度无效");
            float scale = 100 / height, cursor = 0;
            foreach (var c in text)
            {
                var lines = face.Strokes[c];
                float min = lines.Min(line => line.Min(p => p.X));
                float max = lines.Max(line => line.Max(p => p.X));
                foreach (var line in lines)
                {
                    path.StartFigure();
                    path.AddLines(line.Select(p => new PointF(cursor + (p.X - min) * scale, p.Y * scale)).ToArray());
                    if (face.Outline) path.CloseFigure();
                }
                cursor += (max - min) * scale + 14;
            }
            if (!face.Outline)
            {
                using (var pen = new Pen(Color.Black, face.Style.HasFlag(FontStyle.Bold) ? 8 : 5)
                    { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    path.Widen(pen);
            }
            if (face.Style.HasFlag(FontStyle.Italic))
                using (var shear = new Matrix(1, 0, -0.2f, 1, 0, 0)) path.Transform(shear);
            if (face.Style.HasFlag(FontStyle.Underline))
                path.AddRectangle(new RectangleF(0, path.GetBounds().Bottom + 4, cursor - 14, 3));
        }

        void BuildGeometry(double len)
        {
            var members = RulerGeometry.Build(_d, new RulerPlacement { CMin = 0, CMax = len, C0 = 0, E0 = 0, K = _k });
            var labels = _labels = new GraphicsPath(FillMode.Winding);
            var native = _face?.Strokes;
            if (native != null && (!native.ContainsKey('0') ||
                members.Any(m => m.Text != null && m.Text.Any(c => !native.ContainsKey(c)))))
            {
                native = null;
                ReportStyleIssue?.Invoke($"“{_face.Family}”缺少标注字形，使用系统字体近似预览。");
            }
            using (var family = _face == null || _face.Strokes != null ? new FontFamily(Font.Name) : OpenFamily())
            using (var format = StringFormat.GenericTypographic)
            {
                double left = 0, right = 0, top = -len, bottom = 0;
                foreach (var m in members)
                {
                    if (m.Text == null)
                    {
                        left = Math.Min(left, Math.Min(m.V0, m.V1));
                        right = Math.Max(right, Math.Max(m.V0, m.V1));
                        continue;
                    }
                    using (var glyphs = new GraphicsPath())
                    {
                        if (native != null) AddNativeText(glyphs, m.Text, _face);
                        else glyphs.AddString(m.Text, family, (int)_face.Style, 100, PointF.Empty, format);
                        var box = glyphs.GetBounds();
                        if (_face.Overline) glyphs.AddRectangle(new RectangleF(box.Left, box.Top - 5, box.Width, 3));
                        box = glyphs.GetBounds();
                        float unit = (float)(_d.TextHeightMm / 1000 / 100);
                        float x = (float)m.V0 - unit * (box.Left + box.Width * ((int)m.Just / 3) / 2f);
                        float y = (float)-m.C0 - unit * (box.Top + box.Height * ((int)m.Just % 3) / 2f);
                        using (var place = new Matrix(unit, 0, 0, unit, x, y)) glyphs.Transform(place);
                        labels.AddPath(glyphs, false);
                    }
                }
                if (labels.PointCount > 0)
                {
                    var box = labels.GetBounds();
                    left = Math.Min(left, box.Left);
                    right = Math.Max(right, box.Right);
                    top = Math.Min(top, box.Top);
                    bottom = Math.Max(bottom, box.Bottom);
                }
                _left = left;
                _right = right;
                _top = top;
                _bottom = bottom;
                _members = members;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_d == null || Width <= 20 || Height <= 20) return;
            double len = _d.ElevationStep * 4.0 * _k;
            if (!(len > 1e-9) || double.IsInfinity(len)) return;
            if (_members == null)
            {
                try { BuildGeometry(len); }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is System.Runtime.InteropServices.ExternalException)
                {
                    ClearGeometry();
                    _d = null;
                    ReportStyleIssue?.Invoke($"预览绘制失败（{_styleKey}）：{ex.Message}");
                    return;
                }
            }
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Color.FromArgb(31, 58, 86), 1.2f))
            using (var fillBrush = new SolidBrush(Color.FromArgb(93, 155, 209)))
            using (var textBrush = new SolidBrush(Color.FromArgb(20, 20, 20)))
            {
                double s = Zoom * Math.Min((ClientSize.Width - 16) / (_right - _left), (ClientSize.Height - 16) / (_bottom - _top));
                if (!(s > 0) || s > float.MaxValue) return;
                float ox = (float)((ClientSize.Width - (_right + _left) * s) / 2 + _offset.X);
                float oy = (float)((ClientSize.Height - (_top + _bottom) * s) / 2 + _offset.Y);
                PointF Pt(double c, double v) => new PointF(ox + (float)(v * s), oy - (float)(c * s));
                foreach (var m in _members)
                {
                    switch (m.Role)
                    {
                        case MemberRole.LeftLabel:
                        case MemberRole.RightLabel:
                            break;
                        case MemberRole.LeftTick:
                        case MemberRole.RightTick:
                            g.DrawLine(pen, Pt(m.C0, m.V0), Pt(m.C0, m.V1));
                            break;
                        case MemberRole.Center:
                        case MemberRole.LeftLine:
                        case MemberRole.RightLine:
                        case MemberRole.MidLine:
                            g.DrawLine(pen, Pt(m.C0, m.V0), Pt(m.C1, m.V1));
                            break;
                        default:
                            var p0 = Pt(m.C1, m.V0);
                            var p1 = Pt(m.C0, m.V1);
                            var rect = RectangleF.FromLTRB(Math.Min(p0.X, p1.X), Math.Min(p0.Y, p1.Y), Math.Max(p0.X, p1.X), Math.Max(p0.Y, p1.Y));
                            if (m.Filled) g.FillRectangle(fillBrush, rect);
                            g.DrawRectangle(pen, rect.X, rect.Y, Math.Max(0.5f, rect.Width), Math.Max(0.5f, rect.Height));
                            break;
                    }
                }
                if (_labels.PointCount > 0)
                {
                    var state = g.Save();
                    try
                    {
                        g.TranslateTransform(ox, oy);
                        g.ScaleTransform((float)s, (float)s);
                        g.FillPath(textBrush, _labels);
                    }
                    finally { g.Restore(state); }
                }
            }
        }
    }
}
