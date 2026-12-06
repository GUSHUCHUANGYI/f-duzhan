using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileTransferStation.RecentResizeSupport;

internal sealed class WinFormsFileTile : UserControl
{
	private string path;

	private readonly System.Windows.Forms.Timer holdTimer;

	private readonly System.Windows.Forms.Timer clickTimer;

	private readonly PictureBox thumbnailBox;

	private readonly StationTextLabel nameLabel;

	private readonly ContextMenuStrip fileMenu;

	private static readonly SemaphoreSlim ThumbnailSlots = new SemaphoreSlim(4);

	private CancellationTokenSource thumbnailCancellation = new CancellationTokenSource();

	private long boundLength = long.MinValue;

	private long boundModified = long.MinValue;

	private int thumbnailGeneration;

	private static readonly Font TileFont = CreateTileFont();

	private System.Drawing.Point downPoint;

	private System.Drawing.Point lastClickPoint;

	private int clickCount;

	private int lastClickTick;

	private bool down;

	private bool longDone;

	private bool draggingFile;

	private bool thumbnailRequested;

	private bool deleteBusy;

	private bool menuOpen;

	internal string FilePath => path;

	internal bool InteractionActive
	{
		get
		{
			if (!down && !draggingFile && !menuOpen)
			{
				return deleteBusy;
			}
			return true;
		}
	}

	internal bool FileOperationActive => deleteBusy;

	public WinFormsFileTile(string path)
	{
		this.path = path;
		base.Width = 154;
		base.Height = 32;
		base.Margin = new Padding(0);
		BackColor = System.Drawing.Color.Black;
		Cursor = Cursors.Hand;
		thumbnailBox = new PictureBox
		{
			Bounds = new Rectangle(4, 5, 22, 22),
			SizeMode = PictureBoxSizeMode.Zoom,
			Image = new Bitmap(22, 22),
			BackColor = System.Drawing.Color.Black
		};
		base.Controls.Add(thumbnailBox);
		nameLabel = new StationTextLabel
		{
			Text = Path.GetFileName(path),
			ForeColor = System.Drawing.Color.FromArgb(108, 255, 88),
			BackColor = System.Drawing.Color.Black,
			Bounds = new Rectangle(32, 2, Math.Max(80, base.Width - 36), 28),
			AutoEllipsis = false,
			Font = TileFont,
			TextAlign = ContentAlignment.MiddleLeft,
			UseCompatibleTextRendering = false,
			Anchor = (AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right)
		};
		base.Controls.Add(nameLabel);
		holdTimer = new System.Windows.Forms.Timer
		{
			Interval = 700
		};
		System.Windows.Forms.Timer timer = holdTimer;
		EventHandler value = delegate
		{
			holdTimer.Stop();
			if (down)
			{
				longDone = true;
				CopyToClipboard();
			}
		};
		timer.Tick += value;
		clickTimer = new System.Windows.Forms.Timer
		{
			Interval = 320
		};
		clickTimer.Tick += delegate
		{
			clickTimer.Stop();
			if (clickCount == 2)
			{
				OpenFile();
			}
			clickCount = 0;
		};
		base.MouseDown += TileMouseDown;
		base.MouseMove += TileMouseMove;
		base.MouseUp += TileMouseUp;
		foreach (Control control in base.Controls)
		{
			control.MouseDown += TileMouseDown;
			control.MouseMove += TileMouseMove;
			control.MouseUp += TileMouseUp;
		}
		base.MouseCaptureChanged += delegate
		{
			if (!base.Capture && down)
			{
				EndInteraction();
			}
		};
		base.HandleCreated += delegate
		{
			if (base.Visible)
			{
				LoadThumbnailAsync();
			}
		};
		base.VisibleChanged += delegate
		{
			if (base.Visible && base.IsHandleCreated)
			{
				LoadThumbnailAsync();
			}
		};
		StabilitySupport.AttachFileMenu(this, TileFont);
	}

	internal void Bind(StationFileSnapshot entry)
	{
		if (entry == null || InteractionActive)
		{
			return;
		}
		bool flag = !string.Equals(path, entry.Path, StringComparison.OrdinalIgnoreCase);
		bool flag2 = boundLength != entry.Length || boundModified != entry.Modified;
		if (flag || flag2)
		{
			path = entry.Path;
			boundLength = entry.Length;
			boundModified = entry.Modified;
			nameLabel.Text = Path.GetFileName(path);
			if (flag || flag2)
			{
				thumbnailGeneration++;
				thumbnailCancellation.Cancel();
				thumbnailCancellation.Dispose();
				thumbnailCancellation = new CancellationTokenSource();
				thumbnailRequested = false;
				Image? image = thumbnailBox.Image;
				thumbnailBox.Image = null;
				image?.Dispose();
			}
			if (base.Visible && base.IsHandleCreated)
			{
				LoadThumbnailAsync();
			}
			Invalidate();
		}
	}

	private void TileMouseDown(object sender, MouseEventArgs e)
	{
		if (e.Button == MouseButtons.Left)
		{
			down = true;
			longDone = false;
			downPoint = Control.MousePosition;
			base.Capture = true;
			holdTimer.Stop();
			holdTimer.Start();
		}
	}

	private void TileMouseMove(object sender, MouseEventArgs e)
	{
		if (!down || longDone)
		{
			return;
		}
		System.Drawing.Point mousePosition = Control.MousePosition;
		if (Math.Abs(mousePosition.X - downPoint.X) < 6 && Math.Abs(mousePosition.Y - downPoint.Y) < 6)
		{
			return;
		}
		holdTimer.Stop();
		down = false;
		System.Windows.Forms.DataObject dataObject = new System.Windows.Forms.DataObject();
		dataObject.SetData(System.Windows.Forms.DataFormats.FileDrop, new string[1] { path });
		clickTimer.Stop();
		clickCount = 0;
		base.Capture = false;
		draggingFile = true;
		try
		{
			DoDragDrop(dataObject, System.Windows.Forms.DragDropEffects.Copy);
		}
		catch (Exception error)
		{
			TransferLog.Write("Drag failed: " + path, error);
		}
		finally
		{
			draggingFile = false;
			(base.Parent as FileListPanel)?.ApplyPendingPaths();
		}
	}

	private void TileMouseUp(object sender, MouseEventArgs e)
	{
		holdTimer.Stop();
		bool num = down;
		down = false;
		base.Capture = false;
		if (num && !longDone)
		{
			System.Drawing.Point mousePosition = Control.MousePosition;
			if (Math.Abs(mousePosition.X - downPoint.X) <= 6 && Math.Abs(mousePosition.Y - downPoint.Y) <= 6)
			{
				RegisterClick(mousePosition);
			}
		}
		(base.Parent as FileListPanel)?.ApplyPendingPaths();
	}

	private void RegisterClick(System.Drawing.Point point)
	{
		int tickCount = Environment.TickCount;
		bool flag = clickCount > 0 && tickCount - lastClickTick <= 650 && Math.Abs(point.X - lastClickPoint.X) <= 10 && Math.Abs(point.Y - lastClickPoint.Y) <= 10;
		clickCount = ((!flag) ? 1 : (clickCount + 1));
		lastClickTick = tickCount;
		lastClickPoint = point;
		if (clickCount >= 4)
		{
			clickTimer.Stop();
			clickCount = 0;
			DeleteThisTile();
		}
		else if (clickCount == 2)
		{
			clickTimer.Stop();
			clickTimer.Start();
		}
		else
		{
			clickTimer.Stop();
		}
	}

	private async void DeleteThisTile()
	{
		if (deleteBusy || base.IsDisposed)
		{
			return;
		}
		deleteBusy = true;
		try
		{
			await Task.Run(delegate
			{
				WinFormsTransferStationForm.DeleteStationEntry(path);
			});
			if (!base.IsDisposed && base.Parent is FileListPanel fileListPanel)
			{
				fileListPanel.RemoveTile(this);
			}
		}
		catch (Exception ex)
		{
			TransferLog.Write("Delete station tile failed: " + path, ex);
			if (!base.IsDisposed)
			{
				System.Windows.Forms.MessageBox.Show(this, ex.Message, "未移入恢复区", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			}
		}
		finally
		{
			deleteBusy = false;
			if (!base.IsDisposed && !base.Disposing)
			{
				(base.Parent as FileListPanel)?.ApplyPendingPaths();
			}
		}
	}

	private void CopyToClipboard()
	{
		try
		{
			StringCollection stringCollection = new StringCollection();
			stringCollection.Add(path);
			if (!File.Exists(path) && !Directory.Exists(path))
			{
				throw new FileNotFoundException("文件已被移走或删除。", path);
			}
			System.Windows.Forms.DataObject dataObject = new System.Windows.Forms.DataObject();
			dataObject.SetFileDropList(stringCollection);
			System.Windows.Forms.Clipboard.SetDataObject(dataObject, copy: true, 5, 60);
		}
		catch (Exception ex)
		{
			TransferLog.Write("Clipboard copy failed", ex);
			if (!base.IsDisposed)
			{
				System.Windows.Forms.MessageBox.Show(this, ex.Message, "复制失败", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			}
		}
	}

	private void OpenFile()
	{
		try
		{
			Process.Start(new ProcessStartInfo(path)
			{
				UseShellExecute = true
			});
		}
		catch (Exception error)
		{
			TransferLog.Write("Open failed: " + path, error);
			RevealFile();
		}
	}

	private void RevealFile()
	{
		try
		{
			Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"")
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			TransferLog.Write("Reveal failed: " + path, ex);
			if (!base.IsDisposed)
			{
				System.Windows.Forms.MessageBox.Show(this, ex.Message, "无法显示文件", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			}
		}
	}

	private async void LoadThumbnailAsync()
	{
		if (thumbnailRequested || base.IsDisposed || base.Disposing || !base.Visible)
		{
			return;
		}
		thumbnailRequested = true;
		string requestedPath = path;
		int requestedGeneration = thumbnailGeneration;
		CancellationToken cancellationToken = thumbnailCancellation.Token;
		Image image = null;
		bool acquired = false;
		bool completed = false;
		try
		{
			await ThumbnailSlots.WaitAsync(cancellationToken);
			acquired = true;
			if (!base.IsDisposed && !base.Disposing && base.Visible)
			{
				image = await Task.Run(() => LoadThumb(requestedPath), cancellationToken);
				if (base.IsDisposed || base.Disposing || requestedGeneration != thumbnailGeneration || !string.Equals(path, requestedPath, StringComparison.OrdinalIgnoreCase) || !base.Visible)
				{
					image.Dispose();
					image = null;
					return;
				}
				Image? image2 = thumbnailBox.Image;
				thumbnailBox.Image = image;
				image = null;
				image2?.Dispose();
				completed = true;
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception error)
		{
			image?.Dispose();
			TransferLog.Write("Thumbnail failed: " + requestedPath, error);
		}
		finally
		{
			if (acquired)
			{
				ThumbnailSlots.Release();
			}
			if (!completed && requestedGeneration == thumbnailGeneration)
			{
				thumbnailRequested = false;
			}
		}
	}

	private void EndInteraction()
	{
		holdTimer.Stop();
		down = false;
		base.Capture = false;
		(base.Parent as FileListPanel)?.ApplyPendingPaths();
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			thumbnailCancellation.Cancel();
			thumbnailCancellation.Dispose();
			holdTimer?.Stop();
			holdTimer?.Dispose();
			clickTimer?.Stop();
			clickTimer?.Dispose();
			fileMenu?.Dispose();
			if (thumbnailBox != null)
			{
				Image? image = thumbnailBox.Image;
				thumbnailBox.Image = null;
				image?.Dispose();
			}
		}
		base.Dispose(disposing);
	}

	private static Image LoadThumb(string path)
	{
		try
		{
			if (ThumbnailProvider.GetThumbnail(path) is BitmapSource source)
			{
				FormatConvertedBitmap formatConvertedBitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0.0);
				Bitmap bitmap = new Bitmap(formatConvertedBitmap.PixelWidth, formatConvertedBitmap.PixelHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
				try
				{
					BitmapData bitmapData = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
					try
					{
						formatConvertedBitmap.CopyPixels(Int32Rect.Empty, bitmapData.Scan0, checked(bitmapData.Stride * bitmap.Height), bitmapData.Stride);
					}
					finally
					{
						bitmap.UnlockBits(bitmapData);
					}
					return bitmap;
				}
				catch
				{
					bitmap.Dispose();
					throw;
				}
			}
		}
		catch
		{
		}
		return new Bitmap(32, 32);
	}

	private static Font CreateTileFont()
	{
		return StationFont.Create(12f);
	}
}
