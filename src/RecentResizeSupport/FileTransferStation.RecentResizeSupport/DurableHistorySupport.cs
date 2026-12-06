#define TRACE
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;

namespace FileTransferStation.RecentResizeSupport;

public static class DurableHistorySupport
{
	private sealed class PendingIds
	{
		internal readonly object Gate = new object();

		internal readonly List<string> Ids = new List<string>();
	}

	private sealed record VisitProperties(PropertyInfo Path, PropertyInfo Score, PropertyInfo LastUsedUtc);

	private sealed class Snapshot<T>
	{
		internal string? CandidatePath;

		internal byte[]? RawBytes;

		internal long Generation;

		internal List<T> Records = new List<T>();

		internal HashSet<string> AppliedEventIds = new HashSet<string>(StringComparer.Ordinal);
	}

	private sealed record SnapshotEnvelope<T>(int Version, long Generation, List<T> Records, List<string> AppliedEventIds);

	private sealed record JournalEvent
	{
		public int Version { get; init; } = 1;

		public string Id { get; init; } = "";

		public string Path { get; init; } = "";

		public DateTime Now { get; init; }

		public bool Seed { get; init; }

		public double Weight { get; init; } = 1.0;

		public string FilePath { get; init; } = "";
	}

	private const long MaxSnapshotBytes = 67108864L;

	private const long MaxJournalBytes = 1048576L;

	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNameCaseInsensitive = true
	};

	private static readonly ConditionalWeakTable<object, PendingIds> PendingJournalIds = new ConditionalWeakTable<object, PendingIds>();

	private static readonly ConcurrentDictionary<Type, VisitProperties> Properties = new ConcurrentDictionary<Type, VisitProperties>();

	public static List<T> ReadRecords<T>(string path, bool strictRead)
	{
		try
		{
			Snapshot<T> snapshot = LoadBestSnapshot<T>(path);
			List<T> list = CloneRecords(snapshot.Records);
			foreach (JournalEvent item in (from e in ReadJournals(path)
				where !snapshot.AppliedEventIds.Contains(e.Id)
				orderby e.Now
				select e).ThenBy<JournalEvent, string>((JournalEvent e) => e.Id, StringComparer.Ordinal))
			{
				Apply(list, item.Path, item.Now, item.Seed, item.Weight);
			}
			return list;
		}
		catch (Exception ex) when (!strictRead && IsStorageException(ex))
		{
			Log("Folder history read failed; preserving source files", ex);
			return new List<T>();
		}
	}

	public static void ApplyRecords<T>(List<T> records, string path, DateTime now, bool seed, double weight)
	{
		Apply(records, path, now, seed, weight);
	}

	public static IReadOnlyList<T> TopRecords<T>(IReadOnlyList<T> records, DateTime now, int count)
	{
		if (count <= 0 || records.Count == 0)
		{
			return Array.Empty<T>();
		}
		VisitProperties p = GetProperties(typeof(T));
		IOrderedEnumerable<T> orderedEnumerable = (from v in records
			orderby Score(v, p, now) descending, (DateTime)p.LastUsedUtc.GetValue(v) descending
			select v).ThenBy<T, string>((T v) => (string)p.Path.GetValue(v), StringComparer.OrdinalIgnoreCase);
		List<T> list = new List<T>(count);
		foreach (T item in orderedEnumerable)
		{
			if (IsLocalDirectory((string)p.Path.GetValue(item)))
			{
				list.Add(item);
				if (list.Count == count)
				{
					break;
				}
			}
		}
		return list.ToArray();
	}

	public static void Save<T>(string file, List<T> visits, List<(string, DateTime, bool, double)> pending)
	{
		if (pending.Count == 0)
		{
			return;
		}
		PendingIds value = PendingJournalIds.GetValue(pending, (object _) => new PendingIds());
		lock (value.Gate)
		{
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(file) ?? throw new IOException("History directory is unavailable."));
				Directory.CreateDirectory(file + ".pending");
				EnsurePendingJournal(file, pending, value);
				using (AcquireLock(file + ".lock"))
				{
					Snapshot<T> snapshot = LoadBestSnapshot<T>(file);
					List<JournalEvent> list = ReadJournals(file);
					List<T> list2 = CloneRecords(snapshot.Records);
					foreach (JournalEvent item in (from e in list
						where !snapshot.AppliedEventIds.Contains(e.Id)
						orderby e.Now
						select e).ThenBy<JournalEvent, string>((JournalEvent e) => e.Id, StringComparer.Ordinal))
					{
						Apply(list2, item.Path, item.Now, item.Seed, item.Weight);
					}
					HashSet<string> appliedEventIds = list.Select((JournalEvent e) => e.Id).ToHashSet<string>(StringComparer.Ordinal);
					Snapshot<T> next = new Snapshot<T>
					{
						Generation = checked(snapshot.Generation + 1),
						Records = list2,
						AppliedEventIds = appliedEventIds
					};
					CommitSnapshot(file, snapshot, next);
					foreach (JournalEvent item2 in list)
					{
						try
						{
							File.Delete(item2.FilePath);
						}
						catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
						{
							Log("Folder history journal cleanup deferred", ex);
						}
					}
					visits.Clear();
					visits.AddRange(list2);
					pending.Clear();
					value.Ids.Clear();
				}
			}
			catch (Exception ex2) when (IsStorageException(ex2))
			{
				Log("Folder history save deferred; durable journal retained", ex2);
			}
		}
	}

	private static void EnsurePendingJournal(string file, List<(string, DateTime, bool, double)> pending, PendingIds state)
	{
		while (state.Ids.Count < pending.Count)
		{
			state.Ids.Add(Guid.NewGuid().ToString("N"));
		}
		if (state.Ids.Count > pending.Count)
		{
			state.Ids.RemoveRange(pending.Count, state.Ids.Count - pending.Count);
		}
		string path = file + ".pending";
		for (int i = 0; i < pending.Count; i++)
		{
			(string, DateTime, bool, double) tuple = pending[i];
			string text = state.Ids[i];
			string path2 = Path.Combine(path, text + ".json");
			if (File.Exists(path2))
			{
				JournalEvent journalEvent = JsonSerializer.Deserialize<JournalEvent>(File.ReadAllBytes(path2), JsonOptions);
				if ((object)journalEvent == null || !string.Equals(journalEvent.Id, text, StringComparison.Ordinal) || !string.Equals(journalEvent.Path, tuple.Item1, StringComparison.OrdinalIgnoreCase) || journalEvent.Now != tuple.Item2 || journalEvent.Seed != tuple.Item3 || journalEvent.Weight != tuple.Item4)
				{
					throw new InvalidDataException("A pending folder history journal is unreadable; it was preserved for recovery.");
				}
			}
			else
			{
				JournalEvent value = new JournalEvent
				{
					Id = text,
					Path = tuple.Item1,
					Now = tuple.Item2,
					Seed = tuple.Item3,
					Weight = tuple.Item4
				};
				WriteNewDurable(path2, JsonSerializer.SerializeToUtf8Bytes(value));
			}
		}
	}

	private static void CommitSnapshot<T>(string file, Snapshot<T> old, Snapshot<T> next)
	{
		string path = file + ".bak";
		string path2 = file + ".previous";
		if (old.RawBytes != null)
		{
			WriteAtomic(path2, old.RawBytes);
		}
		if (old.CandidatePath != null && !string.Equals(old.CandidatePath, file, StringComparison.OrdinalIgnoreCase) && File.Exists(file))
		{
			string destFileName = file + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N");
			File.Move(file, destFileName);
		}
		byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new SnapshotEnvelope<T>(2, next.Generation, next.Records, next.AppliedEventIds.OrderBy<string, string>((string x) => x, StringComparer.Ordinal).ToList()));
		WriteAtomic(file, bytes);
		WriteAtomic(path, bytes);
	}

	private static void WriteAtomic(string path, byte[] bytes)
	{
		string text = path + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try
		{
			WriteNewDurable(text, bytes);
			if (File.Exists(path))
			{
				File.Replace(text, path, null, ignoreMetadataErrors: true);
			}
			else
			{
				File.Move(text, path);
			}
		}
		finally
		{
			try
			{
				if (File.Exists(text))
				{
					File.Delete(text);
				}
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				Log("Folder history temporary-file cleanup deferred", ex);
			}
		}
	}

	private static void WriteNewDurable(string path, byte[] bytes)
	{
		if (bytes.LongLength > 67108864)
		{
			throw new InvalidDataException("Folder history exceeds the safe size limit.");
		}
		using FileStream fileStream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
		fileStream.Write(bytes);
		fileStream.Flush(flushToDisk: true);
	}

	private static FileStream AcquireLock(string path)
	{
		IOException innerException = null;
		for (int i = 0; i < 20; i++)
		{
			try
			{
				return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
			}
			catch (IOException ex)
			{
				innerException = ex;
				Thread.Sleep(50);
			}
		}
		throw new IOException("Folder history is busy; retry will continue from its journal.", innerException);
	}

	private static Snapshot<T> LoadBestSnapshot<T>(string file)
	{
		string[] obj = new string[3]
		{
			file,
			file + ".bak",
			file + ".previous"
		};
		Snapshot<T> snapshot = null;
		bool flag = false;
		Exception innerException = null;
		string[] array = obj;
		foreach (string text in array)
		{
			if (!File.Exists(text))
			{
				continue;
			}
			flag = true;
			try
			{
				if (new FileInfo(text).Length > 67108864)
				{
					throw new InvalidDataException("Folder history exceeds the safe size limit.");
				}
				byte[] bytes = File.ReadAllBytes(text);
				Snapshot<T> snapshot2 = ParseSnapshot<T>(text, bytes);
				if (snapshot == null || snapshot2.Generation > snapshot.Generation)
				{
					snapshot = snapshot2;
				}
			}
			catch (Exception ex) when (IsStorageException(ex))
			{
				innerException = ex;
				Log("Folder history snapshot is unreadable; checking backup", ex);
			}
		}
		if (snapshot != null)
		{
			return snapshot;
		}
		if (flag)
		{
			throw new InvalidDataException("No valid folder history snapshot remains; existing files were preserved.", innerException);
		}
		return new Snapshot<T>
		{
			Generation = 0L,
			Records = new List<T>(),
			AppliedEventIds = new HashSet<string>(StringComparer.Ordinal)
		};
	}

	private static Snapshot<T> ParseSnapshot<T>(string path, byte[] bytes)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse((ReadOnlyMemory<byte>)bytes, default(JsonDocumentOptions));
		JsonElement rootElement = jsonDocument.RootElement;
		if (rootElement.ValueKind == JsonValueKind.Array)
		{
			List<T> records = JsonSerializer.Deserialize<List<T>>(bytes, JsonOptions) ?? throw new InvalidDataException("Legacy folder history is empty or invalid.");
			return new Snapshot<T>
			{
				CandidatePath = path,
				RawBytes = bytes,
				Generation = 0L,
				Records = ValidateRecords(records),
				AppliedEventIds = new HashSet<string>(StringComparer.Ordinal)
			};
		}
		if (rootElement.ValueKind != JsonValueKind.Object || !TryGetProperty(rootElement, "Records", out var value) || value.ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException("Folder history snapshot has an unsupported format.");
		}
		List<T> records2 = JsonSerializer.Deserialize<List<T>>(value.GetRawText(), JsonOptions) ?? throw new InvalidDataException("Folder history snapshot records are invalid.");
		JsonElement value2;
		long value3;
		long num = ((TryGetProperty(rootElement, "Generation", out value2) && value2.TryGetInt64(out value3)) ? value3 : 0);
		if (num < 0)
		{
			throw new InvalidDataException("Folder history generation is invalid.");
		}
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		if (TryGetProperty(rootElement, "AppliedEventIds", out var value4) && value4.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in value4.EnumerateArray())
			{
				if (item.ValueKind == JsonValueKind.String && Guid.TryParseExact(item.GetString(), "N", out var _))
				{
					hashSet.Add(item.GetString());
				}
			}
		}
		return new Snapshot<T>
		{
			CandidatePath = path,
			RawBytes = bytes,
			Generation = num,
			Records = ValidateRecords(records2),
			AppliedEventIds = hashSet
		};
	}

	private static List<T> ValidateRecords<T>(List<T> records)
	{
		VisitProperties p = GetProperties(typeof(T));
		return records.Where((T v) => v != null).Where(delegate(T v)
		{
			string text = p.Path.GetValue(v) as string;
			double num = Convert.ToDouble(p.Score.GetValue(v));
			return !string.IsNullOrWhiteSpace(text) && Path.IsPathFullyQualified(text) && double.IsFinite(num) && num >= 0.0;
		}).ToList();
	}

	private static List<JournalEvent> ReadJournals(string file)
	{
		string path = file + ".pending";
		if (!Directory.Exists(path))
		{
			return new List<JournalEvent>();
		}
		List<JournalEvent> list = new List<JournalEvent>();
		foreach (string item in Directory.EnumerateFiles(path, "*.json", SearchOption.TopDirectoryOnly))
		{
			try
			{
				if (new FileInfo(item).Length > 1048576)
				{
					throw new InvalidDataException("Folder history journal exceeds the safe size limit.");
				}
				JournalEvent journalEvent = JsonSerializer.Deserialize<JournalEvent>(File.ReadAllBytes(item), JsonOptions) ?? throw new InvalidDataException("Folder history journal is invalid.");
				string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(item);
				if (!Guid.TryParseExact(fileNameWithoutExtension, "N", out var _) || !string.Equals(fileNameWithoutExtension, journalEvent.Id, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(journalEvent.Path) || !Path.IsPathFullyQualified(journalEvent.Path) || !double.IsFinite(journalEvent.Weight) || journalEvent.Weight < 0.0)
				{
					throw new InvalidDataException("Folder history journal contains invalid values.");
				}
				list.Add(journalEvent with
				{
					FilePath = item
				});
			}
			catch (Exception ex) when (IsStorageException(ex))
			{
				Log("Folder history journal is unreadable and was preserved", ex);
			}
		}
		return list;
	}

	private static void Apply<T>(List<T> records, string path, DateTime now, bool seed, double weight)
	{
		VisitProperties p = GetProperties(typeof(T));
		T val = records.FirstOrDefault((T v) => string.Equals((string)p.Path.GetValue(v), path, StringComparison.OrdinalIgnoreCase));
		if (!seed || val == null)
		{
			if (val == null)
			{
				val = (T)(Activator.CreateInstance(typeof(T), nonPublic: true) ?? throw new InvalidDataException("Folder history record cannot be created."));
				p.Path.SetValue(val, path);
				records.Add(val);
			}
			DateTime dateTime = (DateTime)p.LastUsedUtc.GetValue(val);
			DateTime dateTime2 = ((now > dateTime) ? now : dateTime);
			double num = Score(val, p, dateTime2);
			double num2 = weight * Math.Exp((0.0 - Math.Max(0.0, (dateTime2 - now).TotalDays)) / 7.0);
			p.Score.SetValue(val, num + num2);
			p.LastUsedUtc.SetValue(val, dateTime2);
		}
	}

	private static double Score(object record, VisitProperties p, DateTime now)
	{
		double num = Convert.ToDouble(p.Score.GetValue(record));
		DateTime dateTime = (DateTime)p.LastUsedUtc.GetValue(record);
		return num * Math.Exp((0.0 - Math.Max(0.0, (now - dateTime).TotalDays)) / 7.0);
	}

	private static List<T> CloneRecords<T>(List<T> records)
	{
		return JsonSerializer.Deserialize<List<T>>(JsonSerializer.SerializeToUtf8Bytes(records), JsonOptions) ?? new List<T>();
	}

	private static VisitProperties GetProperties(Type type)
	{
		return Properties.GetOrAdd(type, (Type t) => new VisitProperties(t.GetProperty("Path", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidDataException("Folder history Path field is missing."), t.GetProperty("Score", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidDataException("Folder history Score field is missing."), t.GetProperty("LastUsedUtc", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidDataException("Folder history timestamp is missing.")));
	}

	private static bool IsLocalDirectory(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || path.StartsWith("\\\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path))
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

	private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
	{
		if (element.TryGetProperty(name, out value))
		{
			return true;
		}
		foreach (JsonProperty item in element.EnumerateObject())
		{
			if (string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
			{
				value = item.Value;
				return true;
			}
		}
		value = default(JsonElement);
		return false;
	}

	private static bool IsStorageException(Exception ex)
	{
		if (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException || ex is NotSupportedException || ex is ReflectionTypeLoadException)
		{
			return true;
		}
		return false;
	}

	private static void Log(string message, Exception ex)
	{
		Trace.TraceError("{0}: {1}", message, ex);
		try
		{
			((Assembly.GetEntryAssembly()?.GetType("TransferLog", throwOnError: false))?.GetMethod("Write", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new Type[2]
			{
				typeof(string),
				typeof(Exception)
			}, null))?.Invoke(null, new object[2] { message, ex });
		}
		catch
		{
		}
	}
}
