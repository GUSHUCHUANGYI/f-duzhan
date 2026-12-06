using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

internal static class FolderHistoryStorage
{
	internal sealed class VisitEvent
	{
		public int Version { get; set; } = 1;

		public string Id { get; set; } = Guid.NewGuid().ToString("N");

		public string Path { get; set; }

		public DateTime Now { get; set; }

		public bool Seed { get; set; }

		public double Weight { get; set; } = 1.0;
	}

	private sealed class Snapshot
	{
		public int Version { get; set; } = 2;

		public long Generation { get; set; }

		public List<FolderVisit> Records { get; set; } = new List<FolderVisit>();

		public List<string> AppliedEventIds { get; set; } = new List<string>();

		public DateTime LastCleanupUtc { get; set; }
	}

	internal const int MaximumRecords = 12;

	private const int MaximumCandidates = 256;

	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNameCaseInsensitive = true
	};

	private static long lastJournalError;

	internal static List<FolderVisit> Read(string file)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(file));
		using (AcquireLock(file + ".lock"))
		{
			bool repair;
			Snapshot snapshot = LoadBest(file, out repair);
			List<FolderVisit> list = Copy(snapshot.Records);
			Replay(list, snapshot, ReadJournals(file));
			return list;
		}
	}

	internal static List<FolderVisit> Save(string file, List<FolderVisit> cached, List<VisitEvent> pending)
	{
		if (pending.Count == 0)
		{
			return cached;
		}
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			string text = file + ".pending";
			Directory.CreateDirectory(text);
			foreach (VisitEvent item in pending)
			{
				string path = Path.Combine(text, item.Id + ".json");
				if (File.Exists(path))
				{
					VisitEvent visitEvent = JsonSerializer.Deserialize<VisitEvent>(ReadShared(path, 1048576L), JsonOptions);
					if (visitEvent == null || visitEvent.Id != item.Id || visitEvent.Path != item.Path || visitEvent.Now != item.Now || visitEvent.Seed != item.Seed || visitEvent.Weight != item.Weight)
					{
						throw new InvalidDataException("最近文件夹待写记录不一致，已保留。");
					}
				}
				else
				{
					WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(item));
				}
			}
			using (AcquireLock(file + ".lock"))
			{
				bool repair;
				Snapshot snapshot = LoadBest(file, out repair);
				List<FolderVisit> records = Copy(snapshot.Records);
				MergeCached(records, cached);
				List<VisitEvent> journals = ReadJournals(file);
				Replay(records, snapshot, journals);
				List<FolderVisit> list = Rank(records, DateTime.UtcNow, 256);
				Commit(file, snapshot, list, journals, cleanup: false);
				pending.Clear();
				return list;
			}
		}
		catch (Exception error) when (IsStorageError(error))
		{
			TransferLog.Write("Folder history save deferred; durable journal retained", error);
			return cached;
		}
	}

	internal static List<FolderVisit> Trim(string file)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(file));
		using (AcquireLock(file + ".lock"))
		{
			bool repair;
			Snapshot snapshot = LoadBest(file, out repair);
			List<FolderVisit> list = Copy(snapshot.Records);
			List<VisitEvent> list2 = ReadJournals(file);
			Replay(list, snapshot, list2);
			List<FolderVisit> list3 = Rank(list, DateTime.UtcNow, 12);
			bool flag = DateTime.UtcNow - snapshot.LastCleanupUtc >= TimeSpan.FromDays(2);
			if (repair || flag || list2.Count != 0 || list.Count != list3.Count)
			{
				Commit(file, snapshot, list3, list2, flag);
			}
			return list3;
		}
	}

	internal static List<FolderVisit> Rank(IEnumerable<FolderVisit> records, DateTime now, int count)
	{
		return (from v in records
			orderby Score(v, now) descending, v.LastUsedUtc descending
			select v).ThenBy<FolderVisit, string>((FolderVisit v) => v.Path, StringComparer.OrdinalIgnoreCase).Take(count).ToList();
	}

	private static double Score(FolderVisit visit, DateTime now)
	{
		return visit.Score * Math.Exp((0.0 - Math.Max(0.0, (now - visit.LastUsedUtc).TotalDays)) / 7.0);
	}

	private static void MergeCached(List<FolderVisit> records, IEnumerable<FolderVisit> cached)
	{
		foreach (FolderVisit visit in cached)
		{
			FolderVisit folderVisit = records.Find((FolderVisit v) => string.Equals(v.Path, visit.Path, StringComparison.OrdinalIgnoreCase));
			if (folderVisit == null)
			{
				records.Add(new FolderVisit
				{
					Path = visit.Path,
					Score = visit.Score,
					LastUsedUtc = visit.LastUsedUtc
				});
			}
			else
			{
				DateTime dateTime = ((folderVisit.LastUsedUtc > visit.LastUsedUtc) ? folderVisit.LastUsedUtc : visit.LastUsedUtc);
				folderVisit.Score = Math.Max(Score(folderVisit, dateTime), Score(visit, dateTime));
				folderVisit.LastUsedUtc = dateTime;
			}
		}
	}

	private static void Replay(List<FolderVisit> records, Snapshot snapshot, List<VisitEvent> journals)
	{
		HashSet<string> hashSet = new HashSet<string>(snapshot.AppliedEventIds, StringComparer.Ordinal);
		foreach (VisitEvent visit in journals.OrderBy((VisitEvent v) => v.Now).ThenBy<VisitEvent, string>((VisitEvent v) => v.Id, StringComparer.Ordinal))
		{
			if (!hashSet.Add(visit.Id))
			{
				continue;
			}
			FolderVisit folderVisit = records.Find((FolderVisit v) => string.Equals(v.Path, visit.Path, StringComparison.OrdinalIgnoreCase));
			if (!visit.Seed || folderVisit == null)
			{
				if (folderVisit == null)
				{
					folderVisit = new FolderVisit
					{
						Path = visit.Path
					};
					records.Add(folderVisit);
				}
				DateTime dateTime = ((folderVisit.LastUsedUtc > visit.Now) ? folderVisit.LastUsedUtc : visit.Now);
				folderVisit.Score = Score(folderVisit, dateTime) + visit.Weight * Math.Exp((0.0 - Math.Max(0.0, (dateTime - visit.Now).TotalDays)) / 7.0);
				folderVisit.LastUsedUtc = dateTime;
			}
		}
	}

	private static Snapshot LoadBest(string file, out bool repair)
	{
		Snapshot snapshot = null;
		Snapshot snapshot2 = null;
		int num = 0;
		bool flag = false;
		Exception innerException = null;
		string[] array = new string[3]
		{
			file,
			file + ".bak",
			file + ".previous"
		};
		foreach (string text in array)
		{
			if (!File.Exists(text))
			{
				continue;
			}
			flag = true;
			try
			{
				byte[] array2 = ReadShared(text, 67108864L);
				using JsonDocument jsonDocument = JsonDocument.Parse((ReadOnlyMemory<byte>)array2, default(JsonDocumentOptions));
				bool num2 = jsonDocument.RootElement.ValueKind == JsonValueKind.Array;
				if (!num2 && (jsonDocument.RootElement.ValueKind != JsonValueKind.Object || !jsonDocument.RootElement.EnumerateObject().Any((JsonProperty p) => string.Equals(p.Name, "Records", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Array)))
				{
					throw new InvalidDataException("最近文件夹快照缺少记录列表。");
				}
				Snapshot snapshot3 = (num2 ? new Snapshot
				{
					Records = JsonSerializer.Deserialize<List<FolderVisit>>(array2, JsonOptions)
				} : JsonSerializer.Deserialize<Snapshot>(array2, JsonOptions));
				if (snapshot3 == null || snapshot3.Version != 2 || snapshot3.Generation < 0 || snapshot3.Records == null || snapshot3.AppliedEventIds == null)
				{
					throw new InvalidDataException("最近文件夹快照格式无效。");
				}
				List<FolderVisit> records = new List<FolderVisit>();
				foreach (FolderVisit record in snapshot3.Records)
				{
					if (record == null || !ValidPath(record.Path) || !double.IsFinite(record.Score) || record.Score < 0.0)
					{
						throw new InvalidDataException("最近文件夹快照包含无效记录。");
					}
					record.Path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(record.Path));
					record.LastUsedUtc = Utc(record.LastUsedUtc);
				}
				MergeCached(records, snapshot3.Records);
				snapshot3.Records = records;
				snapshot3.AppliedEventIds = snapshot3.AppliedEventIds.Where((string id) => Guid.TryParseExact(id, "N", out var _)).Distinct<string>(StringComparer.Ordinal).ToList();
				snapshot3.LastCleanupUtc = Utc(snapshot3.LastCleanupUtc);
				num++;
				if (text == file)
				{
					snapshot2 = snapshot3;
				}
				if (snapshot == null || snapshot3.Generation > snapshot.Generation)
				{
					snapshot = snapshot3;
				}
			}
			catch (Exception ex) when (IsStorageError(ex))
			{
				innerException = ex;
			}
		}
		if (snapshot == null && flag)
		{
			throw new InvalidDataException("最近文件夹主记录和恢复副本均不可读，已保留原文件。", innerException);
		}
		repair = flag && (snapshot2 == null || snapshot2 != snapshot || num != 3 || snapshot.Records.Count > 12);
		return snapshot ?? new Snapshot();
	}

	private static List<VisitEvent> ReadJournals(string file)
	{
		string path = file + ".pending";
		List<VisitEvent> list = new List<VisitEvent>();
		if (!Directory.Exists(path))
		{
			return list;
		}
		foreach (string item in Directory.EnumerateFiles(path, "*.json"))
		{
			try
			{
				VisitEvent visitEvent = JsonSerializer.Deserialize<VisitEvent>(ReadShared(item, 1048576L), JsonOptions);
				if (visitEvent == null || visitEvent.Version != 1 || !Guid.TryParseExact(visitEvent.Id, "N", out var _) || Path.GetFileNameWithoutExtension(item) != visitEvent.Id || !ValidPath(visitEvent.Path) || !double.IsFinite(visitEvent.Weight) || visitEvent.Weight < 0.0)
				{
					throw new InvalidDataException("最近文件夹待写记录格式无效。");
				}
				visitEvent.Path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(visitEvent.Path));
				visitEvent.Now = Utc(visitEvent.Now);
				list.Add(visitEvent);
			}
			catch (FileNotFoundException)
			{
			}
			catch (Exception error) when (IsStorageError(error))
			{
				long tickCount = Environment.TickCount64;
				if (tickCount - Interlocked.Read(in lastJournalError) > 60000)
				{
					Interlocked.Exchange(ref lastJournalError, tickCount);
					TransferLog.Write("Folder history journal is unreadable and was preserved", error);
				}
			}
		}
		return list;
	}

	private static void Commit(string file, Snapshot old, List<FolderVisit> records, List<VisitEvent> journals, bool cleanup)
	{
		Snapshot value = new Snapshot
		{
			Generation = checked(old.Generation + 1),
			Records = Rank(records, DateTime.UtcNow, 12),
			AppliedEventIds = old.AppliedEventIds.Concat(journals.Select((VisitEvent v) => v.Id)).Distinct<string>(StringComparer.Ordinal).TakeLast(4096)
				.ToList(),
			LastCleanupUtc = (cleanup ? DateTime.UtcNow : old.LastCleanupUtc)
		};
		WriteAtomic(bytes: JsonSerializer.SerializeToUtf8Bytes(new Snapshot
		{
			Generation = old.Generation,
			Records = Rank(old.Records, DateTime.UtcNow, 12),
			AppliedEventIds = old.AppliedEventIds,
			LastCleanupUtc = old.LastCleanupUtc
		}), path: file + ".previous");
		byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value);
		WriteAtomic(file, bytes);
		WriteAtomic(file + ".bak", bytes);
		foreach (VisitEvent journal in journals)
		{
			try
			{
				File.Delete(Path.Combine(file + ".pending", journal.Id + ".json"));
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
		}
	}

	private static byte[] ReadShared(string path, long maximum)
	{
		using FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
		if (fileStream.Length > maximum)
		{
			throw new InvalidDataException("最近文件夹记录超出安全大小。");
		}
		using MemoryStream memoryStream = new MemoryStream();
		fileStream.CopyTo(memoryStream);
		return memoryStream.ToArray();
	}

	private static void WriteAtomic(string path, byte[] bytes)
	{
		string text = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try
		{
			using (FileStream fileStream = new FileStream(text, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
			{
				fileStream.Write(bytes);
				fileStream.Flush(flushToDisk: true);
			}
			File.Move(text, path, overwrite: true);
		}
		finally
		{
			if (File.Exists(text))
			{
				File.Delete(text);
			}
		}
	}

	private static FileStream AcquireLock(string path)
	{
		int num = 0;
		while (true)
		{
			try
			{
				return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
			}
			catch (IOException) when (num < 50)
			{
				Thread.Sleep(20);
			}
			num++;
		}
	}

	private static List<FolderVisit> Copy(IEnumerable<FolderVisit> records)
	{
		return records.Select((FolderVisit v) => new FolderVisit
		{
			Path = v.Path,
			Score = v.Score,
			LastUsedUtc = v.LastUsedUtc
		}).ToList();
	}

	private static DateTime Utc(DateTime value)
	{
		if (value.Kind != DateTimeKind.Unspecified)
		{
			return value.ToUniversalTime();
		}
		return DateTime.SpecifyKind(value, DateTimeKind.Utc);
	}

	private static bool ValidPath(string path)
	{
		if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
		{
			return !path.StartsWith("\\\\", StringComparison.Ordinal);
		}
		return false;
	}

	private static bool IsStorageError(Exception error)
	{
		if (!(error is IOException) && !(error is UnauthorizedAccessException) && !(error is JsonException) && !(error is InvalidDataException) && !(error is ArgumentException))
		{
			return error is NotSupportedException;
		}
		return true;
	}
}
