using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class ThumbnailProvider
{
	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
	private struct SHFILEINFO
	{
		public nint hIcon;

		public int iIcon;

		public uint dwAttributes;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
		public string szDisplayName;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
		public string szTypeName;
	}

	private const uint SHGFI_ICON = 256u;

	private const uint SHGFI_LARGEICON = 0u;

	private const uint SHGFI_USEFILEATTRIBUTES = 16u;

	private const uint FILE_ATTRIBUTE_DIRECTORY = 16u;

	private const uint FILE_ATTRIBUTE_NORMAL = 128u;

	public static ImageSource GetThumbnail(string path)
	{
		try
		{
			if (Directory.Exists(path))
			{
				return SystemIcon(path, folder: true);
			}
			string text = Path.GetExtension(path).ToLowerInvariant();
			if (text != ".png" && text != ".jpg" && text != ".jpeg" && text != ".bmp" && text != ".gif" && text != ".tif" && text != ".tiff")
			{
				return SystemIcon(path, folder: false);
			}
			BitmapImage bitmapImage = new BitmapImage();
			using FileStream streamSource = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			bitmapImage.BeginInit();
			bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
			bitmapImage.DecodePixelWidth = 96;
			bitmapImage.StreamSource = streamSource;
			bitmapImage.EndInit();
			bitmapImage.Freeze();
			return bitmapImage;
		}
		catch
		{
		}
		return SystemIcon(path, Directory.Exists(path));
	}

	private static ImageSource SystemIcon(string path, bool folder)
	{
		return FallbackIcon(folder);
	}

	private static ImageSource FallbackIcon(bool folder)
	{
		DrawingVisual drawingVisual = new DrawingVisual();
		using (DrawingContext drawingContext = drawingVisual.RenderOpen())
		{
			Pen pen = new Pen(new SolidColorBrush(folder ? Color.FromRgb(47, 178, 20) : Color.FromRgb(52, byte.MaxValue, 24)), 2.0);
			drawingContext.DrawRoundedRectangle(null, pen, new Rect(8.0, 8.0, 48.0, 48.0), 5.0, 5.0);
			drawingContext.DrawLine(pen, new Point(16.0, 22.0), new Point(48.0, 22.0));
		}
		RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(64, 64, 96.0, 96.0, PixelFormats.Pbgra32);
		renderTargetBitmap.Render(drawingVisual);
		renderTargetBitmap.Freeze();
		return renderTargetBitmap;
	}

	[DllImport("shell32.dll", CharSet = CharSet.Auto)]
	private static extern nint SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool DestroyIcon(nint hIcon);
}
