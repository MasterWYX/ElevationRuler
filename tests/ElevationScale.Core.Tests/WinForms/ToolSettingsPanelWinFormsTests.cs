using System.Collections.Generic;
using System.Windows.Forms;
using ElevationScale.Core;
using ElevationScale.UI;
using Xunit;

public class ToolSettingsPanelWinFormsTests
{
    [Fact]
    public void WarnDuringTypingWithoutCommittingOrLocking()
    {
        using (var panel = new ToolSettingsPanel())
        {
            double k = 2;
            var number = panel.AddNumber("放大倍数", () => k, v => k = v, mustBePositive: true);
            number.Text = "-1";
            Assert.Contains("大于", panel.ToolTipControl.GetToolTip(number));
            number.Text = "3";
            Assert.True(string.IsNullOrEmpty(panel.ToolTipControl.GetToolTip(number)));
            Assert.Equal(2, k);
            var name = panel.AddText("新标尺名称", "1m", _ => { }, definitionName: true);
            name.Text = "桥/梁";
            Assert.Contains("名称", panel.ToolTipControl.GetToolTip(name));
            var filter = panel.AddText("图层", "", _ => { });
            filter.Text = "桥/梁";
            Assert.True(string.IsNullOrEmpty(panel.ToolTipControl.GetToolTip(filter)));
        }
    }

    [Fact]
    public void TC_T3_03_LockedNumber_LeftCheckboxTooltip_EnterLocks_EndUnlocks_InvalidRestores()
    {
        var statuses = new List<string>();
        double len = 5.0;
        bool locked = false;

        using (var host = new Form())
        using (var panel = new ToolSettingsPanel { StatusSink = statuses.Add })
        {
            host.Controls.Add(panel);
            host.CreateControl();
            panel.CreateControl();

            var (cb, tb) = panel.AddLockedNumber("长度(m)", () => len, v => len = v, () => locked, b => locked = b);
            Assert.Equal("", cb.Text); // 不显示“锁定”文字
            Assert.Equal("锁定长度", panel.ToolTipControl.GetToolTip(cb));
            Assert.Equal(0, panel.Table.GetColumn(cb)); // 位于条目最左端（标签之前）

            // 输入 3.25 后按 Enter → 自动提交并勾选锁定
            tb.Text = "3.25";
            typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(tb, new object[] { new KeyEventArgs(Keys.Enter) });
            Assert.Equal(3.25, len, 6);
            Assert.True(locked);
            Assert.True(cb.Checked);

            // 输入 0.05 (<0.1m) 按 Enter → V-154，保留原值 3.250
            tb.Text = "0.05";
            typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(tb, new object[] { new KeyEventArgs(Keys.Enter) });
            Assert.Equal(3.25, len, 6);
            Assert.Equal("3.250", tb.Text);
            Assert.Contains(Messages.Format("V-154"), statuses);

            // 按 End 键 → 自动解除锁定
            typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(tb, new object[] { new KeyEventArgs(Keys.End) });
            Assert.False(locked);
            Assert.False(cb.Checked);
        }
    }

    [Theory]
    [InlineData(9f)]
    [InlineData(13.5f)]
    [InlineData(18f)]
    public void TC_UI_01_And_DefinitionTreePicker_HighDpiScalingAndCategoryGroupBehavior(float fontPt)
    {
        var defs = new[]
        {
            new RulerDefinition { DefinitionId = "10000000-0000-0000-0000-000000000001", StyleNo = 1, Name = "1m" },
            new RulerDefinition { DefinitionId = "20000000-0000-0000-0000-000000000002", StyleNo = 3, Name = "2m_桥梁" },
        };

        using (var font = new System.Drawing.Font("Microsoft YaHei UI", fontPt))
        using (var host = new Form { Font = font, ClientSize = new System.Drawing.Size(420, 400) })
        using (var panel = new ToolSettingsPanel { Font = font, Dock = DockStyle.Fill })
        using (var defPicker = new DefinitionTreePicker { AllowEmpty = true })
        {
            defPicker.LoadDefinitions(defs);
            defPicker.SelectedDefinition = defs[1];
            panel.AddCustom("高程标尺定义", defPicker);
            panel.AddCombo("轴向", new[] { "自动", "X", "Y", "Z" }, "自动", _ => { });
            panel.AddNumber("基准高程(m)", () => 0.0, _ => { });
            panel.AddLockedNumber("长度(m)", () => 5.0, _ => { }, () => false, _ => { });

            host.Controls.Add(panel);
            host.CreateControl();
            panel.PerformLayout();

            // 验证 DefinitionTreePicker 分类分组不可提交、叶定义可提交
            defPicker.BuildTree();
            Assert.Equal("样式03/2m_桥梁", defPicker.DisplayText);
            var catNode = defPicker.Tree.Nodes[1]; // [0]=空选项, [1]=样式01, [2]=样式03
            Assert.Null(catNode.Tag);
            Assert.False(defPicker.ActivateNode(catNode)); // 分类节点仅展开/折叠，不可选中提交
            Assert.Equal("样式03/2m_桥梁", defPicker.DisplayText);

            var leafNode = catNode.Nodes[0];
            Assert.True(defPicker.ActivateNode(leafNode));
            Assert.Equal("样式01/1m", defPicker.DisplayText);

            // 验证 100%/150%/200% 字号下右侧输入控件无负宽或严重裁切
            foreach (Control c in panel.Table.Controls)
            {
                if (panel.Table.GetColumn(c) == 2)
                    Assert.True(c.Width >= 100);
            }
        }
    }
}
