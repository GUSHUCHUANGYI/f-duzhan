using System;
using System.IO;
using System.Text;

internal static class TransferLog
{
	private static readonly object Sync = new object();

	public static void Write(string message, Exception error)
	{
		try
		{
			string text = ResolveLogPath();
			string text2 = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message;
			if (error != null)
			{
				text2 = text2 + Environment.NewLine + error;
			}
			lock (Sync)
			{
				Directory.CreateDirectory(Path.GetDirectoryName(text));
				if (File.Exists(text) && new FileInfo(text).Length > 2097152)
				{
					File.Move(text, text + ".previous", overwrite: true);
				}
				File.AppendAllText(text, text2 + Environment.NewLine, Encoding.UTF8);
			}
		}
		catch (Exception ex)
		{
			try
			{
				string text3 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileTransferStation", "diagnostic-fallback.log");
				Directory.CreateDirectory(Path.GetDirectoryName(text3));
				if (File.Exists(text3) && new FileInfo(text3).Length > 1048576)
				{
					File.Move(text3, text3 + ".previous", overwrite: true);
				}
				File.AppendAllText(text3, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine + ex?.ToString() + Environment.NewLine + error?.ToString() + Environment.NewLine, Encoding.UTF8);
			}
			catch
			{
			}
		}
	}

	private static string ResolveLogPath()
	{
		try
		{
			return Path.Combine(TransferPaths.AppDataDir, "FileTransferStation.log");
		}
		catch
		{
			string text = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
			if (string.IsNullOrWhiteSpace(text) || !Path.IsPathFullyQualified(text))
			{
				text = Path.GetTempPath();
			}
			return Path.Combine(text, "FileTransferStation", "FileTransferStation-bootstrap.log");
		}
	}
}
