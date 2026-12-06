using System;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

internal static class StationFont
{
	private static readonly PrivateFontCollection Fonts;

	private static readonly FontFamily Family;

	private static readonly nint FontBytes;

	private static readonly nint GdiFont;

	[DllImport("gdi32.dll", SetLastError = true)]
	private static extern nint AddFontMemResourceEx(nint data, uint length, nint reserved, out uint count);

	static StationFont()
	{
		Fonts = new PrivateFontCollection();
		using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("FileTransferStation.fonts.SourceHanSans-Bold.otf") ?? throw new FileNotFoundException("缺少源ノ角ゴシック内嵌字体，请使用完整新版程序。");
		using MemoryStream memoryStream = new MemoryStream();
		stream.CopyTo(memoryStream);
		byte[] array = memoryStream.ToArray();
		FontBytes = Marshal.AllocHGlobal(array.Length);
		Marshal.Copy(array, 0, FontBytes, array.Length);
		GdiFont = AddFontMemResourceEx(FontBytes, (uint)array.Length, IntPtr.Zero, out var count);
		if (GdiFont == IntPtr.Zero || count == 0)
		{
			throw new InvalidOperationException("指定字体无法注册到本进程。");
		}
		Fonts.AddMemoryFont(FontBytes, array.Length);
		if (Fonts.Families.Length != 1 || Fonts.Families[0].Name != "Source Han Sans")
		{
			throw new InvalidOperationException("指定字体无法加载，已停止以避免系统字体替代。");
		}
		Family = Fonts.Families[0];
	}

	internal static Font Create(float pixels)
	{
		return new Font(Family, pixels, FontStyle.Bold, GraphicsUnit.Pixel);
	}

	internal static StringFormat TextFormat(StringFormatFlags flags = (StringFormatFlags)0)
	{
		return new StringFormat(flags | StringFormatFlags.NoFontFallback);
	}
}
