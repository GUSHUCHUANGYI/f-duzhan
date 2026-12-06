using System.Drawing;
using System.Windows.Forms;

internal sealed class StationMenuRenderer : ToolStripProfessionalRenderer
{
	protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
	{
		using StringFormat stringFormat = StationFont.TextFormat(StringFormatFlags.NoWrap);
		stringFormat.LineAlignment = StringAlignment.Center;
		using SolidBrush brush = new SolidBrush(e.TextColor);
		e.Graphics.DrawString(e.Text, e.TextFont, brush, e.TextRectangle, stringFormat);
	}
}
