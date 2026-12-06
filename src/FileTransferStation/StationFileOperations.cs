using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;

internal static class StationFileOperations
{
	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct WIN32_FIND_DATA
	{
		public uint dwFileAttributes;

		public FILETIME ftCreationTime;

		public FILETIME ftLastAccessTime;

		public FILETIME ftLastWriteTime;

		public uint nFileSizeHigh;

		public uint nFileSizeLow;

		public uint dwReserved0;

		public uint dwReserved1;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
		public string cFileName;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
		public string cAlternateFileName;
	}

	private sealed class ThrottledProgress(IProgress<long> target) : IProgress<long>
	{
		private long lastReported;

		public void Report(long value)
		{
			long timestamp = Stopwatch.GetTimestamp();
			if (timestamp - lastReported >= Stopwatch.Frequency / 4)
			{
				lastReported = timestamp;
				target.Report(value);
			}
		}
	}

	private const string RecoveryName = ".fts-recovery";

	private const string MarkerName = ".fts-owned";

	private const string MarkerContents = "FileTransferStation recovery v1";

	private const string StagingPrefix = ".fts-import-";

	private static readonly object OperationLock = new object();

	internal static string EnsureStationDirectory(string root)
	{
		root = Normalize(root);
		if (Exists(root))
		{
			RejectReparsePoint(root);
		}
		Directory.CreateDirectory(root);
		RejectReparsePoint(root);
		return root;
	}

	internal static bool IsStationEntry(string path, string root)
	{
		try
		{
			root = Normalize(root);
			path = Normalize(path);
			return string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase) && !IsInternalEntry(path, root);
		}
		catch
		{
			return false;
		}
	}

	internal static bool IsInternalEntry(string path, string root)
	{
		string fileName = Path.GetFileName(path);
		if (fileName.StartsWith(".fts-import-", StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(fileName.Substring(".fts-import-".Length), "N", out var _))
		{
			return HasOwnedMarker(path, "FileTransferStation import v1");
		}
		if (!string.Equals(fileName, ".fts-recovery", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		return HasOwnedMarker(path, "FileTransferStation recovery v1");
	}

	private static bool HasOwnedMarker(string directory, string expected)
	{
		try
		{
			if (IsNameSurrogate(directory))
			{
				return false;
			}
			FileInfo fileInfo = new FileInfo(Path.Combine(directory, ".fts-owned"));
			return fileInfo.Exists && fileInfo.Length <= 128 && (fileInfo.Attributes & FileAttributes.ReparsePoint) == 0 && File.ReadAllText(fileInfo.FullName) == expected;
		}
		catch
		{
			return false;
		}
	}

	internal static string Import(string source, string root, CancellationToken cancellation = default(CancellationToken), IProgress<long> progress = null)
	{
		lock (OperationLock)
		{
			root = EnsureStationDirectory(root);
			if (progress != null)
			{
				progress = new ThrottledProgress(progress);
			}
			source = Normalize(source);
			RejectReparsePoint(source);
			if (IsWithin(source, root) || IsWithin(root, source))
			{
				throw new IOException("不能导入中转站本身、内部内容或包含中转站的上级文件夹。");
			}
			bool flag = (File.GetAttributes(source) & FileAttributes.Directory) != 0;
			string fileName = Path.GetFileName(source);
			if (string.IsNullOrEmpty(fileName))
			{
				throw new IOException("不能导入磁盘根目录。");
			}
			if (string.Equals(fileName, ".fts-recovery", StringComparison.OrdinalIgnoreCase) || fileName.StartsWith(".fts-import-", StringComparison.OrdinalIgnoreCase))
			{
				throw new IOException("该名称由中转站内部使用，请先重命名后导入。");
			}
			string text = Path.Combine(root, ".fts-import-" + Guid.NewGuid().ToString("N"));
			try
			{
				Directory.CreateDirectory(text);
				File.SetAttributes(text, File.GetAttributes(text) | FileAttributes.Hidden);
				string text2 = Path.Combine(text, fileName);
				File.WriteAllText(Path.Combine(text, ".fts-owned"), "FileTransferStation import v1");
				using (new FileStream(Path.Combine(text, ".lease"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Delete))
				{
					long copiedBytes = 0L;
					if (flag)
					{
						CopyDirectory(source, text2, cancellation, progress, ref copiedBytes);
					}
					else
					{
						CopyFile(source, text2, cancellation, progress, ref copiedBytes);
					}
					cancellation.ThrowIfCancellationRequested();
					for (int i = 0; i < 10000; i++)
					{
						string text3 = Path.Combine(root, CandidateName(fileName, flag, i));
						if (Exists(text3))
						{
							continue;
						}
						try
						{
							if (flag)
							{
								Directory.Move(text2, text3);
							}
							else
							{
								File.Move(text2, text3, overwrite: false);
							}
							return text3;
						}
						catch (IOException) when (Exists(text3))
						{
						}
					}
					throw new IOException("同名文件太多，无法生成新名称。");
				}
			}
			finally
			{
				try
				{
					DeleteOwnedStaging(text, root);
				}
				catch (Exception error)
				{
					TransferLog.Write("Import staging retained: " + text, error);
				}
			}
		}
	}

	internal static string MoveToRecovery(string path, string root)
	{
		lock (OperationLock)
		{
			root = EnsureStationDirectory(root);
			path = Normalize(path);
			if (!IsStationEntry(path, root))
			{
				throw new IOException("只允许移除中转站中的直接条目。");
			}
			if (!Exists(path))
			{
				throw new FileNotFoundException("文件已被移走或删除。", path);
			}
			string text = Path.Combine(root, ".fts-recovery");
			if (Exists(text) && !IsInternalEntry(text, root))
			{
				throw new IOException("恢复区名称已被其他文件占用：" + text);
			}
			Directory.CreateDirectory(text);
			RejectReparsePoint(text);
			string path2 = Path.Combine(text, ".fts-owned");
			if (!File.Exists(path2))
			{
				File.WriteAllText(path2, "FileTransferStation recovery v1", Encoding.UTF8);
			}
			File.SetAttributes(text, File.GetAttributes(text) | FileAttributes.Hidden);
			string text2 = Path.Combine(text, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N"));
			string text3 = Path.Combine(text2, "item");
			Directory.CreateDirectory(text3);
			File.WriteAllText(Path.Combine(text2, "original-path.txt"), path + Environment.NewLine + "Moved UTC: " + DateTime.UtcNow.ToString("O"), Encoding.UTF8);
			string text4 = Path.Combine(text3, Path.GetFileName(path));
			try
			{
				if ((File.GetAttributes(path) & FileAttributes.Directory) != FileAttributes.None)
				{
					SafeMoveDirectory(path, text4);
				}
				else
				{
					SafeMoveFile(path, text4, overwrite: false);
				}
				TransferLog.Write("Station item moved to recovery: " + path + " -> " + text4, null);
				return text4;
			}
			catch
			{
				try
				{
					if (Directory.GetFileSystemEntries(text3).Length == 0)
					{
						Directory.Delete(text3);
						File.Delete(Path.Combine(text2, "original-path.txt"));
						Directory.Delete(text2);
					}
				}
				catch (Exception error)
				{
					TransferLog.Write("Empty recovery receipt retained: " + text2, error);
				}
				throw;
			}
		}
	}

	private static void CopyDirectory(string source, string target, CancellationToken cancellation, IProgress<long> progress, ref long copiedBytes)
	{
		Stack<(string, string)> stack = new Stack<(string, string)>();
		stack.Push((source, target));
		while (stack.Count != 0)
		{
			cancellation.ThrowIfCancellationRequested();
			(string, string) tuple = stack.Pop();
			RejectReparsePoint(tuple.Item1);
			Directory.CreateDirectory(tuple.Item2);
			foreach (string item in Directory.EnumerateFileSystemEntries(tuple.Item1))
			{
				FileAttributes attributes = File.GetAttributes(item);
				if (IsNameSurrogate(item))
				{
					throw new IOException("导入包含链接/联接点，已取消以保护原文件：" + item);
				}
				string text = Path.Combine(tuple.Item2, Path.GetFileName(item));
				if ((attributes & FileAttributes.Directory) != FileAttributes.None)
				{
					stack.Push((item, text));
				}
				else
				{
					CopyFile(item, text, cancellation, progress, ref copiedBytes);
				}
			}
		}
	}

	private static void CopyFile(string source, string target, CancellationToken cancellation, IProgress<long> progress, ref long copiedBytes)
	{
		RejectReparsePoint(source);
		DateTime lastWriteTimeUtc = File.GetLastWriteTimeUtc(source);
		using (FileStream fileStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan))
		{
			using FileStream fileStream2 = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.SequentialScan);
			long length = fileStream.Length;
			string pathRoot = Path.GetPathRoot(Path.GetFullPath(target));
			if (!pathRoot.StartsWith("\\\\", StringComparison.Ordinal) && new DriveInfo(pathRoot).AvailableFreeSpace < length + 67108864)
			{
				throw new IOException("目标磁盘空间不足，至少需保留 64 MiB 空闲空间。");
			}
			byte[] array = new byte[81920];
			int num;
			while ((num = fileStream.Read(array, 0, array.Length)) != 0)
			{
				cancellation.ThrowIfCancellationRequested();
				fileStream2.Write(array, 0, num);
				copiedBytes += num;
				progress?.Report(copiedBytes);
			}
			if (fileStream.Length != length || File.GetLastWriteTimeUtc(source) != lastWriteTimeUtc)
			{
				throw new IOException("源文件在复制中发生变化，请保存后重新导入：" + source);
			}
			fileStream2.Flush(flushToDisk: true);
		}
		File.SetLastWriteTimeUtc(target, lastWriteTimeUtc);
	}

	internal static string[] ListRecent(string root, int maximum = 80)
	{
		return (from entry in ListRecentSnapshot(root, maximum)
			select entry.Path).ToArray();
	}

	internal static StationFileSnapshot[] ListRecentSnapshot(string root, int maximum = 80)
	{
		if (maximum < 1)
		{
			return Array.Empty<StationFileSnapshot>();
		}
		root = EnsureStationDirectory(root);
		PriorityQueue<StationFileSnapshot, (long, string)> priorityQueue = new PriorityQueue<StationFileSnapshot, (long, string)>();
		foreach (FileSystemInfo item in new DirectoryInfo(root).EnumerateFileSystemInfos())
		{
			try
			{
				if (!IsInternalEntry(item.FullName, root))
				{
					long ticks = item.LastWriteTimeUtc.Ticks;
					long ticks2 = item.CreationTimeUtc.Ticks;
					long length = ((item is FileInfo fileInfo) ? fileInfo.Length : (-1));
					priorityQueue.Enqueue(new StationFileSnapshot(item.FullName, length, ticks), (ticks2, item.Name));
					if (priorityQueue.Count > maximum)
					{
						priorityQueue.Dequeue();
					}
				}
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				TransferLog.Write("File list entry skipped", ex);
			}
		}
		return (from x in priorityQueue.UnorderedItems
			orderby x.Priority.Item1 descending, x.Priority.Item2
			select x.Element).ToArray();
	}

	internal static int RecoverInterruptedImports(string root)
	{
		root = EnsureStationDirectory(root);
		int num = 0;
		foreach (string item in Directory.EnumerateDirectories(root, ".fts-import-*"))
		{
			try
			{
				if (!Guid.TryParseExact(Path.GetFileName(item).Substring(".fts-import-".Length), "N", out var result))
				{
					continue;
				}
				RejectReparsePoint(item);
				string text = Path.Combine(item, ".fts-owned");
				if (File.Exists(text) && new FileInfo(text).Length <= 128 && !(File.ReadAllText(text) != "FileTransferStation import v1"))
				{
					using (new FileStream(Path.Combine(item, ".lease"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Delete))
					{
					}
					string text2 = Path.Combine(root, ".fts-recovery");
					if (Exists(text2) && !IsInternalEntry(text2, root))
					{
						throw new IOException("恢复区名称被其他内容占用。");
					}
					Directory.CreateDirectory(text2);
					RejectReparsePoint(text2);
					File.WriteAllText(Path.Combine(text2, ".fts-owned"), "FileTransferStation recovery v1", Encoding.UTF8);
					result = Guid.NewGuid();
					string text3 = Path.Combine(text2, "interrupted-import-" + result.ToString("N"));
					Directory.Move(item, text3);
					num++;
					TransferLog.Write("Interrupted import preserved in recovery: " + text3, null);
				}
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				TransferLog.Write("Import recovery deferred: " + item, ex);
			}
		}
		return num;
	}

	private static string CandidateName(string name, bool directory, int suffix)
	{
		if (suffix == 0)
		{
			return name;
		}
		string text = (directory ? "" : Path.GetExtension(name));
		string text2 = (directory ? name : Path.GetFileNameWithoutExtension(name));
		string text3 = "-" + suffix;
		int num = 255 - text3.Length - text.Length;
		if (num < 1)
		{
			throw new IOException("文件扩展名过长，无法为同名文件生成新名称。");
		}
		if (text2.Length > num)
		{
			text2 = text2.Substring(0, num);
		}
		return text2 + text3 + text;
	}

	private static void DeleteOwnedStaging(string staging, string root)
	{
		if (!string.Equals(Path.GetDirectoryName(staging), root, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(staging).StartsWith(".fts-import-", StringComparison.Ordinal))
		{
			throw new IOException("Refusing to clean a path outside the owned staging directory.");
		}
		if (!Directory.Exists(staging))
		{
			return;
		}
		Stack<(string, bool)> stack = new Stack<(string, bool)>();
		stack.Push((staging, false));
		while (stack.Count != 0)
		{
			(string, bool) tuple = stack.Pop();
			FileAttributes attributes = File.GetAttributes(tuple.Item1);
			if ((attributes & FileAttributes.Directory) == 0)
			{
				File.Delete(tuple.Item1);
				continue;
			}
			if ((attributes & FileAttributes.ReparsePoint) != FileAttributes.None || tuple.Item2)
			{
				Directory.Delete(tuple.Item1, recursive: false);
				continue;
			}
			stack.Push((tuple.Item1, true));
			foreach (string item in Directory.EnumerateFileSystemEntries(tuple.Item1))
			{
				stack.Push((item, false));
			}
		}
	}

	private static bool Exists(string path)
	{
		try
		{
			File.GetAttributes(path);
			return true;
		}
		catch (FileNotFoundException)
		{
			return false;
		}
		catch (DirectoryNotFoundException)
		{
			return false;
		}
	}

	private static bool IsWithin(string path, string root)
	{
		if (!string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
		{
			return path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	private static string Normalize(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
		{
			throw new IOException("必须使用完整绝对路径。");
		}
		path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
		string text = Path.GetDirectoryName(path);
		while (!string.IsNullOrEmpty(text))
		{
			if (Exists(text) && IsNameSurrogate(text))
			{
				FileSystemInfo? obj = new DirectoryInfo(text).ResolveLinkTarget(returnFinalTarget: true) ?? throw new IOException("无法解析重定向目录：" + text);
				path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(path2: Path.GetRelativePath(text, path), path1: obj.FullName)));
				text = path;
			}
			text = Path.GetDirectoryName(text);
		}
		return path;
	}

	private static void RejectReparsePoint(string path)
	{
		if (IsNameSurrogate(path))
		{
			throw new IOException("不支持链接/联接点路径：" + path);
		}
	}

	private static bool IsNameSurrogate(string path)
	{
		if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
		{
			return false;
		}
		WIN32_FIND_DATA data;
		nint num = FindFirstFile(path, out data);
		if (num == new IntPtr(-1))
		{
			throw new IOException("无法检查重解析点：" + path, new Win32Exception(Marshal.GetLastWin32Error()));
		}
		try
		{
			return IsNameSurrogateTag(data.dwReserved0);
		}
		finally
		{
			FindClose(num);
		}
	}

	private static bool IsNameSurrogateTag(uint tag)
	{
		return (tag & 0x20000000) != 0;
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindFirstFileW", SetLastError = true)]
	private static extern nint FindFirstFile(string fileName, out WIN32_FIND_DATA data);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool FindClose(nint handle);

	private static void SafeMoveFile(string source, string destination, bool overwrite)
	{
		Exception innerException = null;
		for (int i = 0; i < 5; i++)
		{
			try
			{
				File.Move(source, destination, overwrite);
				return;
			}
			catch (IOException ex) when ((uint)((ex.HResult & 0xFFFF) - 32) <= 1u)
			{
				innerException = ex;
			}
			catch (UnauthorizedAccessException inner)
			{
				throw new UnauthorizedAccessException("当前用户没有权限将此文件移入恢复区。请检查文件及中转站文件夹的权限后再试。原文件已保留。", inner);
			}
			if (i + 1 < 5)
			{
				Thread.Sleep(200);
			}
		}
		throw new IOException("文件正在被其他程序使用。请先关闭正在使用它的程序或预览窗口，再重试移入恢复区。原文件已保留。", innerException);
	}

	private static void SafeMoveDirectory(string source, string destination)
	{
		Exception innerException = null;
		for (int i = 0; i < 5; i++)
		{
			try
			{
				Directory.Move(source, destination);
				return;
			}
			catch (IOException ex) when ((uint)((ex.HResult & 0xFFFF) - 32) <= 1u)
			{
				innerException = ex;
			}
			catch (UnauthorizedAccessException ex2)
			{
				innerException = ex2;
			}
			if (i + 1 < 5)
			{
				Thread.Sleep(200);
			}
		}
		throw new IOException("文件夹或其中的文件正在被其他程序使用，或当前用户没有权限。请关闭占用程序，或检查文件夹权限后重试。原文件已保留。", innerException);
	}
}
