using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class StationHoverTip : Form
{
	private readonly Font hintFont = StationFont.Create(14f);

	private readonly Timer delay = new Timer
	{
		Interval = 550
	};

	private readonly Timer expire = new Timer
	{
		Interval = 8000
	};

	private Form hintOwner;

	private string message = "";

	private Point anchor;

	protected override bool ShowWithoutActivation => true;

	protected override CreateParams CreateParams
	{
		get
		{
			CreateParams createParams = base.CreateParams;
			createParams.ExStyle |= 134217896;
			return createParams;
		}
	}

	internal StationHoverTip()
	{
		Text = "文件中转站提示";
		base.AutoScaleMode = AutoScaleMode.None;
		Font = hintFont;
		base.FormBorderStyle = FormBorderStyle.None;
		base.ShowInTaskbar = false;
		base.StartPosition = FormStartPosition.Manual;
		MinimumSize = new Size(1, 1);
		BackColor = Color.Black;
		DoubleBuffered = true;
		SetStyle(ControlStyles.Selectable, value: false);
		delay.Tick += delegate
		{
			delay.Stop();
			ShowPending();
		};
		expire.Tick += delegate
		{
			expire.Stop();
			Hide();
		};
	}

	internal void SetText(Form owner, string text, Point point)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			Clear();
		}
		else if (hintOwner != owner || !(message == text))
		{
			Clear();
			hintOwner = owner;
			message = text;
			anchor = point;
			delay.Start();
		}
	}

	internal void ShowPending()
	{
		delay.Stop();
		if (hintOwner == null || hintOwner.IsDisposed || !hintOwner.Visible || hintOwner.Capture || message.Length == 0)
		{
			return;
		}
		Rectangle workingArea = Screen.FromPoint(anchor).WorkingArea;
		int num = Math.Max(80, Math.Min(420, workingArea.Width - 24));
		using Graphics graphics = hintOwner.CreateGraphics();
		using StringFormat stringFormat = StationFont.TextFormat(StringFormatFlags.LineLimit);
		stringFormat.Trimming = StringTrimming.EllipsisCharacter;
		SizeF sizeF = graphics.MeasureString(message, hintFont, num - 16, stringFormat);
		base.Size = new Size(Math.Clamp((int)Math.Ceiling(sizeF.Width) + 16, 32, num), Math.Clamp((int)Math.Ceiling(sizeF.Height) + 12, 28, 120));
		base.Location = new Point(Math.Clamp(anchor.X, workingArea.Left + 6, Math.Max(workingArea.Left + 6, workingArea.Right - base.Width - 6)), Math.Clamp(anchor.Y, workingArea.Top + 6, Math.Max(workingArea.Top + 6, workingArea.Bottom - base.Height - 6)));
		Show(hintOwner);
		Invalidate();
		expire.Start();
	}

	internal void Clear()
	{
		delay.Stop();
		expire.Stop();
		Hide();
		hintOwner = null;
		message = "";
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		e.Graphics.Clear(Color.Black);
		e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
		using Pen pen = new Pen(RecentFoldersForm.Accent, 1f);
		e.Graphics.DrawRectangle(pen, 0, 0, base.Width - 1, base.Height - 1);
		using SolidBrush brush = new SolidBrush(RecentFoldersForm.Accent);
		using StringFormat stringFormat = StationFont.TextFormat(StringFormatFlags.LineLimit);
		stringFormat.Trimming = StringTrimming.EllipsisCharacter;
		e.Graphics.DrawString(message, hintFont, brush, new RectangleF(8f, 6f, base.Width - 16, base.Height - 12), stringFormat);
	}

	protected override void WndProc(ref Message message)
	{
		if (message.Msg == 132)
		{
			message.Result = new IntPtr(-1);
		}
		else if (message.Msg == 33)
		{
			message.Result = new IntPtr(3);
		}
		else
		{
			base.WndProc(ref message);
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			delay.Dispose();
			expire.Dispose();
			hintFont.Dispose();
		}
		base.Dispose(disposing);
	}
}
