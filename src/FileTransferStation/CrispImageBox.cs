using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

internal sealed class CrispImageBox : PictureBox
{
	public CrispImageBox()
	{
		SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, value: true);
		DoubleBuffered = true;
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		e.Graphics.Clear(BackColor);
		if (base.Image == null || base.ClientSize.Width <= 0 || base.ClientSize.Height <= 0)
		{
			return;
		}
		int num = Math.Min(base.ClientSize.Width, base.ClientSize.Height);
		Rectangle destRect = new Rectangle((base.ClientSize.Width - num) / 2, (base.ClientSize.Height - num) / 2, num, num);
		GraphicsState gstate = e.Graphics.Save();
		try
		{
			e.Graphics.CompositingMode = CompositingMode.SourceCopy;
			e.Graphics.CompositingQuality = CompositingQuality.HighQuality;
			e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
			e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
			e.Graphics.SmoothingMode = SmoothingMode.HighQuality;
			using ImageAttributes imageAttributes = new ImageAttributes();
			imageAttributes.SetWrapMode(WrapMode.TileFlipXY);
			e.Graphics.DrawImage(base.Image, destRect, 0, 0, base.Image.Width, base.Image.Height, GraphicsUnit.Pixel, imageAttributes);
		}
		finally
		{
			e.Graphics.Restore(gstate);
		}
	}
}
