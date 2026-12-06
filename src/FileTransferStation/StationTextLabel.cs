using System.Drawing;
using System.Drawing.Text;
using System.Windows.Forms;

internal sealed class StationTextLabel : Label
{
	protected override void OnPaint(PaintEventArgs e)
	{
		e.Graphics.Clear(BackColor);
		e.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
		using StringFormat stringFormat = StationFont.TextFormat(StringFormatFlags.NoWrap);
		stringFormat.LineAlignment = StringAlignment.Center;
		stringFormat.Trimming = StringTrimming.EllipsisCharacter;
		using SolidBrush brush = new SolidBrush(ForeColor);
		e.Graphics.DrawString(Text, Font, brush, base.ClientRectangle, stringFormat);
	}
}
