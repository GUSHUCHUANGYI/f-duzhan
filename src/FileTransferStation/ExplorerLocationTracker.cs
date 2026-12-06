using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class ExplorerLocationTracker
{
	private sealed class Snapshot
	{
		internal HashSet<string> Paths;

		internal long LastSeen;
	}

	private readonly Dictionary<ExplorerWindowKey, Snapshot> windows = new Dictionary<ExplorerWindowKey, Snapshot>();

	internal void Apply(IReadOnlyList<ExplorerFolderLocation> current, long now, Action<string> visit)
	{
		foreach (IGrouping<ExplorerWindowKey, ExplorerFolderLocation> item in current.GroupBy(delegate(ExplorerFolderLocation location)
		{
			ExplorerFolderLocation explorerFolderLocation = location;
			return explorerFolderLocation.Key;
		}))
		{
			HashSet<string> hashSet = new HashSet<string>(item.Where(delegate(ExplorerFolderLocation location)
			{
				ExplorerFolderLocation explorerFolderLocation = location;
				return !string.IsNullOrEmpty(explorerFolderLocation.Path);
			}).Select(delegate(ExplorerFolderLocation location)
			{
				ExplorerFolderLocation explorerFolderLocation = location;
				return explorerFolderLocation.Path;
			}), StringComparer.OrdinalIgnoreCase);
			windows.TryGetValue(item.Key, out var value);
			foreach (string item2 in hashSet)
			{
				if (value == null || !value.Paths.Contains(item2))
				{
					visit(item2);
				}
			}
			windows[item.Key] = new Snapshot
			{
				Paths = hashSet,
				LastSeen = now
			};
		}
		ExplorerWindowKey[] array = windows.Keys.Where((ExplorerWindowKey key2) => now - windows[key2].LastSeen > 5000).ToArray();
		foreach (ExplorerWindowKey key in array)
		{
			windows.Remove(key);
		}
	}
}
