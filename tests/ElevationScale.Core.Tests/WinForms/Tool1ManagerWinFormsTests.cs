using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Linq;
using System.Windows.Forms;
using ElevationScale.Core;
using ElevationScale.Core.Library;
using ElevationScale.UI;
using Xunit;

public class Tool1ManagerWinFormsTests
{
    [Fact]
    public void WorkspaceTrueTypeUsesPrivateFamilyAndRestoresAfterSwitch()
    {
        var folder = System.Environment.GetFolderPath(System.Environment.SpecialFolder.Fonts);
        var file = PreviewTypeface.FindFontFile("Arial", ";\"" + folder + "\";");
        Assert.NotNull(file);
        Assert.Null(PreviewTypeface.FindFontFile(@"..\Arial", folder));
        var warnings = new List<string>();
        using (var box = new PreviewBox { Size = new Size(181, 180), ReportStyleIssue = warnings.Add,
            ResolveTypeface = key => new PreviewTypeface { Family = key, FontFile = key == "Arial" ? file : null } })
        {
            int[] Pixels(string style)
            {
                box.Show(new RulerDefinition { TextStyle = style });
                using (var bmp = new Bitmap(box.Width, box.Height))
                {
                    box.DrawToBitmap(bmp, box.ClientRectangle);
                    return Enumerable.Range(0, bmp.Width * bmp.Height)
                        .Select(i => bmp.GetPixel(i % bmp.Width, i / bmp.Width).ToArgb()).ToArray();
                }
            }
            var first = Pixels("Arial");
            Assert.False(first.SequenceEqual(Pixels("Times New Roman")));
            Assert.True(first.SequenceEqual(Pixels("Arial")));
            Assert.Empty(warnings);
        }
    }

    [Fact]
    public void InvalidDraftNeverOverwritesDisabledValuesOrRoundsOtherFields()
    {
        using (var panel = new ParamPanel(textStyles: new[] {
            new TextStyleOption { StyleName = "A" }, new TextStyleOption { StyleName = "B" } }))
        {
            var d = new RulerDefinition { TextStyle = "A", LeftWidth = 0.0123456, TextHeightMm = 300.125 };
            panel.Bind(d, true);
            panel.TextStyleCombo.SelectedIndex = 1;
            Assert.Equal("B", d.TextStyle);
            Assert.Equal(0.0123456, d.LeftWidth);
            Assert.Equal(300.125, d.TextHeightMm);
            panel.LeftTickLenBox.Text = "abc";
            Assert.Contains("左侧刻度线长度", panel.InputIssue);
            panel.TicksCombo.SelectedIndex = (int)SideOption.None;
            Assert.False(panel.HasParseError);
            Assert.Equal(0.01, d.LeftTickLength);
            panel.TicksCombo.SelectedIndex = (int)SideOption.Left;
            Assert.True(panel.HasParseError);
            panel.LeftTickLenBox.Text = "0.025";
            Assert.False(panel.HasParseError);
            Assert.Equal(0.025, d.LeftTickLength);
        }
    }

    [Fact]
    public void CompactSectionsValidateDraftAndRefreshBeforeCreating()
    {
        var messages = new List<string>();
        using (var form = new ManagerForm(SampleLib(), statusSink: messages.Add) { Opacity = 0 })
        {
            form.Show();
            var panel = form.Parameters;
            Assert.Equal("搜索高程标尺名称", form.SearchBox.AccessibleName);
            Assert.Equal("1m_1", panel.NameText);
            Assert.Equal(new[] { "基本参数", "刻度线", "标注" },
                panel.Controls.OfType<Label>().Where(l => panel.GetColumnSpan(l) == 2).Select(l => l.Text));
            Assert.Equal(AccessibleRole.ComboBox, panel.TemplatePicker.Controls.OfType<Button>().Single().AccessibleRole);
            panel.NameBox.Text = "1m";
            Assert.False(form.ActionButton.Enabled);
            panel.NameBox.Text = "桥/梁";
            Assert.False(form.ExecutePrimaryAction());
            panel.NameBox.Text = "新桥";
            form.SearchBox.Text = "1M";
            form.SearchBox.Text = "zzNoMatch";
            Assert.True(form.HasNoSearchMatch);
            form.SearchBox.Clear();
            Assert.Equal("cat1", form.StructureTree.SelectedNode.Name);
            Assert.Equal("新桥", panel.NameText);
            foreach (var bad in new[] { "NaN", "abc", "0", "0.3", "-1" })
            {
                panel.StepBox.Text = bad;
                Assert.False(form.ActionButton.Enabled);
                Assert.False(string.IsNullOrWhiteSpace(messages.Last()));
                Assert.Empty(form.Preview.TypefaceDescription);
            }
            panel.StepBox.Text = "0.5";
            Assert.NotEmpty(form.Preview.TypefaceDescription);
            Assert.True(form.ActionButton.Enabled);
            Assert.True(form.ExecutePrimaryAction());
            var created = Assert.IsType<RulerDefinition>(form.StructureTree.SelectedNode.Tag);
            Assert.Equal("新桥", created.Name);
            Assert.Equal(0.5, created.ElevationStep);
        }
    }

    [Fact]
    public void NativeDigitsRenderWithoutInstalledWindowsFamily()
    {
        var messages = new List<string>();
        var strokes = "0123456789".ToDictionary(c => c, c => new[]
            { new[] { new PointF(0, 0), new PointF(60, -100), new PointF(60, 0) } });
        using (var box = new PreviewBox { Size = new Size(220, 260), ReportStyleIssue = messages.Add,
            ResolveTypeface = key => new PreviewTypeface { Family = "Native Test", Strokes = strokes } })
        using (var image = new Bitmap(box.Width, box.Height))
        {
            box.Show(new RulerDefinition());
            box.DrawToBitmap(image, box.ClientRectangle);
            Assert.Empty(messages);
            Assert.Contains("Native Test", box.TypefaceDescription);
            Assert.Contains(Enumerable.Range(0, image.Height), y =>
                Enumerable.Range(5, image.Width - 10).Count(x => image.GetPixel(x, y).GetBrightness() < 0.7f) > 6);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern System.IntPtr SendMessage(System.IntPtr hwnd, int message, System.IntPtr wParam, System.IntPtr lParam);

    static System.IntPtr Coordinates(Point p) => new System.IntPtr((p.X & 0xffff) | (p.Y << 16));

    [Theory]
    [InlineData(ManagerForm.Mode.Normal)]
    [InlineData(ManagerForm.Mode.ConstructAdjust)]
    public void ManagerRoutesWheelAndLimitsBorderHitTests(ManagerForm.Mode mode)
    {
        using (var form = new ManagerForm(SampleLib(), mode, adjust: new RulerDefinition(), adjustInstanceK: 3)
               { Opacity = 0, StartPosition = FormStartPosition.CenterScreen })
        {
            form.Show();
            var entry = form.Parameters.StepBox;
            Assert.True(entry.Focus());
            var original = entry.Text;
            var preview = form.Preview;
            var wheel = Message.Create(entry.Handle, 0x020A, new System.IntPtr(120 << 16),
                Coordinates(preview.PointToScreen(new Point(25, 35))));
            Assert.True(Application.FilterMessage(ref wheel));
            Assert.Equal(1.2, preview.Zoom, 6);
            wheel.LParam = Coordinates(entry.PointToScreen(new Point(5, 5)));
            Assert.False(Application.FilterMessage(ref wheel));
            Assert.Equal(1.2, preview.Zoom, 6);
            SendMessage(preview.Handle, 0x0204, new System.IntPtr(2), Coordinates(new Point(25, 35)));
            SendMessage(preview.Handle, 0x0205, System.IntPtr.Zero, Coordinates(new Point(25, 35)));
            Assert.Equal(1, preview.Zoom);
            Assert.Equal(original, entry.Text);
            Assert.Equal(mode == ManagerForm.Mode.Normal ? 1 : 3, preview.PreviewK);

            int Hit(int x, int y) => SendMessage(form.Handle, 0x0084, System.IntPtr.Zero,
                Coordinates(new Point(x, y))).ToInt32();
            var bounds = form.Bounds;
            foreach (int y in new[] { bounds.Top + 1, bounds.Bottom - 2 })
            {
                Assert.DoesNotContain(Hit(bounds.Left + bounds.Width / 2, y), new[] { 10, 11, 12, 13, 14, 15, 16, 17 });
                Assert.DoesNotContain(Hit(bounds.Left + 1, y), new[] { 10, 11, 12, 13, 14, 15, 16, 17 });
                Assert.DoesNotContain(Hit(bounds.Right - 2, y), new[] { 10, 11, 12, 13, 14, 15, 16, 17 });
            }
            Assert.DoesNotContain(Hit(bounds.Left + 1, bounds.Top + bounds.Height / 2), new[] { 10, 11, 12, 13, 14, 15, 16, 17 });
            Assert.DoesNotContain(Hit(bounds.Right - 2, bounds.Top + bounds.Height / 2), new[] { 10, 11, 12, 13, 14, 15, 16, 17 });
        }
    }

    sealed class MemFs : ILibraryFileAccess
    {
        public string Text;
        public bool Writable = true;
        public bool IsDirectory(string p) => false;
        public bool Exists(string p) => true;
        public bool IsWritable(string p) => Writable;
        public string ReadAllText(string p) => Text;
        public void WriteAllTextAtomic(string p, string t) => Text = t;
    }

    internal static DefinitionLibrary SampleLib(bool writable = true)
    {
        var defs = new[]
        {
            new RulerDefinition { DefinitionId = "10000000-0000-0000-0000-000000000001", StyleNo = 1, Name = "1m" },
            new RulerDefinition { DefinitionId = "10000000-0000-0000-0000-000000000002", StyleNo = 1, Name = "0.5m", ElevationStep = 0.5 },
            new RulerDefinition { DefinitionId = "10000000-0000-0000-0000-000000000003", StyleNo = 2, Name = "2m", ElevationStep = 2.0 },
        };
        return DefinitionLibrary.Open("C:\\cfg\\lib.xml", new MemFs { Text = DefinitionLibrary.BuildDocument(defs).ToString(), Writable = writable });
    }

    [Fact]
    public void ManagerStyleSelectionRepaintsWithTheSelectedSource()
    {
        var keys = new List<string>();
        var styles = new[]
        {
            new TextStyleOption { SourceKind = ResourceSourceKind.CurrentDgn, StyleName = "标注" },
            new TextStyleOption { SourceKind = ResourceSourceKind.Reference, SourceName = "Road.dgn", StyleName = "标注" },
            new TextStyleOption { SourceKind = ResourceSourceKind.DgnLib, SourceName = "CN.dgnlib", StyleName = "标注" }
        };
        using (var form = new ManagerForm(SampleLib(), textStyles: styles, resolveTypeface: key =>
        {
            keys.Add(key);
            return new PreviewTypeface
            {
                Family = "Arial",
                Style = key == "Road.dgn:标注" ? FontStyle.Bold : FontStyle.Regular,
                Overline = key == "CN.dgnlib:标注"
            };
        }) { Opacity = 0 })
        {
            form.Show();
            var box = form.Preview;
            int[] Render(int index)
            {
                form.Parameters.TextStyleCombo.SelectedIndex = index;
                Assert.Equal(styles[index].StoredKey, keys.Last());
                Assert.True(box.HasValidPreview);
                using (var bmp = new Bitmap(box.Width, box.Height))
                {
                    box.DrawToBitmap(bmp, box.ClientRectangle);
                    return Enumerable.Range(0, bmp.Width * bmp.Height)
                        .Select(i => bmp.GetPixel(i % bmp.Width, i / bmp.Width).ToArgb()).ToArray();
                }
            }
            var local = Render(0);
            var reference = Render(1);
            var library = Render(2);
            Assert.False(local.SequenceEqual(reference));
            Assert.False(reference.SequenceEqual(library));
            Assert.False(local.SequenceEqual(library));
            Assert.True(local.SequenceEqual(Render(0)));
        }
    }

    [Fact]
    public void ManagerLocksHeightAndMatchesBothPanes()
    {
        using (var form = new ManagerForm(SampleLib()) { ShowInTaskbar = false, Opacity = 0 })
        {
            form.Show();
            Application.DoEvents();
            int height = form.Height, width = form.Width;
            form.Size = new Size(width + 50, height + 100);
            Application.DoEvents();
            Assert.Equal(width, form.Width);
            Assert.Equal(height, form.Height);
            form.Height = height - 100;
            Application.DoEvents();
            Assert.Equal(height, form.Height);
            Assert.Equal(form.Splitter.Panel1.Height, form.Splitter.Panel2.Height);
            Assert.True(form.Parameters.JustificationCombo.Bottom <= form.Parameters.ClientSize.Height || form.Parameters.VerticalScroll.Visible);

            var searchPanel = form.SearchBox.Parent.Parent;
            var treePanel = form.StructureTree.Parent.Parent;
            var preview = form.Preview;
            var leftMain = preview.Parent;
            Assert.Equal(searchPanel.Width, treePanel.Width);
            Assert.Equal(searchPanel.Width, preview.Width);
            Assert.True(searchPanel.Right <= leftMain.ClientSize.Width);
            Assert.True(treePanel.Right <= leftMain.ClientSize.Width);
            Assert.True(preview.Right <= leftMain.ClientSize.Width);

            int leftTopY = leftMain.PointToScreen(Point.Empty).Y;
            int leftBottomY = leftMain.PointToScreen(new Point(0, leftMain.Height)).Y;
            int rightTopY = form.Parameters.PointToScreen(Point.Empty).Y;
            int rightBottomY = form.Parameters.PointToScreen(new Point(0, form.Parameters.Height)).Y;
            Assert.Equal(rightTopY, leftTopY);
            Assert.Equal(rightBottomY, leftBottomY);

            // 右栏全部 16 个参数输入/选择控件严格等宽对齐
            var editors = form.Parameters.AllEditors;
            Assert.Equal(16, editors.Count);
            int expectedLeft = editors[0].Left;
            int expectedWidth = editors[0].Width;
            int expectedRight = editors[0].Right;
            Assert.InRange(expectedWidth, 90, 120);
            foreach (var ed in editors)
            {
                Assert.Equal(expectedLeft, ed.Left);
                Assert.Equal(expectedWidth, ed.Width);
                Assert.Equal(expectedRight, ed.Right);
            }
            AssertParameterPaneIntact(form);
        }
    }

    // 右栏宽度曾写死：界面字体使标签变宽时输入框越出右边界，右侧边框被裁掉并压住分组框线。
    [Theory]
    [InlineData("Segoe UI", 9f)]
    [InlineData("Microsoft YaHei UI", 9f)]
    [InlineData("SimSun", 9f)]
    [InlineData("Tahoma", 9f)]
    [InlineData("Tahoma", 11.25f)]
    [InlineData("Microsoft Sans Serif", 13.5f)]
    public void ParameterEditorsKeepTheirBordersForAnyUiFont(string family, float points)
    {
        using (var font = new Font(family, points))
        using (var form = new ManagerForm(SampleLib()) { ShowInTaskbar = false, Opacity = 0, Font = font })
        {
            form.Show();
            Application.DoEvents();
            Assert.False(form.Parameters.VerticalScroll.Visible);
            AssertParameterPaneIntact(form);
        }
    }

    [Fact]
    public void ParameterPaneScrollsInsteadOfClippingOnAShortScreen()
    {
        for (float points = 12f; points <= 96f; points += 2f)
            using (var font = new Font("Segoe UI", points))
            using (var form = new ManagerForm(SampleLib()) { ShowInTaskbar = false, Opacity = 0, Font = font })
            {
                form.Show();
                Application.DoEvents();
                var pane = form.Parameters;
                if (!pane.AutoScroll) continue;

                Assert.True(pane.VerticalScroll.Visible);
                Assert.True(form.Height <= Screen.FromControl(form).WorkingArea.Height);
                AssertParameterPaneIntact(form);
                pane.AutoScrollPosition = new Point(0, int.MaxValue / 2);
                Application.DoEvents();
                Assert.True(pane.JustificationCombo.Bottom + 4 <= pane.ClientSize.Height - 1);
                return;
            }
        Assert.Fail("No font size made the manager taller than the screen.");
    }

    static void AssertParameterPaneIntact(ManagerForm form)
    {
        var pane = form.Parameters;
        int[] columns = pane.GetColumnWidths();
        int cellLeft = pane.Padding.Left + columns[0], cellRight = cellLeft + columns[1];
        Assert.Equal(pane.ClientSize.Width - pane.Padding.Right, cellRight);
        Assert.False(pane.HorizontalScroll.Visible);
        foreach (var editor in pane.AllEditors)
        {
            Assert.True(editor.Width >= editor.MinimumSize.Width, $"{editor.GetType().Name} narrower than its minimum");
            Assert.True(editor.Left >= cellLeft && editor.Right <= cellRight,
                $"{editor.GetType().Name} {editor.Bounds} leaves its cell {cellLeft}..{cellRight}");
        }
        foreach (var label in pane.Controls.OfType<Label>())
            Assert.True(label.Right <= (pane.GetColumnSpan(label) > 1 ? cellRight : cellLeft), $"'{label.Text}' overlaps the editor column");
        // 末组框线在最后一个输入框下方 4 像素处，须落在面板内。
        Assert.True(pane.VerticalScroll.Visible || pane.JustificationCombo.Bottom + 4 <= pane.ClientSize.Height - 1);
    }

    [Fact]
    public void PreviewChangesTypefaceZoomsAndResetsWithoutChangingDefinition()
    {
        using (var box = new PreviewBox { Size = new Size(240, 300) })
        {
            box.ResolveTypeface = key => new PreviewTypeface { Family = key, Style = key == "Arial" ? FontStyle.Bold : FontStyle.Italic };
            var d = new RulerDefinition { TextStyle = "Arial" };
            int Pixels()
            {
                using (var image = new Bitmap(box.Width, box.Height))
                {
                    box.DrawToBitmap(image, box.ClientRectangle);
                    int dark = 0;
                    for (int y = 1; y < image.Height - 2; y++)
                    for (int x = 1; x < image.Width - 2; x++)
                        if (image.GetPixel(x,y).B < 60) dark++;
                    return dark;
                }
            }
            box.Show(d);
            int first = Pixels();
            Assert.True(first > 0);
            d.TextStyle = "Times New Roman";
            box.Show(d);
            int second = Pixels();
            Assert.NotEqual(first, second);
            void Mouse(string method, MouseButtons button, int delta) =>
                typeof(PreviewBox).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(box, new object[] { new MouseEventArgs(button, 1, 120, 150, delta) });
            Mouse("OnMouseWheel", MouseButtons.None, 120);
            Assert.True(box.Zoom > 1);
            Assert.NotEqual(second, Pixels());
            Mouse("OnMouseWheel", MouseButtons.None, -240);
            Assert.True(box.Zoom < 1);
            Mouse("OnMouseDown", MouseButtons.Right, 0);
            Assert.Equal(1.0, box.Zoom);
            Assert.Equal(second, Pixels());
            Assert.Equal(600, d.TextHeightMm);
        }
    }

    [Fact]
    public void TC_T1_03_ResizeRecentersOffAxisZoomWithoutChangingScale()
    {
        using (var moved = new PreviewBox { Size = new Size(240, 300) })
        using (var centered = new PreviewBox { Size = new Size(360, 300) })
        using (var expected = new Bitmap(360, 300))
        using (var actual = new Bitmap(360, 300))
        {
            var definition = new RulerDefinition();
            moved.Show(definition);
            centered.Show(definition);
            moved.ZoomAt(new Point(10, 15), -240);
            centered.ZoomAt(new Point(centered.ClientSize.Width / 2, centered.ClientSize.Height / 2), -240);
            moved.Width = centered.Width;
            Assert.Equal(centered.Zoom, moved.Zoom);
            centered.DrawToBitmap(expected, centered.ClientRectangle);
            moved.DrawToBitmap(actual, moved.ClientRectangle);
            int ink = 0;
            for (int y = 2; y < actual.Height - 3; y++)
            for (int x = 2; x < actual.Width - 3; x++)
            {
                var pixel = actual.GetPixel(x, y);
                if (pixel.B < 100) ink++;
                Assert.Equal(expected.GetPixel(x, y), pixel);
            }
            Assert.True(ink > 0);
        }
    }

    [Fact]
    public void ConstructPreviewRetainsKAndInvalidatesGeometryAfterEditing()
    {
        var definition = new RulerDefinition { TextStyle = "Arial" };
        using (var form = new ManagerForm(SampleLib(), ManagerForm.Mode.ConstructAdjust,
            adjust: definition, adjustInstanceK: 2.5, resolveTypeface: key => new PreviewTypeface { Family = key }))
        using (var bitmap = new Bitmap(240, 300))
        using (var box = new PreviewBox { Size = bitmap.Size })
        {
            Assert.Equal(2.5, form.Preview.PreviewK);
            form.Preview.ZoomAt(Point.Empty, 120);
            Assert.Equal(2.5, form.Preview.PreviewK);
            int[] Pixels()
            {
                box.DrawToBitmap(bitmap, box.ClientRectangle);
                return Enumerable.Range(0, bitmap.Width * bitmap.Height)
                    .Select(i => bitmap.GetPixel(i % bitmap.Width, i / bitmap.Width).ToArgb()).ToArray();
            }
            box.Show(definition, 2.5);
            var initial = Pixels();
            var origin = new Point(60, 85);
            box.ZoomAt(origin, 12000);
            Assert.Equal(32, box.Zoom);
            Assert.False(initial.SequenceEqual(Pixels()));
            box.ZoomAt(origin, -12000);
            Assert.Equal(0.1, box.Zoom);
            Assert.False(initial.SequenceEqual(Pixels()));
            typeof(PreviewBox).GetMethod("OnMouseDown", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(box, new object[] { new MouseEventArgs(MouseButtons.Right, 1, 15, 22, 0) });
            Assert.True(initial.SequenceEqual(Pixels()));
            definition.Labels = SideOption.None;
            box.Show(definition, 2.5);
            var lines = Pixels();
            Assert.False(initial.SequenceEqual(lines));
            box.Show(definition, 2.5, hasParseError: true);
            Assert.False(box.HasValidPreview);
            Assert.False(lines.SequenceEqual(Pixels()));
        }
    }

    [Fact]
    public void TC_T1_01_AlignmentLabelStaysBesideItsComboWhenTall()
    {
        using (var panel = new ParamPanel { AutoSize = false, Width = 550, Height = 1100 })
        {
            panel.CreateControl();
            panel.PerformLayout();
            var label = panel.Controls.OfType<Label>().Single(l => l.Text == "文字对齐点");
            var combo = panel.JustificationCombo;
            Assert.InRange(label.Top + label.Height / 2, combo.Top, combo.Bottom);
        }
    }

    [Fact]
    public void TC_T1_02C_ShiftRangeExcludesCollapsedDefinitions()
    {
        var lib = SampleLib();
        var last = new RulerDefinition { DefinitionId = "10000000-0000-0000-0000-000000000004", StyleNo = 3 };
        lib.Definitions.Add(last);
        using (var form = new ManagerForm(lib))
        {
            form.StructureTree.Nodes.Find("cat2", true).Single().Collapse();
            form.SelectWithModifiers("10000000-0000-0000-0000-000000000001", Keys.None);
            form.SelectWithModifiers(last.DefinitionId, Keys.Shift);
            Assert.Equal(2, form.MultiSelectedIds.Count);
            Assert.DoesNotContain("10000000-0000-0000-0000-000000000003", form.MultiSelectedIds);
        }
    }

    [Fact]
    public void TC_T1_05_10_11_12_15_Search_ShiftMultiSelect_LinkageGrey_ZeroWidthClearsPreview()
    {
        var statuses = new List<string>();
        using (var form = new ManagerForm(
            SampleLib(),
            dgnKey: "D:\\test1.dgn",
            templateCatalogLoader: () => new List<string> { @"Road\Cut\Main", @"Road\Fill\Main" },
            textStyles: new[]
            {
                new TextStyleOption { SourceKind = ResourceSourceKind.CurrentDgn, StyleName = "标注" },
                new TextStyleOption { SourceKind = ResourceSourceKind.DgnLib, SourceName = "CN.dgnlib", StyleName = "标注" },
            },
            statusSink: statuses.Add))
        {
            form.CreateControl();

            // T1-08：同名文字样式自动附带来源区分
            Assert.Contains("标注（当前 DGN）", form.Parameters.TextStyleCombo.Items.Cast<string>());
            Assert.Contains("标注（CN.dgnlib）", form.Parameters.TextStyleCombo.Items.Cast<string>());

            // T1-13：标注位置切换右侧 → 左中，切换左侧 → 右中
            form.Parameters.LabelsCombo.SelectedIndex = (int)SideOption.Right;
            Assert.Equal((int)TextJust.LeftMiddle, form.Parameters.JustificationCombo.SelectedIndex);
            form.Parameters.LabelsCombo.SelectedIndex = (int)SideOption.Left;
            Assert.Equal((int)TextJust.RightMiddle, form.Parameters.JustificationCombo.SelectedIndex);

            // T1-10：添加刻度线设为“无”时灰显并保留原值，恢复后还原
            form.Parameters.LeftTickLenBox.Text = "0.025";
            form.Parameters.TicksCombo.SelectedIndex = (int)SideOption.None;
            Assert.False(form.Parameters.TickMultipleBox.Enabled);
            Assert.False(form.Parameters.LeftTickLenBox.Enabled);
            Assert.Equal(0.025, form.Parameters.Current.LeftTickLength, 6);

            // T1-11 / V-160：样式02 双侧宽度均为 0 时提示 V-160 且清除预览
            form.StructureTree.SelectedNode = form.StructureTree.Nodes.Find("cat2", true).Single();
            Assert.True(form.Preview.HasValidPreview);
            form.Parameters.LeftWidthBox.Text = "0";
            form.Parameters.RightWidthBox.Text = "0";
            Assert.False(form.Preview.HasValidPreview);
            Assert.Contains(Messages.Format("V-160"), statuses);

            // T1-05-D：搜索无匹配时一级节点始终显示，树区显示“无匹配的高程标尺”，清空恢复
            form.SearchBox.Text = "不存在的名称";
            Assert.True(form.HasNoSearchMatch);
            Assert.Equal("高程标尺定义", form.StructureTree.Nodes[0].Text);
            Assert.Equal("无匹配的高程标尺", form.StructureTree.Nodes[0].Nodes[0].Text);
            form.SearchBox.Text = "";
            Assert.False(form.HasNoSearchMatch);
            Assert.Equal(5, form.StructureTree.Nodes[0].Nodes.Count);

            // T1-02-C：Shift 连选 3 个三级节点 → 右键菜单仅“删除”，参数/预览/导出不可用
            form.SelectWithModifiers("10000000-0000-0000-0000-000000000002", Keys.None); // 样式01 首项 0.5m
            form.SelectWithModifiers("10000000-0000-0000-0000-000000000003", Keys.Shift); // 连选至样式02 2m
            Assert.Equal(3, form.MultiSelectedIds.Count);
            Assert.False(form.Parameters.Enabled);
            Assert.False(form.ExportButton.Enabled);
            var menu = form.BuildContextMenu(form.StructureTree.SelectedNode);
            Assert.Single(menu.Items);
            Assert.Equal("删除", menu.Items[0].Text);

            int confirmedCount = 0;
            form.ConfirmDeletePrompt = cnt => { confirmedCount = cnt; return true; };
            Assert.True(form.DeleteSelected());
            Assert.Equal(3, confirmedCount);
            Assert.Empty(form.Model.Working);
        }
    }

    [Fact]
    public void TC_IE_05_And_T4_CP_08_ImportFromDgnAndConstructAdjustUsesInstanceK()
    {
        var messages = new List<string>();
        var dgnSnaps = new List<RulerDefinition>
        {
            new RulerDefinition { DefinitionId = "50000000-0000-0000-0000-000000000005", StyleNo = 3, Name = "DGN提取样式", ElevationStep = 1.5 }
        };
        using (var form = new ManagerForm(SampleLib(), dgnSnapshotProvider: () => dgnSnaps, messageSink: messages.Add))
        {
            form.CreateControl();
            Assert.True(form.ImportFromDgnSnapshots());
            Assert.Contains(form.Model.In(3), d => d.Name == "DGN提取样式");
            Assert.Contains(messages, m => m.Contains("[样式03]"));
        }

        // T4-CP-08：构造参数调整模式下树灰显、名称灰显、预览使用当前实例 K
        var snap = new RulerDefinition { StyleNo = 1, Name = "1m" };
        using (var cpDlg = new ManagerForm(SampleLib(), ManagerForm.Mode.ConstructAdjust, adjust: snap, adjustName: "1m_A0", adjustInstanceK: 2.5))
        {
            cpDlg.CreateControl();
            Assert.False(cpDlg.StructureTree.Enabled);
            Assert.False(cpDlg.Parameters.NameBox.Enabled);
            Assert.Equal("1m_A0", cpDlg.Parameters.NameText);
            Assert.Equal(2.5, cpDlg.Preview.PreviewK);
        }

        // T1-16：视图操作放行而 Fit View / Model 切换拦截
        Assert.True(ManagerViewGuard.IsAllowedHostCommand("VIEW PAN"));
        Assert.True(ManagerViewGuard.IsAllowedHostCommand("ZOOM IN"));
        Assert.True(ManagerViewGuard.IsAllowedHostCommand("ROTATE VIEW"));
        Assert.False(ManagerViewGuard.IsAllowedHostCommand("FIT VIEW"));
        Assert.False(ManagerViewGuard.IsAllowedHostCommand("MODEL ACTIVE Default"));
    }

    [Fact]
    public void T1_17_TECH_23_ChosenLibraryPathIsAppliedOnlyWhenValidAndConfirmed()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "er-libpath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            // 管理器按“样式01”分类导出的文件：只含一个分类，应可作为定义库采用
            string subset = System.IO.Path.Combine(dir, "1.xml");
            System.IO.File.WriteAllText(subset, SampleLib().Export(style: 1));
            string broken = System.IO.Path.Combine(dir, "broken.xml");
            System.IO.File.WriteAllText(broken, "<Broken><Unclosed>");
            var applied = new List<string>();

            using (var f = new ManagerForm(SampleLib()))
            {
                f.CreateControl();
                Assert.False(f.TryApplyLibraryPath(subset));   // 无宿主回调时不谎称已生效
                Assert.Null(f.AppliedLibraryPath);
            }

            using (var f = new ManagerForm(SampleLib(), applyLibraryPath: p => { applied.Add(p); return null; }))
            {
                bool closed = false;
                f.FormClosed += (s, e) => closed = true;
                Assert.NotEqual(IntPtr.Zero, f.Handle);   // 未显示的窗体需先建句柄，Close 才会走正常关闭流程

                Assert.False(f.TryApplyLibraryPath("  "));
                Assert.False(f.TryApplyLibraryPath(System.IO.Path.Combine(dir, "missing.xml")));   // V-60
                Assert.False(f.TryApplyLibraryPath(broken));                                        // V-64
                Assert.False(f.TryApplyLibraryPath(@"C:\cfg\LIB.xml"));                             // 即当前库
                Assert.Empty(applied);

                // 有未保存修改：取消则不切换，修改保留
                f.Model.Edit("10000000-0000-0000-0000-000000000001", d => d.ElevationStep = 3.0);
                f.UnsavedClosePrompt = () => DialogResult.Cancel;
                Assert.False(f.TryApplyLibraryPath(subset));
                Assert.True(f.Model.HasUnsaved);
                Assert.Empty(applied);
                Assert.False(closed);

                // 放弃修改后采用：宿主收到路径，管理器关闭以便按新库重新打开
                f.UnsavedClosePrompt = () => DialogResult.No;
                Assert.True(f.TryApplyLibraryPath(subset));
                Assert.Equal(new[] { subset }, applied);
                Assert.Equal(subset, f.AppliedLibraryPath);
                Assert.True(closed);
            }

            // 宿主未能采用（如变量被锁定）：显示原因，管理器保持打开
            using (var f = new ManagerForm(SampleLib(), applyLibraryPath: p => "配置变量被锁定"))
            {
                bool closed = false;
                f.FormClosed += (s, e) => closed = true;
                Assert.NotEqual(IntPtr.Zero, f.Handle);
                Assert.False(f.TryApplyLibraryPath(subset));
                Assert.Null(f.AppliedLibraryPath);
                Assert.False(closed);
            }
        }
        finally { System.IO.Directory.Delete(dir, true); }
    }
}
