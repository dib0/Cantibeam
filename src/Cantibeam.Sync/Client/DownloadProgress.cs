namespace Cantibeam.Sync.Client;

/// <summary>How far a download is: the bytes received so far, and the size of the file when the portal said it.</summary>
public readonly record struct DownloadProgress(long Received, long? Total);
