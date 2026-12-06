using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

internal static class TransferPaths
{
	public static readonly string Desktop = ResolveDesktop();

	private static readonly string TestRoot = ResolveTestRoot();

	public static readonly string AppDataDir = ((TestRoot == null) ? Path.Combine(ResolveAppData(), "FileTransferStation") : Path.Combine(TestRoot, "logs"));

	public static readonly string StationDir = ResolveStationDirectory();

	internal static bool IsTestMode => TestRoot != null;

	internal static string InstanceSuffix
	{
		get
		{
			if (TestRoot != null)
			{
				return "-Test-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(TestRoot.ToUpperInvariant()))).Substring(0, 16);
			}
			return "";
		}
	}

	internal static bool IsInTestRoot(string path)
	{
		if (TestRoot != null)
		{
			return Path.GetFullPath(path).StartsWith(TestRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
		}
		return false;
	}

	private static string ResolveStationDirectory()
	{
		if (TestRoot != null)
		{
			return Path.Combine(TestRoot, "station");
		}
		string text = Path.Combine(AppDataDir, "station-directory.txt");
		if (!File.Exists(text))
		{
			return Path.Combine(Desktop, "文件中转站");
		}
		string path = File.ReadAllText(text).Trim();
		if (!IsAbsolute(path))
		{
			throw new IOException("中转站目录配置无效，请检查：" + text);
		}
		return Path.GetFullPath(path);
	}

	private static string ResolveTestRoot()
	{
		string environmentVariable = Environment.GetEnvironmentVariable("FILE_TRANSFER_STATION_TEST_ROOT");
		if (string.IsNullOrEmpty(environmentVariable))
		{
			return null;
		}
		if (!IsAbsolute(environmentVariable))
		{
			throw new IOException("隔离测试目录必须使用绝对路径。");
		}
		environmentVariable = Path.TrimEndingDirectorySeparator(Path.GetFullPath(environmentVariable));
		if (!Directory.Exists(environmentVariable) || File.ReadAllText(Path.Combine(environmentVariable, ".fts-test-root")) != "FileTransferStation isolated test v1")
		{
			throw new IOException("隔离测试目录不存在或缺少正确的 .fts-test-root 标记。");
		}
		return environmentVariable;
	}

	private static string ResolveDesktop()
	{
		string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
		if (IsAbsolute(folderPath))
		{
			return Path.GetFullPath(folderPath);
		}
		string folderPath2 = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (IsAbsolute(folderPath2))
		{
			return Path.Combine(folderPath2, "Desktop");
		}
		throw new IOException("无法解析当前用户的桌面目录，请检查 Windows 用户配置。");
	}

	private static string ResolveAppData()
	{
		string text = Path.Combine(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..")), "station-user-data-root.txt");
		if (File.Exists(text))
		{
			string path = File.ReadAllText(text).Trim();
			if (!IsAbsolute(path))
			{
				throw new IOException("中转站用户数据目录配置无效：" + text);
			}
			path = Path.GetFullPath(path);
			if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != FileAttributes.None)
			{
				throw new IOException("中转站用户数据目录不存在或是链接：" + path);
			}
			return Path.Combine(path, "Roaming");
		}
		string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
		if (IsAbsolute(folderPath))
		{
			return Path.GetFullPath(folderPath);
		}
		string folderPath2 = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
		if (IsAbsolute(folderPath2))
		{
			return Path.GetFullPath(folderPath2);
		}
		string folderPath3 = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (IsAbsolute(folderPath3))
		{
			return Path.Combine(folderPath3, "AppData", "Local");
		}
		return Path.GetFullPath(Path.GetTempPath());
	}

	private static bool IsAbsolute(string path)
	{
		if (!string.IsNullOrWhiteSpace(path))
		{
			return Path.IsPathFullyQualified(path);
		}
		return false;
	}
}
