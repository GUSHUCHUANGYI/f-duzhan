using System;
using System.Windows.Forms;

internal sealed class StationActivity : IDisposable
{
	internal StationActivity(Form station, Func<bool> busy)
	{
	}

	internal void Touch()
	{
	}

	internal void CheckIdle(long now)
	{
	}

	public void Dispose()
	{
	}
}
