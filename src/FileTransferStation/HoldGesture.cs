using System.Diagnostics;

internal sealed class HoldGesture
{
	internal const int HoldMilliseconds = 500;

	private long started;

	private bool down;

	private bool cancelled;

	private bool fired;

	internal bool Update(bool pressed, bool allowed, long timestamp)
	{
		if (!pressed)
		{
			down = (cancelled = (fired = false));
			return false;
		}
		if (!down)
		{
			down = true;
			started = timestamp;
		}
		if (!allowed)
		{
			cancelled = true;
		}
		if (cancelled || fired || timestamp - started < Stopwatch.Frequency / 2)
		{
			return false;
		}
		fired = true;
		return true;
	}
}
