using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class StationTrayMenu : Form
{
	private readonly Font textFont = StationFont.Create(13f);

	private readonly string[] labels = new string[3] { "显示文件中转站", "打开存放文件夹", "退出" };

	private readonly Action<int> selected;

	private readonly Action used;

	private int hover = -1;

	private int pressed = -1;

	internal StationTrayMenu(Action<int> selected, Action used)
	{
		this.selected = selected;
		this.used = used;
		base.AutoScaleMode = AutoScaleMode.None;
		Font = textFont;
		base.FormBorderStyle = FormBorderStyle.None;
		base.ShowInTaskbar = false;
		base.TopMost = true;
		base.StartPosition = FormStartPosition.Manual;
		base.Size = new Size(216, 116);
		BackColor = Color.Black;
		DoubleBuffered = true;
		base.KeyPreview = true;
		base.Deactivate += delegate
		{
			Hide();
		};
	}

	internal void ShowAt(Point anchor, Form owner)
	{
		used();
		hover = -1;
		pressed = -1;
		Rectangle workingArea = Screen.FromPoint(anchor).WorkingArea;
		base.Location = new Point(Math.Clamp(anchor.X, workingArea.Left, Math.Max(workingArea.Left, workingArea.Right - base.Width)), Math.Clamp(anchor.Y, workingArea.Top, Math.Max(workingArea.Top, workingArea.Bottom - base.Height)));
		if (!base.Visible)
		{
			Show(owner);
		}
		Activate();
		Invalidate();
	}

	private static Rectangle Row(int index)
	{
		return new Rectangle(4, 4 + 36 * index, 208, 36);
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		base.OnPaint(e);
		e.Graphics.Clear(Color.Black);
		using Pen pen = new Pen(RecentFoldersForm.Accent, 2f);
		e.Graphics.DrawRectangle(pen, 1, 1, base.Width - 2, base.Height - 2);
		using StringFormat stringFormat = StationFont.TextFormat(StringFormatFlags.NoWrap);
		stringFormat.LineAlignment = StringAlignment.Center;
		for (int i = 0; i < labels.Length; i++)
		{
			Rectangle rectangle = Row(i);
			if (i == hover)
			{
				using SolidBrush brush = new SolidBrush(RecentFoldersForm.Accent);
				e.Graphics.FillRectangle(brush, rectangle);
			}
			Rectangle rectangle2 = rectangle;
			rectangle2.X += 12;
			rectangle2.Width -= 24;
			using SolidBrush brush2 = new SolidBrush((i == hover) ? Color.Black : RecentFoldersForm.Accent);
			e.Graphics.DrawString(labels[i], textFont, brush2, rectangle2, stringFormat);
		}
	}

	private int Hit(Point point)
	{
		for (int i = 0; i < labels.Length; i++)
		{
			if (Row(i).Contains(point))
			{
				return i;
			}
		}
		return -1;
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
		used();
		int num = Hit(e.Location);
		if (num != hover)
		{
			hover = num;
			Invalidate();
		}
	}

	protected override void OnMouseDown(MouseEventArgs e)
	{
		base.OnMouseDown(e);
		used();
		if (e.Button == MouseButtons.Left)
		{
			pressed = Hit(e.Location);
		}
	}

	protected override void OnMouseUp(MouseEventArgs e)
	{
		base.OnMouseUp(e);
		used();
		int num = Hit(e.Location);
		if (e.Button == MouseButtons.Left && num >= 0 && num == pressed)
		{
			Choose(num);
		}
		pressed = -1;
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		used();
		if (e.KeyCode == Keys.Escape)
		{
			Hide();
			e.Handled = true;
		}
		else if (e.KeyCode == Keys.Down)
		{
			hover = (hover + 1) % labels.Length;
			Invalidate();
			e.Handled = true;
		}
		else if (e.KeyCode == Keys.Up)
		{
			hover = ((hover <= 0) ? (labels.Length - 1) : (hover - 1));
			Invalidate();
			e.Handled = true;
		}
		else if (e.KeyCode == Keys.Return && hover >= 0)
		{
			Choose(hover);
			e.Handled = true;
		}
	}

	private void Choose(int index)
	{
		Hide();
		selected(index);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			textFont.Dispose();
		}
		base.Dispose(disposing);
	}
}
