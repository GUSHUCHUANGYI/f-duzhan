using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

internal sealed class ThumbGrip : FrameworkElement
{
	public ThumbGrip()
	{
		base.Cursor = Cursors.SizeNS;
	}

	protected override void OnRender(DrawingContext dc)
	{
		base.OnRender(dc);
		Pen pen = new Pen(new SolidColorBrush(Color.FromArgb(150, 52, byte.MaxValue, 24)), 2.0);
		double num = base.ActualHeight / 2.0;
		dc.DrawLine(pen, new Point(base.ActualWidth * 0.36, num - 4.0), new Point(base.ActualWidth * 0.64, num - 4.0));
		dc.DrawLine(pen, new Point(base.ActualWidth * 0.36, num + 4.0), new Point(base.ActualWidth * 0.64, num + 4.0));
	}
}
