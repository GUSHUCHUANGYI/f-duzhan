using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal sealed class TransferStationWindow : Window
{
	private const double CollapsedSize = 130.0;

	private const double ExpandedWidth = 180.0;

	private const double MinExpandedHeight = 220.0;

	private const double MaxExpandedHeight = 560.0;

	private readonly Border rootBorder;

	private readonly Grid rootGrid;

	private readonly Image crestImage;

	private readonly ScrollViewer fileScroll;

	private readonly StackPanel filePanel;

	private readonly TextBlock emptyText;

	private readonly DispatcherTimer refreshTimer;

	private readonly FileSystemWatcher watcher;

	private readonly string assetRoot;

	private bool expanded;

	private bool resizing;

	private bool draggingWindow;

	private Point dragStart;

	private Point mouseDownScreen;

	private bool mouseMoved;

	private bool mouseDownOnMask;

	private double resizeStartHeight;

	private double expandedHeight = 330.0;

	private nint hwnd;

	public TransferStationWindow()
	{
		Directory.CreateDirectory(TransferPaths.StationDir);
		Directory.CreateDirectory(TransferPaths.AppDataDir);
		assetRoot = ResolveAssetRoot();
		base.Width = 130.0;
		base.Height = 130.0;
		base.WindowStyle = WindowStyle.None;
		base.AllowsTransparency = true;
		base.Background = Brushes.Transparent;
		base.ResizeMode = ResizeMode.NoResize;
		base.Topmost = true;
		base.ShowInTaskbar = false;
		base.Left = Math.Max(SystemParameters.WorkArea.Left + 20.0, SystemParameters.WorkArea.Right - 130.0 - 64.0);
		base.Top = Math.Max(SystemParameters.WorkArea.Top + 20.0, SystemParameters.WorkArea.Top + 220.0);
		base.AllowDrop = true;
		base.UseLayoutRounding = true;
		base.SnapsToDevicePixels = true;
		rootGrid = new Grid();
		rootBorder = new Border
		{
			Background = new SolidColorBrush(Color.FromRgb(0, 0, 0)),
			BorderBrush = new SolidColorBrush(Color.FromRgb(52, byte.MaxValue, 24)),
			BorderThickness = new Thickness(3.0),
			CornerRadius = new CornerRadius(18.0),
			Child = rootGrid
		};
		base.Content = rootBorder;
		crestImage = new Image
		{
			Source = LoadBitmap(File.Exists(Path.Combine(assetRoot, "crest-ui.png")) ? Path.Combine(assetRoot, "crest-ui.png") : Path.Combine(assetRoot, "crest.png")),
			Stretch = Stretch.Uniform,
			Width = 104.0,
			Height = 88.0,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			IsHitTestVisible = true,
			Cursor = Cursors.Hand
		};
		rootGrid.Children.Add(crestImage);
		crestImage.MouseLeftButtonDown += WindowMouseLeftButtonDown;
		crestImage.MouseMove += WindowMouseMove;
		crestImage.MouseLeftButtonUp += WindowMouseLeftButtonUp;
		filePanel = new StackPanel
		{
			Orientation = Orientation.Vertical
		};
		fileScroll = new ScrollViewer
		{
			Content = filePanel,
			Margin = new Thickness(12.0, 118.0, 12.0, 42.0),
			VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			Visibility = Visibility.Collapsed
		};
		rootGrid.Children.Add(fileScroll);
		emptyText = new TextBlock
		{
			Text = "拖入文件",
			Foreground = new SolidColorBrush(Color.FromRgb(52, byte.MaxValue, 24)),
			FontSize = 16.0,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Top,
			Margin = new Thickness(0.0, 132.0, 0.0, 0.0),
			Visibility = Visibility.Collapsed,
			IsHitTestVisible = false
		};
		rootGrid.Children.Add(emptyText);
		ThumbGrip grip = new ThumbGrip();
		grip.HorizontalAlignment = HorizontalAlignment.Stretch;
		grip.VerticalAlignment = VerticalAlignment.Bottom;
		grip.Height = 34.0;
		grip.Visibility = Visibility.Collapsed;
		rootGrid.Children.Add(grip);
		refreshTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(160.0)
		};
		refreshTimer.Tick += delegate
		{
			refreshTimer.Stop();
			RefreshFiles();
		};
		watcher = new FileSystemWatcher(TransferPaths.StationDir);
		watcher.IncludeSubdirectories = false;
		watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite;
		watcher.Created += WatcherChanged;
		watcher.Deleted += WatcherChanged;
		watcher.Renamed += WatcherChanged;
		watcher.Changed += WatcherChanged;
		watcher.EnableRaisingEvents = true;
		base.MouseLeftButtonDown += WindowMouseLeftButtonDown;
		base.MouseMove += WindowMouseMove;
		base.MouseLeftButtonUp += WindowMouseLeftButtonUp;
		base.MouseRightButtonUp += delegate
		{
			Hide();
		};
		base.Drop += WindowDrop;
		base.DragOver += WindowDragOver;
		base.KeyDown += WindowKeyDown;
		grip.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
		{
			if (expanded)
			{
				resizing = true;
				dragStart = PointToScreen(e.GetPosition(this));
				resizeStartHeight = base.Height;
				grip.CaptureMouse();
				e.Handled = true;
			}
		};
		grip.MouseMove += delegate(object sender, MouseEventArgs e)
		{
			if (resizing)
			{
				double num = PointToScreen(e.GetPosition(this)).Y - dragStart.Y;
				double num2 = Math.Max(220.0, Math.Min(560.0, resizeStartHeight + num));
				if (!(Math.Abs(num2 - expandedHeight) < 2.0))
				{
					expandedHeight = num2;
					base.Height = expandedHeight;
					e.Handled = true;
				}
			}
		};
		grip.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
		{
			resizing = false;
			grip.ReleaseMouseCapture();
			e.Handled = true;
		};
		base.Loaded += delegate
		{
			hwnd = new WindowInteropHelper(this).Handle;
			ToggleExpanded(show: false);
			PlaceCollapsedDefault();
			RefreshFiles();
		};
	}

	private void PlaceCollapsedDefault()
	{
		base.Left = Math.Max(SystemParameters.WorkArea.Left + 20.0, SystemParameters.WorkArea.Right - 130.0 - 64.0);
		base.Top = Math.Max(SystemParameters.WorkArea.Top + 20.0, SystemParameters.WorkArea.Top + 220.0);
		KeepOnScreen();
	}

	public void SummonMask()
	{
		if (!base.IsVisible)
		{
			Show();
		}
		if (base.WindowState == WindowState.Minimized)
		{
			base.WindowState = WindowState.Normal;
		}
		ToggleExpanded(show: false);
		base.Topmost = false;
		base.Topmost = true;
		Activate();
	}

	private void WindowMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		Point position = e.GetPosition(this);
		mouseDownOnMask = !expanded || position.Y <= 126.0;
		if (mouseDownOnMask)
		{
			draggingWindow = true;
			mouseMoved = false;
			mouseDownScreen = PointToScreen(position);
			dragStart = mouseDownScreen;
			CaptureMouse();
			e.Handled = true;
		}
	}

	private void WindowMouseMove(object sender, MouseEventArgs e)
	{
		if (!draggingWindow)
		{
			return;
		}
		Point point = PointToScreen(e.GetPosition(this));
		double num = point.X - dragStart.X;
		double num2 = point.Y - dragStart.Y;
		if (Math.Abs(num) > 2.0 || Math.Abs(num2) > 2.0)
		{
			if (Math.Abs(point.X - mouseDownScreen.X) > 6.0 || Math.Abs(point.Y - mouseDownScreen.Y) > 6.0)
			{
				mouseMoved = true;
			}
			base.Left += num;
			base.Top += num2;
			KeepOnScreen();
			dragStart = point;
		}
	}

	private void WindowMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		if (draggingWindow)
		{
			draggingWindow = false;
			ReleaseMouseCapture();
			if (!mouseMoved && mouseDownOnMask)
			{
				ToggleExpanded();
			}
			e.Handled = true;
		}
	}

	private void WindowKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Escape)
		{
			ToggleExpanded(show: false);
			e.Handled = true;
		}
	}

	private void WindowDragOver(object sender, DragEventArgs e)
	{
		e.Effects = (e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None);
		e.Handled = true;
	}

	private void WindowDrop(object sender, DragEventArgs e)
	{
		try
		{
			if (!e.Data.GetDataPresent(DataFormats.FileDrop))
			{
				return;
			}
			string[] array = (string[])e.Data.GetData(DataFormats.FileDrop);
			if (array != null)
			{
				string[] array2 = array;
				foreach (string path in array2)
				{
					ImportPath(path);
				}
				RefreshFiles();
			}
		}
		catch (Exception error)
		{
			TransferLog.Write("Drop failed", error);
		}
	}

	private void ImportPath(string path)
	{
		if (!string.IsNullOrWhiteSpace(path))
		{
			if (Directory.Exists(path))
			{
				string target = UniquePath(Path.Combine(TransferPaths.StationDir, Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))));
				CopyDirectory(path, target);
			}
			else if (File.Exists(path))
			{
				string destFileName = UniquePath(Path.Combine(TransferPaths.StationDir, Path.GetFileName(path)));
				File.Copy(path, destFileName, overwrite: false);
			}
		}
	}

	private static void CopyDirectory(string source, string target)
	{
		Directory.CreateDirectory(target);
		string[] files = Directory.GetFiles(source);
		foreach (string text in files)
		{
			File.Copy(text, UniquePath(Path.Combine(target, Path.GetFileName(text))), overwrite: false);
		}
		files = Directory.GetDirectories(source);
		foreach (string text2 in files)
		{
			CopyDirectory(text2, UniquePath(Path.Combine(target, Path.GetFileName(text2))));
		}
	}

	private static string UniquePath(string path)
	{
		if (!File.Exists(path) && !Directory.Exists(path))
		{
			return path;
		}
		string directoryName = Path.GetDirectoryName(path);
		string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(path);
		string extension = Path.GetExtension(path);
		for (int i = 1; i < 10000; i++)
		{
			string text = Path.Combine(directoryName, fileNameWithoutExtension + "-" + i + extension);
			if (!File.Exists(text) && !Directory.Exists(text))
			{
				return text;
			}
		}
		throw new IOException("Cannot create unique file name: " + path);
	}

	private void ToggleExpanded()
	{
		ToggleExpanded(!expanded);
	}

	private void ToggleExpanded(bool show)
	{
		expanded = show;
		if (expanded)
		{
			base.Width = 180.0;
			base.Height = expandedHeight;
			rootBorder.Background = new SolidColorBrush(Color.FromRgb(0, 0, 0));
			rootBorder.BorderThickness = new Thickness(4.0);
			rootBorder.CornerRadius = new CornerRadius(28.0);
			rootBorder.Effect = new DropShadowEffect
			{
				Color = Color.FromRgb(52, byte.MaxValue, 24),
				BlurRadius = 18.0,
				ShadowDepth = 0.0,
				Opacity = 0.35
			};
			crestImage.Width = 104.0;
			crestImage.Height = 88.0;
			crestImage.HorizontalAlignment = HorizontalAlignment.Center;
			crestImage.VerticalAlignment = VerticalAlignment.Top;
			crestImage.Margin = new Thickness(0.0, 20.0, 0.0, 0.0);
			fileScroll.Visibility = Visibility.Visible;
			emptyText.Visibility = ((filePanel.Children.Count != 0) ? Visibility.Collapsed : Visibility.Visible);
			((ThumbGrip)rootGrid.Children[rootGrid.Children.Count - 1]).Visibility = Visibility.Visible;
			RefreshFiles();
			KeepOnScreen();
		}
		else
		{
			base.Width = 130.0;
			base.Height = 130.0;
			rootBorder.Background = new SolidColorBrush(Color.FromRgb(0, 0, 0));
			rootBorder.BorderThickness = new Thickness(3.0);
			rootBorder.CornerRadius = new CornerRadius(18.0);
			rootBorder.Effect = null;
			crestImage.Width = 104.0;
			crestImage.Height = 88.0;
			crestImage.HorizontalAlignment = HorizontalAlignment.Center;
			crestImage.VerticalAlignment = VerticalAlignment.Center;
			crestImage.Margin = new Thickness(0.0);
			fileScroll.Visibility = Visibility.Collapsed;
			emptyText.Visibility = Visibility.Collapsed;
			((ThumbGrip)rootGrid.Children[rootGrid.Children.Count - 1]).Visibility = Visibility.Collapsed;
			KeepOnScreen();
		}
	}

	private void KeepOnScreen()
	{
		if (base.Left + base.Width > SystemParameters.WorkArea.Right)
		{
			base.Left = SystemParameters.WorkArea.Right - base.Width - 8.0;
		}
		if (base.Top + base.Height > SystemParameters.WorkArea.Bottom)
		{
			base.Top = SystemParameters.WorkArea.Bottom - base.Height - 8.0;
		}
		if (base.Left < SystemParameters.WorkArea.Left)
		{
			base.Left = SystemParameters.WorkArea.Left + 8.0;
		}
		if (base.Top < SystemParameters.WorkArea.Top)
		{
			base.Top = SystemParameters.WorkArea.Top + 8.0;
		}
	}

	private void RefreshFiles()
	{
		try
		{
			Directory.CreateDirectory(TransferPaths.StationDir);
			filePanel.Children.Clear();
			string[] fileSystemEntries = Directory.GetFileSystemEntries(TransferPaths.StationDir);
			Array.Sort(fileSystemEntries, delegate(string a, string b)
			{
				DateTime value = (Directory.Exists(a) ? Directory.GetLastWriteTime(a) : File.GetLastWriteTime(a));
				return (Directory.Exists(b) ? Directory.GetLastWriteTime(b) : File.GetLastWriteTime(b)).CompareTo(value);
			});
			int num = Math.Min(fileSystemEntries.Length, 80);
			for (int num2 = 0; num2 < num; num2++)
			{
				filePanel.Children.Add(new FileTile(fileSystemEntries[num2]));
			}
			emptyText.Visibility = ((!expanded || num != 0) ? Visibility.Collapsed : Visibility.Visible);
		}
		catch (Exception error)
		{
			TransferLog.Write("Refresh failed", error);
		}
	}

	private void WatcherChanged(object sender, FileSystemEventArgs e)
	{
		base.Dispatcher.BeginInvoke((Action)delegate
		{
			refreshTimer.Stop();
			refreshTimer.Start();
		});
	}

	private BitmapImage LoadBitmap(string path)
	{
		try
		{
			if (!File.Exists(path))
			{
				return null;
			}
			BitmapImage bitmapImage = new BitmapImage();
			bitmapImage.BeginInit();
			bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
			bitmapImage.UriSource = new Uri(path);
			bitmapImage.EndInit();
			bitmapImage.Freeze();
			return bitmapImage;
		}
		catch
		{
			return null;
		}
	}

	private static string ResolveAssetRoot()
	{
		string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
		string[] array = new string[4]
		{
			Path.Combine(baseDirectory, "assets"),
			Path.Combine(baseDirectory, "..", "assets"),
			Path.Combine(baseDirectory, "..", "client", "assets"),
			Path.Combine(baseDirectory, "..", "ai-illustrator-element-edit-plugin", "client", "assets")
		};
		for (int i = 0; i < array.Length; i++)
		{
			string fullPath = Path.GetFullPath(array[i]);
			if (File.Exists(Path.Combine(fullPath, "crest.png")))
			{
				return fullPath;
			}
		}
		return baseDirectory;
	}

	[DllImport("user32.dll")]
	private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

	[DllImport("user32.dll")]
	private static extern int GetSystemMetrics(int nIndex);
}
