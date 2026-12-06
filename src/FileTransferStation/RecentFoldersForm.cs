using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using FileTransferStation.RecentResizeSupport;

internal sealed class RecentFoldersForm : Form
{
	internal const int MaximumRows = 12;

	internal const int DesignWidth = 420;

	internal const int InitialHeight = 420;

	internal const int MaximumHeight = 894;

	internal static readonly Color Accent = LayeredStationVisual.FrameColor;

	private static readonly int[] RowTops = new int[12]
	{
		139, 197, 258, 320, 381, 439, 500, 562, 623, 681,
		742, 804
	};

	private readonly Font emptyFont = StationFont.Create(18f);

	private readonly Action used;

	private readonly Action home;

	private readonly Action<int> scaled;

	private readonly Timer refresh = new Timer
	{
		Interval = 500
	};

	private readonly StationHoverTip tooltip = new StationHoverTip();

	private IReadOnlyList<FolderVisit> folders = Array.Empty<FolderVisit>();

	private Bitmap canvas;

	private string canvasPaths = "";

	private string hoverText;

	private int canvasGeneration;

	private int requestedFirstIndex;

	private bool loading;

	private long lastRefreshError;

	private int hover = -2;

	private bool pressed;

	private bool resizing;

	private bool zooming;

	private bool moved;

	private bool refreshPending;

	private bool canMove;

	private Point pressPoint;

	private Point moveStart;

	private int resizeStartHeight;

	private int resizeStartTop;

	private int zoomStartSide;

	private Rectangle resizeArea;

	private string pressedPath;

	private bool pressedTitle;

	private Form host;

	internal Rectangle FloatingBounds => host?.Bounds ?? base.Bounds;

	internal int HomeSide { get; private set; }

	private float ScaleFactor => (float)HomeSide / 420f;

	internal int VisibleRows => Math.Max(4, Enumerable.Range(0, 12).Count((int i) => Pixel(RowTops[i]) + Pixel(43f) <= base.Height - Pixel(47f)));

	internal int FirstVisibleIndex { get; private set; }

	internal IReadOnlyList<FolderVisit> Folders => folders;

	private Rectangle ZoomBounds => StationZoomGrip.Bounds(base.ClientSize, Math.Max(10, Pixel(47f)));

	private Rectangle GripBounds => new Rectangle(3, base.Height - Math.Max(10, Pixel(38f)), Math.Max(1, ZoomBounds.Left - 6), Math.Max(10, Pixel(32f)));

	internal void AttachTo(Form owner)
	{
		base.TopLevel = false;
		base.TopMost = false;
		host = owner;
		Region? region = base.Region;
		base.Region = null;
		region?.Dispose();
		base.Location = Point.Empty;
		owner.Controls.Add(this);
	}

	private void SetFloatingBounds(Rectangle bounds)
	{
		if (host == null)
		{
			base.Bounds = bounds;
			return;
		}
		base.Bounds = new Rectangle(Point.Empty, bounds.Size);
		if (base.Visible)
		{
			host.Bounds = bounds;
		}
	}

	internal RecentFoldersForm(Action used, Action home, int initialSide = 130, Action<int> scaled = null)
	{
		this.used = used;
		this.home = home;
		this.scaled = scaled;
		HomeSide = Math.Clamp(initialSide, 65, 780);
		Text = "最近常用文件夹";
		base.AutoScaleMode = AutoScaleMode.None;
		Font = emptyFont;
		base.FormBorderStyle = FormBorderStyle.None;
		base.ShowInTaskbar = false;
		base.TopMost = true;
		BackColor = Color.Black;
		base.StartPosition = FormStartPosition.Manual;
		MinimumSize = new Size(65, 65);
		base.Size = new Size(HomeSide, HomeSide);
		DoubleBuffered = true;
		base.ResizeRedraw = true;
		base.KeyPreview = true;
		UpdateOutline();
		refresh.Tick += delegate
		{
			RefreshFolders();
		};
		base.KeyDown += delegate(object? _, KeyEventArgs e)
		{
			used();
			if (e.KeyCode == Keys.Escape)
			{
				e.Handled = true;
				ReturnHome();
			}
		};
		base.FormClosing += delegate
		{
			home();
		};
		base.VisibleChanged += delegate
		{
			if (!Visible)
			{
				tooltip.Clear();
				refresh.Stop();
			}
			else
			{
				refresh.Start();
			}
		};
	}

	internal void PrepareForDisplay(int side, Rectangle area)
	{
		tooltip.Clear();
		FinishPress();
		if (requestedFirstIndex != 0 || FirstVisibleIndex != 0)
		{
			requestedFirstIndex = 0;
			ClearCanvas();
		}
		SetScaleCore(side, area, 420.0);
		_ = base.Handle;
		if (folders.Count == 0)
		{
			try
			{
				folders = FolderHistory.LoadTopTwelve(TransferPaths.AppDataDir);
				canvasPaths = string.Join("\0", folders.Select((FolderVisit folder) => folder.Path));
			}
			catch (Exception error)
			{
				TransferLog.Write("Initial recent folder read failed", error);
			}
		}
		if (canvas == null)
		{
			canvas = RenderCanvas(HomeSide, FirstVisibleIndex, folders);
		}
		RefreshFolders();
		if (base.Visible)
		{
			refresh.Start();
		}
		else
		{
			refresh.Stop();
		}
	}

	internal void ReturnHome()
	{
		tooltip.Clear();
		FinishPress();
		home();
		Hide();
	}

	internal void HidePanel()
	{
		tooltip.Clear();
		FinishPress();
		Hide();
	}

	internal async void RefreshFolders()
	{
		if (pressed)
		{
			refreshPending = true;
		}
		else
		{
			if (base.IsDisposed || base.Disposing)
			{
				return;
			}
			if (!loading)
			{
				loading = true;
				refreshPending = false;
				int generation = canvasGeneration;
				int side = HomeSide;
				int first = requestedFirstIndex;
				string previous = canvasPaths;
				bool missing = canvas == null || canvas.Width != CanvasSide(side);
				Bitmap rendered = null;
				try
				{
					(IReadOnlyList<FolderVisit>, string, Bitmap) tuple = await Task.Run(delegate
					{
						IReadOnlyList<FolderVisit> readOnlyList = FolderHistory.LoadTopTwelve(TransferPaths.AppDataDir);
						string text = string.Join("\0", readOnlyList.Select((FolderVisit folder) => folder.Path));
						Bitmap item = ((missing || text != previous || generation != 0) ? RenderCanvas(side, first, readOnlyList) : null);
						return (snapshot: readOnlyList, paths: text, frame: item);
					});
					rendered = tuple.Item3;
					if (base.IsDisposed || base.Disposing)
					{
						return;
					}
					if (pressed)
					{
						refreshPending = true;
						return;
					}
					if (generation != canvasGeneration || side != HomeSide || first != requestedFirstIndex)
					{
						refreshPending = true;
						return;
					}
					folders = tuple.Item1;
					canvasPaths = tuple.Item2;
					FirstVisibleIndex = first;
					if (rendered != null)
					{
						Bitmap bitmap = canvas;
						canvas = rendered;
						rendered = null;
						bitmap?.Dispose();
					}
					canvasGeneration = 0;
					if (base.Visible && base.IsHandleCreated)
					{
						UpdateHover(PointToClient(Control.MousePosition));
					}
					if (base.Visible && tuple.Item3 != null)
					{
						Invalidate();
					}
					return;
				}
				catch (Exception error)
				{
					if (Environment.TickCount64 - lastRefreshError > 60000)
					{
						lastRefreshError = Environment.TickCount64;
						TransferLog.Write("Recent folder refresh failed; keeping last complete frame", error);
					}
					return;
				}
				finally
				{
					rendered?.Dispose();
					loading = false;
					if (!base.IsDisposed && !base.Disposing && base.Visible && refreshPending && !pressed)
					{
						RefreshFolders();
					}
				}
			}
			refreshPending = true;
		}
	}

	internal static int HeightForRows(int count)
	{
		if (count > 4)
		{
			return RowTops[Math.Clamp(count, 4, 12) - 1] + 43 + 47;
		}
		return 420;
	}

	internal Rectangle RowBounds(int index)
	{
		int num = index - FirstVisibleIndex;
		if (num < 0 || num >= 12)
		{
			return Rectangle.Empty;
		}
		Rectangle rectangle = new Rectangle(6, RowTops[num], 408, 43);
		return Rectangle.Intersect(new Rectangle(Pixel(rectangle.X), Pixel(rectangle.Y), Pixel(rectangle.Width), Pixel(rectangle.Height)), new Rectangle(0, Pixel(135f), base.Width, Math.Max(0, base.Height - Pixel(47f) - Pixel(135f))));
	}

	private int Pixel(float logical)
	{
		return (int)Math.Round(logical * ScaleFactor);
	}

	protected override void OnResize(EventArgs e)
	{
		base.OnResize(e);
		UpdateOutline();
	}

	private void UpdateOutline()
	{
		if (host != null || base.Width < 16 || base.Height < 16)
		{
			return;
		}
		using GraphicsPath path = LayeredStationVisual.CreateOutline(base.ClientSize, expanded: false);
		Region? region = base.Region;
		base.Region = new Region(path);
		region?.Dispose();
	}

	private void ClearCanvas()
	{
		canvasGeneration++;
	}

	private static Bitmap RenderCanvas(int side, int first, IReadOnlyList<FolderVisit> snapshot)
	{
		side = CanvasSide(side);
		float num = (float)side / 420f;
		Bitmap bitmap = new Bitmap(side, (int)Math.Round(894f * num), PixelFormat.Format32bppPArgb);
		try
		{
			using Font font = StationFont.Create(72f);
			using Font font2 = StationFont.Create(23f);
			using Font font3 = StationFont.Create(18f);
			using Graphics graphics = Graphics.FromImage(bitmap);
			graphics.Clear(Color.Black);
			graphics.ScaleTransform(num, num);
			graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
			using SolidBrush brush = new SolidBrush(Accent);
			using StringFormat stringFormat = StationFont.TextFormat();
			stringFormat.Alignment = StringAlignment.Center;
			stringFormat.LineAlignment = StringAlignment.Center;
			graphics.DrawString("最近", font, brush, new RectangleF(6f, 18f, 408f, 116f), stringFormat);
			using StringFormat stringFormat2 = StationFont.TextFormat(StringFormatFlags.NoWrap);
			stringFormat2.LineAlignment = StringAlignment.Center;
			stringFormat2.Trimming = StringTrimming.EllipsisCharacter;
			for (int i = 0; i < 12 - first; i++)
			{
				int num2 = first + i;
				int num3 = RowTops[i];
				graphics.FillRectangle(brush, 6, num3, 408, 43);
				graphics.DrawString("文件夹" + (num2 + 1) + "：", font2, Brushes.Black, new RectangleF(27f, num3, 131f, 43f), stringFormat2);
				graphics.DrawString((num2 < snapshot.Count) ? FolderName(snapshot[num2].Path) : "暂无记录", (num2 < snapshot.Count) ? font2 : font3, Brushes.Black, new RectangleF(163f, num3, 235f, 43f), stringFormat2);
			}
			return bitmap;
		}
		catch
		{
			bitmap.Dispose();
			throw;
		}
	}

	private static int CanvasSide(int side)
	{
		return Math.Clamp(side * 3, 195, 780);
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		base.OnPaint(e);
		Graphics graphics = e.Graphics;
		graphics.Clear(Color.Black);
		bool flag = pressed && (zooming || resizing);
		e.Graphics.InterpolationMode = (flag ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBilinear);
		e.Graphics.PixelOffsetMode = (flag ? PixelOffsetMode.Half : PixelOffsetMode.HighQuality);
		GraphicsState gstate = graphics.Save();
		graphics.SetClip(new Rectangle(0, 0, base.Width, Math.Max(0, base.Height - Pixel(47f))));
		if (canvas != null)
		{
			if (canvas.Width == HomeSide)
			{
				graphics.DrawImageUnscaled(canvas, 0, 0);
			}
			else
			{
				graphics.DrawImage(canvas, new Rectangle(0, 0, HomeSide, (int)Math.Round((double)(canvas.Height * HomeSide) / (double)canvas.Width)));
			}
		}
		graphics.Restore(gstate);
		graphics.SmoothingMode = SmoothingMode.AntiAlias;
		LayeredStationVisual.DrawFrame(graphics, base.ClientSize, expanded: false);
		StationZoomGrip.Draw(graphics, base.ClientSize, LayeredStationVisual.FrameColor, Math.Max(10, Pixel(47f)));
	}

	internal static string FolderName(string path)
	{
		string fileName = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
		if (!string.IsNullOrEmpty(fileName))
		{
			return fileName;
		}
		return path;
	}

	protected override void OnMouseDown(MouseEventArgs e)
	{
		base.OnMouseDown(e);
		used();
		if (e.Button == MouseButtons.Left)
		{
			pressed = true;
			moved = false;
			pressPoint = PointToScreen(e.Location);
			moveStart = FloatingBounds.Location;
			pressedTitle = e.Y < Pixel(135f);
			pressedPath = null;
			int num = Hit(e.Location);
			if (num >= 0 && num < folders.Count)
			{
				pressedPath = folders[num].Path;
			}
			zooming = ZoomBounds.Contains(e.Location);
			resizing = !zooming && GripBounds.Contains(e.Location);
			canMove = !zooming && !resizing && (pressedTitle || num < 0);
			tooltip.Clear();
			if (zooming || resizing)
			{
				pressedTitle = false;
				pressedPath = null;
				resizeStartHeight = base.Height;
				resizeStartTop = FloatingBounds.Top;
				zoomStartSide = HomeSide;
				resizeArea = Screen.FromControl(this).WorkingArea;
				Cursor = (zooming ? Cursors.SizeNWSE : Cursors.SizeNS);
			}
			base.Capture = true;
		}
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
		if (pressed)
		{
			Point point = PointToScreen(e.Location);
			int num = point.X - pressPoint.X;
			int num2 = point.Y - pressPoint.Y;
			if (Math.Abs(num) > 6 || Math.Abs(num2) > 6)
			{
				moved = true;
			}
			if (zooming)
			{
				used();
				double num3 = (double)(num2 * zoomStartSide) / (double)resizeStartHeight;
				int num4 = (int)Math.Round(((double)Math.Abs(num) >= Math.Abs(num3)) ? ((double)num) : num3);
				RecentResizeSupport.Request(this, zoomStartSide + num4, resizeArea, (double)(resizeStartHeight * 420) / (double)zoomStartSide);
				return;
			}
			if (resizing)
			{
				used();
				ApplyResize(num2, resizeArea);
				return;
			}
			if (canMove && moved)
			{
				used();
				Cursor = Cursors.SizeAll;
				Rectangle workingArea = Screen.FromPoint(point).WorkingArea;
				Point location = new Point(Math.Clamp(moveStart.X + num, workingArea.Left + 12, Math.Max(workingArea.Left + 12, workingArea.Right - base.Width - 12)), Math.Clamp(moveStart.Y + num2, workingArea.Top + 12, Math.Max(workingArea.Top + 12, workingArea.Bottom - base.Height - 12)));
				if (host == null)
				{
					base.Location = location;
				}
				else
				{
					host.Location = location;
				}
				return;
			}
		}
		UpdateHover(e.Location);
	}

	internal void ApplyResize(int delta, Rectangle area)
	{
		int max = Math.Max(HomeSide, Math.Min(Pixel(894f), area.Height - 24));
		int num = Math.Clamp(resizeStartHeight + delta, HomeSide, max);
		int num2 = Math.Clamp(resizeStartTop, area.Top + 12, Math.Max(area.Top + 12, area.Bottom - num - 12));
		int num3 = Math.Clamp(FloatingBounds.Left, area.Left + 12, Math.Max(area.Left + 12, area.Right - HomeSide - 12));
		if (num != base.Height || num2 != FloatingBounds.Top || num3 != FloatingBounds.Left)
		{
			SetFloatingBounds(new Rectangle(num3, num2, HomeSide, num));
			ClampFirstRow();
			Invalidate();
		}
	}

	internal void SetScale(int side, Rectangle area)
	{
		SetScaleCore(side, area, (double)base.Height / (double)ScaleFactor);
	}

	private void SetScaleCore(int side, Rectangle area, double logicalHeight)
	{
		side = Math.Clamp(side, 65, Math.Min(780, Math.Max(65, Math.Min(area.Width, area.Height) - 24)));
		int num = Math.Max(side, Math.Min((int)Math.Round(logicalHeight * (double)side / 420.0), Math.Max(side, area.Height - 24)));
		int x = Math.Clamp(FloatingBounds.Left, area.Left + 12, Math.Max(area.Left + 12, area.Right - side - 12));
		int y = Math.Clamp(FloatingBounds.Top, area.Top + 12, Math.Max(area.Top + 12, area.Bottom - num - 12));
		if (side != HomeSide || !(base.Size == new Size(side, num)) || !(FloatingBounds.Location == new Point(x, y)))
		{
			bool num2 = side != HomeSide;
			if (num2)
			{
				HomeSide = side;
			}
			SetFloatingBounds(new Rectangle(x, y, side, num));
			ClampFirstRow();
			if (num2)
			{
				scaled?.Invoke(side);
			}
			Invalidate();
			RefreshFolders();
		}
	}

	protected override void WndProc(ref Message message)
	{
		base.WndProc(ref message);
		if (message.Msg == 126 && base.IsHandleCreated && !base.IsDisposed)
		{
			SetScale(HomeSide, Screen.FromControl(this).WorkingArea);
		}
	}

	private void ClampFirstRow()
	{
		int num = Math.Min(requestedFirstIndex, 12 - VisibleRows);
		if (num != requestedFirstIndex)
		{
			requestedFirstIndex = num;
			ClearCanvas();
		}
	}

	protected override void OnMouseUp(MouseEventArgs e)
	{
		base.OnMouseUp(e);
		used();
		if (e.Button == MouseButtons.Right)
		{
			FinishPress();
			ReturnHome();
		}
		else
		{
			if (e.Button != MouseButtons.Left || !pressed)
			{
				return;
			}
			string path = pressedPath;
			int num = Hit(e.Location);
			bool flag = !resizing && !zooming && !moved && path != null && num >= 0 && num < folders.Count && string.Equals(path, folders[num].Path, StringComparison.OrdinalIgnoreCase);
			bool num2 = !resizing && !zooming && !moved && pressedTitle && e.Y < Pixel(135f);
			FinishPress();
			if (num2)
			{
				ReturnHome();
			}
			else
			{
				if (!flag)
				{
					return;
				}
				Task.Run(delegate
				{
					try
					{
						if (Directory.Exists(path))
						{
							Process.Start(new ProcessStartInfo(path)
							{
								UseShellExecute = true
							});
						}
					}
					catch (Exception error)
					{
						TransferLog.Write("Open recent folder failed", error);
					}
				});
			}
		}
	}

	protected override void OnMouseCaptureChanged(EventArgs e)
	{
		base.OnMouseCaptureChanged(e);
		if (!base.Capture && pressed)
		{
			FinishPress();
		}
	}

	private void FinishPress()
	{
		bool num = resizing || zooming;
		RecentResizeSupport.Flush(this);
		pressed = false;
		resizing = false;
		zooming = false;
		canMove = false;
		pressedPath = null;
		pressedTitle = false;
		if (base.Capture)
		{
			base.Capture = false;
		}
		Cursor = Cursors.Default;
		hover = -2;
		if (refreshPending)
		{
			RefreshFolders();
		}
		if (num && base.IsHandleCreated)
		{
			Invalidate();
		}
	}

	protected override void OnMouseLeave(EventArgs e)
	{
		base.OnMouseLeave(e);
		tooltip.Clear();
		hover = -2;
		hoverText = null;
	}

	protected override void OnMouseWheel(MouseEventArgs e)
	{
		base.OnMouseWheel(e);
		used();
		if (!pressed && e.Delta != 0)
		{
			if ((Control.ModifierKeys & Keys.Control) != Keys.None)
			{
				SetScale((int)Math.Round((double)HomeSide * Math.Pow(1.12, (double)e.Delta / 120.0)), Screen.FromControl(this).WorkingArea);
			}
			else
			{
				ScrollRows((e.Delta < 0) ? 1 : (-1));
			}
		}
	}

	internal void ScrollRows(int delta)
	{
		requestedFirstIndex = Math.Clamp(requestedFirstIndex + delta, 0, 12 - VisibleRows);
		hover = -2;
		tooltip.Clear();
		ClearCanvas();
		RefreshFolders();
		Invalidate();
	}

	private void UpdateHover(Point point)
	{
		int num = Hit(point);
		int num2 = (ZoomBounds.Contains(point) ? (-5) : (GripBounds.Contains(point) ? (-3) : ((point.Y < Pixel(135f)) ? (-4) : num)));
		string text = num2 switch
		{
			-4 => "拖动标题移动窗口；点击返回首页", 
			-3 => "向下连续拖动显示更多文件夹，最多 12 个", 
			-5 => "拖动右下角等比缩放；Ctrl＋滚轮也可缩放", 
			_ => (num >= 0 && num < folders.Count) ? folders[num].Path : "", 
		};
		if (num2 != hover || !(text == hoverText))
		{
			hover = num2;
			hoverText = text;
			Cursor = num2 switch
			{
				-4 => Cursors.SizeAll, 
				-3 => Cursors.SizeNS, 
				-5 => Cursors.SizeNWSE, 
				_ => (num >= 0 && num < folders.Count) ? Cursors.Hand : Cursors.Default, 
			};
			if (base.ClientRectangle.Contains(point))
			{
				tooltip.SetText(this, text, new Point(PointToScreen(point).X + 14, PointToScreen(point).Y + 18));
			}
			else
			{
				tooltip.Clear();
			}
		}
	}

	private int Hit(Point point)
	{
		for (int i = FirstVisibleIndex; i < 12; i++)
		{
			if (RowBounds(i).Contains(point))
			{
				return i;
			}
		}
		return -1;
	}

	protected override void Dispose(bool disposing)
	{
		RecentResizeSupport.Release(this);
		if (disposing)
		{
			refresh.Stop();
			canvas?.Dispose();
			canvas = null;
			refresh.Dispose();
			tooltip.Dispose();
			emptyFont.Dispose();
		}
		base.Dispose(disposing);
	}
}
