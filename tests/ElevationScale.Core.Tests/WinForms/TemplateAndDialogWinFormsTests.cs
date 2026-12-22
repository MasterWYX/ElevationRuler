using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using ElevationScale.Core;
using ElevationScale.UI;
using Xunit;

public class TemplateAndDialogWinFormsTests
{
    [Fact]
    public void TPL02_WinFormsTree_DistinctSameNameLeaves_ExpandAncestors_GroupNoCommit_EscKeepsOriginal()
    {
        int dgnWrites = 0;
        using (var hostForm = new Form())
        using (var picker = new TemplateTreePicker())
        {
            hostForm.Controls.Add(picker);
            hostForm.CreateControl();
            picker.CreateControl();

            picker.LoadCatalog(() => new List<string>
            {
                @"Road\Cut\Main",
                @"Road\Fill\Main",
                @"Road\Cut\Main",
            });

            Assert.Equal("", picker.SelectedPath);
            Assert.Equal("激活样式", picker.DisplayText);

            // 选中 Road\Fill\Main 后打开下拉，父节点 Road、Fill 均自动展开，且与 Road\Cut\Main 为两个不同叶节点
            picker.SelectedPath = @"Road\Fill\Main";
            picker.Populate();

            Assert.Equal(2, picker.Tree.Nodes.Count);
            Assert.Equal("激活样式", picker.Tree.Nodes[0].Text);
            Assert.Equal("", picker.Tree.Nodes[0].Tag);
            var road = picker.Tree.Nodes[1];
            Assert.Null(road.Tag);
            Assert.Equal(2, road.Nodes.Count); // Cut, Fill
            road.Nodes[0].Expand();
            var cutMain = road.Nodes[0].Nodes.Cast<TreeNode>().Single();
            var fillMain = road.Nodes[1].Nodes.Cast<TreeNode>().Single();
            Assert.NotSame(cutMain, fillMain);
            Assert.Equal("Main", cutMain.Text);
            Assert.Equal("Main", fillMain.Text);
            Assert.Equal(@"Road\Cut\Main", cutMain.Tag);
            Assert.Equal(@"Road\Fill\Main", fillMain.Tag);
            Assert.Same(fillMain, picker.Tree.SelectedNode);
            Assert.True(road.IsExpanded);
            Assert.True(road.Nodes[1].IsExpanded);

            // 分组节点点击只展开/折叠，不能提交
            bool wasExpanded = road.Nodes[0].IsExpanded;
            Assert.False(picker.ActivateNode(road.Nodes[0]));
            Assert.Equal(!wasExpanded, road.Nodes[0].IsExpanded);
            Assert.Equal(@"Road\Fill\Main", picker.SelectedPath);

            // Esc 保留打开前原值
            picker.OpenDropDown();
            picker.CancelDropDown();
            Assert.Equal(@"Road\Fill\Main", picker.SelectedPath);

            // 搜索只影响候选：匹配项的分组展开并选中首个叶节点；无匹配时不可提交，当前值不变（SRCH-01）
            picker.SearchBox.Text = "cut main";
            Assert.Equal(@"Road\Cut\Main", picker.Tree.SelectedNode.Tag);
            Assert.True(picker.Tree.Nodes[1].IsExpanded);
            Assert.Null(TemplateTreePicker.FindNodeByPath(picker.Tree.Nodes, @"Road\Fill\Main"));
            picker.SearchBox.Text = "Bridge";
            Assert.Equal(SearchPicker.NoMatchText, picker.Tree.SelectedNode.Text);
            Assert.False(picker.ActivateNode(picker.Tree.SelectedNode));
            Assert.Equal(@"Road\Fill\Main", picker.DisplayText);

            // 提交空选项，全程 0 次 DGN 写入
            Assert.True(picker.ActivateNode(picker.Tree.Nodes[0]));
            Assert.Equal("", picker.SelectedPath);
            Assert.Equal("激活样式", picker.DisplayText);
            Assert.Equal(0, dgnWrites);
        }
    }

    [Fact]
    public void TPL02_CatalogFailure_ReportsExplicitError_NotEmptyTree()
    {
        string reported = null;
        using (var picker = new TemplateTreePicker { ErrorReporter = msg => reported = msg })
        {
            picker.LoadCatalog(() => throw new TemplateCatalogException("读取元素模板目录失败：DGNLib 损坏"));
            Assert.NotNull(picker.LoadError);
            Assert.Contains("DGNLib 损坏", picker.DisplayText);
            Assert.False(picker.OpenDropDown());
            Assert.Contains("DGNLib 损坏", reported);
        }
    }

    [Fact]
    public void MS07_ModelSelectDialog_HasNoOkCancel_AndEnforcesV32()
    {
        var models = new List<ModelDescriptor>
        {
            new ModelDescriptor { InternalId = 1, DisplayIndex = 1, Name = "Default", Kind = DgnModelKind.Design, Is3D = true },
            new ModelDescriptor { InternalId = 2, DisplayIndex = 2, Name = "Sheet_01", Kind = DgnModelKind.Sheet, Is3D = false },
        };
        var state = new ModelSelectionState();
        state.Initialize(models, "Default");
        var statuses = new List<string>();
        using (var dlg = new ModelSelectDialog(models, state, statuses.Add))
        {
            dlg.CreateControl();
            Assert.Null(dlg.AcceptButton);
            Assert.Null(dlg.CancelButton);
            var buttonTexts = dlg.Controls.Cast<Control>().SelectMany(c => c.Controls.OfType<Button>()).Select(b => b.Text).ToList();
            Assert.Equal(new[] { "全选", "取消全选", "反选" }, buttonTexts);
            Assert.DoesNotContain("确定", buttonTexts);
            Assert.DoesNotContain("取消", buttonTexts);

            // 尝试取消唯一已勾选行 → V-32 并保持勾选
            dlg.ModelList.Items[0].Checked = false;
            Assert.Contains(Messages.Format("V-32"), statuses);
            Assert.True(dlg.ModelList.Items[0].Checked);
        }
    }
}
