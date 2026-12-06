using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class LayeredStationVisual : Form
{
	private struct POINT
	{
		public int X;

		public int Y;
	}

	private struct SIZE
	{
		public int CX;

		public int CY;
	}

	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	private struct BLENDFUNCTION
	{
		public byte BlendOp;

		public byte BlendFlags;

		public byte SourceConstantAlpha;

		public byte AlphaFormat;
	}

	private struct BITMAPINFOHEADER
	{
		public uint Size;

		public int Width;

		public int Height;

		public ushort Planes;

		public ushort BitCount;

		public uint Compression;

		public uint ImageSize;

		public int XPelsPerMeter;

		public int YPelsPerMeter;

		public uint ColorsUsed;

		public uint ColorsImportant;
	}

	private struct BITMAPINFO
	{
		public BITMAPINFOHEADER Header;

		public uint Color;
	}

	private const int RenderScale = 4;

	private const uint SWP_NOSIZE = 1u;

	private const uint SWP_NOMOVE = 2u;

	private const uint SWP_NOACTIVATE = 16u;

	private const uint SWP_SHOWWINDOW = 64u;

	private const int WS_EX_LAYERED = 524288;

	private const int WS_EX_TRANSPARENT = 32;

	private const int WS_EX_TOOLWINDOW = 128;

	private const int WS_EX_NOACTIVATE = 134217728;

	private const byte AC_SRC_OVER = 0;

	private const byte AC_SRC_ALPHA = 1;

	private const int WM_NCHITTEST = 132;

	private const int WM_MOUSEACTIVATE = 33;

	private const int HTTRANSPARENT = -1;

	private const int MA_NOACTIVATE = 3;

	private static readonly nint HWND_TOPMOST = new IntPtr(-1);

	private readonly Image crest;

	private bool expanded;

	private Rectangle crestRect;

	private int lastX = int.MinValue;

	private int lastY = int.MinValue;

	private int lastWidth = -1;

	private int lastHeight = -1;

	private bool lastExpanded;

	private bool lastFast;

	private Rectangle lastCrestRect = Rectangle.Empty;

	internal static readonly Color FrameColor = Color.FromArgb(52, 255, 24);

	protected override CreateParams CreateParams
	{
		get
		{
			CreateParams createParams = base.CreateParams;
			createParams.ExStyle |= 134742184;
			return createParams;
		}
	}

	protected override bool ShowWithoutActivation => true;

	public LayeredStationVisual(Image crest)
	{
		this.crest = crest;
		base.FormBorderStyle = FormBorderStyle.None;
		base.AutoScaleMode = AutoScaleMode.None;
		MinimumSize = new Size(1, 1);
		base.ShowInTaskbar = false;
		base.TopMost = true;
		base.StartPosition = FormStartPosition.Manual;
	}

	public void SetVisual(int x, int y, int width, int height, bool expandedState, Rectangle crestBounds, bool fast)
	{
		if (width <= 0 || height <= 0)
		{
			return;
		}
		bool flag = (x != lastX || y != lastY) && lastWidth > 0 && width == lastWidth && height == lastHeight && expandedState == lastExpanded && crestBounds == lastCrestRect && fast == lastFast;
		if (x != lastX || y != lastY || width != lastWidth || height != lastHeight || expandedState != lastExpanded || !(crestBounds == lastCrestRect) || fast != lastFast)
		{
			expanded = expandedState;
			crestRect = crestBounds;
			if (base.Left != x || base.Top != y || base.Width != width || base.Height != height)
			{
				base.Bounds = new Rectangle(x, y, width, height);
			}
			if (!flag && !UpdateLayeredBitmap(width, height, fast))
			{
				lastWidth = -1;
				return;
			}
			lastX = x;
			lastY = y;
			lastWidth = width;
			lastHeight = height;
			lastExpanded = expandedState;
			lastFast = fast;
			lastCrestRect = crestBounds;
		}
	}

	private void KeepTopMost()
	{
		if (base.IsHandleCreated)
		{
			SetWindowPos(base.Handle, HWND_TOPMOST, 0, 0, 0, 0, 19u);
		}
	}

	private bool UpdateLayeredBitmap(int width, int height, bool fast)
	{
		using Bitmap bitmap = RenderBitmap(width, height, fast);
		return ApplyLayeredBitmap(bitmap);
	}

	private Bitmap RenderBitmap(int width, int height, bool fast)
	{
		Bitmap bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
		try
		{
			using Graphics graphics = Graphics.FromImage(bitmap);
			graphics.Clear(Color.Transparent);
			graphics.CompositingQuality = (fast ? CompositingQuality.HighSpeed : CompositingQuality.HighQuality);
			graphics.SmoothingMode = SmoothingMode.AntiAlias;
			graphics.InterpolationMode = (fast ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic);
			graphics.PixelOffsetMode = (fast ? PixelOffsetMode.Half : PixelOffsetMode.HighQuality);
			DrawFrame(graphics, width, height);
			DrawImageZoom(graphics, crest, crestRect);
			if (!expanded)
			{
				StationZoomGrip.Draw(graphics, new Size(width, height), Color.FromArgb(52, 255, 24));
			}
			return bitmap;
		}
		catch
		{
			bitmap.Dispose();
			throw;
		}
	}

	private bool ApplyLayeredBitmap(Bitmap bitmap)
	{
		nint dC = GetDC(IntPtr.Zero);
		nint num = CreateCompatibleDC(dC);
		nint num2 = IntPtr.Zero;
		nint num3 = IntPtr.Zero;
		try
		{
			if (dC == IntPtr.Zero || num == IntPtr.Zero)
			{
				throw new ExternalException("Cannot allocate layered window device context.");
			}
			num2 = CreateLayeredDib(bitmap);
			num3 = SelectObject(num, num2);
			if (num3 == IntPtr.Zero || num3 == new IntPtr(-1))
			{
				throw new ExternalException("Cannot select layered window bitmap.");
			}
			POINT pptDst = new POINT
			{
				X = base.Left,
				Y = base.Top
			};
			SIZE psize = new SIZE
			{
				CX = bitmap.Width,
				CY = bitmap.Height
			};
			POINT pptSrc = new POINT
			{
				X = 0,
				Y = 0
			};
			BLENDFUNCTION pblend = new BLENDFUNCTION
			{
				BlendOp = 0,
				BlendFlags = 0,
				SourceConstantAlpha = byte.MaxValue,
				AlphaFormat = 1
			};
			if (!UpdateLayeredWindow(base.Handle, dC, ref pptDst, ref psize, num, ref pptSrc, 0, ref pblend, 2))
			{
				TransferLog.Write("Layered frame update failed: " + Marshal.GetLastWin32Error(), null);
				return false;
			}
			return true;
		}
		finally
		{
			if (num != IntPtr.Zero)
			{
				if (num3 != IntPtr.Zero && num3 != new IntPtr(-1))
				{
					SelectObject(num, num3);
				}
				DeleteDC(num);
			}
			if (num2 != IntPtr.Zero)
			{
				DeleteObject(num2);
			}
			if (dC != IntPtr.Zero)
			{
				ReleaseDC(IntPtr.Zero, dC);
			}
		}
	}

	private static nint CreateLayeredDib(Bitmap bitmap)
	{
		BITMAPINFO pbmi = new BITMAPINFO
		{
			Header = new BITMAPINFOHEADER
			{
				Size = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
				Width = bitmap.Width,
				Height = -bitmap.Height,
				Planes = 1,
				BitCount = 32,
				Compression = 0u,
				ImageSize = (uint)(bitmap.Width * bitmap.Height * 4)
			}
		};
		nint bits;
		nint num = CreateDIBSection(IntPtr.Zero, ref pbmi, 0u, out bits, IntPtr.Zero, 0u);
		if (num == IntPtr.Zero || bits == IntPtr.Zero)
		{
			if (num != IntPtr.Zero)
			{
				DeleteObject(num);
			}
			throw new ExternalException("CreateDIBSection failed: " + Marshal.GetLastWin32Error());
		}
		BitmapData bitmapData = null;
		try
		{
			bitmapData = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
			int num2 = bitmap.Width * 4;
			byte[] array = new byte[num2];
			for (int i = 0; i < bitmap.Height; i++)
			{
				nint source = IntPtr.Add(bitmapData.Scan0, i * bitmapData.Stride);
				nint destination = IntPtr.Add(bits, i * num2);
				Marshal.Copy(source, array, 0, num2);
				Marshal.Copy(array, 0, destination, num2);
			}
			return num;
		}
		catch
		{
			DeleteObject(num);
			throw;
		}
		finally
		{
			if (bitmapData != null)
			{
				bitmap.UnlockBits(bitmapData);
			}
		}
	}

	private void DrawFrame(Graphics g, int width, int height)
	{
		DrawFrame(g, new Size(width, height), expanded);
	}

	internal static void DrawFrame(Graphics g, Size size, bool expanded)
	{
		int width = size.Width;
		int height = size.Height;
		float num = (expanded ? 1f : ((float)width / 130f));
		float num2 = (float)(expanded ? 28 : 18) * num;
		float num3 = (float)(expanded ? 4 : 3) * num;
		Color frameColor = FrameColor;
		new RectangleF(0f, 0f, width, height);
		RectangleF rect = new RectangleF(num3, num3, Math.Max(1f, (float)width - num3 * 2f), Math.Max(1f, (float)height - num3 * 2f));
		using GraphicsPath graphicsPath = new GraphicsPath(FillMode.Alternate);
		using (GraphicsPath addingPath = CreateOutline(new Size(width, height), expanded))
		{
			graphicsPath.AddPath(addingPath, connect: false);
		}
		using (GraphicsPath addingPath2 = RoundedRect(rect, Math.Max(1f, num2 - num3)))
		{
			graphicsPath.AddPath(addingPath2, connect: false);
		}
		using SolidBrush brush = new SolidBrush(frameColor);
		g.FillPath(brush, graphicsPath);
		using Pen pen = new Pen(frameColor, Math.Max(1f, num3 * 0.5f));
		using GraphicsPath path = RoundedRect(rect, Math.Max(1f, num2 - num3));
		g.DrawPath(pen, path);
	}

	internal static GraphicsPath CreateOutline(Size size, bool expanded)
	{
		float num = (expanded ? 1f : ((float)size.Width / 130f));
		return RoundedRect(new RectangleF(0f, 0f, Math.Max(1, size.Width), Math.Max(1, size.Height)), (float)(expanded ? 28 : 18) * num);
	}

	private static GraphicsPath RoundedRect(RectangleF rect, float radius)
	{
		GraphicsPath graphicsPath = new GraphicsPath();
		float num = radius * 2f;
		graphicsPath.AddArc(rect.Left, rect.Top, num, num, 180f, 90f);
		graphicsPath.AddArc(rect.Right - num, rect.Top, num, num, 270f, 90f);
		graphicsPath.AddArc(rect.Right - num, rect.Bottom - num, num, num, 0f, 90f);
		graphicsPath.AddArc(rect.Left, rect.Bottom - num, num, num, 90f, 90f);
		graphicsPath.CloseFigure();
		return graphicsPath;
	}

	private static void DrawImageZoom(Graphics graphics, Image image, Rectangle bounds)
	{
		if (image != null && image.Width > 0 && image.Height > 0)
		{
			double num = Math.Min((double)bounds.Width / (double)image.Width, (double)bounds.Height / (double)image.Height);
			int num2 = Math.Max(1, (int)Math.Round((double)image.Width * num));
			int num3 = Math.Max(1, (int)Math.Round((double)image.Height * num));
			int x = bounds.Left + (bounds.Width - num2) / 2;
			int y = bounds.Top + (bounds.Height - num3) / 2;
			graphics.DrawImage(image, new Rectangle(x, y, num2, num3));
		}
	}

	private static GraphicsPath RoundedRect(Rectangle rect, int radius)
	{
		GraphicsPath graphicsPath = new GraphicsPath();
		int num = radius * 2;
		graphicsPath.AddArc(rect.Left, rect.Top, num, num, 180f, 90f);
		graphicsPath.AddArc(rect.Right - num, rect.Top, num, num, 270f, 90f);
		graphicsPath.AddArc(rect.Right - num, rect.Bottom - num, num, num, 0f, 90f);
		graphicsPath.AddArc(rect.Left, rect.Bottom - num, num, num, 90f, 90f);
		graphicsPath.CloseFigure();
		return graphicsPath;
	}

	protected override void WndProc(ref Message m)
	{
		if (m.Msg == 132)
		{
			m.Result = new IntPtr(-1);
		}
		else if (m.Msg == 33)
		{
			m.Result = new IntPtr(3);
		}
		else
		{
			base.WndProc(ref m);
		}
	}

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool UpdateLayeredWindow(nint hwnd, nint hdcDst, ref POINT pptDst, ref SIZE psize, nint hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern nint GetDC(nint hWnd);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern int ReleaseDC(nint hWnd, nint hDC);

	[DllImport("gdi32.dll", SetLastError = true)]
	private static extern nint CreateCompatibleDC(nint hDC);

	[DllImport("gdi32.dll", SetLastError = true)]
	private static extern nint CreateDIBSection(nint hdc, ref BITMAPINFO pbmi, uint usage, out nint bits, nint section, uint offset);

	[DllImport("gdi32.dll", SetLastError = true)]
	private static extern bool DeleteDC(nint hdc);

	[DllImport("gdi32.dll", SetLastError = true)]
	private static extern nint SelectObject(nint hdc, nint hgdiobj);

	[DllImport("gdi32.dll", SetLastError = true)]
	private static extern bool DeleteObject(nint hObject);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}
