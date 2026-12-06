using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;

internal sealed class ExplorerFolderObserver : IDisposable
{
	private object shell;

	private readonly FolderHistory history;

	private readonly ExplorerLocationTracker locations = new ExplorerLocationTracker();

	private long lastError;

	private bool baselineReady;

	internal ExplorerFolderObserver(FolderHistory history)
	{
		this.history = history;
	}

	internal void Poll()
	{
		object obj = null;
		try
		{
			if (shell == null)
			{
				shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
			}
			dynamic val = shell;
			obj = val.Windows();
			dynamic val2 = obj;
			List<ExplorerFolderLocation> list = new List<ExplorerFolderLocation>();
			Uri uri = default(Uri);
			for (int i = 0; i < val2.Count; i++)
			{
				object obj2 = null;
				try
				{
					obj2 = val2.Item(i);
					dynamic val3 = obj2;
					long handle = (long)val3.HWND;
					string text = ((Uri.TryCreate(val3.LocationURL, UriKind.Absolute, out uri) && uri.IsFile && !uri.IsUnc) ? uri.LocalPath : null);
					if (text != null && TransferPaths.IsTestMode && !TransferPaths.IsInTestRoot(text))
					{
						text = null;
					}
					list.Add(new ExplorerFolderLocation(new ExplorerWindowKey(handle), text));
				}
				catch (Exception ex) when (ex is COMException || ex is InvalidCastException || ex is RuntimeBinderException)
				{
				}
				finally
				{
					Release(obj2);
				}
			}
			locations.Apply(list, Environment.TickCount64, delegate(string path)
			{
				if (baselineReady)
				{
					history.Record(path, DateTime.UtcNow);
				}
			});
			baselineReady = true;
			history.FlushPending();
		}
		catch (Exception error)
		{
			if (Environment.TickCount64 - lastError > 60000)
			{
				lastError = Environment.TickCount64;
				TransferLog.Write("Explorer folder observation unavailable", error);
			}
			Release(shell);
			shell = null;
		}
		finally
		{
			Release(obj);
		}
	}

	internal void TrimHistory()
	{
		history.TrimStored();
	}

	internal void SeedRecent()
	{
		if (TransferPaths.IsTestMode || history.HasRecords)
		{
			return;
		}
		string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
		object obj = null;
		try
		{
			obj = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
			dynamic val = obj;
			foreach (string item in Directory.EnumerateFiles(folderPath, "*.lnk").OrderByDescending(File.GetLastWriteTimeUtc).Take(40))
			{
				object obj2 = null;
				try
				{
					obj2 = val.CreateShortcut(item);
					dynamic val2 = obj2;
					string text = val2.TargetPath;
					if (!string.IsNullOrWhiteSpace(text) && !text.StartsWith("\\", StringComparison.Ordinal))
					{
						if (!Directory.Exists(text))
						{
							text = Path.GetDirectoryName(text);
						}
						if (!string.IsNullOrEmpty(text))
						{
							history.Record(text, File.GetLastWriteTimeUtc(item), seed: true);
						}
					}
				}
				catch (Exception ex) when (ex is COMException || ex is IOException || ex is ArgumentException)
				{
				}
				finally
				{
					Release(obj2);
				}
			}
		}
		catch (Exception error)
		{
			TransferLog.Write("Recent folder seed unavailable", error);
		}
		finally
		{
			Release(obj);
		}
	}

	private static void Release(object value)
	{
		if (value != null && Marshal.IsComObject(value))
		{
			Marshal.ReleaseComObject(value);
		}
	}

	public void Dispose()
	{
		Release(shell);
		shell = null;
	}
}
