using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed class FileListPanel : Panel
{
	private const int TileHeight = 32;

	private const int TilePitch = 36;

	private const int OverscanRows = 4;

	private int scrollOffset;

	private int firstPooledIndex;

	private int interactionDeferralCount;

	private bool layoutPending;

	private bool rebindPending;

	private StationFileSnapshot[] pendingPaths;

	private StationFileSnapshot[] displayedPaths = Array.Empty<StationFileSnapshot>();

	private readonly List<WinFormsFileTile> tilePool = new List<WinFormsFileTile>();

	internal bool FileOperationActive
	{
		get
		{
			foreach (WinFormsFileTile item in tilePool)
			{
				if (item.FileOperationActive)
				{
					return true;
				}
			}
			return false;
		}
	}

	public FileListPanel()
	{
		AutoScroll = false;
		DoubleBuffered = true;
		base.TabStop = true;
		SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, value: true);
		base.MouseEnter += delegate
		{
			Focus();
		};
	}

	internal void BeginInteractiveChange()
	{
		interactionDeferralCount++;
	}

	internal void EndInteractiveChange()
	{
		if (interactionDeferralCount > 0)
		{
			interactionDeferralCount--;
		}
		if (interactionDeferralCount == 0)
		{
			ApplyPendingPaths();
		}
	}

	internal void SetSnapshot(StationFileSnapshot[] entries)
	{
		if (entries == null)
		{
			entries = Array.Empty<StationFileSnapshot>();
		}
		if (interactionDeferralCount > 0 || HasActiveInteraction())
		{
			pendingPaths = entries;
			return;
		}
		pendingPaths = null;
		if (!displayedPaths.SequenceEqual(entries))
		{
			displayedPaths = entries;
			ClampScroll();
			LayoutTiles(forceRebind: true);
		}
	}

	internal void ApplyPendingPaths()
	{
		if (interactionDeferralCount <= 0 && !base.IsDisposed && !base.Disposing && !HasActiveInteraction())
		{
			if (pendingPaths != null)
			{
				StationFileSnapshot[] snapshot = pendingPaths;
				pendingPaths = null;
				SetSnapshot(snapshot);
			}
			if (layoutPending && interactionDeferralCount == 0 && !HasActiveInteraction())
			{
				layoutPending = false;
				LayoutTiles();
			}
		}
	}

	private bool HasActiveInteraction()
	{
		foreach (WinFormsFileTile item in tilePool)
		{
			if (item.InteractionActive)
			{
				return true;
			}
		}
		return false;
	}

	public void RemoveTile(WinFormsFileTile tile)
	{
		if (tile == null || tile.Parent != this)
		{
			return;
		}
		string removedPath = tile.FilePath;
		int num = Array.FindIndex(displayedPaths, (StationFileSnapshot entry) => string.Equals(entry.Path, removedPath, StringComparison.OrdinalIgnoreCase));
		if (num < 0)
		{
			return;
		}
		List<StationFileSnapshot> list = new List<StationFileSnapshot>(displayedPaths.Length - 1);
		for (int num2 = 0; num2 < displayedPaths.Length; num2++)
		{
			if (num2 != num)
			{
				list.Add(displayedPaths[num2]);
			}
		}
		displayedPaths = list.ToArray();
		if (pendingPaths != null)
		{
			pendingPaths = pendingPaths.Where((StationFileSnapshot entry) => !string.Equals(entry.Path, removedPath, StringComparison.OrdinalIgnoreCase)).ToArray();
		}
		ClampScroll();
		LayoutTiles(forceRebind: true);
	}

	protected override void OnResize(EventArgs e)
	{
		base.OnResize(e);
		if (interactionDeferralCount > 0)
		{
			layoutPending = true;
			return;
		}
		ClampScroll();
		LayoutTiles();
	}

	protected override void OnMouseWheel(MouseEventArgs e)
	{
		base.OnMouseWheel(e);
		scrollOffset -= Math.Sign(e.Delta) * 36;
		ClampScroll();
		LayoutTiles();
	}

	private void ClampScroll()
	{
		int max = Math.Max(0, displayedPaths.Length * 36 - GapForLastTile() - base.ClientSize.Height);
		scrollOffset = Math.Clamp(scrollOffset, 0, max);
	}

	private static int GapForLastTile()
	{
		return 4;
	}

	private void LayoutTiles(bool forceRebind = false)
	{
		if (interactionDeferralCount > 0)
		{
			layoutPending = true;
			rebindPending |= forceRebind;
			return;
		}
		if (HasActiveInteraction())
		{
			layoutPending = true;
			rebindPending |= forceRebind;
			return;
		}
		layoutPending = false;
		forceRebind |= rebindPending;
		rebindPending = false;
		int num = displayedPaths.Length;
		if (num == 0)
		{
			DisposeAllTiles();
			Invalidate();
			return;
		}
		if (base.ClientSize.Height <= 0)
		{
			layoutPending = true;
			return;
		}
		int num2 = scrollOffset / 36;
		int num3 = Math.Min(num - 1, (scrollOffset + base.ClientSize.Height) / 36 + 1);
		int num4 = Math.Max(0, num2 - 4);
		int num5 = Math.Min(num, num3 + 4 + 1);
		int num6 = Math.Max(0, num5 - num4);
		if (tilePool.Count == 0)
		{
			firstPooledIndex = num4;
		}
		else if (num4 != firstPooledIndex)
		{
			int num7 = num4 - firstPooledIndex;
			if (!forceRebind && Math.Abs(num7) < tilePool.Count)
			{
				if (num7 > 0)
				{
					for (int i = 0; i < num7; i++)
					{
						WinFormsFileTile winFormsFileTile = tilePool[0];
						tilePool.RemoveAt(0);
						tilePool.Add(winFormsFileTile);
						firstPooledIndex++;
						int num8 = firstPooledIndex + tilePool.Count - 1;
						if (num8 < num)
						{
							winFormsFileTile.Bind(displayedPaths[num8]);
						}
					}
				}
				else
				{
					for (int num9 = 0; num9 > num7; num9--)
					{
						WinFormsFileTile winFormsFileTile2 = tilePool[tilePool.Count - 1];
						tilePool.RemoveAt(tilePool.Count - 1);
						tilePool.Insert(0, winFormsFileTile2);
						firstPooledIndex--;
						winFormsFileTile2.Bind(displayedPaths[firstPooledIndex]);
					}
				}
			}
			else
			{
				firstPooledIndex = num4;
				forceRebind = true;
			}
		}
		while (tilePool.Count > num6)
		{
			WinFormsFileTile winFormsFileTile3 = tilePool[tilePool.Count - 1];
			tilePool.RemoveAt(tilePool.Count - 1);
			base.Controls.Remove(winFormsFileTile3);
			winFormsFileTile3.Dispose();
		}
		while (tilePool.Count < num6)
		{
			int num10 = firstPooledIndex + tilePool.Count;
			WinFormsFileTile winFormsFileTile4 = new WinFormsFileTile(displayedPaths[num10].Path)
			{
				Visible = false
			};
			winFormsFileTile4.Bind(displayedPaths[num10]);
			tilePool.Add(winFormsFileTile4);
			base.Controls.Add(winFormsFileTile4);
		}
		for (int j = 0; j < tilePool.Count; j++)
		{
			int num11 = firstPooledIndex + j;
			WinFormsFileTile winFormsFileTile5 = tilePool[j];
			if (num11 >= num)
			{
				if (winFormsFileTile5.Visible)
				{
					winFormsFileTile5.Visible = false;
				}
				continue;
			}
			if (forceRebind)
			{
				winFormsFileTile5.Bind(displayedPaths[num11]);
			}
			int num12 = num11 * 36 - scrollOffset;
			Rectangle rectangle = new Rectangle(2, num12, Math.Max(80, base.ClientSize.Width - 4), 32);
			if (winFormsFileTile5.Bounds != rectangle)
			{
				winFormsFileTile5.Bounds = rectangle;
			}
			bool flag = num12 + 32 >= 0 && num12 <= base.ClientSize.Height;
			if (winFormsFileTile5.Visible != flag)
			{
				winFormsFileTile5.Visible = flag;
			}
		}
		Invalidate();
	}

	private void DisposeAllTiles()
	{
		foreach (WinFormsFileTile item in tilePool)
		{
			base.Controls.Remove(item);
			item.Dispose();
		}
		tilePool.Clear();
		firstPooledIndex = 0;
	}
}
