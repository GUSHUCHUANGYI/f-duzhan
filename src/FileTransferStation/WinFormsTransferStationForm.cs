using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FileTransferStation.RecentResizeSupport;

internal sealed class WinFormsTransferStationForm : Form
{
	private const int WS_EX_COMPOSITED = 33554432;

	private const int FrameRenderScale = 4;

	private const int ExpandedWidth = 180;

	private const int MinExpandedHeight = 220;

	private const int MaxExpandedHeight = 1200;

	private const int ResizeGripHeight = 54;

	private readonly string assetRoot;

	private readonly Image crest;

	private readonly Image clearButtonImage;

	private readonly LayeredStationVisual edgeVisual;

	private readonly PictureBox crestBox;

	private readonly System.Windows.Forms.Timer maskHoldTimer;

	private readonly StationActivity activity;

	private readonly StationViewSettings viewSettings;

	private readonly System.Windows.Forms.Timer saveSizeTimer;

	private bool zooming;

	private int zoomStartSide;

	private Rectangle zoomArea;

	private RecentFoldersForm recentFolders;

	private RecentFoldersForm preparedRecentFolders;

	private bool closingStation;

	private readonly FileListPanel filePanel;

	private readonly PictureBox clearButton;

	private readonly System.Windows.Forms.Timer refreshTimer;

	private readonly System.Windows.Forms.Timer watcherRecoveryTimer;

	private readonly NotifyIcon trayIcon;

	private readonly StationTrayMenu trayMenu;

	private bool ignoreDoubleClick;

	private int watcherFailed;

	private bool watcherRecoveryRunning;

	private readonly System.Windows.Forms.Timer resizeTimer;

	private readonly FileSystemWatcher watcher;

	private bool expanded;

	private bool dragging;

	private bool moved;

	private Point downPoint;

	private Point formStart;

	private bool resizing;

	private int refreshQueued;

	private long lastSummon = -4611686018427387904L;

	private int resizeStartHeight;

	private int resizeStartTop;

	private int expandedHeight = 330;

	private bool fileOperationBusy;

	private bool refreshFilesRunning;

	private bool refreshFilesAgain;

	private CancellationTokenSource importCancellation;

	private bool dragFormatKnown;

	private bool dragHasFiles;

	private IDataObject dragDataSource;

	protected override CreateParams CreateParams => base.CreateParams;

	private Rectangle HomeZoomBounds => StationZoomGrip.Bounds(base.ClientSize);

	private bool FileOperationActive
	{
		get
		{
			if (!fileOperationBusy)
			{
				return filePanel.FileOperationActive;
			}
			return true;
		}
	}

	public WinFormsTransferStationForm()
	{
		TransferLog.Write("Form constructor begin", null);
		StationFileOperations.EnsureStationDirectory(TransferPaths.StationDir);
		Directory.CreateDirectory(TransferPaths.AppDataDir);
		viewSettings = new StationViewSettings(TransferPaths.AppDataDir);
		saveSizeTimer = new System.Windows.Forms.Timer
		{
			Interval = 300
		};
		saveSizeTimer.Tick += delegate
		{
			saveSizeTimer.Stop();
			viewSettings.Save();
		};
		assetRoot = ResolveAssetRoot();
		string path = Path.Combine(assetRoot, "crest-ui.png");
		crest = LoadImage(path);
		edgeVisual = new LayeredStationVisual(crest);
		clearButtonImage = LoadImage(Path.Combine(assetRoot, "f-clear.png"));
		TransferLog.Write("Crest loaded " + crest.Width + "x" + crest.Height, null);
		base.FormBorderStyle = FormBorderStyle.None;
		base.AutoScaleMode = AutoScaleMode.None;
		MinimumSize = new Size(65, 65);
		base.ShowInTaskbar = false;
		base.TopMost = true;
		TransferLog.Write("Station window flags ready", null);
		base.StartPosition = FormStartPosition.Manual;
		BackColor = Color.Black;
		base.TransparencyKey = Color.Empty;
		DoubleBuffered = true;
		base.ResizeRedraw = true;
		SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, value: true);
		UpdateStyles();
		TransferLog.Write("Station styles ready", null);
		base.Size = new Size(viewSettings.HomeSide, viewSettings.HomeSide);
		Rectangle workingArea = Screen.PrimaryScreen.WorkingArea;
		base.Location = new Point(Math.Max(workingArea.Left + 20, workingArea.Right - base.Width - 64), Math.Max(workingArea.Top + 20, workingArea.Top + 220));
		crestBox = new PictureBox
		{
			Image = crest,
			SizeMode = PictureBoxSizeMode.Zoom,
			BackColor = Color.Black,
			Cursor = Cursors.Hand,
			Bounds = new Rectangle(6, 6, 118, 118)
		};
		crestBox.Visible = false;
		base.Controls.Add(crestBox);
		TransferLog.Write("Station crest control ready", null);
		filePanel = new FileListPanel
		{
			BackColor = Color.Black,
			Visible = false,
			Bounds = new Rectangle(16, 136, 228, 430)
		};
		base.Controls.Add(filePanel);
		TransferLog.Write("Station file panel ready", null);
		clearButton = new CrispImageBox
		{
			Image = clearButtonImage,
			SizeMode = PictureBoxSizeMode.Zoom,
			BackColor = Color.Black,
			Cursor = Cursors.Hand,
			Visible = false
		};
		base.Controls.Add(clearButton);
		EnableFileDrop(this);
		EnableFileDrop(edgeVisual);
		TransferLog.Write("Station OLE drop ready on window and child controls", null);
		clearButton.Click += delegate
		{
			if (importCancellation != null)
			{
				importCancellation.Cancel();
			}
			else
			{
				ClearStationFiles();
			}
		};
		TransferLog.Write("Station controls ready", null);
		crestBox.MouseDown += BeginMoveOrClick;
		crestBox.MouseMove += MoveWindow;
		crestBox.MouseUp += EndMoveOrClick;
		crestBox.MouseCaptureChanged += CancelMoveOnCaptureLoss;
		base.MouseDown += BeginMoveOrClick;
		base.MouseMove += MoveWindow;
		base.MouseUp += EndMoveOrClick;
		base.MouseCaptureChanged += CancelMoveOnCaptureLoss;
		base.Paint += FormPaint;
		resizeTimer = new System.Windows.Forms.Timer
		{
			Interval = 16
		};
		resizeTimer.Tick += delegate
		{
			if (zooming)
			{
				ContinueHomeZoomFromCursor();
			}
			else
			{
				ContinueResizeFromCursor();
			}
		};
		refreshTimer = new System.Windows.Forms.Timer
		{
			Interval = 250
		};
		refreshTimer.Tick += delegate
		{
			if (expanded && base.Visible && Interlocked.Exchange(ref refreshQueued, 0) != 0)
			{
				RefreshFiles();
			}
		};
		watcherRecoveryTimer = new System.Windows.Forms.Timer
		{
			Interval = 2000
		};
		watcherRecoveryTimer.Tick += async delegate
		{
			if (watcherRecoveryRunning || closingStation)
			{
				return;
			}
			watcherRecoveryRunning = true;
			try
			{
				if (await Task.Run(delegate
				{
					if (Volatile.Read(in watcherFailed) == 0 && Directory.Exists(TransferPaths.StationDir))
					{
						return false;
					}
					StationFileOperations.EnsureStationDirectory(TransferPaths.StationDir);
					return true;
				}) && !closingStation && !base.IsDisposed && !base.Disposing)
				{
					watcher.EnableRaisingEvents = false;
					watcher.Path = TransferPaths.StationDir;
					watcher.EnableRaisingEvents = true;
					Interlocked.Exchange(ref watcherFailed, 0);
					QueueRefresh();
				}
			}
			catch (Exception error)
			{
				TransferLog.Write("Watcher recovery failed", error);
			}
			finally
			{
				watcherRecoveryRunning = false;
			}
		};
		trayMenu = new StationTrayMenu(delegate(int index)
		{
			switch (index)
			{
			case 0:
				SummonMask();
				break;
			case 1:
				try
				{
					Process.Start(new ProcessStartInfo(TransferPaths.StationDir)
					{
						UseShellExecute = true
					});
					break;
				}
				catch (Exception error)
				{
					TransferLog.Write("Open station folder failed", error);
					break;
				}
			default:
				Close();
				break;
			}
		}, delegate
		{
			activity?.Touch();
		});
		trayIcon = new NotifyIcon
		{
			Icon = SystemIcons.Application,
			Text = "文件中转站：长按空格 0.5 秒",
			Visible = true
		};
		trayIcon.MouseUp += delegate(object? _, MouseEventArgs e)
		{
			if (e.Button == MouseButtons.Right)
			{
				trayMenu.ShowAt(Control.MousePosition, this);
			}
		};
		trayIcon.DoubleClick += delegate
		{
			SummonMask();
		};
		TransferLog.Write("Station tray ready", null);
		watcher = new FileSystemWatcher(TransferPaths.StationDir);
		watcher.IncludeSubdirectories = false;
		watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite;
		watcher.Created += delegate
		{
			QueueRefresh();
		};
		watcher.Deleted += delegate
		{
			QueueRefresh();
		};
		watcher.Renamed += delegate
		{
			QueueRefresh();
		};
		watcher.Changed += delegate
		{
			QueueRefresh();
		};
		watcher.Error += delegate(object sender, ErrorEventArgs e)
		{
			TransferLog.Write("Station watcher error", e.GetException());
			Interlocked.Exchange(ref watcherFailed, 1);
			QueueRefresh();
		};
		watcher.EnableRaisingEvents = true;
		TransferLog.Write("Station watcher ready", null);
		ApplyCollapsedLayout();
		TransferLog.Write("Station initial layout ready", null);
		base.HandleCreated += delegate
		{
			TransferLog.Write("Handle created " + (IntPtr)base.Handle, null);
		};
		base.Shown += delegate
		{
			TransferLog.Write("Form shown " + base.Size.Width + "x" + base.Size.Height, null);
			if (expanded)
			{
				refreshTimer.Start();
			}
			watcherRecoveryTimer.Start();
			SyncEdgeVisual();
			BeginInvoke(PrepareRecentFolders);
		};
		base.LocationChanged += delegate
		{
			SyncEdgeVisual(fast: true);
		};
		base.SizeChanged += delegate
		{
			if (recentFolders != null && !recentFolders.IsDisposed && recentFolders.Visible)
			{
				SetContentRegion();
			}
			SyncEdgeVisual();
		};
		base.VisibleChanged += delegate
		{
			if (expanded && base.Visible)
			{
				refreshTimer.Start();
			}
			else
			{
				refreshTimer.Stop();
			}
			SyncEdgeVisual();
		};
		base.FormClosing += delegate(object sender, FormClosingEventArgs e)
		{
			if (FileOperationActive && e.CloseReason == CloseReason.UserClosing)
			{
				e.Cancel = true;
				trayIcon.ShowBalloonTip(2000, "文件中转站", "正在处理文件，完成后再退出。", ToolTipIcon.Info);
			}
			if (!e.Cancel)
			{
				closingStation = true;
			}
		};
		TransferLog.Write("Form constructor end", null);
		maskHoldTimer = new System.Windows.Forms.Timer
		{
			Interval = 500
		};
		maskHoldTimer.Tick += delegate
		{
			maskHoldTimer.Stop();
			if (dragging && !moved && !ignoreDoubleClick && !expanded)
			{
				dragging = false;
				base.Capture = false;
				filePanel.EndInteractiveChange();
				ShowRecentFolders();
			}
		};
		activity = new StationActivity(this, () => FileOperationActive);
		base.KeyPreview = true;
		base.KeyDown += delegate(object? _, KeyEventArgs e)
		{
			if (e.KeyCode == Keys.Escape)
			{
				RecentFoldersForm recentFoldersForm = recentFolders;
				if (recentFoldersForm != null && recentFoldersForm.Visible)
				{
					recentFolders.ReturnHome();
					e.Handled = true;
					e.SuppressKeyPress = true;
				}
			}
		};
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			closingStation = true;
			activity?.Dispose();
			saveSizeTimer?.Dispose();
			viewSettings?.Save();
			maskHoldTimer?.Dispose();
			recentFolders?.Dispose();
			if (preparedRecentFolders != recentFolders)
			{
				preparedRecentFolders?.Dispose();
			}
			watcher?.Dispose();
			refreshTimer?.Dispose();
			watcherRecoveryTimer?.Dispose();
			resizeTimer?.Dispose();
			trayIcon?.Dispose();
			trayMenu?.Dispose();
			edgeVisual?.Dispose();
		}
		base.Dispose(disposing);
		if (disposing)
		{
			clearButtonImage?.Dispose();
			crest?.Dispose();
		}
	}

	private void QueueRefresh()
	{
		Interlocked.Exchange(ref refreshQueued, 1);
	}

	private void BeginMoveOrClick(object sender, MouseEventArgs e)
	{
		activity?.Touch();
		if (e.Button != MouseButtons.Left)
		{
			return;
		}
		if (!expanded && HomeZoomBounds.Contains(e.Location))
		{
			maskHoldTimer.Stop();
			zooming = true;
			downPoint = ((Control)sender).PointToScreen(e.Location);
			zoomStartSide = viewSettings.HomeSide;
			zoomArea = Screen.FromControl(this).WorkingArea;
			base.Capture = true;
			Cursor = Cursors.SizeNWSE;
			resizeTimer.Start();
			return;
		}
		if (expanded && e.Y >= base.ClientSize.Height - 54)
		{
			BeginResize();
			return;
		}
		dragging = true;
		filePanel.BeginInteractiveChange();
		moved = false;
		ignoreDoubleClick = e.Clicks > 1;
		if (sender is Control control)
		{
			control.Capture = true;
		}
		downPoint = Control.MousePosition;
		formStart = base.Location;
		if (!expanded && !ignoreDoubleClick && (sender == crestBox || GetCrestRect(expandedState: false).Contains(e.Location)))
		{
			maskHoldTimer.Start();
		}
	}

	private void MoveWindow(object sender, MouseEventArgs e)
	{
		if (zooming || resizing)
		{
			return;
		}
		if (!dragging)
		{
			Cursor = ((!expanded && HomeZoomBounds.Contains(e.Location)) ? Cursors.SizeNWSE : ((expanded && e.Y >= base.ClientSize.Height - 54) ? Cursors.SizeNS : Cursors.Default));
		}
		else if (dragging)
		{
			Point mousePosition = Control.MousePosition;
			int num = mousePosition.X - downPoint.X;
			int num2 = mousePosition.Y - downPoint.Y;
			if (Math.Abs(num) > 6 || Math.Abs(num2) > 6)
			{
				moved = true;
				maskHoldTimer.Stop();
			}
			if (moved)
			{
				base.Location = new Point(formStart.X + num, formStart.Y + num2);
			}
		}
	}

	private void EndMoveOrClick(object sender, MouseEventArgs e)
	{
		maskHoldTimer.Stop();
		if (e.Button != MouseButtons.Left)
		{
			return;
		}
		if (zooming)
		{
			ContinueHomeZoomFromCursor();
			resizeTimer.Stop();
			zooming = false;
			saveSizeTimer.Stop();
			saveSizeTimer.Start();
			base.Capture = false;
			Cursor = Cursors.Default;
			SyncEdgeVisual();
		}
		else if (resizing)
		{
			EndResize();
		}
		else if (dragging)
		{
			dragging = false;
			if (sender is Control control)
			{
				control.Capture = false;
			}
			filePanel.EndInteractiveChange();
			if (!moved && !ignoreDoubleClick)
			{
				ToggleExpanded();
			}
			KeepFormOnScreen();
		}
	}

	private void CancelMoveOnCaptureLoss(object sender, EventArgs e)
	{
		if (sender is Control { Capture: false })
		{
			maskHoldTimer.Stop();
			if (dragging)
			{
				dragging = false;
				filePanel.EndInteractiveChange();
			}
			if (resizing)
			{
				EndResize();
			}
			if (zooming)
			{
				resizeTimer.Stop();
				saveSizeTimer.Stop();
				saveSizeTimer.Start();
				zooming = false;
				SyncEdgeVisual();
			}
			dragging = false;
		}
	}

	private void ToggleExpanded()
	{
		expanded = !expanded;
		if (expanded)
		{
			ApplyExpandedLayout(refreshFiles: true);
		}
		else
		{
			ApplyCollapsedLayout();
		}
	}

	private void BeginResize()
	{
		if (expanded && !resizing)
		{
			resizing = true;
			downPoint = Control.MousePosition;
			resizeStartHeight = base.Height;
			resizeStartTop = base.Top;
			base.Capture = true;
			filePanel.BeginInteractiveChange();
			filePanel.SuspendLayout();
			resizeTimer.Start();
		}
	}

	private void ContinueHomeZoomFromCursor()
	{
		if (zooming)
		{
			Point mousePosition = Control.MousePosition;
			int num = mousePosition.X - downPoint.X;
			int num2 = mousePosition.Y - downPoint.Y;
			SetHomeSide(zoomStartSide + ((Math.Abs(num) >= Math.Abs(num2)) ? num : num2), zoomArea);
		}
	}

	private void ContinueResizeFromCursor()
	{
		if (!resizing)
		{
			return;
		}
		if ((Control.MouseButtons & MouseButtons.Left) == 0)
		{
			EndResize();
			return;
		}
		Rectangle workingArea = Screen.FromPoint(Control.MousePosition).WorkingArea;
		int num = workingArea.Top + 12;
		int num2 = workingArea.Bottom - 12;
		int val = Math.Max(220, Math.Min(1200, num2 - num));
		int num3 = Control.MousePosition.Y - downPoint.Y;
		int num4 = Math.Max(220, Math.Min(val, resizeStartHeight + num3));
		int num5 = resizeStartTop;
		if (num5 + num4 > num2)
		{
			num5 = num2 - num4;
		}
		if (num5 < num)
		{
			num5 = num;
		}
		if (num4 != expandedHeight || num5 != base.Top)
		{
			expandedHeight = num4;
			ApplyExpandedResizeFast(num5);
		}
	}

	private void EndResize()
	{
		if (resizing)
		{
			resizeTimer.Stop();
			resizing = false;
			base.Capture = false;
			filePanel.ResumeLayout(performLayout: false);
			filePanel.EndInteractiveChange();
			ApplyExpandedLayout(refreshFiles: false);
		}
	}

	public void ToggleMaskFromShortcut()
	{
		activity?.Touch();
		if (recentFolders != null && !recentFolders.IsDisposed && recentFolders.Visible)
		{
			RecentFoldersForm recentFoldersForm = recentFolders;
			recentFolders = null;
			recentFoldersForm.HidePanel();
			HideStation();
			return;
		}
		long tickCount = Environment.TickCount64;
		if (tickCount - lastSummon < 220)
		{
			return;
		}
		TransferLog.Write("ToggleMask invoked", null);
		if (!base.IsDisposed)
		{
			if (base.Visible)
			{
				lastSummon = tickCount;
				HideStation();
			}
			else
			{
				SummonMask();
			}
		}
	}

	public void SummonMask()
	{
		activity?.Touch();
		if (recentFolders != null && !recentFolders.IsDisposed && recentFolders.Visible)
		{
			recentFolders.ReturnHome();
			return;
		}
		long tickCount = Environment.TickCount64;
		if (base.Visible && tickCount - lastSummon < 120)
		{
			return;
		}
		lastSummon = tickCount;
		TransferLog.Write("SummonMask invoked", null);
		if (!base.IsDisposed)
		{
			base.WindowState = FormWindowState.Normal;
			expanded = false;
			ApplyCollapsedLayout();
			if (!base.Visible)
			{
				Show();
			}
			if (!base.ContainsFocus)
			{
				BringToFront();
				Activate();
			}
		}
	}

	private void HideStation()
	{
		TransferLog.Write("HideStation invoked", null);
		Hide();
	}

	private void PrepareRecentFolders()
	{
		if (closingStation || base.IsDisposed || base.Disposing || (preparedRecentFolders != null && !preparedRecentFolders.IsDisposed))
		{
			return;
		}
		RecentFoldersForm opened = null;
		opened = new RecentFoldersForm(activity.Touch, delegate
		{
			if (recentFolders == opened)
			{
				recentFolders = null;
				if (!closingStation && !base.IsDisposed && !base.Disposing)
				{
					base.Location = opened.FloatingBounds.Location;
					lastSummon = -4611686018427387904L;
					SummonMask();
					Update();
				}
			}
		}, viewSettings.HomeSide, RememberHomeSide);
		preparedRecentFolders = opened;
		opened.AttachTo(this);
		opened.FormClosed += delegate
		{
			if (preparedRecentFolders == opened)
			{
				preparedRecentFolders = null;
			}
			if (!closingStation && !base.IsDisposed && !base.Disposing)
			{
				BeginInvoke(PrepareRecentFolders);
			}
		};
		opened.PrepareForDisplay(viewSettings.HomeSide, Screen.FromControl(this).WorkingArea);
	}

	private void ShowRecentFolders()
	{
		activity.Touch();
		if (recentFolders != null && !recentFolders.IsDisposed && recentFolders.Visible)
		{
			recentFolders.Select();
			return;
		}
		PrepareRecentFolders();
		recentFolders = preparedRecentFolders;
		Rectangle workingArea = Screen.FromControl(this).WorkingArea;
		recentFolders.PrepareForDisplay(viewSettings.HomeSide, workingArea);
		base.Bounds = new Rectangle(new Point(Math.Max(workingArea.Left + 12, Math.Min(base.Left, workingArea.Right - recentFolders.Width - 12)), Math.Max(workingArea.Top + 12, Math.Min(base.Top, workingArea.Bottom - recentFolders.Height - 12))), recentFolders.Size);
		recentFolders.Show();
		recentFolders.BringToFront();
		recentFolders.Update();
		edgeVisual.Hide();
		recentFolders.Select();
	}

	private void RememberHomeSide(int side)
	{
		viewSettings.SetSide(side);
		if (!zooming)
		{
			saveSizeTimer.Stop();
			saveSizeTimer.Start();
		}
	}

	internal void SetHomeSide(int side, Rectangle area)
	{
		int max = Math.Min(780, Math.Max(65, Math.Min(area.Width, area.Height) - 24));
		side = Math.Clamp(side, 65, max);
		if (viewSettings.HomeSide != side)
		{
			RememberHomeSide(side);
			if (!expanded)
			{
				ApplyHomeZoomFrame(area);
			}
			activity?.Touch();
		}
	}

	protected override void OnMouseWheel(MouseEventArgs e)
	{
		base.OnMouseWheel(e);
		RecentFoldersForm recentFoldersForm = recentFolders;
		if ((recentFoldersForm == null || !recentFoldersForm.Visible) && !expanded && !dragging && !resizing && !zooming && e.Delta != 0)
		{
			SetHomeSide((int)Math.Round((double)viewSettings.HomeSide * Math.Pow(1.12, (double)e.Delta / 120.0)), Screen.FromControl(this).WorkingArea);
		}
	}

	private void SyncEdgeVisual(bool fast = false)
	{
		StabilitySupport.ScheduleEdge(this);
	}

	protected override void OnLoad(EventArgs e)
	{
		expanded = false;
		ApplyCollapsedLayout();
		base.OnLoad(e);
	}

	private void SetContentRegion()
	{
		using GraphicsPath path = LayeredStationVisual.CreateOutline(base.ClientSize, expanded);
		Region? region = base.Region;
		base.Region = new Region(path);
		region?.Dispose();
	}

	private void ApplyCollapsedLayout()
	{
		Rectangle workingArea = Screen.FromControl(this).WorkingArea;
		int num = Math.Min(780, Math.Max(65, Math.Min(workingArea.Width, workingArea.Height) - 24));
		if (viewSettings.HomeSide > num)
		{
			RememberHomeSide(num);
		}
		base.Opacity = 1.0;
		BackColor = Color.Black;
		base.Size = new Size(viewSettings.HomeSide, viewSettings.HomeSide);
		crestBox.BackColor = Color.Black;
		crestBox.Bounds = GetCrestRect(expandedState: false);
		filePanel.Visible = false;
		refreshTimer.Stop();
		clearButton.Visible = false;
		SetContentRegion();
		KeepFormOnScreen();
		SyncEdgeVisual();
		Invalidate();
	}

	private void ApplyHomeZoomFrame(Rectangle area)
	{
		int homeSide = viewSettings.HomeSide;
		int x = Math.Clamp(base.Left, area.Left + 12, Math.Max(area.Left + 12, area.Right - homeSide - 12));
		int y = Math.Clamp(base.Top, area.Top + 12, Math.Max(area.Top + 12, area.Bottom - homeSide - 12));
		SetBounds(x, y, homeSide, homeSide);
		SetContentRegion();
	}

	private void ApplyExpandedLayout()
	{
		ApplyExpandedLayout(refreshFiles: true);
	}

	private void ApplyExpandedLayout(bool refreshFiles)
	{
		Rectangle workingArea = Screen.FromControl(this).WorkingArea;
		expandedHeight = Math.Max(220, Math.Min(expandedHeight, workingArea.Height - 24));
		SuspendLayout();
		base.Opacity = 1.0;
		BackColor = Color.Black;
		base.Size = new Size(180, expandedHeight);
		crestBox.BackColor = Color.Black;
		crestBox.Bounds = GetCrestRect(expandedState: true);
		filePanel.Bounds = new Rectangle(12, 118, 156, Math.Max(58, expandedHeight - 178));
		filePanel.Visible = true;
		if (base.Visible)
		{
			refreshTimer.Start();
		}
		clearButton.Bounds = new Rectangle(70, expandedHeight - 52, 40, 40);
		clearButton.Visible = true;
		clearButton.BringToFront();
		SetContentRegion();
		KeepFormOnScreen();
		if (refreshFiles)
		{
			RefreshFiles();
		}
		ResumeLayout(performLayout: false);
		SyncEdgeVisual();
		Invalidate();
	}

	private void ApplyExpandedResizeFast(int top)
	{
		SetBounds(base.Left, top, 180, expandedHeight, BoundsSpecified.Size | BoundsSpecified.Y);
		crestBox.SetBounds(GetCrestRect(expandedState: true).X, GetCrestRect(expandedState: true).Y, GetCrestRect(expandedState: true).Width, GetCrestRect(expandedState: true).Height);
		filePanel.SetBounds(12, 118, 156, Math.Max(58, expandedHeight - 178));
		clearButton.SetBounds(70, expandedHeight - 52, 40, 40);
		SetContentRegion();
		Invalidate();
	}

	private void KeepFormOnScreen()
	{
		Rectangle workingArea = Screen.FromControl(this).WorkingArea;
		int num = Math.Max(workingArea.Left + 12, Math.Min(base.Left, workingArea.Right - base.Width - 12));
		int num2 = Math.Max(workingArea.Top + 12, Math.Min(base.Top, workingArea.Bottom - base.Height - 12));
		if (num != base.Left || num2 != base.Top)
		{
			base.Location = new Point(num, num2);
		}
	}

	private void FormPaint(object sender, PaintEventArgs e)
	{
		int width = base.ClientSize.Width;
		int height = base.ClientSize.Height;
		if (width > 0 && height > 0)
		{
			e.Graphics.Clear(Color.Black);
		}
	}

	protected override void OnPaintBackground(PaintEventArgs e)
	{
	}

	protected override void WndProc(ref Message message)
	{
		base.WndProc(ref message);
		if (message.Msg == 126 && base.IsHandleCreated && !base.IsDisposed)
		{
			RecentFoldersForm recentFoldersForm = recentFolders;
			if (recentFoldersForm != null && recentFoldersForm.Visible)
			{
				recentFolders.SetScale(recentFolders.HomeSide, Screen.FromControl(this).WorkingArea);
				SetContentRegion();
			}
			else if (expanded)
			{
				ApplyExpandedLayout(refreshFiles: false);
			}
			else
			{
				ApplyCollapsedLayout();
			}
		}
	}

	private Rectangle GetCrestRect(bool expandedState)
	{
		float num = (float)base.Width / 130f;
		int num2 = (int)Math.Round(12f * num);
		int num3 = (int)Math.Round(16f * num);
		Rectangle result = (expandedState ? new Rectangle(22, 18, 136, 96) : new Rectangle(num2, num3, base.Width - num2 * 2, base.Height - num3 * 2));
		if (crest.Width <= 0 || crest.Height <= 0)
		{
			return result;
		}
		double num4 = Math.Min((double)result.Width / (double)crest.Width, (double)result.Height / (double)crest.Height);
		int num5 = Math.Max(1, (int)Math.Round((double)crest.Width * num4));
		int num6 = Math.Max(1, (int)Math.Round((double)crest.Height * num4));
		int x = result.Left + (result.Width - num5) / 2;
		int y = result.Top + (result.Height - num6) / 2;
		return new Rectangle(x, y, num5, num6);
	}

	private void DrawGreenFrame(Graphics graphics, int radius, int thickness)
	{
		float num = Math.Max(1f, thickness);
		Color color = Color.FromArgb(52, 255, 24);
		RectangleF rect = new RectangleF(0f, 0f, base.ClientSize.Width, base.ClientSize.Height);
		RectangleF rect2 = new RectangleF(num, num, Math.Max(1f, rect.Width - num * 2f), Math.Max(1f, rect.Height - num * 2f));
		using GraphicsPath graphicsPath = new GraphicsPath(FillMode.Alternate);
		using (GraphicsPath addingPath = RoundedRect(rect, radius))
		{
			graphicsPath.AddPath(addingPath, connect: false);
		}
		using (GraphicsPath addingPath2 = RoundedRect(rect2, Math.Max(1f, (float)radius - num)))
		{
			graphicsPath.AddPath(addingPath2, connect: false);
		}
		using SolidBrush brush = new SolidBrush(color);
		graphics.FillPath(brush, graphicsPath);
		using Pen pen = new Pen(color, Math.Max(1f, num * 0.5f));
		using GraphicsPath path = RoundedRect(rect2, Math.Max(1f, (float)radius - num));
		graphics.DrawPath(pen, path);
	}

	private static GraphicsPath RoundedRect(RectangleF rect, float radius)
	{
		GraphicsPath graphicsPath = new GraphicsPath();
		float num = radius * 2f;
		graphicsPath.AddArc(rect.Left, rect.Top, num, num, 180f, 90f);
		graphicsPath.AddArc(rect.Right - num, rect.Top, num, num, 270f, 90f);
		graphicsPath.AddArc(rect.Right - num, rect.Bottom - num, num, num, 0f, 90f);
		graphicsPath.AddArc(rect.Left, rect.Bottom - num, num, num, 90f, 90f);
		graphicsPath.CloseFigure();
		return graphicsPath;
	}

	private static void DrawImageZoom(Graphics graphics, Image image, Rectangle bounds)
	{
		if (image.Width > 0 && image.Height > 0)
		{
			double num = Math.Min((double)bounds.Width / (double)image.Width, (double)bounds.Height / (double)image.Height);
			int num2 = Math.Max(1, (int)Math.Round((double)image.Width * num));
			int num3 = Math.Max(1, (int)Math.Round((double)image.Height * num));
			int x = bounds.Left + (bounds.Width - num2) / 2;
			int y = bounds.Top + (bounds.Height - num3) / 2;
			graphics.DrawImage(image, new Rectangle(x, y, num2, num3));
		}
	}

	private static GraphicsPath RoundedRect(Rectangle rect, int radius)
	{
		GraphicsPath graphicsPath = new GraphicsPath();
		int num = radius * 2;
		graphicsPath.AddArc(rect.Left, rect.Top, num, num, 180f, 90f);
		graphicsPath.AddArc(rect.Right - num, rect.Top, num, num, 270f, 90f);
		graphicsPath.AddArc(rect.Right - num, rect.Bottom - num, num, num, 0f, 90f);
		graphicsPath.AddArc(rect.Left, rect.Bottom - num, num, num, 90f, 90f);
		graphicsPath.CloseFigure();
		return graphicsPath;
	}

	private static Region CreateImageRegion(Image image, Rectangle target, byte alphaThreshold)
	{
		Bitmap bitmap = new Bitmap(image);
		Bitmap bitmap2 = new Bitmap(target.Width, target.Height, PixelFormat.Format32bppArgb);
		using (Graphics graphics = Graphics.FromImage(bitmap2))
		{
			graphics.Clear(Color.Transparent);
			graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
			graphics.SmoothingMode = SmoothingMode.AntiAlias;
			graphics.DrawImage(bitmap, new Rectangle(0, 0, target.Width, target.Height));
		}
		Region region = new Region();
		region.MakeEmpty();
		for (int i = 0; i < bitmap2.Height; i++)
		{
			int j = 0;
			while (j < bitmap2.Width)
			{
				for (; j < bitmap2.Width && bitmap2.GetPixel(j, i).A <= alphaThreshold; j++)
				{
				}
				int num = j;
				for (; j < bitmap2.Width && bitmap2.GetPixel(j, i).A > alphaThreshold; j++)
				{
				}
				if (j > num)
				{
					region.Union(new Rectangle(target.Left + num, target.Top + i, j - num, 1));
				}
			}
		}
		bitmap.Dispose();
		bitmap2.Dispose();
		return region;
	}

	private void FormDragEnter(object sender, DragEventArgs e)
	{
		if (e.Data == null || dragDataSource != e.Data)
		{
			dragDataSource = e.Data;
			dragFormatKnown = false;
		}
		UpdateFileDropEffect(e);
	}

	private void FormDragOver(object sender, DragEventArgs e)
	{
		UpdateFileDropEffect(e);
	}

	private void UpdateFileDropEffect(DragEventArgs e)
	{
		try
		{
			if (!dragFormatKnown)
			{
				dragHasFiles = e.Data?.GetDataPresent(DataFormats.FileDrop) ?? false;
				dragFormatKnown = true;
			}
			e.Effect = ((!fileOperationBusy && dragHasFiles && (e.AllowedEffect & DragDropEffects.Copy) != DragDropEffects.None) ? DragDropEffects.Copy : DragDropEffects.None);
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception error = ex2;
			dragFormatKnown = true;
			dragHasFiles = false;
			e.Effect = DragDropEffects.None;
			Task.Run(delegate
			{
				TransferLog.Write("File drag inspection failed", error);
			});
		}
	}

	private void EnableFileDrop(Control control)
	{
		control.AllowDrop = true;
		control.DragEnter += FormDragEnter;
		control.DragOver += FormDragOver;
		control.DragDrop += FormDragDrop;
		control.ControlAdded += delegate(object? _, ControlEventArgs e)
		{
			EnableFileDrop(e.Control);
		};
		foreach (Control control2 in control.Controls)
		{
			EnableFileDrop(control2);
		}
	}

	private async void FormDragDrop(object sender, DragEventArgs e)
	{
		dragDataSource = null;
		dragFormatKnown = false;
		dragHasFiles = false;
		if (fileOperationBusy)
		{
			return;
		}
		object obj;
		try
		{
			obj = e.Data?.GetData(DataFormats.FileDrop);
		}
		catch (Exception error)
		{
			TransferLog.Write("File drop data could not be read", error);
			MessageBox.Show(this, "无法读取拖入的文件。请先将文件保存到磁盘，再从资源管理器拖入。", "文件中转站", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		string[] paths = obj as string[];
		if (paths == null || paths.Length == 0)
		{
			TransferLog.Write("File drop did not contain disk paths", null);
			MessageBox.Show(this, "拖入内容没有可读取的磁盘文件路径。请先保存到磁盘，再从资源管理器拖入。", "文件中转站", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		fileOperationBusy = true;
		importCancellation = new CancellationTokenSource();
		clearButton.Enabled = true;
		List<string> failures = new List<string>();
		int importedCount = 0;
		try
		{
			await Task.Run(delegate
			{
				TransferLog.Write("File drop received: " + paths.Length + " item(s)", null);
				string[] array = paths;
				foreach (string text in array)
				{
					try
					{
						importCancellation.Token.ThrowIfCancellationRequested();
						string text2 = StationFileOperations.Import(text, TransferPaths.StationDir, importCancellation.Token);
						TransferLog.Write("Import complete: " + text + " -> " + text2, null);
						importedCount++;
						QueueRefresh();
					}
					catch (OperationCanceledException)
					{
						failures.Add("导入已取消，未完成的副本已清理，原文件保持。");
						break;
					}
					catch (Exception ex3)
					{
						TransferLog.Write("Import failed: " + text, ex3);
						failures.Add(Path.GetFileName(text) + ": " + ex3.Message);
					}
				}
			});
		}
		catch (Exception ex)
		{
			TransferLog.Write("Drop failed", ex);
			failures.Add(ex.Message);
		}
		finally
		{
			importCancellation.Dispose();
			importCancellation = null;
			fileOperationBusy = false;
			if (!base.IsDisposed && !base.Disposing)
			{
				clearButton.Enabled = true;
				RefreshFiles();
				if (importedCount > 0 && !expanded)
				{
					try
					{
						trayIcon.ShowBalloonTip(1500, "文件中转站", "已存入 " + importedCount + " 项；点击面具可查看。", ToolTipIcon.Info);
					}
					catch (Exception error2)
					{
						TransferLog.Write("Import notification failed", error2);
					}
				}
				if (failures.Count != 0)
				{
					MessageBox.Show(this, string.Join(Environment.NewLine, failures), "部分文件未导入", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
				}
			}
		}
	}

	private void ImportPath(string path)
	{
		string text = StationFileOperations.Import(path, TransferPaths.StationDir);
		TransferLog.Write("Import complete: " + path + " -> " + text, null);
	}

	private async void RefreshFiles()
	{
		if (!expanded || !base.Visible)
		{
			QueueRefresh();
			return;
		}
		if (refreshFilesRunning)
		{
			refreshFilesAgain = true;
			return;
		}
		refreshFilesRunning = true;
		try
		{
			do
			{
				refreshFilesAgain = false;
				StationFileSnapshot[] snapshot = await Task.Run(() => StationFileOperations.ListRecentSnapshot(TransferPaths.StationDir));
				if (base.IsDisposed || base.Disposing)
				{
					break;
				}
				filePanel.SetSnapshot(snapshot);
			}
			while (refreshFilesAgain);
		}
		catch (Exception error)
		{
			TransferLog.Write("Refresh files failed", error);
		}
		finally
		{
			refreshFilesRunning = false;
		}
	}

	private async void ClearStationFiles()
	{
		if (fileOperationBusy)
		{
			return;
		}
		fileOperationBusy = true;
		clearButton.Enabled = false;
		List<string> failures = new List<string>();
		try
		{
			await Task.Run(delegate
			{
				StationFileOperations.EnsureStationDirectory(TransferPaths.StationDir);
				string[] fileSystemEntries = Directory.GetFileSystemEntries(TransferPaths.StationDir);
				foreach (string text in fileSystemEntries)
				{
					if (!StationFileOperations.IsInternalEntry(text, TransferPaths.StationDir))
					{
						try
						{
							DeleteStationEntry(text);
						}
						catch (Exception ex2)
						{
							TransferLog.Write("Clear entry failed: " + text, ex2);
							failures.Add(Path.GetFileName(text) + ": " + ex2.Message);
						}
					}
				}
			});
		}
		catch (Exception ex)
		{
			TransferLog.Write("Clear station failed", ex);
			failures.Add(ex.Message);
		}
		finally
		{
			fileOperationBusy = false;
			if (!base.IsDisposed && !base.Disposing)
			{
				clearButton.Enabled = true;
				RefreshFiles();
				if (failures.Count != 0)
				{
					MessageBox.Show(this, string.Join(Environment.NewLine, failures), "部分文件未移入恢复区", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
				}
			}
		}
	}

	internal static bool IsStationEntry(string path)
	{
		return StationFileOperations.IsStationEntry(path, TransferPaths.StationDir);
	}

	internal static void DeleteStationEntry(string path)
	{
		StationFileOperations.MoveToRecovery(path, TransferPaths.StationDir);
	}

	private static Image LoadImage(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				using (Image original = Image.FromFile(path))
				{
					return new Bitmap(original);
				}
			}
		}
		catch (Exception error)
		{
			TransferLog.Write("External asset load failed: " + path, error);
		}
		using Stream stream = typeof(WinFormsTransferStationForm).Assembly.GetManifestResourceStream("FileTransferStation.assets." + Path.GetFileName(path));
		if (stream != null)
		{
			using (Image original2 = Image.FromStream(stream))
			{
				return new Bitmap(original2);
			}
		}
		TransferLog.Write("Missing asset: " + path, null);
		return SystemIcons.Application.ToBitmap();
	}

	private static Image LoadCroppedImage(string path)
	{
		Image image = LoadImage(path);
		Bitmap bitmap = new Bitmap(image);
		image.Dispose();
		Rectangle srcRect = FindOpaqueBounds(bitmap, 12);
		if (srcRect.Width <= 0 || srcRect.Height <= 0)
		{
			return bitmap;
		}
		Bitmap bitmap2 = new Bitmap(srcRect.Width, srcRect.Height, PixelFormat.Format32bppArgb);
		using (Graphics graphics = Graphics.FromImage(bitmap2))
		{
			graphics.Clear(Color.Transparent);
			graphics.DrawImage(bitmap, new Rectangle(0, 0, srcRect.Width, srcRect.Height), srcRect, GraphicsUnit.Pixel);
		}
		bitmap.Dispose();
		return bitmap2;
	}

	private static Rectangle FindOpaqueBounds(Bitmap bitmap, byte alphaThreshold)
	{
		int num = bitmap.Width;
		int num2 = bitmap.Height;
		int num3 = -1;
		int num4 = -1;
		for (int i = 0; i < bitmap.Height; i++)
		{
			for (int j = 0; j < bitmap.Width; j++)
			{
				if (bitmap.GetPixel(j, i).A > alphaThreshold)
				{
					if (j < num)
					{
						num = j;
					}
					if (j > num3)
					{
						num3 = j;
					}
					if (i < num2)
					{
						num2 = i;
					}
					if (i > num4)
					{
						num4 = i;
					}
				}
			}
		}
		if (num3 < num || num4 < num2)
		{
			return Rectangle.Empty;
		}
		return Rectangle.FromLTRB(num, num2, num3 + 1, num4 + 1);
	}

	private static string ResolveAssetRoot()
	{
		string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
		string[] array = new string[3]
		{
			Path.Combine(baseDirectory, "assets"),
			Path.Combine(Directory.GetParent(baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName ?? baseDirectory, "assets"),
			baseDirectory
		};
		foreach (string text in array)
		{
			if (File.Exists(Path.Combine(text, "crest-ui.png")) || File.Exists(Path.Combine(text, "crest.png")))
			{
				return text;
			}
		}
		return baseDirectory;
	}

	private static bool IsStationPathOrSame(string path)
	{
		try
		{
			string text = Path.GetFullPath(TransferPaths.StationDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			string text2 = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			return text2.Equals(text, StringComparison.OrdinalIgnoreCase) || text2.StartsWith(text + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	private void RenderEdgeVisualCore(bool fast = false)
	{
		if (edgeVisual.IsDisposed || base.IsDisposed || !base.IsHandleCreated)
		{
			return;
		}
		if (!base.Visible)
		{
			if (edgeVisual.Visible)
			{
				edgeVisual.Hide();
			}
			return;
		}
		if (recentFolders != null && !recentFolders.IsDisposed && recentFolders.Visible)
		{
			edgeVisual.Hide();
			return;
		}
		edgeVisual.SetVisual(base.Left, base.Top, base.Width, base.Height, expanded, GetCrestRect(expanded), fast || zooming || resizing);
		if (!edgeVisual.Visible)
		{
			edgeVisual.Show(this);
		}
	}
}
