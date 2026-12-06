using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace FileTransferStation.RecentResizeSupport;

public static class RecentResizeSupport
{
	private sealed class PendingScale : IDisposable
	{
		private readonly Form owner;

		private readonly Action<int, Rectangle, double> apply;

		private readonly Timer timer = new Timer
		{
			Interval = 8
		};

		private bool pending;

		private int side;

		private Rectangle area;

		private double logicalHeight;

		internal PendingScale(Form owner)
		{
			this.owner = owner;
			MethodInfo methodInfo = owner.GetType().GetMethod("SetScaleCore", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new MissingMethodException(owner.GetType().FullName, "SetScaleCore");
			apply = methodInfo.CreateDelegate<Action<int, Rectangle, double>>(owner);
			timer.Tick += OnTick;
		}

		internal void Request(int side, Rectangle area, double logicalHeight)
		{
			this.side = side;
			this.area = area;
			this.logicalHeight = logicalHeight;
			pending = true;
			if (!timer.Enabled)
			{
				timer.Start();
			}
		}

		private void OnTick(object? sender, EventArgs args)
		{
			Flush();
		}

		internal void Flush()
		{
			timer.Stop();
			if (pending)
			{
				pending = false;
				if (!owner.IsDisposed && !owner.Disposing)
				{
					apply(side, area, logicalHeight);
				}
			}
		}

		public void Dispose()
		{
			pending = false;
			timer.Stop();
			timer.Tick -= OnTick;
			timer.Dispose();
		}
	}

	private static readonly ConditionalWeakTable<Form, PendingScale> States = new ConditionalWeakTable<Form, PendingScale>();

	public static void Request(Form owner, int side, Rectangle area, double logicalHeight)
	{
		States.GetValue(owner, (Form form) => new PendingScale(form)).Request(side, area, logicalHeight);
	}

	public static void Flush(Form owner)
	{
		if (States.TryGetValue(owner, out PendingScale value))
		{
			value.Flush();
		}
	}

	public static void Release(Form owner)
	{
		if (States.TryGetValue(owner, out PendingScale value))
		{
			value.Dispose();
			States.Remove(owner);
		}
	}
}
