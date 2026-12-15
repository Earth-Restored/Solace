namespace Solace.Mobile.Android.Services;

public sealed record UpdateDownloadProgress(
    string Stage,
    long BytesDownloaded,
    long? TotalBytes)
{
    public double? Percent => TotalBytes is > 0
        ? double.Clamp((double)BytesDownloaded / TotalBytes.Value * 100.0, 0.0, 100.0)
        : null;
}
