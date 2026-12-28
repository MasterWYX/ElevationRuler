using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ElevationScale.Core;
using ElevationScale.Core.Library;
using ElevationScale.UI;

// Renders the manager the way the host would at a given DPI and reports every border that is cut off.
//   LayoutProbe <out.png> [--aware] [--sim <dpi>] [--adjust]
// --aware : real system-DPI-aware process (what ORD is without a compatibility override)
// --sim   : DPI-unaware process, WinForms told the device DPI is <dpi>, fonts enlarged to match (approximation)
static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    sealed class MemFs : ILibraryFileAccess
    {
        public string Text;
        public bool IsDirectory(string p) => false;
        public bool Exists(string p) => true;
        public bool IsWritable(string p) => true;
        public string ReadAllText(string p) => Text;
        public void WriteAllTextAtomic(string p, string t) => Text = t;
    }

    [STAThread]
    static int Main(string[] args)
    {
        string png = args[0];
        bool aware = args.Contains("--aware");
        bool adjust = args.Contains("--adjust");
        int sim = 0;
        int i = Array.IndexOf(args, "--sim");
        if (i >= 0) sim = int.Parse(args[i + 1]);
        if (aware) SetProcessDPIAware();
        Application.EnableVisualStyles();
        string fontName = null; int fi = Array.IndexOf(args, "--font"); if (fi >= 0) fontName = args[fi + 1];
        bool quiet = args.Contains("--quiet");

        var helper = typeof(Control).Assembly.GetType("System.Windows.Forms.DpiHelper");
        const BindingFlags F = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        // Force initialisation, then override.
        _ = helper.GetProperty("DeviceDpi", F).GetValue(null);
        if (sim > 0)
        {
            helper.GetField("deviceDpi", F).SetValue(null, (double)sim);
            helper.GetField("logicalToDeviceUnitsScalingFactor", F).SetValue(null, 0.0);
        }
        Console.WriteLine("DpiHelper: " + string.Join(", ", helper.GetFields(F)
            .Where(f => f.FieldType.IsPrimitive).Select(f => f.Name + "=" + f.GetValue(null))));

        var defs = new[]
        {
            new RulerDefinition { DefinitionId = "10000000-0000-0000-0000-000000000001", StyleNo = 1, Name = "1m" },
            new RulerDefinition { DefinitionId = "10000000-0000-0000-0000-000000000002", StyleNo = 1, Name = "0.5m", ElevationStep = 0.5 },
            new RulerDefinition { DefinitionId = "10000000-0000-0000-0000-000000000003", StyleNo = 2, Name = "2m", ElevationStep = 2.0 },
        };
        var lib = DefinitionLibrary.Open("C:\\cfg\\lib.xml", new MemFs { Text = DefinitionLibrary.BuildDocument(defs).ToString() });

        int bad = 0;
        using (var form = adjust
            ? new ManagerForm(lib, ManagerForm.Mode.ConstructAdjust, defs[0], "T1_1m_AA00")
            : new ManagerForm(lib))
        {
            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(40, 40);
            if (sim > 0 || fontName != null) form.Font = new Font(fontName ?? form.Font.FontFamily.Name, form.Font.SizeInPoints * (sim > 0 ? sim : 96) / 96f, form.Font.Style);
            form.Show();
            Application.DoEvents();
            Application.DoEvents();

            var p = form.Parameters;
            Console.WriteLine($"DeviceDpi={form.DeviceDpi} font={form.Font.Name} {form.Font.SizeInPoints}pt h={form.Font.Height}px");
            Console.WriteLine($"form={form.Size} client={form.ClientSize} work={Screen.FromControl(form).WorkingArea}");
            Console.WriteLine($"params bounds={p.Bounds} client={p.ClientSize} pad={p.Padding} pref={p.GetPreferredSize(new Size(p.Width, 0))} scroll={p.AutoScroll}/{p.VerticalScroll.Visible}");
            Console.WriteLine($"cols={string.Join(",", p.GetColumnWidths())} parent={p.Parent.ClientSize} parentPad={p.Parent.Padding}");

            // Every editor must sit inside its own table cell and clear of the section frame.
            var colW = p.GetColumnWidths();
            int cellLeft = p.Padding.Left + colW[0], cellRight = cellLeft + colW[1];
            foreach (Control c in p.Controls)
            {
                var b = c.Bounds;
                bool isLabel = c is Label;
                var problems = new List<string>();
                if (b.Left < 0 || b.Right > p.ClientSize.Width || (b.Bottom > p.ClientSize.Height && !p.VerticalScroll.Visible)) problems.Add("outside pane");
                if (!isLabel && (b.Left < cellLeft || b.Right > cellRight)) problems.Add($"overflows cell {cellLeft}..{cellRight}");
                if (isLabel && p.GetColumnSpan(c) == 1 && b.Right > cellLeft) problems.Add("label overlaps editor");
                if (c is TextBox tb && tb.Height < tb.PreferredHeight) problems.Add("too short");
                if (problems.Count > 0) bad++;
                if (!quiet || problems.Count > 0)
                    Console.WriteLine($"  {(problems.Count == 0 ? "ok " : "BAD")} {c.GetType().Name,-18} {b} {(isLabel ? "'" + c.Text + "'" : "")} {string.Join("; ", problems)}");
            }
            // Left pane boxes.
            foreach (var c in new Control[] { form.SearchBox.Parent.Parent, form.StructureTree.Parent.Parent, form.Preview })
            {
                var host = c.Parent;
                bool ok = c.Left >= 0 && c.Top >= 0 && c.Right <= host.ClientSize.Width && c.Bottom <= host.ClientSize.Height;
                if (!ok) bad++;
                if (!quiet || !ok) Console.WriteLine($"  {(ok ? "ok " : "BAD")} left box {c.GetType().Name} {c.Bounds} in {host.ClientSize}");
            }
            if (p.JustificationCombo.Bottom > p.ClientSize.Height && !p.VerticalScroll.Visible) { bad++; Console.WriteLine("  BAD content taller than pane and no scroll bar"); }
            if (p.HorizontalScroll.Visible) { bad++; Console.WriteLine("  BAD horizontal scroll bar"); }
            if (p.VerticalScroll.Visible)
            {
                // Scroll to the end: the last row and the last frame must become reachable.
                p.AutoScrollPosition = new Point(0, 100000);
                Application.DoEvents();
                bool reach = p.JustificationCombo.Bottom + 4 <= p.ClientSize.Height - 1;
                if (!reach) bad++;
                Console.WriteLine($"  {(reach ? "ok " : "BAD")} scrolled to end: last editor bottom={p.JustificationCombo.Bottom} pane h={p.ClientSize.Height}");
            }
            using (var bmp = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
                bmp.Save(png, ImageFormat.Png);
            }
            // Parameter pane on its own, enlarged so single-pixel borders are visible.
            p.Refresh();
            using (var bmp = new Bitmap(p.Width, p.Height))
            {
                p.DrawToBitmap(bmp, new Rectangle(Point.Empty, p.Size));
                int k = Math.Max(1, (int)Math.Round(288.0 / Math.Max(96, form.DeviceDpi)));
                using (var big = new Bitmap(bmp.Width * k, bmp.Height * k))
                using (var g = Graphics.FromImage(big))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    g.DrawImage(bmp, 0, 0, big.Width, big.Height);
                    big.Save(System.IO.Path.ChangeExtension(png, null) + "-params.png", ImageFormat.Png);
                }
                // Section frames, read back from the rendered pane: every edge must be drawn in full and no
                // editor may touch it. Geometry mirrors ParamPanel.OnPaint.
                int bg = p.BackColor.ToArgb();
                var heads = p.Controls.OfType<Label>().Where(l => p.GetColumnSpan(l) == 2).OrderBy(l => l.Top).ToList();
                int cw = p.ClientSize.Width, ch = p.ClientSize.Height;
                for (int s = 0; s < heads.Count; s++)
                {
                    int top = heads[s].Top + heads[s].Height / 2;
                    int bottom = s < heads.Count - 1 ? heads[s + 1].Top - 3 : p.JustificationCombo.Bottom + 4;
                    int left = 1, right = cw - 2;
                    var miss = new List<string>();
                    if (bottom > ch - 1 && !p.VerticalScroll.Visible) miss.Add($"bottom edge y={bottom} below pane h={ch}");
                    int y0 = Math.Max(top, 0), y1 = Math.Min(bottom, ch - 1);
                    int gapL = Enumerable.Range(y0, Math.Max(0, y1 - y0 + 1)).Count(y => bmp.GetPixel(left, y).ToArgb() == bg);
                    int gapR = Enumerable.Range(y0, Math.Max(0, y1 - y0 + 1)).Count(y => bmp.GetPixel(right, y).ToArgb() == bg);
                    int gapB = bottom <= ch - 1 ? Enumerable.Range(left, right - left + 1).Count(x => bmp.GetPixel(x, bottom).ToArgb() == bg) : 0;
                    if (gapL > 0) miss.Add($"left edge {gapL}px missing");
                    if (gapR > 0) miss.Add($"right edge {gapR}px missing");
                    if (gapB > 0) miss.Add($"bottom edge {gapB}px missing");
                    foreach (var c in p.Controls.Cast<Control>().Where(c => !(c is Label) && c.Top >= top && c.Bottom <= bottom + 1))
                        if (c.Right > right - 1 || c.Left < left + 2 || c.Bottom > bottom - 1) { miss.Add($"{c.GetType().Name} at {c.Bounds} touches frame"); break; }
                    if (miss.Count > 0) bad++;
                    Console.WriteLine($"  {(miss.Count == 0 ? "ok " : "BAD")} frame '{heads[s].Text}' x={left}..{right} y={top}..{bottom} pane={cw}x{ch} {string.Join("; ", miss)}");
                }
            }
            form.Close();
        }
        Console.WriteLine("BAD=" + bad);
        return 0;
    }
}
