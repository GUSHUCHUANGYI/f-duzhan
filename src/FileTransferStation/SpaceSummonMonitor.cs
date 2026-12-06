using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

internal sealed class SpaceSummonMonitor : IDisposable
{
	private readonly object sync = new object();

	private readonly Action summon;

	private readonly HoldGesture hold = new HoldGesture();

	private readonly Timer timer;

	private bool disposed;

	public SpaceSummonMonitor(Action summon)
	{
		this.summon = summon;
		hold.Update(IsDown(32), allowed: false, Stopwatch.GetTimestamp());
		timer = new Timer(Poll, null, 0, 20);
	}

	private void Poll(object state)
	{
		lock (sync)
		{
			if (disposed)
			{
				return;
			}
			bool flag = IsDown(32);
			bool allowed = flag && !IsDown(1) && !IsDown(16) && !IsDown(17) && !IsDown(18) && !IsDown(91) && !IsDown(92);
			if (!hold.Update(flag, allowed, Stopwatch.GetTimestamp()))
			{
				return;
			}
			try
			{
				summon();
			}
			catch (Exception error)
			{
				TransferLog.Write("Space hold summon failed", error);
			}
		}
	}

	private static bool IsDown(int key)
	{
		return (GetAsyncKeyState(key) & 0x8000) != 0;
	}

	public void Dispose()
	{
		lock (sync)
		{
			disposed = true;
		}
		timer.Dispose();
	}

	[DllImport("user32.dll")]
	private static extern short GetAsyncKeyState(int key);
}
