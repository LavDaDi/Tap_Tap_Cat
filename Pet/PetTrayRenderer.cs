using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TapTapCat;

internal sealed class PetTrayRenderer : ToolStripProfessionalRenderer
{
    private readonly Palette palette;
    private readonly Color ink = DesktopTheme.DrawingColor("Ink");
    private readonly Color muted = DesktopTheme.DrawingColor("Muted");
    private readonly Color accent = DesktopTheme.DrawingColor("Plum");
    private readonly Color danger = DesktopTheme.DrawingColor("DiffRemovedInk");

    internal PetTrayRenderer() : this(new Palette()) { }

    private PetTrayRenderer(Palette palette) : base(palette)
    {
        this.palette = palette;
        RoundedEdges = false;
    }

    private sealed class Palette : ProfessionalColorTable
    {
        private readonly Color panel = DesktopTheme.DrawingColor("AssistantMenu");
        private readonly Color line = DesktopTheme.DrawingColor("Line");
        internal Color Hover { get; } = DesktopTheme.DrawingColor("AssistantMenuHover");

        public override Color ToolStripDropDownBackground => panel;
        public override Color ImageMarginGradientBegin => panel;
        public override Color ImageMarginGradientMiddle => panel;
        public override Color ImageMarginGradientEnd => panel;
        public override Color MenuBorder => line;
        public override Color SeparatorDark => line;
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled)
            return;

        int inset = Scale(e.Graphics, 4);
        var bounds = new Rectangle(inset, 1, e.Item.Width - 2 * inset, e.Item.Height - 2);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        int corner = Scale(e.Graphics, 5);
        var previousSmoothing = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(palette.Hover);
        e.Graphics.FillRoundedRectangle(brush, bounds, new Size(corner, corner));
        e.Graphics.SmoothingMode = previousSmoothing;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Name switch
        {
            "TrayHeading" => ink,
            "Exit" => danger,
            _ => e.Item.Enabled ? ink : muted
        };
        if (e.Item.Enabled)
            base.OnRenderItemText(e);
        else
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, e.TextColor, e.TextFormat);

        string? glyph = e.Item.Name switch
        {
            "Assistant" => "\uE8BD",
            "MiniChat" => "\uE8A7",
            "Workplaces" => "\uE7F4",
            "Settings" => "\uE713",
            "PetVisibility" => "\uE890",
            "Focus" => "\uE916",
            "Exit" => "\uE8BB",
            _ => null
        };
        if (glyph is null) return;

        int gutter = e.TextRectangle.Left - Scale(e.Graphics, 7);
        if (gutter <= 0) return;
        using var font = new Font("Segoe MDL2 Assets", 10);
        var bounds = new Rectangle(Scale(e.Graphics, 5), 0, gutter, e.Item.Height);
        TextRenderer.DrawText(e.Graphics, glyph, font, bounds, e.Item.Selected ? accent : muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var box = e.ImageRectangle;
        if (box.Width == 0 || box.Height == 0) return;
        using var pen = new Pen(accent, Scale(e.Graphics, 2)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var previousSmoothing = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(pen, new PointF[]
        {
            new(box.Left + box.Width * .22f, box.Top + box.Height * .52f),
            new(box.Left + box.Width * .42f, box.Top + box.Height * .71f),
            new(box.Left + box.Width * .79f, box.Top + box.Height * .30f)
        });
        e.Graphics.SmoothingMode = previousSmoothing;
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        if (e.Vertical)
        {
            base.OnRenderSeparator(e);
            return;
        }
        int inset = Scale(e.Graphics, 10);
        int middle = e.Item.Height / 2;
        using var pen = new Pen(palette.SeparatorDark);
        e.Graphics.DrawLine(pen, inset, middle, e.Item.Width - inset, middle);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Selected == true ? accent : muted;
        base.OnRenderArrow(e);
    }

    private static int Scale(Graphics graphics, int pixels) => (int)(pixels * graphics.DpiX / 96f + .5f);
}
