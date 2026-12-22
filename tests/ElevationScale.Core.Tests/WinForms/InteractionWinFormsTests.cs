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
    public void SettingsPanelFitsItsRowsAndModelRowIsOnlyAButton()
    {
        using (var panel = new ToolSettingsPanel())
        {
            panel.AddCombo("删除范围", new[] { "选择集" }, "选择集", _ => { });
            int one = panel.CompactSize(270).Height;
            Assert.InRange(one, 24, 50);
            var btn = panel.AddModelSelectButton(() => "1 个 Model", () => { });
            Assert.InRange(panel.CompactSize(270).Height - one, 20, 40);
            Assert.Equal(3, panel.Table.GetColumnSpan(btn));
            Assert.DoesNotContain(panel.Table.Controls.OfType<Label>(), l => l.Text == "Model选择");
            Assert.StartsWith("⚙ Model选择", btn.Text);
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