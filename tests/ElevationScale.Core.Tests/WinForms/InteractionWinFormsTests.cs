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
            Assert.True(dlg.ClientSize.Width >= 400);
            foreach (var c in new Control[] { dlg.HeaderLabel, dlg.Grid, dlg.IncludeIncompleteCheckBox, dlg.ConfirmButton, dlg.CancelActionButton })
            {
                var r = dlg.RectangleToClient(c.Parent.RectangleToScreen(c.Bounds));
                Assert.True(dlg.ClientRectangle.Contains(r), $"{c.Text} {r} 超出 {dlg.ClientRectangle}");
            }
            Assert.Equal(dlg.Grid.ClientSize.Width, dlg.Grid.Columns.Cast<DataGridViewColumn>().Sum(c => c.Width), 3.0);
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
}