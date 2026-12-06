using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace FileTransferStation.RecentResizeSupport;

public static class StabilitySupport
{
	private sealed class EdgeState : IDisposable
	{
		private readonly Form owner;

		private readonly Action<bool> render;

		private readonly FieldInfo expanded;

		private readonly FieldInfo recent;

		private readonly Timer timer = new Timer
		{
			Interval = 16
		};

		private bool? lastExpanded;

		private bool wasVisible;

		private bool hadRecent;

		private bool disposed;

		internal EdgeState(Form owner)
		{
			this.owner = owner;
			Type type = owner.GetType();
			render = type.GetMethod("RenderEdgeVisualCore", BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate<Action<bool>>(owner);
			expanded = type.GetField("expanded", BindingFlags.Instance | BindingFlags.NonPublic);
			recent = type.GetField("recentFolders", BindingFlags.Instance | BindingFlags.NonPublic);
			timer.Tick += OnTick;
			owner.Disposed += OnDisposed;
		}

		internal void Request()
		{
			if (!disposed)
			{
				bool flag = (bool)expanded.GetValue(owner);
				bool flag2 = recent.GetValue(owner) is Control control && control.Visible;
				bool visible = owner.Visible;
				bool num = !visible || flag2 || !wasVisible || hadRecent || lastExpanded != flag;
				lastExpanded = flag;
				wasVisible = visible;
				hadRecent = flag2;
				if (num)
				{
					timer.Stop();
					render(obj: false);
				}
				else if (!timer.Enabled)
				{
					timer.Start();
				}
			}
		}

		private void OnTick(object? sender, EventArgs args)
		{
			timer.Stop();
			if (!disposed && !owner.IsDisposed && !owner.Disposing)
			{
				render(obj: false);
			}
		}

		private void OnDisposed(object? sender, EventArgs args)
		{
			Dispose();
		}

		public void Dispose()
		{
			if (!disposed)
			{
				disposed = true;
				timer.Stop();
				timer.Tick -= OnTick;
				timer.Dispose();
				owner.Disposed -= OnDisposed;
				Edges.Remove(owner);
			}
		}
	}

	private sealed class TileState : IDisposable
	{
		private readonly Control tile;

		private readonly Font font;

		private readonly FieldInfo menuOpen;

		private readonly FieldInfo holdTimer;

		private readonly FieldInfo clickTimer;

		private readonly FieldInfo clickCount;

		private readonly Action[] commands;

		private FileMenu? menu;

		private Form? menuOwner;

		private bool disposed;

		internal TileState(Control tile, Font font)
		{
			this.tile = tile;
			this.font = font;
			Type type = tile.GetType();
			menuOpen = type.GetField("menuOpen", BindingFlags.Instance | BindingFlags.NonPublic);
			holdTimer = type.GetField("holdTimer", BindingFlags.Instance | BindingFlags.NonPublic);
			clickTimer = type.GetField("clickTimer", BindingFlags.Instance | BindingFlags.NonPublic);
			clickCount = type.GetField("clickCount", BindingFlags.Instance | BindingFlags.NonPublic);
			commands = new string[4] { "OpenFile", "CopyToClipboard", "RevealFile", "DeleteThisTile" }.Select((string name) => type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate<Action>(tile)).ToArray();
			tile.MouseUp += OnMouseUp;
			tile.KeyDown += OnKeyDown;
			tile.VisibleChanged += OnVisibleChanged;
			foreach (Control control in tile.Controls)
			{
				control.MouseUp += OnMouseUp;
				control.KeyDown += OnKeyDown;
			}
			tile.Disposed += OnDisposed;
		}

		private void OnMouseUp(object? sender, MouseEventArgs args)
		{
			if (args.Button == MouseButtons.Right)
			{
				ShowMenu(((Control)sender).PointToScreen(args.Location));
			}
		}

		private void OnKeyDown(object? sender, KeyEventArgs args)
		{
			if (args.KeyCode == Keys.Apps || (args.KeyCode == Keys.F10 && args.Shift))
			{
				bool handled = (args.SuppressKeyPress = true);
				args.Handled = handled;
				ShowMenu(tile.PointToScreen(new Point(4, tile.Height)));
			}
		}

		private void ShowMenu(Point location)
		{
			if (disposed || tile.IsDisposed || tile.Disposing)
			{
				return;
			}
			((Timer)holdTimer.GetValue(tile)).Stop();
			((Timer)clickTimer.GetValue(tile)).Stop();
			clickCount.SetValue(tile, 0);
			Form form = tile.FindForm();
			if (form != menuOwner)
			{
				if (menuOwner != null)
				{
					menuOwner.VisibleChanged -= OnVisibleChanged;
				}
				menuOwner = form;
				if (menuOwner != null)
				{
					menuOwner.VisibleChanged += OnVisibleChanged;
				}
			}
			if (menu == null)
			{
				menu = new FileMenu(font, delegate(int index)
				{
					commands[index]();
				}, delegate
				{
					OnClosed();
				});
			}
			menuOpen.SetValue(tile, true);
			try
			{
				menu.ShowAt(location, form);
			}
			catch
			{
				OnClosed();
				throw;
			}
		}

		private void OnClosed()
		{
			menuOpen.SetValue(tile, false);
			if (disposed || tile.IsDisposed || tile.Disposing || !tile.IsHandleCreated)
			{
				return;
			}
			try
			{
				tile.BeginInvoke(delegate
				{
					if (!tile.IsDisposed)
					{
						Control parent = tile.Parent;
						parent?.GetType().GetMethod("ApplyPendingPaths", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(parent, null);
					}
				});
			}
			catch (InvalidOperationException)
			{
			}
		}

		private void OnVisibleChanged(object? sender, EventArgs args)
		{
			if (!tile.Visible)
			{
				menu?.Dismiss();
			}
		}

		private void OnDisposed(object? sender, EventArgs args)
		{
			Dispose();
		}

		public void Dispose()
		{
			if (disposed)
			{
				return;
			}
			disposed = true;
			tile.Disposed -= OnDisposed;
			tile.MouseUp -= OnMouseUp;
			tile.KeyDown -= OnKeyDown;
			tile.VisibleChanged -= OnVisibleChanged;
			if (menuOwner != null)
			{
				menuOwner.VisibleChanged -= OnVisibleChanged;
			}
			foreach (Control control in tile.Controls)
			{
				control.MouseUp -= OnMouseUp;
				control.KeyDown -= OnKeyDown;
			}
			menu?.Dispose();
			Tiles.Remove(tile);
		}
	}

	private sealed class FileMenu : Form
	{
		private static readonly Color Accent = Color.FromArgb(52, 255, 24);

		private static readonly string[] Labels = new string[4] { "打开", "复制到剪贴板", "在文件夹中显示", "移到恢复区" };

		private readonly Action<int> choose;

		private readonly Action closed;

		private int hover = -1;

		private int pressed = -1;

		private bool notified = true;

		internal FileMenu(Font font, Action<int> choose, Action closed)
		{
			this.choose = choose;
			this.closed = closed;
			base.AutoScaleMode = AutoScaleMode.None;
			Font = font;
			base.FormBorderStyle = FormBorderStyle.None;
			base.ShowInTaskbar = false;
			base.TopMost = true;
			base.StartPosition = FormStartPosition.Manual;
			base.Size = new Size(216, 152);
			BackColor = Color.Black;
			DoubleBuffered = true;
			base.KeyPreview = true;
			base.Deactivate += delegate
			{
				Dismiss();
			};
		}

		internal void ShowAt(Point location, Form? owner)
		{
			Rectangle workingArea = Screen.FromPoint(location).WorkingArea;
			base.Location = new Point(Math.Clamp(location.X, workingArea.Left, Math.Max(workingArea.Left, workingArea.Right - base.Width)), Math.Clamp(location.Y, workingArea.Top, Math.Max(workingArea.Top, workingArea.Bottom - base.Height)));
			hover = (pressed = -1);
			notified = false;
			if (!base.Visible)
			{
				if (owner == null)
				{
					Show();
				}
				else
				{
					Show(owner);
				}
			}
			Activate();
			Invalidate();
		}

		internal void Dismiss()
		{
			if (base.Visible)
			{
				Hide();
			}
			if (!notified)
			{
				notified = true;
				closed();
			}
		}

		private static Rectangle Row(int index)
		{
			return new Rectangle(4, 4 + index * 36, 208, 36);
		}

		private int Hit(Point point)
		{
			for (int i = 0; i < 4; i++)
			{
				if (Row(i).Contains(point))
				{
					return i;
				}
			}
			return -1;
		}

		protected override void OnPaint(PaintEventArgs e)
		{
			base.OnPaint(e);
			e.Graphics.Clear(Color.Black);
			using Pen pen = new Pen(Accent, 2f);
			e.Graphics.DrawRectangle(pen, 1, 1, base.Width - 2, base.Height - 2);
			using StringFormat format = new StringFormat(StringFormatFlags.NoFontFallback | StringFormatFlags.NoWrap)
			{
				LineAlignment = StringAlignment.Center
			};
			for (int i = 0; i < Labels.Length; i++)
			{
				Rectangle rectangle = Row(i);
				using SolidBrush brush = new SolidBrush((i == hover) ? Color.Black : Accent);
				if (i == hover)
				{
					using SolidBrush brush2 = new SolidBrush(Accent);
					e.Graphics.FillRectangle(brush2, rectangle);
				}
				rectangle.X += 12;
				rectangle.Width -= 24;
				e.Graphics.DrawString(Labels[i], Font, brush, rectangle, format);
			}
		}

		protected override void OnMouseMove(MouseEventArgs e)
		{
			base.OnMouseMove(e);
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
			if (e.Button == MouseButtons.Left)
			{
				pressed = Hit(e.Location);
			}
		}

		protected override void OnMouseUp(MouseEventArgs e)
		{
			base.OnMouseUp(e);
			int num = Hit(e.Location);
			if (e.Button == MouseButtons.Left && num >= 0 && num == pressed)
			{
				Dismiss();
				choose(num);
			}
			pressed = -1;
		}

		protected override void OnKeyDown(KeyEventArgs e)
		{
			base.OnKeyDown(e);
			if (e.KeyCode == Keys.Escape)
			{
				Dismiss();
				e.Handled = true;
			}
			else if (e.KeyCode == Keys.Down)
			{
				hover = (hover + 1) % 4;
				Invalidate();
				e.Handled = true;
			}
			else if (e.KeyCode == Keys.Up)
			{
				hover = ((hover <= 0) ? 3 : (hover - 1));
				Invalidate();
				e.Handled = true;
			}
			else if (e.KeyCode == Keys.Return && hover >= 0)
			{
				int obj = hover;
				Dismiss();
				choose(obj);
				e.Handled = true;
			}
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				Dismiss();
			}
			base.Dispose(disposing);
		}
	}

	private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

	private static readonly ConditionalWeakTable<Form, EdgeState> Edges = new ConditionalWeakTable<Form, EdgeState>();

	private static readonly ConditionalWeakTable<Control, TileState> Tiles = new ConditionalWeakTable<Control, TileState>();

	public static void ScheduleEdge(Form owner)
	{
		if (!owner.IsDisposed && !owner.Disposing && owner.IsHandleCreated)
		{
			Edges.GetValue(owner, (Form form) => new EdgeState(form)).Request();
		}
	}

	public static void AttachFileMenu(Control tile, Font font)
	{
		Tiles.GetValue(tile, (Control control) => new TileState(control, font));
	}
}
