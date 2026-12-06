using System.Collections.Generic;

internal static class FolderHistoryRetention
{
	internal const int MaximumRecords = 12;

	internal static List<FolderVisit> Compact(string file)
	{
		return FolderHistoryStorage.Trim(file);
	}
}
