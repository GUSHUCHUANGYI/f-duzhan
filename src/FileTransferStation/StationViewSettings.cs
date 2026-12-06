using System;
using System.IO;
using System.Text.Json;

internal sealed class StationViewSettings
{
	private sealed class Saved
	{
		public int HomeSide { get; set; }

		public int SizeRevision { get; set; }
	}

	internal const int DefaultSide = 145;

	private const int CurrentSizeRevision = 1;

	internal const int MinimumSide = 65;

	internal const int MaximumSide = 780;

	private readonly string file;

	private int savedSide = 145;

	internal int HomeSide { get; private set; } = 145;

	internal StationViewSettings(string directory)
	{
		file = Path.Combine(directory, "view-size.json");
		bool flag = false;
		try
		{
			using FileStream fileStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			if (fileStream.Length > 4096)
			{
				throw new IOException("缩放设置超过允许大小。");
			}
			Saved saved = JsonSerializer.Deserialize<Saved>(fileStream);
			if (saved != null && saved.HomeSide >= 65 && saved.HomeSide <= 780)
			{
				flag = saved.SizeRevision == 0 && saved.HomeSide == 65;
				HomeSide = (flag ? 145 : saved.HomeSide);
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
		{
		}
		savedSide = (flag ? 65 : HomeSide);
		if (flag)
		{
			Save();
		}
	}

	internal void SetSide(int side)
	{
		HomeSide = Math.Clamp(side, 65, 780);
	}

	internal void Save()
	{
		if (HomeSide == savedSide)
		{
			return;
		}
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			string text = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
			File.WriteAllText(text, JsonSerializer.Serialize(new Saved
			{
				HomeSide = HomeSide,
				SizeRevision = 1
			}));
			File.Move(text, file, overwrite: true);
			savedSide = HomeSide;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			TransferLog.Write("View size save failed", ex);
		}
	}
}
