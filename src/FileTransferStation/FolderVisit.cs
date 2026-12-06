using System;

internal sealed class FolderVisit
{
	public string Path { get; set; }

	public double Score { get; set; }

	public DateTime LastUsedUtc { get; set; }
}
