using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.UI;
using Xunit;

public class InteractionWinFormsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemovalDialogShowsEveryControlInsideTheWindow(bool delete)
    {
        using (var dlg = new RemovalConfirmDialog(delete, Enumerable.Empty<RulerRecord>(), "Default") { Opacity = 0, ShowInTaskbar = false })
        {
            dlg.Show();
            Assert.InRange(dlg.ClientSize.Width, 260, 420);
            foreach (var c in new Control[] { dlg.HeaderLabel, dlg.Grid, dlg.IncludeIncompleteCheckBox, dlg.ConfirmButton, dlg.CancelActionButton })
            {
                var r = dlg.RectangleToClient(c.Parent.RectangleToScreen(c.Bounds));
                Assert.True(dlg.ClientRectangle.Contains(r), $"{c.Text} {r} 超出 {dlg.ClientRectangle}");
            }
            Assert.Equal(dlg.Grid.ClientSize.Width, dlg.Grid.Columns.Cast<DataGridViewColumn>().Sum(c => c.Width), 3.0);
            int expectedGridH = dlg.Grid.ColumnHeadersHeight + dlg.Grid.Rows[0].Height + 2;
            Assert.Equal(expectedGridH, dlg.Grid.Height);
        }
    }

    [Fact]
    public void SettingsPanelFitsItsRowsAndModelRowHasLabelAndGear()
    {
        using (var panel = new ToolSettingsPanel())
        {
            panel.AddCombo("删除范围", new[] { "选择集" }, "选择集", _ => { });
            int one = panel.CompactSize(270).Height;
            Assert.InRange(one, 24, 50);
            var btn = panel.AddModelSelectButton(() => "1 个 Model", () => { });
            Assert.InRange(panel.CompactSize(270).Height - one, 20, 40);
            var label = Assert.Single(panel.Table.Controls.OfType<Label>(), l => l.Text == "模型选择");
            Assert.Equal(panel.Table.GetRow(btn), panel.Table.GetRow(label));
            Assert.Equal(panel.Table.GetColumn(btn) - 1, panel.Table.GetColumn(label));
            Assert.Equal("", btn.Text);
            Assert.InRange(btn.Width, 20, 60);
            Assert.Contains("1 个 Model", panel.ToolTipControl.GetToolTip(btn));
        }
    }

    /// <summary>参数回调经由宿主工具给出的入口执行：回调抛出的异常由该入口接住，不再向消息循环传播。</summary>
    [Fact]
    public void SettingsPanelRoutesEveryParameterCallbackThroughTheToolBoundary()
    {
        using (var panel = new ToolSettingsPanel())
        {
            var caught = new System.Collections.Generic.List<string>();
            int ran = 0;
            panel.CallbackRunner = body =>
            {
                try { body(); ran++; }
                catch (System.InvalidOperationException ex) { caught.Add(ex.Message); }
            };
            var combo = panel.AddCombo("转换模式", new[] { "按选择集", "按图层" }, "按选择集", v => throw new System.InvalidOperationException("combo " + v));
            var check = panel.AddCheck("保留原始图元", true, v => throw new System.InvalidOperationException("check " + v));
            var text = panel.AddText("名称", "a", v => throw new System.InvalidOperationException("text " + v));
            double value = 1;
            var number = panel.AddNumber("基准高程(m)", () => value, v => throw new System.InvalidOperationException("number " + v));
            var gear = panel.AddModelSelectButton(() => "1 个 Model", () => throw new System.InvalidOperationException("dialog"));
            var ok = panel.AddCheck("正常回调", false, v => value = 7);
            Assert.NotEqual(System.IntPtr.Zero, panel.Handle);

            combo.SelectedItem = "按图层";
            check.Checked = false;
            text.Text = "b";
            number.Text = "2.5";
            typeof(Control).GetMethod("OnLeave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(number, new object[] { System.EventArgs.Empty });
            gear.PerformClick();
            ok.Checked = true;

            Assert.Equal(new[] { "combo 按图层", "check False", "text b", "number 2.5", "dialog" }, caught);
            Assert.Equal(1, ran);
            Assert.Equal(7, value);
        }

        // 未接入入口时保持原有行为：直接执行
        using (var panel = new ToolSettingsPanel())
        {
            string seen = null;
            var combo = panel.AddCombo("转换模式", new[] { "a", "b" }, "a", v => seen = v);
            combo.SelectedItem = "b";
            Assert.Equal("b", seen);
        }
    }

    [Fact]
    public void ModelDialogButtonsStayCompact()
    {
        var models = new[] { new ModelDescriptor { InternalId = 0, DisplayIndex = 1, Name = "Default" } };
        var state = new ModelSelectionState();
        state.Initialize(models, "Default", null);
        using (var dlg = new ModelSelectDialog(models, state) { Opacity = 0, ShowInTaskbar = false })
        {
            dlg.Show();
            foreach (var b in dlg.Controls.OfType<TableLayoutPanel>().SelectMany(t => t.Controls.OfType<Button>()))
                Assert.InRange(b.Height, 20, 34);
            var itemRect = dlg.ModelList.GetItemRect(0);
            Assert.InRange(dlg.ModelList.ClientSize.Height - itemRect.Bottom, 0, 6);
            int colsSum = dlg.ModelList.Columns.Cast<ColumnHeader>().Sum(c => c.Width);
            Assert.Equal(dlg.ModelList.ClientSize.Width, colsSum, 2.0);
        }
    }

    [Fact]
    public void ManagerDraftPrefersDefaultStyleAndShortNameResolvesFromDgnLib()
    {
        var styles = new[]
        {
            new TextStyleOption { SourceKind = ResourceSourceKind.CurrentDgn, StyleName = "工程字体" },
            new TextStyleOption { SourceKind = ResourceSourceKind.DgnLib, SourceName = "A.dgnlib", StyleName = RulerDefinition.DefaultTextStyle },
        };
        using (var form = new ManagerForm(Tool1ManagerWinFormsTests.SampleLib(), textStyles: styles) { Opacity = 0, ShowInTaskbar = false })
        {
            form.Show();
            Assert.Equal("Arial 3.5 mm Ctr Bot（A.dgnlib）", form.Parameters.TextStyleCombo.Text);
        }
        using (var panel = new ParamPanel(null, styles))
        {
            var d = new RulerDefinition();
            panel.Bind(d, true);
            Assert.Equal("Arial 3.5 mm Ctr Bot（A.dgnlib）", panel.TextStyleCombo.Text);
            panel.StepBox.Text = "2";
            Assert.Equal(RulerDefinition.DefaultTextStyle, d.TextStyle); // 未改选样式，不改写原引用
            panel.TextStyleCombo.SelectedIndex = 0;
            Assert.Equal("工程字体", d.TextStyle);
        }
    }

    [Fact]
    public void TemplatePickerSurvivesRepeatedOpenSearchAndClose()
    {
        System.Exception error = null;
        System.Threading.ThreadExceptionEventHandler onError = (s, e) => error = error ?? e.Exception;
        Application.ThreadException += onError;
        try
        {
            using (var host = new Form { Opacity = 0, ShowInTaskbar = false })
            using (var picker = new TemplateTreePicker())
            {
                picker.LoadCatalog(() => Enumerable.Range(0, 1500).Select(i => $@"组{i % 12}\类{i % 60}\模板{i}").ToList());
                host.Controls.Add(picker);
                host.Show();
                for (int i = 0; i < 25; i++)
                {
                    picker.OpenDropDown();
                    foreach (var q in new[] { "组1", "模板14", "zz", "" })
                    {
                        picker.SearchBox.Text = q;
                        picker.Tree.Refresh();
                        Application.DoEvents();
                    }
                    if (i % 2 == 0) picker.CancelDropDown(); else picker.ActivateNode(TemplateTreePicker.FindNodeByPath(picker.Tree.Nodes, ""));
                    Application.DoEvents();
                }
            }
        }
        finally { Application.ThreadException -= onError; }
        Assert.Null(error);
    }

    [Fact]
    public void ListPickerSearchesCommitsAndKeepsValueOnEscape()
    {
        using (var host = new Form { Opacity = 0, ShowInTaskbar = false })
        using (var picker = new ListPicker { AllowEmpty = true, EmptyText = "激活图层（Default）" })
        {
            picker.Items.AddRange(new[] { "Default", "Road_Center", "Road_Edge" });
            host.Controls.Add(picker);
            host.Show();
            int changed = 0;
            picker.SelectedIndexChanged += (s, e) => changed++;
            Assert.Equal("激活图层（Default）", picker.DisplayText);

            Assert.True(picker.OpenDropDown());
            Assert.True(picker.IsDropDownOpen);
            Assert.Equal("", picker.Tree.SelectedNode.Tag);
            picker.SearchBox.Text = "roadedge";
            Assert.True(picker.ActivateNode(picker.Tree.SelectedNode));
            Assert.False(picker.IsDropDownOpen);
            Assert.Equal("Road_Edge", picker.DisplayText);
            Assert.Equal(1, changed);

            picker.OpenDropDown();
            Assert.Equal("", picker.SearchBox.Text);
            Assert.Equal("Road_Edge", picker.Tree.SelectedNode.Tag);
            picker.SearchBox.Text = "center";
            picker.CancelDropDown();
            Assert.Equal("Road_Edge", picker.DisplayText);

            picker.OpenDropDown();
            picker.ActivateNode(picker.Tree.Nodes[0]);
            Assert.Equal("", picker.SelectedItem);
            Assert.Equal("激活图层（Default）", picker.DisplayText);
            Assert.Equal(2, changed);
        }
    }

    [Fact]
    public void ManagerDraftUsesFirstAvailableStyleAndSelectedNodeStaysBlue()
    {
        var styles = new[]
        {
            new TextStyleOption { SourceKind = ResourceSourceKind.CurrentDgn, StyleName = "工程字体" },
            new TextStyleOption { SourceKind = ResourceSourceKind.CurrentDgn, StyleName = "标注" },
        };
        using (var form = new ManagerForm(Tool1ManagerWinFormsTests.SampleLib(), textStyles: styles) { Opacity = 0, ShowInTaskbar = false })
        {
            form.Show();
            Assert.Equal("工程字体", form.Parameters.TextStyleCombo.Text);
            form.Parameters.StepBox.Focus();
            var tree = form.StructureTree;
            Assert.False(tree.Focused);
            foreach (var node in new[] { tree.Nodes[0].Nodes[0], tree.Nodes[0].Nodes[0].Nodes[0] })
            {
                tree.SelectedNode = node;
                form.Parameters.StepBox.Focus();
                tree.Refresh();
                using (var bmp = new Bitmap(tree.Width, tree.Height))
                {
                    tree.DrawToBitmap(bmp, tree.ClientRectangle);
                    var b = node.Bounds;
                    Assert.Equal(SystemColors.Highlight.ToArgb(), bmp.GetPixel(b.Left + 2, b.Top + 2).ToArgb());
                }
            }
        }
    }

    [Fact]
    public void ModelSelectDialogPlacesBesideFloatingOrDockedParentWithoutCoveringOrOriginFallback()
    {
        var models = new[]
        {
            new ModelDescriptor { InternalId = 1, DisplayIndex = 1, Name = "Default" },
            new ModelDescriptor { InternalId = 2, DisplayIndex = 2, Name = "Plan_Model" },
        };
        var state = new ModelSelectionState();
        state.Initialize(models, "Default", null);
        var wa = Screen.PrimaryScreen.WorkingArea;

        // 1) 浮动父窗口位于屏幕中部偏左：紧邻右侧弹出，不重叠
        using (var parent = new Form { FormBorderStyle = FormBorderStyle.FixedToolWindow, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(wa.Left + 180, wa.Top + 140, 280, 260), Opacity = 0, ShowInTaskbar = false })
        using (var panel = new ToolSettingsPanel { Dock = DockStyle.Fill })
        {
            parent.Controls.Add(panel);
            parent.Show();
            using (var dlg = new ModelSelectDialog(models, state, null, panel) { Opacity = 0, ShowInTaskbar = false })
            {
                dlg.Show();
                Assert.True(dlg.Left >= parent.Right);
                Assert.InRange(dlg.Left - parent.Right, 4, 16);
                Assert.Equal(parent.Top, dlg.Top);
                Assert.False(dlg.Bounds.IntersectsWith(parent.Bounds));
            }
        }

        // 2) 浮动父窗口靠近屏幕右边缘：紧邻左侧弹出，不重叠、不飞到屏幕最左 (0,0)
        using (var parentRight = new Form { FormBorderStyle = FormBorderStyle.FixedToolWindow, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(wa.Right - 300, wa.Top + 120, 280, 260), Opacity = 0, ShowInTaskbar = false })
        using (var panelRight = new ToolSettingsPanel { Dock = DockStyle.Fill })
        {
            parentRight.Controls.Add(panelRight);
            parentRight.Show();
            using (var dlg = new ModelSelectDialog(models, state, null, panelRight) { Opacity = 0, ShowInTaskbar = false })
            {
                dlg.Show();
                Assert.True(dlg.Right <= parentRight.Left);
                Assert.InRange(parentRight.Left - dlg.Right, 4, 16);
                Assert.Equal(parentRight.Top, dlg.Top);
                Assert.True(dlg.Left > wa.Left + 100);
                Assert.False(dlg.Bounds.IntersectsWith(parentRight.Bounds));
            }
        }

        // 3) 面板停靠在大型主窗口内：锚定停靠面板本身而非大主窗口外框
        using (var bigMain = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(wa.Left + 20, wa.Top + 20, System.Math.Min(1400, wa.Width - 40), System.Math.Min(850, wa.Height - 40)), Opacity = 0, ShowInTaskbar = false })
        using (var dockHost = new Panel { Bounds = new Rectangle(300, 90, 270, 240) })
        using (var panelDocked = new ToolSettingsPanel { Dock = DockStyle.Fill })
        {
            dockHost.Controls.Add(panelDocked);
            bigMain.Controls.Add(dockHost);
            bigMain.Show();
            var resolved = ModelSelectDialog.ResolveAnchorBounds(panelDocked, null);
            Assert.NotEqual(bigMain.Bounds, resolved);
        }
    }

    [Fact]
    public void CursorHudRendersBlueHighlightWithoutExtraTitleAndSupportsCivilFields()
    {
        try
        {
            CursorHud.Clear();
            CursorHud.SetPrompt("↑↓/←→ 切换轴向，Enter 或左键确认，右键返回");
            CursorHud.SetOptions(new OptionGroup
            {
                Title = "统一轴向",
                Labels = new[] { "X 轴（7 条）", "Y 轴（5 条）" },
                Current = 1,
            }, 1);

            string desc = CursorHud.Describe();
            Assert.DoesNotContain("方向键切换，Enter 采用", desc);
            Assert.Contains("▶Y 轴（5 条）", desc);

            using (var bmp = CursorHud.RenderSnapshotBitmap())
            {
                // 校验存在蓝底高亮像素（B 显著大于 R）
                bool hasBlueHighlight = Enumerable.Range(0, bmp.Height).Any(y =>
                    Enumerable.Range(0, bmp.Width).Count(x =>
                    {
                        var c = bmp.GetPixel(x, y);
                        return c.B > 170 && c.R < 30;
                    }) > 40);
                Assert.True(hasBlueHighlight);
            }

            CursorHud.SetOptions(null, 0);
            CursorHud.SetFields(new[]
            {
                new HudField { Label = "增量", ValueText = "+2.500m", ShowLockBox = true, IsLocked = true, IsEditable = true, CanSwitchMode = true },
            });
            CursorHud.SetPrompt("长度 9.496 m，左键确认，右键返回");
            string civilDesc = CursorHud.Describe();
            Assert.Contains("[☑]增量=+2.500m", civilDesc);
            using (var civilBmp = CursorHud.RenderSnapshotBitmap())
            {
                Assert.True(civilBmp.Width >= 140 && civilBmp.Height >= 40);
            }

            // 非构造参数调整三行参数同时展示，焦点行高亮
            CursorHud.SetPrompt("");
            CursorHud.SetFields(new[]
            {
                new HudField { Label = "基准高程", ValueText = "0.000m", IsEditable = false },
                new HudField { Label = "竖向放大倍数", ValueText = "1.500", IsEditable = true },
                new HudField { Label = "偏移距离", ValueText = "-0.250m", IsEditable = false },
            });
            string npDesc = CursorHud.Describe();
            Assert.Contains("基准高程=0.000m", npDesc);
            Assert.Contains("竖向放大倍数=1.500", npDesc);
            Assert.Contains("偏移距离=-0.250m", npDesc);
        }
        finally
        {
            CursorHud.Clear();
        }
    }

    [Fact]
    public void ToolSettingsPanelSilentSyncUpdatesLiveValuesWithoutValidationSpam()
    {
        var errors = new System.Collections.Generic.List<string>();
        double val = 5.0;
        bool locked = false;
        using (var panel = new ToolSettingsPanel { StatusSink = errors.Add })
        {
            var (cb, tb) = panel.AddLockedNumber("长度(m)", () => val, v => val = v, () => locked, b => locked = b);
            panel.SetSilentText(tb, "0.025"); // 鼠标靠近起点的临时长度不应误报 V-154
            Assert.Equal("0.025", tb.Text);
            Assert.Equal(SystemColors.Window, tb.BackColor);
            Assert.Empty(errors);

            panel.SetSilentText(tb, "8.320");
            cb.Checked = true; // 手动勾选锁定复选框应直接采用当前显示的动态值 8.320
            Assert.True(locked);
            Assert.Equal(8.32, val, 6);
        }
    }
}