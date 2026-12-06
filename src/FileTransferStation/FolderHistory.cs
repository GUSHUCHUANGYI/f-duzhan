using System;
using System.Collections.Generic;
using System.IO;
using FileTransferStation.RecentResizeSupport;

internal sealed class FolderHistory
{
	private readonly string file;

	private readonly List<FolderVisit> visits;

	private readonly List<FolderHistoryStorage.VisitEvent> pending = new List<FolderHistoryStorage.VisitEvent>();

	internal bool HasRecords => visits.Count != 0;

	internal FolderHistory(string directory)
		: this(directory, strictRead: false)
	{
	}

	private FolderHistory(string directory, bool strictRead)
	{
		Directory.CreateDirectory(directory);
		file = Path.Combine(directory, "recent-folders.json");
		visits = Read(file, strictRead);
	}

	private static List<FolderVisit> Read(string path, bool strictRead = false)
	{
		return FolderHistoryStorage.Read(path);
	}

	internal void Record(string path, DateTime now, bool seed = false)
	{
		try
		{
			path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
		}
		catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException)
		{
			return;
		}
		if (IsLocalDirectory(path))
		{
			pending.Add(new FolderHistoryStorage.VisitEvent
			{
				Path = path,
				Now = now,
				Seed = seed
			});
			SavePending();
		}
	}

	private static void Apply(List<FolderVisit> records, string path, DateTime now, bool seed, double weight = 1.0)
	{
		DurableHistorySupport.ApplyRecords(records, path, now, seed, weight);
	}

	private static double Score(FolderVisit v, DateTime now)
	{
		return v.Score * Math.Exp((0.0 - Math.Max(0.0, (now - v.LastUsedUtc).TotalDays)) / 7.0);
	}

	private static bool IsLocalDirectory(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || path.StartsWith("\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path))
		{
			return false;
		}
		try
		{
			return new DriveInfo(Path.GetPathRoot(path)).DriveType != DriveType.Network && Directory.Exists(path);
		}
		catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return false;
		}
	}

	private IReadOnlyList<FolderVisit> Top(DateTime now, int count)
	{
		return DurableHistorySupport.TopRecords(visits, now, count);
	}

	internal IReadOnlyList<FolderVisit> TopFour(DateTime now)
	{
		return Top(now, 4);
	}

	internal IReadOnlyList<FolderVisit> TopTwelve(DateTime now)
	{
		return Top(now, 12);
	}

	internal static IReadOnlyList<FolderVisit> LoadTopFour(string directory)
	{
		return new FolderHistory(directory).TopFour(DateTime.UtcNow);
	}

	internal static IReadOnlyList<FolderVisit> LoadTopTwelve(string directory)
	{
		return new FolderHistory(directory, strictRead: true).TopTwelve(DateTime.UtcNow);
	}

	internal void FlushPending()
	{
		SavePending();
	}

	internal static void TrimStored(string directory)
	{
		FolderHistoryRetention.Compact(Path.Combine(directory, "recent-folders.json"));
	}

	internal void TrimStored()
	{
		SavePending();
		if (pending.Count == 0)
		{
			List<FolderVisit> collection = FolderHistoryRetention.Compact(file);
			visits.Clear();
			visits.AddRange(collection);
		}
	}

	private void SavePending()
	{
		if (pending.Count != 0)
		{
			List<FolderVisit> list = FolderHistoryStorage.Save(file, visits, pending);
			if (list != visits)
			{
				visits.Clear();
				visits.AddRange(list);
			}
		}
	}
}
