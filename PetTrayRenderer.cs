using System.Drawing;
using System.Windows.Forms;

namespace TapTapCat;

internal sealed class PetTrayRenderer : ToolStripProfessionalRenderer
{
    private static readonly Color Ink = Color.FromArgb(53, 38, 48);
    private static readonly Color Muted = Color.FromArgb(105, 84, 96);

    internal PetTrayRenderer() : base(new Palette()) { }

    private sealed class Palette : ProfessionalColorTable
    {
        private static readonly Color Paper = Color.FromArgb(255, 251, 245);
        private static readonly Color Line = Color.FromArgb(230, 215, 209);
        private static readonly Color Tint = Color.FromArgb(238, 220, 232);

        public override Color ToolStripDropDownBackground => Paper;
        public override Color ImageMarginGradientBegin => Paper;
        public override Color ImageMarginGradientMiddle => Paper;
        public override Color ImageMarginGradientEnd => Paper;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Tint;
        public override Color MenuItemSelected => Tint;
        public override Color MenuItemSelectedGradientBegin => Tint;
        public override Color MenuItemSelectedGradientEnd => Tint;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Paper;
        public override Color CheckBackground => Tint;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Ink : Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Muted;
        base.OnRenderArrow(e);
    }
}
