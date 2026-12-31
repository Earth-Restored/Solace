using System.IO.Hashing;
using System.Text.Json.Serialization;
using Solace.Db.Earth.Models;

namespace Solace.AuthServer.Features.XboxLive.Profile;

public static class ProfileUtils
{
    public const string DefaultPicturePath = "images/default_pfp.png";

    [JsonNamingPolicy(JsonKnownNamingPolicy.CamelCase)]
    public sealed record ProfileSettingsResponse(
        IEnumerable<ProfileUser> ProfileUsers
    );

    // Echo the id in the form the client used: Guid (Android) or numeric xuid (iOS)
    [JsonNamingPolicy(JsonKnownNamingPolicy.CamelCase)]
    public sealed record ProfileUser(
        string Id,
        string HostId,
        IEnumerable<ProfileSetting> Settings,
        bool IsSponsoredUser
    );

    [JsonNamingPolicy(JsonKnownNamingPolicy.CamelCase)]
    public sealed record ProfileSetting(
        string Id,
        string? Value
    );

    public static string ComputeSkinVersion(ReadOnlySpan<byte> skinImageData)
    {
        Span<byte> hash = stackalloc byte[8];
        _ = XxHash3.Hash(skinImageData, hash);
        return Convert.ToHexStringLower(hash);
    }

    public static string GetProfilePictureUrl(ProfileEF account, HttpRequest request)
    {
        var scheme = request.IsHttps ? "https://" : "http://";
        var host = request.Host.Value;

        if (account.SkinImageData is { Length: > 0 })
        {
            var version = ComputeSkinVersion(account.SkinImageData);
            return $"{scheme}{host}/xboxlive/profile/picture/{account.Id:D}?v={version}";
        }

        return $"{scheme}{host}/{DefaultPicturePath}?v=default";
    }

    public static IEnumerable<ProfileSetting> GetProfileFields(ProfileEF account, IEnumerable<string> fields, HttpRequest request)
    {
        var profile = GetProfile(account, request);

        return fields
            .Where(profile.ContainsKey)
            .Select(field => new ProfileSetting(field, profile[field]));
    }

    private static Dictionary<string, string?> GetProfile(ProfileEF account, HttpRequest request)
    {
        var pictureUrl = GetProfilePictureUrl(account, request);

        return new(StringComparer.Ordinal)
        {
            ["AppDisplayName"] = account.Username,
            ["AppDisplayPicRaw"] = pictureUrl,
            ["GameDisplayName"] = account.Username,
            ["GameDisplayPicRaw"] = pictureUrl,
            ["Gamertag"] = account.Username,
            ["Gamerscore"] = "100",
            ["FirstName"] = "",
            ["LastName"] = "",
            ["SpeechAccessibility"] = "",
        };
    }
}
