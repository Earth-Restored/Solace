namespace Solace.Mobile.Android.Services;

public sealed record AvailableUpdateInfo(
    string TagName,
    string Version,
    string ApkAssetName,
    string ApkDownloadUrl,
    long? ApkSizeBytes,
    string? ChecksumAssetName,
    string? ChecksumDownloadUrl,
    string? ReleaseUrl);
