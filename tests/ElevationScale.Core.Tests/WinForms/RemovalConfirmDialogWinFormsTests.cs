using System.Collections.Generic;
using System.Windows.Forms;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.UI;
using Xunit;

public class RemovalConfirmDialogWinFormsTests
{
    [Fact]
    public void TC_T6_01_04_05_06_ThreeColumnsTwoLineHeader_DefaultFocusCancel_CheckboxUpdatesCountsAndDisablesConfirm()
    {
        var candidates = new List<RulerRecord>
        {
            // 活动 Model：1 条结构不完整且不可见标尺 + 1 条已锁定标尺 + 1 条 I-5-A 损坏标尺（不计入任何列）+ 1 条 I-5-B 损坏标尺（计入中间列）
            new RulerRecord
            {
                Model = "Default", GroupName = "T1_1m_AA00", Visible = false,
                Facts = new GroupFacts { Data = new InstanceCodec.DecodeResult { Status = InstanceCodec.DecodeStatus.Ok, Instance = new RulerInstance() } },
                Assessment = new Assessment { Status = RulerStatus.Incomplete, Flags = IncFlags.I1_MissingMember }
            },
            new RulerRecord
            {
                Model = "Default", GroupName = "T1_1m_AA01", Visible = true,
                Facts = new GroupFacts(),
                Assessment = new Assessment { Status = RulerStatus.Complete, Locked = true }
            },
            new RulerRecord
            {
                Model = "Default", GroupName = "BrokenA", Visible = true,
                Facts = new GroupFacts(),
                Assessment = new Assessment { Status = RulerStatus.DataDamagedA }
            },
            new RulerRecord
            {
                Model = "Default", GroupName = "BrokenB", Visible = true,
                Facts = new GroupFacts(),
                Assessment = new Assessment { Status = RulerStatus.DataDamagedB }
            },
        };

        using (var dlg = new RemovalConfirmDialog(isDelete: true, candidates, activeModel: "Default", initialIncludeIncomplete: true))
        {
            dlg.CreateControl();

            // 三列与双行表头核对（V-131-L）
            Assert.Equal(3, dlg.Grid.Columns.Count);
            Assert.Equal("Model", dlg.Grid.Columns[0].HeaderText);
            Assert.Equal("不可删除的标尺\n(参考文件/已锁定/数据损坏)", dlg.Grid.Columns[1].HeaderText);
            Assert.Equal("删除数量", dlg.Grid.Columns[2].HeaderText);

            // 默认焦点在“取消删除”（V-131-A）
            Assert.Same(dlg.CancelActionButton, dlg.ActiveControl);
            Assert.Same(dlg.CancelActionButton, dlg.CancelButton);

            // 初始勾选“删除不完整的标尺”：M=1，H=1，中间列=2（已锁定 + I-5-B，不含 I-5-A）
            Assert.Contains("将删除 1 个 Model 中的 1 条高程标尺（其中 1 条当前不可见）", dlg.HeaderLabel.Text);
            Assert.Equal("2", dlg.Grid.Rows[0].Cells[1].Value.ToString());
            Assert.Equal("1", dlg.Grid.Rows[0].Cells[2].Value.ToString());
            Assert.True(dlg.ConfirmButton.Enabled);

            // 取消勾选“删除不完整的标尺”（V-131-F / T6-11）：结构不完整标尺不计入任何列，M=0，H=0（省略括号），确认按钮灰显
            dlg.IncludeIncompleteCheckBox.Checked = false;
            Assert.Equal("是否删除选中的高程标尺？将删除 0 个 Model 中的 0 条高程标尺", dlg.HeaderLabel.Text);
            Assert.Equal("2", dlg.Grid.Rows[0].Cells[1].Value.ToString());
            Assert.Equal("0", dlg.Grid.Rows[0].Cells[2].Value.ToString());
            Assert.False(dlg.ConfirmButton.Enabled);
        }
    }
}
