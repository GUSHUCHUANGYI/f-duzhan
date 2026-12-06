using System;
using System.Diagnostics;
using System.Security.Principal;
using System.Threading;

internal static class SpaceLauncher
{
	internal static string EventName(string kind)
	{
		using WindowsIdentity windowsIdentity = WindowsIdentity.GetCurrent();
		return "Local\\FileTransferStation_" + kind + "_" + windowsIdentity.User.Value + TransferPaths.InstanceSuffix;
	}

	internal static bool IsReady()
	{
		if (!EventWaitHandle.TryOpenExisting(EventName("LauncherReady"), out EventWaitHandle result))
		{
			return false;
		}
		using (result)
		{
			return result.WaitOne(0);
		}
	}

	internal static void EnsureStarted()
	{
		if (IsReady())
		{
			return;
		}
		try
		{
			Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--watch-space")
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				WorkingDirectory = AppContext.BaseDirectory,
				WindowStyle = ProcessWindowStyle.Hidden
			})?.Dispose();
		}
		catch (Exception error)
		{
			TransferLog.Write("Space launcher startup failed", error);
		}
	}

	internal static int Run()
	{
		using Mutex mutex = new Mutex(initiallyOwned: false, EventName("LauncherSingleInstance"));
		bool flag;
		try
		{
			flag = mutex.WaitOne(0);
		}
		catch (AbandonedMutexException)
		{
			flag = true;
		}
		if (!flag)
		{
			return 0;
		}
		try
		{
			EventWaitHandle wake = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, EventName("LauncherWake"));
			try
			{
				using EventWaitHandle eventWaitHandle = new EventWaitHandle(initialState: false, EventResetMode.ManualReset, EventName("LauncherStop"));
				using EventWaitHandle eventWaitHandle2 = new EventWaitHandle(initialState: false, EventResetMode.ManualReset, EventName("LauncherReady"));
				using (new SpaceSummonMonitor(delegate
				{
					wake.Set();
				}))
				{
					eventWaitHandle2.Set();
					TransferLog.Write("Lightweight space launcher ready", null);
					int foldersStopped = 0;
					Thread thread = new Thread((ThreadStart)delegate
					{
						while (Volatile.Read(in foldersStopped) == 0)
						{
							try
							{
								FolderHistory.TrimStored(TransferPaths.AppDataDir);
								using ExplorerFolderObserver explorerFolderObserver = new ExplorerFolderObserver(new FolderHistory(TransferPaths.AppDataDir));
								explorerFolderObserver.SeedRecent();
								DateTime dateTime = DateTime.UtcNow.AddDays(2.0);
								while (Volatile.Read(in foldersStopped) == 0)
								{
									explorerFolderObserver.Poll();
									if (DateTime.UtcNow >= dateTime)
									{
										explorerFolderObserver.TrimHistory();
										dateTime = DateTime.UtcNow.AddDays(2.0);
									}
									for (int i = 0; i < 5; i++)
									{
										if (Volatile.Read(in foldersStopped) != 0)
										{
											break;
										}
										Thread.Sleep(100);
									}
								}
							}
							catch (Exception error2)
							{
								TransferLog.Write("Folder observer unavailable; retrying", error2);
							}
							for (int j = 0; j < 20; j++)
							{
								if (Volatile.Read(in foldersStopped) != 0)
								{
									break;
								}
								Thread.Sleep(100);
							}
						}
					})
					{
						IsBackground = true,
						Name = "Recent Explorer folders"
					};
					thread.SetApartmentState(ApartmentState.STA);
					thread.Start();
					Process starting = null;
					try
					{
						WaitHandle[] waitHandles = new WaitHandle[2] { eventWaitHandle, wake };
						int num;
						while ((num = WaitHandle.WaitAny(waitHandles, 500)) != 0)
						{
							if (num == 1)
							{
								try
								{
									Activate(ref starting);
								}
								catch (Exception error)
								{
									TransferLog.Write("Space launcher activation failed", error);
								}
							}
						}
					}
					finally
					{
						Interlocked.Exchange(ref foldersStopped, 1);
						thread.Join(1000);
						starting?.Dispose();
						eventWaitHandle2.Reset();
					}
					return 0;
				}
			}
			finally
			{
				if (wake != null)
				{
					((IDisposable)wake).Dispose();
				}
			}
		}
		finally
		{
			mutex.ReleaseMutex();
		}
	}

	private static void Activate(ref Process starting)
	{
		if (EventWaitHandle.TryOpenExisting(EventName("Shortcut"), out EventWaitHandle result))
		{
			using (result)
			{
				result.Set();
				return;
			}
		}
		if (starting == null || starting.HasExited)
		{
			starting?.Dispose();
			starting = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--from-space")
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				WorkingDirectory = AppContext.BaseDirectory,
				WindowStyle = ProcessWindowStyle.Hidden
			});
			TransferLog.Write("Space launcher started UI process " + starting?.Id, null);
		}
	}
}
