using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

internal sealed class FileTile : Border
{
	private readonly string path;

	private readonly DispatcherTimer holdTimer;

	private Point downPoint;

	private bool isDown;

	private bool longPressDone;

	public FileTile(string path)
	{
		this.path = path;
		base.Width = 78.0;
		base.Height = 92.0;
		base.Margin = new Thickness(0.0, 0.0, 10.0, 0.0);
		base.CornerRadius = new CornerRadius(12.0);
		base.Background = new SolidColorBrush(Color.FromRgb(9, 9, 9));
		base.BorderBrush = new SolidColorBrush(Color.FromRgb(47, 178, 20));
		base.BorderThickness = new Thickness(1.0);
		base.ToolTip = path;
		Grid grid = new Grid
		{
			RowDefinitions = 
			{
				new RowDefinition
				{
					Height = new GridLength(58.0)
				},
				new RowDefinition
				{
					Height = new GridLength(1.0, GridUnitType.Star)
				}
			}
		};
		Image element = new Image
		{
			Source = ThumbnailProvider.GetThumbnail(path),
			Stretch = Stretch.Uniform,
			Margin = new Thickness(7.0),
			SnapsToDevicePixels = true
		};
		Grid.SetRow(element, 0);
		grid.Children.Add(element);
		TextBlock element2 = new TextBlock
		{
			Text = Path.GetFileName(path),
			Foreground = new SolidColorBrush(Color.FromRgb(52, byte.MaxValue, 24)),
			FontSize = 10.0,
			TextTrimming = TextTrimming.CharacterEllipsis,
			TextAlignment = TextAlignment.Center,
			Margin = new Thickness(4.0, 0.0, 4.0, 4.0)
		};
		Grid.SetRow(element2, 1);
		grid.Children.Add(element2);
		Child = grid;
		holdTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(700.0)
		};
		DispatcherTimer dispatcherTimer = holdTimer;
		EventHandler value = delegate
		{
			holdTimer.Stop();
			if (isDown)
			{
				longPressDone = true;
				CopyFileToClipboard();
				Flash();
			}
		};
		dispatcherTimer.Tick += value;
		base.MouseLeftButtonDown += TileMouseLeftButtonDown;
		base.MouseMove += TileMouseMove;
		base.MouseLeftButtonUp += TileMouseLeftButtonUp;
		base.MouseRightButtonUp += TileMouseRightButtonUp;
		base.LostMouseCapture += delegate
		{
			holdTimer.Stop();
			isDown = false;
		};
		base.Unloaded += delegate
		{
			holdTimer.Stop();
			isDown = false;
		};
	}

	private void TileMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (e.ClickCount == 2)
		{
			holdTimer.Stop();
			isDown = false;
			ReleaseMouseCapture();
			OpenFile();
			e.Handled = true;
		}
		else
		{
			isDown = true;
			longPressDone = false;
			downPoint = e.GetPosition(this);
			CaptureMouse();
			holdTimer.Stop();
			holdTimer.Start();
			e.Handled = true;
		}
	}

	private void TileMouseMove(object sender, MouseEventArgs e)
	{
		if (isDown && !longPressDone)
		{
			Point position = e.GetPosition(this);
			if (!(Math.Abs(position.X - downPoint.X) < 6.0) || !(Math.Abs(position.Y - downPoint.Y) < 6.0))
			{
				holdTimer.Stop();
				isDown = false;
				ReleaseMouseCapture();
				StartFileDrag();
			}
		}
	}

	private void TileMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		holdTimer.Stop();
		isDown = false;
		ReleaseMouseCapture();
		e.Handled = true;
	}

	private void TileMouseRightButtonUp(object sender, MouseButtonEventArgs e)
	{
		ContextMenu contextMenu = new ContextMenu();
		MenuItem menuItem = new MenuItem
		{
			Header = "打开"
		};
		menuItem.Click += delegate
		{
			OpenFile();
		};
		MenuItem menuItem2 = new MenuItem
		{
			Header = "复制到剪贴板"
		};
		menuItem2.Click += delegate
		{
			CopyFileToClipboard();
		};
		MenuItem menuItem3 = new MenuItem
		{
			Header = "在文件夹中显示"
		};
		menuItem3.Click += delegate
		{
			RevealFile();
		};
		MenuItem menuItem4 = new MenuItem
		{
			Header = "移到恢复区"
		};
		menuItem4.Click += delegate
		{
			RecycleFile();
		};
		contextMenu.Items.Add(menuItem);
		contextMenu.Items.Add(menuItem2);
		contextMenu.Items.Add(menuItem3);
		contextMenu.Items.Add(new Separator());
		contextMenu.Items.Add(menuItem4);
		base.ContextMenu = contextMenu;
		contextMenu.IsOpen = true;
		e.Handled = true;
	}

	private void StartFileDrag()
	{
		try
		{
			if (File.Exists(path) || Directory.Exists(path))
			{
				DataObject dataObject = new DataObject();
				StringCollection stringCollection = new StringCollection();
				stringCollection.Add(path);
				dataObject.SetFileDropList(stringCollection);
				DragDrop.DoDragDrop(this, dataObject, DragDropEffects.Copy);
			}
		}
		catch (Exception error)
		{
			TransferLog.Write("Drag failed", error);
		}
	}

	private void CopyFileToClipboard()
	{
		try
		{
			if (File.Exists(path) || Directory.Exists(path))
			{
				Clipboard.SetFileDropList(new StringCollection { path });
				TransferLog.Write("Copied file to clipboard: " + path, null);
			}
		}
		catch (Exception error)
		{
			TransferLog.Write("Clipboard copy failed", error);
		}
	}

	private void OpenFile()
	{
		try
		{
			if (File.Exists(path) || Directory.Exists(path))
			{
				Process.Start(new ProcessStartInfo(path)
				{
					UseShellExecute = true
				});
			}
		}
		catch (Exception error)
		{
			TransferLog.Write("Open failed", error);
			RevealFile();
		}
	}

	private void RevealFile()
	{
		try
		{
			if (File.Exists(path))
			{
				Process.Start("explorer.exe", "/select,\"" + path + "\"");
			}
			else if (Directory.Exists(path))
			{
				Process.Start(new ProcessStartInfo(path)
				{
					UseShellExecute = true
				});
			}
		}
		catch (Exception error)
		{
			TransferLog.Write("Reveal failed", error);
		}
	}

	private async void RecycleFile()
	{
		try
		{
			await Task.Run(delegate
			{
				WinFormsTransferStationForm.DeleteStationEntry(path);
			});
		}
		catch (Exception ex)
		{
			TransferLog.Write("Station delete failed", ex);
			MessageBox.Show(ex.Message, "未移入恢复区", MessageBoxButton.OK, MessageBoxImage.Exclamation);
		}
	}

	private void Flash()
	{
		base.Effect = new DropShadowEffect
		{
			Color = Color.FromRgb(52, byte.MaxValue, 24),
			BlurRadius = 24.0,
			ShadowDepth = 0.0,
			Opacity = 0.9
		};
		DispatcherTimer timer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(450.0)
		};
		timer.Tick += delegate
		{
			timer.Stop();
			base.Effect = null;
		};
		timer.Start();
	}
}
