using System;
using System.Drawing;
using System.Drawing.Drawing2D;

internal static class StationZoomGrip
{
	private static void Geometry(Size size, int footerHeight, out float inset, out float length, out float scale)
	{
		scale = (float)size.Width / 130f;
		float num = 18f * scale;
		inset = Math.Max(5f, num / 2f);
		length = Math.Min(Math.Max(6f, 10f * scale), (footerHeight == int.MaxValue) ? float.MaxValue : ((float)footerHeight - inset - 1f));
	}

	internal static Rectangle Bounds(Size size, int footerHeight = int.MaxValue)
	{
		Geometry(size, footerHeight, out var inset, out var length, out var _);
		int num = (int)Math.Ceiling(inset + length + 5f);
		int num2 = Math.Max(0, (int)Math.Floor(inset - 5f));
		int num3 = size.Height - num;
		if (footerHeight != int.MaxValue)
		{
			num3 = Math.Max(num3, size.Height - footerHeight);
		}
		return new Rectangle(size.Width - num, num3, num - num2, size.Height - num2 - num3);
	}

	internal static void Draw(Graphics graphics, Size size, Color color, int footerHeight = int.MaxValue)
	{
		Geometry(size, footerHeight, out var inset, out var length, out var scale);
		float num = (float)size.Width - inset;
		float num2 = (float)size.Height - inset;
		if (length < 3f)
		{
			return;
		}
		graphics.SmoothingMode = SmoothingMode.AntiAlias;
		using Pen pen = new Pen(color, Math.Max(1.2f, scale));
		for (float num3 = 0f; num3 < length; num3 += Math.Max(3f, 4f * scale))
		{
			graphics.DrawLine(pen, num - length + num3, num2, num, num2 - length + num3);
		}
	}
}
