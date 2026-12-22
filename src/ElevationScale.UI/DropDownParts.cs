using System.Drawing;
using System.Windows.Forms;

namespace ElevationScale.UI
{
    /// <summary>带标准下拉箭头的显示框，供定义树与元素模板树共用。</summary>
    internal sealed class DropButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Enabled ? SystemColors.Window : SystemColors.Control);
            ControlPaint.DrawBorder(g, ClientRectangle, Focused ? SystemColors.Highlight : SystemColors.ControlDark, ButtonBorderStyle.Solid);
            int arrow = System.Math.Min(Height - 2, LogicalToDeviceUnits(19));
            if (arrow < 2 || Width <= arrow + 6) return;
            var rect = new Rectangle(Width - arrow - 1, 1, arrow, Height - 2);
            if (ComboBoxRenderer.IsSupported)
                ComboBoxRenderer.DrawDropDownButton(g, rect, Enabled
                    ? System.Windows.Forms.VisualStyles.ComboBoxState.Normal
                    : System.Windows.Forms.VisualStyles.ComboBoxState.Disabled);
            else ControlPaint.DrawComboButton(g, rect, Enabled ? ButtonState.Normal : ButtonState.Inactive);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(4, 1, rect.Left - 5, Height - 2),
                Enabled ? ForeColor : SystemColors.GrayText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>仅含齿轮图标的按钮。</summary>
    internal sealed class GearButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float r = System.Math.Min(Width, Height) * 0.3f;
            g.TranslateTransform(Width / 2f, Height / 2f);
            var color = Enabled ? Color.FromArgb(70, 70, 70) : SystemColors.GrayText;
            using (var tooth = new Pen(color, r * 0.42f))
            using (var ring = new Pen(color, r * 0.36f))
            {
                for (int i = 0; i < 8; i++)
                {
                    g.DrawLine(tooth, 0, -r * 0.7f, 0, -r * 1.12f);
                    g.RotateTransform(45);
                }
                g.DrawEllipse(ring, -r * 0.62f, -r * 0.62f, r * 1.24f, r * 1.24f);
            }
        }
    }
    internal static class TreeHighlight
    {
        /// <summary>选中项始终蓝底白字，焦点移到右侧参数区后也不褪成灰色。</summary>
        public static void Attach(TreeView tree, System.Func<TreeNode, bool> alsoSelected = null)
        {
            tree.HideSelection = false;
            tree.DrawMode = TreeViewDrawMode.OwnerDrawText;
            tree.DrawNode += (s, e) =>
            {
                if (e.Bounds.Width <= 0 || e.Bounds.Height <= 0 || e.Node.IsEditing) return;
                bool on = tree.Enabled && (e.Node.IsSelected || alsoSelected?.Invoke(e.Node) == true);
                var font = e.Node.NodeFont ?? tree.Font;
                var box = new Rectangle(e.Bounds.X, e.Bounds.Y,
                    System.Math.Max(e.Bounds.Width, TextRenderer.MeasureText(e.Node.Text, font).Width), e.Bounds.Height);
                using (var b = new SolidBrush(on ? SystemColors.Highlight : tree.BackColor)) e.Graphics.FillRectangle(b, box);
                TextRenderer.DrawText(e.Graphics, e.Node.Text, font, box,
                    on ? SystemColors.HighlightText : tree.Enabled ? tree.ForeColor : SystemColors.GrayText,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            };
        }
    }
}