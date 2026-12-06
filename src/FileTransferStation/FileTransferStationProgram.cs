using System;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

internal static class FileTransferStationProgram
{
	private static string MutexName;

	private static string SummonEventName;

	private static string ReadyEventName;

	[STAThread]
	private static int Main(string[] args)
	{
		try
		{
			if (Array.Exists(args, (string arg) => string.Equals(arg, "--watch-space", StringComparison.OrdinalIgnoreCase)))
			{
				return SpaceLauncher.Run();
			}
			bool flag = Array.Exists(args, (string arg) => string.Equals(arg, "--background", StringComparison.OrdinalIgnoreCase));
			using WindowsIdentity windowsIdentity = WindowsIdentity.GetCurrent();
			string text = windowsIdentity.User.Value + TransferPaths.InstanceSuffix;
			MutexName = "Local\\FileTransferStation_SingleInstance_" + text;
			SummonEventName = "Local\\FileTransferStation_Summon_" + text;
			ReadyEventName = "Local\\FileTransferStation_Ready_" + text;
			using Mutex mutex = new Mutex(initiallyOwned: false, MutexName);
			bool flag2;
			try
			{
				flag2 = mutex.WaitOne(0);
			}
			catch (AbandonedMutexException)
			{
				flag2 = true;
			}
			if (!flag2)
			{
				return (!flag) ? SignalExistingInstance() : 0;
			}
			if (!TransferPaths.IsTestMode)
			{
				SpaceLauncher.EnsureStarted();
			}
			try
			{
				return RunStation(flag);
			}
			finally
			{
				mutex.ReleaseMutex();
			}
		}
		catch (Exception error)
		{
			ReportStartupFailure(error);
			return 1;
		}
	}

	private static int SignalExistingInstance()
	{
		for (int i = 0; i < 50; i++)
		{
			if (EventWaitHandle.TryOpenExisting(SummonEventName, out EventWaitHandle result))
			{
				using (result)
				{
					result.Set();
				}
				TransferLog.Write("Second instance signaled existing station", null);
				return 0;
			}
			Thread.Sleep(100);
		}
		throw new InvalidOperationException("已有中转站进程，但 5 秒内未能建立唤出连接。请检查日志后重试。");
	}

	private static int RunStation(bool background)
	{
		AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
		{
			TransferLog.Write("Unhandled exception", e.ExceptionObject as Exception);
		};
		Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
		{
			TransferLog.Write("WinForms thread exception", e.Exception);
			MessageBox.Show("操作失败：" + e.Exception.Message, "文件中转站", MessageBoxButtons.OK, MessageBoxIcon.Hand);
		};
		StationFileOperations.RecoverInterruptedImports(TransferPaths.StationDir);
		TransferLog.Write("Starting WinForms station", null);
		EventWaitHandle summonEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, SummonEventName);
		try
		{
			EventWaitHandle readyEvent = new EventWaitHandle(initialState: false, EventResetMode.ManualReset, ReadyEventName);
			try
			{
				EventWaitHandle shortcutEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, SpaceLauncher.EventName("Shortcut"));
				try
				{
					EventWaitHandle exitEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, SpaceLauncher.EventName("Exit"));
					try
					{
						Application.SetHighDpiMode(HighDpiMode.SystemAware);
						Application.SetDefaultFont(StationFont.Create(13f));
						TransferLog.Write("Embedded application font ready", null);
						Application.EnableVisualStyles();
						Application.SetCompatibleTextRenderingDefault(defaultValue: false);
						using (new SpaceSummonMonitor(delegate
						{
							if (!SpaceLauncher.IsReady())
							{
								shortcutEvent.Set();
							}
						}))
						{
							TransferLog.Write("Space monitor ready before UI initialization", null);
							WinFormsTransferStationForm form = new WinFormsTransferStationForm();
							try
							{
								form.Shown += delegate
								{
									readyEvent.Set();
								};
								if (background)
								{
									form.FormClosed += delegate
									{
										Application.ExitThread();
									};
								}
								_ = form.Handle;
								ManualResetEvent stopped = new ManualResetEvent(initialState: false);
								try
								{
									Thread thread = new Thread((ThreadStart)delegate
									{
										WaitHandle[] waitHandles = new WaitHandle[4] { stopped, summonEvent, shortcutEvent, exitEvent };
										int num;
										while ((num = WaitHandle.WaitAny(waitHandles)) != 0)
										{
											WinFormsTransferStationForm form2 = form;
											PostToForm(form2, num switch
											{
												2 => form.ToggleMaskFromShortcut, 
												1 => form.SummonMask, 
												_ => form.Close, 
											});
										}
									})
									{
										IsBackground = true,
										Name = "Station summon listener"
									};
									thread.Start();
									try
									{
										if (background)
										{
											form.BeginInvoke(delegate
											{
												TransferLog.Write("Background station ready; waiting for space hold", null);
												readyEvent.Set();
											});
											Application.Run();
										}
										else
										{
											Application.Run(form);
										}
									}
									finally
									{
										readyEvent.Reset();
										stopped.Set();
										thread.Join();
									}
									TransferLog.Write("WinForms station exited", null);
									return 0;
								}
								finally
								{
									if (stopped != null)
									{
										((IDisposable)stopped).Dispose();
									}
								}
							}
							finally
							{
								if (form != null)
								{
									((IDisposable)form).Dispose();
								}
							}
						}
					}
					finally
					{
						if (exitEvent != null)
						{
							((IDisposable)exitEvent).Dispose();
						}
					}
				}
				finally
				{
					if (shortcutEvent != null)
					{
						((IDisposable)shortcutEvent).Dispose();
					}
				}
			}
			finally
			{
				if (readyEvent != null)
				{
					((IDisposable)readyEvent).Dispose();
				}
			}
		}
		finally
		{
			if (summonEvent != null)
			{
				((IDisposable)summonEvent).Dispose();
			}
		}
	}

	private static void PostToForm(WinFormsTransferStationForm form, Action action)
	{
		if (form.IsDisposed || form.Disposing || !form.IsHandleCreated)
		{
			return;
		}
		try
		{
			form.BeginInvoke(action);
		}
		catch (InvalidOperationException)
		{
		}
	}

	private static void ReportStartupFailure(Exception error)
	{
		TransferLog.Write("Startup failed", error);
		MessageBox.Show("文件中转站启动失败：" + error.Message + "\n日志目录：%APPDATA%\\FileTransferStation", "文件中转站", MessageBoxButtons.OK, MessageBoxIcon.Hand);
	}
}
