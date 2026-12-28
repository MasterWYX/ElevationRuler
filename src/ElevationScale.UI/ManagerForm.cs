using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Xml.Linq;
using ElevationScale.Core;
using ElevationScale.Core.Library;

namespace ElevationScale.UI
{
    /// <summary>
    /// Tool 1 高程标尺管理器 &amp; Tool 4 构造参数调整对话框（T1-01～T1-16 / T4-CP-08）：
    /// - 左栏（搜索框 + 三级结构树 + 居中预览 + 左下导入/导出）| 可拖拽分栏条（记忆宽度）| 右栏（参数面板 + 右下新建/保存）
    /// - 支持 Ctrl 多选、Shift 当前可见节点连选（多选仅允许删除，参数/预览/导出不可用）
    /// - 支持 4 种三级重命名入口：右键重命名、左键双击、左键长按不拖动、单击后改右侧标尺名称
    /// - 支持从 XML 文件导入与从当前 DGN 及参考导入（T1-IE-05）
    /// </summary>
    public sealed class ManagerForm : Form
    {
        public enum Mode { Normal, ConstructAdjust }

        readonly Mode _mode;
        readonly DefinitionLibrary _lib;
        readonly ManagerModel _m;
        readonly string _dgnKey;
        readonly double _previewK;
        readonly Action<string> _statusSink;
        readonly Action<string> _messageSink;
        readonly Func<List<RulerDefinition>> _dgnSnapshotProvider;
        readonly Func<string, bool> _templateExists;
        readonly Func<string, bool> _textStyleExists;
        readonly Func<string, string> _applyLibraryPath;

        readonly SplitContainer _split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
        Panel _leftPanel;
        Panel _rightPanel;
        FlowLayoutPanel _bottomLeft;
        FlowLayoutPanel _bottomRight;
        const string SearchPrompt = "搜索高程标尺名称";
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, string text);
        readonly TextBox _search = new TextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, AccessibleName = SearchPrompt };
        readonly Label _notice = new Label { Dock = DockStyle.Bottom, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        readonly TreeView _tree = new TreeView
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            HideSelection = false,
            Scrollable = true,
            LabelEdit = true,
            ShowLines = true,
            ShowPlusMinus = true,
            ShowRootLines = true,
        };
        readonly Label _emptyLabel = new Label { Text = "无匹配的高程标尺", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false };
        readonly PreviewBox _preview = new PreviewBox { Dock = DockStyle.Bottom };
        readonly ParamPanel _params;
        readonly Button _action = new Button { Text = "新建", AutoSize = true };
        readonly Button _import = new Button { Text = "导入", AutoSize = true };
        readonly Button _export = new Button { Text = "导出", AutoSize = true };
        readonly GearButton _libraryPathButton = new GearButton { AccessibleName = "高程标尺库文件存储路径" };
        readonly ToolTip _toolTip = new ToolTip();
        string _selectedLibraryPath;

        readonly HashSet<string> _multiIds = new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<int, string> _draftNames = new Dictionary<int, string>();
        string _anchorId;
        HashSet<string> _expandedBeforeSearch;
        string _filteredSelection;
        readonly Timer _longPressTimer = new Timer { Interval = 550 };
        TreeNode _longPressCandidate;
        Point _mouseDownPt;

        public RulerDefinition EditedDefinition { get; private set; }
        public ManagerModel Model => _m;
        public TreeView StructureTree => _tree;
        public TextBox SearchBox => _search;
        public ParamPanel Parameters => _params;
        public PreviewBox Preview => _preview;
        public Button ActionButton => _action;
        public Button ImportButton => _import;
        public Button ExportButton => _export;
        public bool HasNoSearchMatch { get; private set; }
        public SplitContainer Splitter => _split;
        public IReadOnlyCollection<string> MultiSelectedIds => _multiIds;

        /// <summary>T1-17 / TECH-23：本次已切换到的定义库路径；非空时管理器随即关闭，由宿主按新库重新打开。</summary>
        public string AppliedLibraryPath { get; private set; }

        /// <summary>测试钩子：可接管删除确认、关闭保存提示、导入前未保存提示，避免无头单测阻塞弹窗。</summary>
        public Func<int, bool> ConfirmDeletePrompt { get; set; }
        public Func<DialogResult> UnsavedClosePrompt { get; set; }
        public Func<DialogResult> UnsavedImportPrompt { get; set; }
        public Func<DialogResult> UnsavedExportPrompt { get; set; }

        public ManagerForm(
            DefinitionLibrary lib,
            Mode mode = Mode.Normal,
            RulerDefinition adjust = null,
            string adjustName = null,
            double adjustInstanceK = 1.0,
            string dgnKey = "default",
            Func<List<string>> templateCatalogLoader = null,
            IEnumerable<TextStyleOption> textStyles = null,
            Func<List<RulerDefinition>> dgnSnapshotProvider = null,
            Func<string, bool> templateExists = null,
            Func<string, bool> textStyleExists = null,
            Action<string> statusSink = null,
            Action<string> messageSink = null,
            Func<string, PreviewTypeface> resolveTypeface = null,
            Func<string, string> applyLibraryPath = null)
        {
            _lib = lib ?? throw new ArgumentNullException(nameof(lib));
            _applyLibraryPath = applyLibraryPath;
            _mode = mode;
            _m = new ManagerModel(lib);
            _dgnKey = dgnKey ?? "default";
            _previewK = mode == Mode.ConstructAdjust && adjustInstanceK > 0 ? adjustInstanceK : 1.0;
            _dgnSnapshotProvider = dgnSnapshotProvider;
            _templateExists = templateExists;
            _textStyleExists = textStyleExists;
            _statusSink = statusSink;
            _messageSink = messageSink;
            _selectedLibraryPath = _lib.Path ?? "";

            Text = mode == Mode.ConstructAdjust
                ? "标尺构造参数调整"
                : "高程标尺管理器" + (_m.ReadOnly ? "（只读）" : "");
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            SizeGripStyle = SizeGripStyle.Hide;
            ShowInTaskbar = false;
            ClientSize = new Size(LogicalToDeviceUnits(434), LogicalToDeviceUnits(520));

            _params = new ParamPanel(templateCatalogLoader, textStyles) { Dock = DockStyle.Fill, AutoScroll = false };
            _preview.Dock = DockStyle.Fill;
            _preview.Margin = Padding.Empty;
            _preview.ResolveTypeface = resolveTypeface;
            _preview.ReportStyleIssue = ReportStatus;
            _notice.Height = Font.Height + LogicalToDeviceUnits(5);
            _notice.Padding = new Padding(6, 0, 6, 0);
            _notice.ForeColor = Color.Firebrick;
            _notice.Visible = false;

            TreeHighlight.Attach(_tree, n => n.Tag is RulerDefinition d && _multiIds.Count > 1 && _multiIds.Contains(d.DefinitionId));
            if (mode == Mode.Normal && _params.DefaultTextStyleKey != null)
                foreach (var draft in _m.Secondary.Values) draft.TextStyle = _params.DefaultTextStyleKey;

            var leftTreeHost = new Panel { Dock = DockStyle.Fill };
            leftTreeHost.Controls.Add(_tree);
            leftTreeHost.Controls.Add(_emptyLabel);

            int btnW = LogicalToDeviceUnits(66);
            int btnGap = LogicalToDeviceUnits(6);
            int gearGap = LogicalToDeviceUnits(4);
            int gearW = LogicalToDeviceUnits(24);
            foreach (var b in new[] { _import, _export, _action }) b.Width = btnW;
            _import.Margin = new Padding(0, 0, btnGap, 0);
            _export.Margin = new Padding(0, 0, gearGap, 0);
            _libraryPathButton.Size = new Size(gearW, _export.Height);
            _libraryPathButton.Margin = Padding.Empty;
            _toolTip.SetToolTip(_libraryPathButton, "高程标尺库文件存储路径");

            _bottomLeft = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = false,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(0, LogicalToDeviceUnits(6), 0, 0),
                Margin = Padding.Empty,
                WrapContents = false,
            };
            _bottomLeft.Controls.Add(_import);
            _bottomLeft.Controls.Add(_export);
            _bottomLeft.Controls.Add(_libraryPathButton);

            var searchBar = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(LogicalToDeviceUnits(4), LogicalToDeviceUnits(3), LogicalToDeviceUnits(2), LogicalToDeviceUnits(2)),
                Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(4)),
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = SystemColors.Window,
            };
            var searchRow = new Panel { Dock = DockStyle.Fill };
            var clear = new Button
            {
                Text = "×",
                Dock = DockStyle.Right,
                Width = _search.PreferredHeight + LogicalToDeviceUnits(4),
                AccessibleName = "清除搜索",
                FlatStyle = FlatStyle.Flat,
                Visible = false,
            };
            clear.FlatAppearance.BorderSize = 0;
            clear.Click += (s, e) => { _search.Clear(); _search.Focus(); };
            _search.HandleCreated += (s, e) => SendMessage(_search.Handle, 0x1501, (IntPtr)1, SearchPrompt);
            _search.TextChanged += (s, e) => clear.Visible = _search.TextLength > 0;
            _search.EnabledChanged += (s, e) => searchBar.BackColor = _search.Enabled ? SystemColors.Window : SystemColors.Control;
            _search.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Escape || _search.TextLength == 0) return;
                _search.Clear();
                e.SuppressKeyPress = true;
            };
            searchRow.Controls.Add(_search);
            searchRow.Controls.Add(clear);
            searchBar.Controls.Add(searchRow);

            var treePanel = new Panel
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = SystemColors.Window,
                Padding = new Padding(1),
                Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(6)),
            };
            _tree.EnabledChanged += (s, e) => treePanel.BackColor = _tree.Enabled ? SystemColors.Window : SystemColors.Control;
            treePanel.Controls.Add(leftTreeHost);

            int searchRowH = _search.PreferredHeight + LogicalToDeviceUnits(8) + searchBar.Margin.Vertical;
            int previewRowH = LogicalToDeviceUnits(195);
            var leftMain = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 3,
                ColumnCount = 1,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
            };
            leftMain.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            leftMain.RowStyles.Add(new RowStyle(SizeType.Absolute, searchRowH));
            leftMain.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            leftMain.RowStyles.Add(new RowStyle(SizeType.Absolute, previewRowH));
            leftMain.Controls.Add(searchBar, 0, 0);
            leftMain.Controls.Add(treePanel, 0, 1);
            leftMain.Controls.Add(_preview, 0, 2);

            int padOuter = LogicalToDeviceUnits(6);
            int padInner = LogicalToDeviceUnits(2);
            int padVert = LogicalToDeviceUnits(6);
            _split.SplitterWidth = LogicalToDeviceUnits(4);

            _leftPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(padOuter, padVert, padInner, padVert) };
            _leftPanel.Controls.Add(leftMain);
            _leftPanel.Controls.Add(_bottomLeft);
            _split.Panel1.Controls.Add(_leftPanel);

            _bottomRight = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = false,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, LogicalToDeviceUnits(6), 0, 0),
                Margin = Padding.Empty,
                WrapContents = false,
            };
            _action.Margin = Padding.Empty;
            if (mode == Mode.ConstructAdjust)
            {
                var cancel = new Button { Text = "取消", AutoSize = true, Width = btnW, Margin = new Padding(btnGap, 0, 0, 0), DialogResult = DialogResult.Cancel };
                _bottomRight.Controls.Add(cancel);
                CancelButton = cancel;
            }
            else
            {
                var close = new Button { Text = "关闭", AutoSize = true, Width = btnW, Margin = new Padding(btnGap, 0, 0, 0) };
                close.Click += (s, e) => Close();
                _bottomRight.Controls.Add(close);
            }
            _bottomRight.Controls.Add(_action);

            _rightPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(padInner, padVert, padOuter, padVert) };
            _rightPanel.Controls.Add(_params);
            _rightPanel.Controls.Add(_bottomRight);
            _split.Panel2.Controls.Add(_rightPanel);
            Controls.Add(_split);
            Controls.Add(_notice);

            Load += (s, e) => FitAndLockLayout();
            DpiChanged += (s, e) => BeginInvoke((Action)FitAndLockLayout);
            _split.SplitterMoved += (s, e) =>
            {
                if (IsHandleCreated)
                    SessionMemory.Instance.Set(_dgnKey, "t1", "split", _split.SplitterDistance);
            };

            _ = _tree.Handle;
            WireEvents();
            Rebuild(expandAll: true);

            if (mode == Mode.ConstructAdjust)
            {
                _tree.Enabled = false;
                _search.Enabled = false;
                _import.Visible = false;
                _export.Visible = false;
                _libraryPathButton.Visible = false;
                EditedDefinition = (adjust ?? new RulerDefinition()).Clone();
                EditedDefinition.Name = adjustName ?? EditedDefinition.Name;
                _params.Bind(EditedDefinition, nameEditable: false, overrideName: EditedDefinition.Name);
                RefreshPreview();
                _action.Text = "确定";
                _action.Enabled = true;
            }
            else
            {
                _import.Enabled = !_m.ReadOnly;
                if (_tree.Nodes.Count > 0 && _tree.Nodes[0].Nodes.Count > 0)
                    _tree.SelectedNode = _tree.Nodes[0].Nodes[0];
                ShowSelectedNode();
            }
        }

        void FitAndLockLayout()
        {
            if (IsDisposed) return;
            MinimumSize = Size.Empty;
            MaximumSize = Size.Empty;

            int btnH = Math.Max(_import.PreferredSize.Height, _action.PreferredSize.Height);
            _libraryPathButton.Size = new Size(LogicalToDeviceUnits(24), btnH);
            int bottomBarH = btnH + LogicalToDeviceUnits(8);
            _bottomLeft.Height = bottomBarH;
            _bottomRight.Height = bottomBarH;

            int leftContentW = _import.Width + _import.Margin.Horizontal
                + _export.Width + _export.Margin.Horizontal
                + _libraryPathButton.Width + _libraryPathButton.Margin.Horizontal;
            int fixedLeftW = _leftPanel.Padding.Horizontal + leftContentW;
            // 右栏宽度取决于标签文字宽度（随界面字体变化），不能写死。
            int rightColW = Math.Max(LogicalToDeviceUnits(242), _rightPanel.Padding.Horizontal + _params.RequiredWidth);
            int targetClientW = fixedLeftW + _split.SplitterWidth + rightColW;

            _params.AutoScroll = false;
            _params.AutoScrollMinSize = Size.Empty;
            ClientSize = new Size(targetClientW, ClientSize.Height);
            _split.IsSplitterFixed = true;
            _split.Panel1MinSize = fixedLeftW;
            _split.Panel2MinSize = LogicalToDeviceUnits(200);
            _split.SplitterDistance = fixedLeftW;
            PerformLayout();
            _split.Panel2.PerformLayout();
            _rightPanel.PerformLayout();
            _params.PerformLayout();

            int paramContentH = Math.Max(
                _params.JustificationCombo.Bottom + LogicalToDeviceUnits(5),
                _params.GetPreferredSize(new Size(_params.Width, 0)).Height);
            int targetClientH = _rightPanel.Padding.Vertical + bottomBarH + paramContentH
                + (_notice.Visible ? _notice.Height : 0);

            int chromeH = Height - ClientSize.Height;
            int maxOuterH = Screen.FromControl(this).WorkingArea.Height;
            if (targetClientH + chromeH > maxOuterH)
            {
                targetClientH = Math.Max(LogicalToDeviceUnits(360), maxOuterH - chromeH);
                // 滚动条占用右栏宽度，须另外留出。表格内的控件不参与自动滚动范围计算，须显式给出内容高度。
                targetClientW += SystemInformation.VerticalScrollBarWidth;
                _params.AutoScroll = true;
                _params.AutoScrollMinSize = new Size(0, paramContentH);
            }

            ClientSize = new Size(targetClientW, targetClientH);
            _split.SplitterDistance = fixedLeftW;
            PerformLayout();

            MinimumSize = Size;
            MaximumSize = Size;
        }

        void WireEvents()
        {
            _search.TextChanged += (s, e) => Rebuild();
            _tree.AfterSelect += (s, e) =>
            {
                if (e.Node.Tag is int) _multiIds.Clear();
                ShowSelectedNode();
            };
            _tree.NodeMouseDoubleClick += OnNodeDoubleClick;
            _tree.MouseDown += OnTreeMouseDown;
            _tree.MouseMove += OnTreeMouseMove;
            _tree.MouseUp += (s, e) => _longPressTimer.Stop();
            _longPressTimer.Tick += (s, e) =>
            {
                _longPressTimer.Stop();
                if (_longPressCandidate?.Tag is RulerDefinition && !_m.ReadOnly && _mode == Mode.Normal && _multiIds.Count <= 1)
                    _longPressCandidate.BeginEdit();
            };
            _tree.BeforeLabelEdit += (s, e) =>
                e.CancelEdit = !(e.Node?.Tag is RulerDefinition) || _m.ReadOnly || _mode == Mode.ConstructAdjust || _multiIds.Count > 1;
            _tree.AfterLabelEdit += OnAfterLabelEdit;
            _tree.NodeMouseClick += OnNodeMouseClick;
            _tree.KeyDown += OnTreeKeyDown;
            _params.Changed += OnParamsChanged;
            _action.Click += (s, e) => ExecutePrimaryAction();
            _export.Click += (s, e) => ExportInteractive();
            _import.Click += (s, e) => ShowImportMenu();
            _libraryPathButton.Click += (s, e) => ShowLibraryPathDialog();
            FormClosing += OnFormClosing;
        }

        void ShowLibraryPathDialog()
        {
            using (var dlg = new Form())
            {
                dlg.Text = "高程标尺库文件存储路径";
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MinimizeBox = false;
                dlg.MaximizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.ClientSize = new Size(LogicalToDeviceUnits(620), LogicalToDeviceUnits(88));

                var row = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    ColumnCount = 3,
                    RowCount = 1,
                    Padding = new Padding(8, 8, 8, 0)
                };
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(42)));

                var label = new Label
                {
                    Text = "库文件路径",
                    AutoSize = true,
                    Anchor = AnchorStyles.Left,
                    ForeColor = SystemColors.GrayText,
                    Margin = new Padding(0, 5, 8, 0)
                };
                var pathBox = new TextBox
                {
                    ReadOnly = true,
                    Dock = DockStyle.Fill,
                    Text = _selectedLibraryPath ?? "",
                    BackColor = SystemColors.ControlLightLight
                };
                pathBox.ContextMenuStrip = new ContextMenuStrip();
                pathBox.ContextMenuStrip.Items.Add("复制", null, (s, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(pathBox.Text)) Clipboard.SetText(pathBox.Text);
                });
                var pick = new Button
                {
                    Text = "...",
                    Width = LogicalToDeviceUnits(36),
                    Height = pathBox.Height,
                    Anchor = AnchorStyles.Left
                };
                pick.Click += (s, e) =>
                {
                    using (var fd = new OpenFileDialog { Filter = "XML 定义库|*.xml", FileName = "ElevationScaleLibrary.xml", CheckFileExists = true })
                    {
                        if (!string.IsNullOrWhiteSpace(pathBox.Text))
                        {
                            try
                            {
                                fd.InitialDirectory = System.IO.Path.GetDirectoryName(pathBox.Text);
                                fd.FileName = System.IO.Path.GetFileName(pathBox.Text);
                            }
                            catch (Exception) { }
                        }
                        if (fd.ShowDialog(dlg) == DialogResult.OK)
                            pathBox.Text = fd.FileName;
                    }
                };
                row.Controls.Add(label, 0, 0);
                row.Controls.Add(pathBox, 1, 0);
                row.Controls.Add(pick, 2, 0);

                var footer = new FlowLayoutPanel
                {
                    Dock = DockStyle.Bottom,
                    AutoSize = true,
                    FlowDirection = FlowDirection.RightToLeft,
                    Padding = new Padding(8)
                };
                var ok = new Button { Text = "确定", Width = LogicalToDeviceUnits(84), DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "取消", Width = LogicalToDeviceUnits(84), DialogResult = DialogResult.Cancel };
                footer.Controls.Add(cancel);
                footer.Controls.Add(ok);

                dlg.Controls.Add(row);
                dlg.Controls.Add(footer);
                dlg.AcceptButton = ok;
                dlg.CancelButton = cancel;

                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                TryApplyLibraryPath(pathBox.Text);
            }
        }

        /// <summary>
        /// T1-17 / TECH-23：采用所选定义库。文件缺失（V-60）或结构损坏（V-64）不采用；
        /// 有未保存修改时先按关闭管理器的规则处理；生效后关闭管理器，由宿主按新库重新打开。
        /// </summary>
        public bool TryApplyLibraryPath(string path)
        {
            var next = (path ?? "").Trim();
            if (string.IsNullOrWhiteSpace(next)) { ReportStatus("定义库路径为空"); return false; }
            if (SamePath(next, _lib.Path)) { ReportStatus("所选文件即当前定义库，未作更改"); return false; }
            var nextLib = DefinitionLibrary.Open(next);
            if (nextLib.State == LibraryState.Missing) { ReportStatus("V-60"); return false; }
            if (nextLib.State == LibraryState.Corrupt) { ReportStatus("V-64"); return false; }
            if (_applyLibraryPath == null) { ReportStatus("当前环境不支持切换定义库，路径未更改"); return false; }
            if (!ResolveUnsavedBeforeLeaving()) return false;

            var error = _applyLibraryPath(next);
            if (error != null) { ReportStatus(error); return false; }
            _selectedLibraryPath = next;
            AppliedLibraryPath = next;
            Close();
            return true;
        }

        static bool SamePath(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            try { return string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
        }

        public void Rebuild(bool expandAll = false)
        {
            string query = (_search.Text ?? "").Trim();
            if (query.Length > 0 && _expandedBeforeSearch == null && _tree.Nodes.Count > 0)
            {
                _expandedBeforeSearch = new HashSet<string>(
                    Flatten(_tree.Nodes[0]).Where(n => n.IsExpanded && !string.IsNullOrEmpty(n.Name)).Select(n => n.Name),
                    StringComparer.Ordinal);
            }
            var prevExpanded = _tree.Nodes.Count > 0
                ? new HashSet<string>(Flatten(_tree.Nodes[0]).Where(n => n.IsExpanded && !string.IsNullOrEmpty(n.Name)).Select(n => n.Name), StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);

            string currentSelectedName = _tree.SelectedNode?.Name;
            if (string.IsNullOrEmpty(currentSelectedName) || currentSelectedName == "empty")
                currentSelectedName = _filteredSelection;
            _filteredSelection = null;
            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            var root = _tree.Nodes.Add("root", "高程标尺定义");
            var vis = _m.Filter(query);
            foreach (var kv in vis)
            {
                var cat = root.Nodes.Add("cat" + kv.Key, DefinitionLibrary.CategoryNames[kv.Key - 1]);
                cat.Tag = kv.Key;
                foreach (var d in kv.Value)
                {
                    var dn = cat.Nodes.Add(d.DefinitionId, (_m.Dirty.Contains(d.DefinitionId) ? "*" : "") + d.Name);
                    dn.Tag = d;
                }
                if (expandAll || query.Length > 0 || prevExpanded.Contains(cat.Name))
                    cat.Expand();
            }
            bool noMatch = query.Length > 0 && vis.Values.Sum(v => v.Count) == 0;
            HasNoSearchMatch = noMatch;
            if (noMatch)
                root.Nodes.Add("empty", "无匹配的高程标尺");
            root.Expand();
            if (query.Length == 0 && _expandedBeforeSearch != null)
            {
                foreach (TreeNode cat in root.Nodes)
                    if (_expandedBeforeSearch.Contains(cat.Name)) cat.Expand(); else cat.Collapse();
                _expandedBeforeSearch = null;
            }
            UpdateMultiHighlight();
            _tree.EndUpdate();

            if (!string.IsNullOrEmpty(currentSelectedName))
            {
                var found = _tree.Nodes.Find(currentSelectedName, true);
                if (found.Length > 0) _tree.SelectedNode = found[0];
                else if (_mode == Mode.Normal)
                {
                    if (query.Length > 0) _filteredSelection = currentSelectedName;
                    ShowSelectedNode();
                }
            }
        }

        static IEnumerable<TreeNode> Flatten(TreeNode n) =>
            new[] { n }.Concat(n.Nodes.Cast<TreeNode>().SelectMany(Flatten));

        public List<RulerDefinition> VisibleLevel3Definitions()
        {
            if (_tree.Nodes.Count == 0 || !_tree.Nodes[0].IsExpanded) return new List<RulerDefinition>();
            var list = new List<RulerDefinition>();
            foreach (TreeNode cat in _tree.Nodes[0].Nodes)
            {
                if (!cat.IsExpanded) continue;
                foreach (TreeNode dn in cat.Nodes)
                    if (dn.Tag is RulerDefinition d) list.Add(d);
            }
            return list;
        }

        public void SelectWithModifiers(string definitionId, Keys modifiers)
        {
            if ((modifiers & Keys.Shift) != 0 && !string.IsNullOrEmpty(_anchorId))
            {
                var visible = VisibleLevel3Definitions();
                int i0 = visible.FindIndex(d => d.DefinitionId == _anchorId);
                int i1 = visible.FindIndex(d => d.DefinitionId == definitionId);
                if (i0 >= 0 && i1 >= 0)
                {
                    if ((modifiers & Keys.Control) == 0) _multiIds.Clear();
                    for (int i = Math.Min(i0, i1); i <= Math.Max(i0, i1); i++)
                        _multiIds.Add(visible[i].DefinitionId);
                }
                else
                {
                    _multiIds.Clear();
                    _multiIds.Add(definitionId);
                    _anchorId = definitionId;
                }
            }
            else if ((modifiers & Keys.Control) != 0)
            {
                if (!_multiIds.Add(definitionId)) _multiIds.Remove(definitionId);
                _anchorId = definitionId;
            }
            else
            {
                _multiIds.Clear();
                _multiIds.Add(definitionId);
                _anchorId = definitionId;
            }

            var node = _tree.Nodes.Find(definitionId, true).FirstOrDefault();
            if (node != null) _tree.SelectedNode = node;
            UpdateMultiHighlight();
            ShowSelectedNode();
        }

        void UpdateMultiHighlight()
        {
            if (_tree.Nodes.Count == 0) return;
            foreach (var n in Flatten(_tree.Nodes[0]))
            {
                bool hi = n.Tag is RulerDefinition d && _multiIds.Contains(d.DefinitionId) && _multiIds.Count > 1;
                n.BackColor = hi ? SystemColors.Highlight : _tree.BackColor;
                n.ForeColor = hi ? SystemColors.HighlightText : _tree.ForeColor;
            }
            _tree.Invalidate();
        }

        void ShowSelectedNode()
        {
            if (_mode == Mode.ConstructAdjust) return;
            HideNotice();
            if (_multiIds.Count > 1)
            {
                _params.Clear();
                _preview.Show(null);
                _action.Enabled = false;
                _export.Enabled = false;
                return;
            }

            _export.Enabled = true;
            var tag = _tree.SelectedNode?.Tag;
            if (tag is int style)
            {
                string suggested = _draftNames.TryGetValue(style, out var draft) ? draft : _m.SuggestSecondaryName(style);
                _params.Bind(_m.Secondary[style], nameEditable: !_m.ReadOnly, overrideName: suggested);
                if (_m.ReadOnly) _params.Enabled = false;
                _action.Text = "新建";
                _action.Enabled = !_m.ReadOnly;
                RefreshPreview();
                if (InputError() is string issue) { _action.Enabled = false; ReportStatus(issue); }
            }
            else if (tag is RulerDefinition d)
            {
                _multiIds.Clear();
                _multiIds.Add(d.DefinitionId);
                _anchorId = d.DefinitionId;
                _params.Bind(d, nameEditable: !_m.ReadOnly);
                if (_m.ReadOnly) _params.Enabled = false;
                _action.Text = "保存";
                _action.Enabled = !_m.ReadOnly;
                RefreshPreview();
            }
            else
            {
                _multiIds.Clear();
                _params.Clear();
                _action.Text = "保存";
                _action.Enabled = false;
                _preview.Show(null);
            }
        }

        void RefreshPreview()
        {
            _preview.Show(_params.Current, _previewK, _params.HasParseError);
        }

        void OnParamsChanged()
        {
            HideNotice();
            string error = InputError();
            _action.Enabled = error == null && (_mode == Mode.ConstructAdjust || !_m.ReadOnly);
            if (_mode == Mode.ConstructAdjust)
            {
                RefreshPreview();
                if (error != null) ReportStatus(error);
                if (EditedDefinition != null && EditedDefinition.StyleNo != 1 && EditedDefinition.LeftWidth == 0 && EditedDefinition.RightWidth == 0)
                    ReportStatus("V-160");
                return;
            }

            var tag = _tree.SelectedNode?.Tag;
            if (tag is int category) _draftNames[category] = _params.NameText;
            if (tag is RulerDefinition d && !_params.HasParseError)
            {
                if (_params.NameText != d.Name && error == null)
                {
                    var err = _m.Rename(d.DefinitionId, _params.NameText);
                    if (err != null) ReportStatus(err);
                }
                _m.Edit(d.DefinitionId, null);
                if (_tree.SelectedNode != null)
                    _tree.SelectedNode.Text = "*" + d.Name;
            }
            RefreshPreview();
            if (error != null) ReportStatus(error);
        }

        string InputError()
        {
            var d = _params.Current;
            if (d == null) return null;
            if (_params.InputIssue != null) return _params.InputIssue;
            if (_mode == Mode.Normal)
            {
                var nameError = _m.CheckName(d.StyleNo, _params.NameText, d.DefinitionId);
                if (nameError != null) return nameError;
            }
            var check = d.Clone();
            check.Name = "preview";
            var issue = DefinitionValidator.Validate(check).FirstOrDefault();
            if (issue?.Code == "V-160") return issue.Code;
            if (issue != null) return issue.Field + "：" + issue.Message;
            return _params.HasParseError ? "请输入有效的数值或从列表选择文字样式。" : null;
        }

        public bool ExecutePrimaryAction()
        {
            var inputError = InputError();
            if (inputError != null) { ReportStatus(inputError); return false; }
            if (_mode == Mode.ConstructAdjust)
            {
                if (_params.HasParseError) { ReportStatus("T1-PAR"); return false; }
                var check = EditedDefinition.Clone();
                if (string.IsNullOrEmpty(check.Name)) check.Name = "adjust";
                var issues = DefinitionValidator.Validate(check);
                if (issues.Count > 0) { ReportStatus(issues[0].Code); return false; }
                DialogResult = DialogResult.OK;
                Close();
                return true;
            }

            if (_params.HasParseError)
            {
                ReportStatus("输入参数无效，请检查参数范围");
                return false;
            }

            if (_tree.SelectedNode?.Tag is int style)
            {
                var (created, err) = _m.New(style, _params.NameText);
                if (err != null) { ReportStatus(err); return false; }
                _draftNames.Remove(style);
                if (_search.TextLength > 0) _search.Clear();
                Rebuild();
                var node = _tree.Nodes.Find(created.DefinitionId, true).FirstOrDefault();
                if (node != null)
                {
                    node.Parent?.Expand(); // T1-05-C 新建后自动展开所属二级节点
                    _tree.SelectedNode = node;
                }
                ShowSelectedNode();
                return true;
            }
            else
            {
                var err = _m.Save();
                if (err != null) { ReportStatus(err); return false; }
                Rebuild();
                ShowSelectedNode();
                return true;
            }
        }

        void OnNodeDoubleClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Button != MouseButtons.Left || e.Node == null) return;
            if (e.Node.Tag is RulerDefinition && !_m.ReadOnly && _mode == Mode.Normal && _multiIds.Count <= 1)
                e.Node.BeginEdit(); // T1-02-C 左键双击重命名
        }

        void OnTreeMouseDown(object sender, MouseEventArgs e)
        {
            _longPressTimer.Stop();
            if (e.Button != MouseButtons.Left) return;
            var hit = _tree.HitTest(e.Location);
            if (hit.Node?.Tag is RulerDefinition && (hit.Location & TreeViewHitTestLocations.Label) != 0)
            {
                _longPressCandidate = hit.Node;
                _mouseDownPt = e.Location;
                _longPressTimer.Start(); // T1-02-C 左键长按不拖动进入重命名
            }
        }

        void OnTreeMouseMove(object sender, MouseEventArgs e)
        {
            if (_longPressTimer.Enabled && (Math.Abs(e.X - _mouseDownPt.X) > 4 || Math.Abs(e.Y - _mouseDownPt.Y) > 4))
                _longPressTimer.Stop();
        }

        void OnAfterLabelEdit(object sender, NodeLabelEditEventArgs e)
        {
            if (e.Label == null || !(e.Node?.Tag is RulerDefinition d)) return;
            e.CancelEdit = true;
            string clean = e.Label.TrimStart('*').Trim();
            var err = _m.Rename(d.DefinitionId, clean);
            if (err != null) { ReportStatus(err); return; }
            if (IsHandleCreated) BeginInvoke((Action)(() => { Rebuild(); ShowSelectedNode(); }));
            else { Rebuild(); ShowSelectedNode(); }
        }

        void OnNodeMouseClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Node == null) return;
            if (e.Node.Tag is RulerDefinition d)
            {
                if (e.Button == MouseButtons.Left || !_multiIds.Contains(d.DefinitionId))
                    SelectWithModifiers(d.DefinitionId, ModifierKeys);
            }
            else
            {
                _multiIds.Clear();
                _anchorId = null;
                UpdateMultiHighlight();
            }

            if (e.Button == MouseButtons.Right && !_m.ReadOnly && _mode == Mode.Normal)
            {
                var menu = BuildContextMenu(e.Node);
                menu?.Show(_tree, e.Location);
            }
        }

        public ContextMenuStrip BuildContextMenu(TreeNode node)
        {
            if (_m.ReadOnly || _mode == Mode.ConstructAdjust || node == null) return null;
            var menu = new ContextMenuStrip();
            if (node.Tag is int style)
            {
                menu.Items.Add("新建", null, (a, b) =>
                {
                    _tree.SelectedNode = node;
                    ExecutePrimaryAction();
                });
                return menu;
            }
            if (node.Tag is RulerDefinition d)
            {
                if (_multiIds.Count > 1)
                {
                    menu.Items.Add("删除", null, (a, b) => DeleteSelected());
                }
                else
                {
                    menu.Items.Add("复制", null, (a, b) => CopyDefinition(d.DefinitionId));
                    menu.Items.Add("重命名", null, (a, b) => node.BeginEdit());
                    menu.Items.Add("删除", null, (a, b) => DeleteSelected());
                }
                return menu;
            }
            return null;
        }

        public RulerDefinition CopyDefinition(string definitionId)
        {
            var (copy, err) = _m.Copy(definitionId);
            if (err != null) { ReportStatus(err); return null; }
            Rebuild();
            var n = _tree.Nodes.Find(copy.DefinitionId, true).FirstOrDefault();
            if (n != null)
            {
                n.Parent?.Expand(); // T1-05-C 复制后自动展开所属二级节点
                _tree.SelectedNode = n;
            }
            ShowSelectedNode();
            return copy;
        }

        void OnTreeKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Delete && _multiIds.Count > 0 && !_m.ReadOnly && _mode == Mode.Normal)
            {
                DeleteSelected();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Left && _tree.SelectedNode != null && !(_tree.SelectedNode.Tag is RulerDefinition))
            {
                _tree.SelectedNode.Collapse();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Right && _tree.SelectedNode != null && !(_tree.SelectedNode.Tag is RulerDefinition))
            {
                _tree.SelectedNode.Expand();
                e.Handled = true;
            }
        }

        public bool DeleteSelected()
        {
            if (_m.ReadOnly || _multiIds.Count == 0) return false;
            bool ok = ConfirmDeletePrompt != null
                ? ConfirmDeletePrompt(_multiIds.Count)
                : MessageBox.Show(this, $"确定删除选中的 {_multiIds.Count} 个高程标尺定义？", Text,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK;
            if (!ok) return false;
            _m.Delete(_multiIds);
            _multiIds.Clear();
            _anchorId = null;
            Rebuild();
            ShowSelectedNode();
            return true;
        }

        public string ExportSelectedToXml()
        {
            if (_multiIds.Count > 1) return null;
            var tag = _tree.SelectedNode?.Tag;
            if (tag is RulerDefinition d) return _m.ExportWorking(definitionId: d.DefinitionId);
            if (tag is int s) return _m.ExportWorking(style: s);
            return _m.ExportWorking();
        }

        void ExportInteractive()
        {
            if (_multiIds.Count > 1) return;
            if (!PrepareUnsavedBeforeExport()) return;
            using (var dlg = new SaveFileDialog { Filter = "XML 定义库|*.xml", FileName = "高程标尺定义.xml" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                System.IO.File.WriteAllText(dlg.FileName, ExportSelectedToXml(), new System.Text.UTF8Encoding(false));
            }
        }

        void ShowImportMenu()
        {
            if (_m.ReadOnly) return;
            if (_dgnSnapshotProvider == null)
            {
                ImportFromXmlInteractive();
                return;
            }
            var menu = new ContextMenuStrip();
            menu.Items.Add("从 XML 文件导入...", null, (s, e) => ImportFromXmlInteractive());
            menu.Items.Add("从当前 DGN 及参考导入", null, (s, e) => ImportFromDgnSnapshots());
            menu.Show(_import, new Point(0, _import.Height));
        }

        bool PrepareUnsavedBeforeImport()
        {
            DialogResult AskUnsavedImportChoice()
            {
                using (var dlg = new Form())
                {
                    dlg.Text = Text;
                    dlg.StartPosition = FormStartPosition.CenterParent;
                    dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                    dlg.MinimizeBox = false;
                    dlg.MaximizeBox = false;
                    dlg.ShowInTaskbar = false;
                    dlg.ClientSize = new Size(LogicalToDeviceUnits(430), LogicalToDeviceUnits(140));

                    var label = new Label
                    {
                        Dock = DockStyle.Fill,
                        Text = "模板定义修改尚未保存。",
                        TextAlign = ContentAlignment.MiddleLeft,
                        Padding = new Padding(16, 16, 16, 4)
                    };
                    var buttons = new FlowLayoutPanel
                    {
                        Dock = DockStyle.Bottom,
                        FlowDirection = FlowDirection.RightToLeft,
                        AutoSize = true,
                        Padding = new Padding(8)
                    };
                    var cancel = new Button { Text = "取消导入", Width = LogicalToDeviceUnits(96), DialogResult = DialogResult.Cancel };
                    var discard = new Button { Text = "放弃修改", Width = LogicalToDeviceUnits(96), DialogResult = DialogResult.No };
                    var save = new Button { Text = "保存修改", Width = LogicalToDeviceUnits(96), DialogResult = DialogResult.Yes };
                    buttons.Controls.Add(cancel);
                    buttons.Controls.Add(discard);
                    buttons.Controls.Add(save);
                    dlg.Controls.Add(label);
                    dlg.Controls.Add(buttons);
                    dlg.AcceptButton = save;
                    dlg.CancelButton = cancel;
                    return dlg.ShowDialog(this);
                }
            }

            if (!_m.HasUnsaved) return true; // IE-22：二级修改本身不触发提示
            var choice = UnsavedImportPrompt != null
                ? UnsavedImportPrompt()
                : AskUnsavedImportChoice();
            if (choice == DialogResult.Cancel) return false;
            if (choice == DialogResult.Yes)
            {
                if (_tree.SelectedNode?.Tag is RulerDefinition && InputError() is string issue)
                { ReportStatus(issue); return false; }
                var err = _m.Save();
                if (err != null) { ReportStatus(err); return false; }
                Rebuild();
            }
            else if (choice == DialogResult.No)
            {
                _m.DiscardUnsaved();
                Rebuild();
            }
            return true;
        }

        bool PrepareUnsavedBeforeExport()
        {
            if (!_m.HasUnsaved) return true;
            var choice = UnsavedExportPrompt != null
                ? UnsavedExportPrompt()
                : MessageBox.Show(this, "存在未保存的三级定义修改。\n是 = 保存修改后导出\n否 = 直接导出当前内容\n取消 = 取消导出",
                    Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (choice == DialogResult.Cancel) return false;
            if (choice == DialogResult.Yes)
            {
                if (_tree.SelectedNode?.Tag is RulerDefinition && InputError() is string issue)
                { ReportStatus(issue); return false; }
                var err = _m.Save();
                if (err != null) { ReportStatus(err); return false; }
                Rebuild();
                ShowSelectedNode();
            }
            return true;
        }

        void ImportFromXmlInteractive()
        {
            if (!PrepareUnsavedBeforeImport()) return;
            using (var dlg = new OpenFileDialog { Filter = "XML 定义库|*.xml" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return; // IE-22：已保存或放弃后取消文件选择，之前操作仍有效不回滚
                ImportFromXmlText(System.IO.File.ReadAllText(dlg.FileName));
            }
        }

        public bool ImportFromXmlText(string xmlText)
        {
            List<RulerDefinition> src;
            try { src = DefinitionLibrary.ParseDocument(XDocument.Parse(xmlText), strictStructure: false); }
            catch (Exception ex) { ReportStatus("导入文件无法解析：" + ex.Message); return false; }
            return CompleteImport(src);
        }

        public bool ImportFromDgnSnapshots()
        {
            if (!PrepareUnsavedBeforeImport()) return false;
            var snaps = _dgnSnapshotProvider?.Invoke() ?? new List<RulerDefinition>();
            return CompleteImport(snaps);
        }

        bool CompleteImport(IEnumerable<RulerDefinition> sources)
        {
            var (items, err) = _m.Import(sources);
            if (err != null) { ReportStatus(err); return false; }
            _messageSink?.Invoke(ManagerModel.FormatImportReport(items, _templateExists, _textStyleExists));
            Rebuild();
            ShowSelectedNode();
            return true;
        }

        void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (_mode == Mode.ConstructAdjust || DialogResult == DialogResult.OK) return;
            if (!ResolveUnsavedBeforeLeaving()) e.Cancel = true;
        }

        /// <summary>关闭管理器或切换定义库前处理未保存的三级定义修改；用户取消或保存失败时返回 false。</summary>
        bool ResolveUnsavedBeforeLeaving()
        {
            if (!_m.HasUnsaved) return true;
            var choice = UnsavedClosePrompt != null
                ? UnsavedClosePrompt()
                : MessageBox.Show(this, "存在未保存的三级定义修改。\n是 = 保存\n否 = 放弃\n取消 = 继续编辑",
                    Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (choice == DialogResult.Cancel) return false;
            if (choice == DialogResult.Yes)
            {
                if (_tree.SelectedNode?.Tag is RulerDefinition && InputError() is string issue)
                { ReportStatus(issue); return false; }
                var err = _m.Save();
                if (err != null) { ReportStatus(err); return false; }
            }
            else if (choice == DialogResult.No)
            {
                _m.DiscardUnsaved();
            }
            return true;
        }

        void ReportStatus(string codeOrText)
        {
            if (string.IsNullOrEmpty(codeOrText)) return;
            string msg = codeOrText == "V-63"
                ? Messages.Format("V-63", new Dictionary<string, object> { ["原因"] = "文件只读或无写入权限" })
                : codeOrText == "V-102"
                ? Messages.Format("V-102", new Dictionary<string, object> { ["原因"] = "仅允许中英文、数字、下划线、短横杠，长度 1～64" })
                : codeOrText == "V-101" && _tree.SelectedNode != null
                ? Messages.Format("V-101", new Dictionary<string, object>
                {
                    ["名称"] = _params.NameText,
                    ["分类"] = DefinitionLibrary.CategoryNames[(_params.Current?.StyleNo ?? 1) - 1]
                })
                : Messages.All.ContainsKey(codeOrText) ? Messages.Format(codeOrText) : codeOrText;
            bool wasVisible = _notice.Visible;
            _notice.ForeColor = Color.Firebrick;
            _notice.Text = msg;
            _notice.Visible = true;
            if (!wasVisible && IsHandleCreated) FitAndLockLayout();
            _statusSink?.Invoke(msg);
        }

        void HideNotice()
        {
            bool wasVisible = _notice.Visible;
            _notice.Text = "";
            _notice.Visible = false;
            if (wasVisible && IsHandleCreated) FitAndLockLayout();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _longPressTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
