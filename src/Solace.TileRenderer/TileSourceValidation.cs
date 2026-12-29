using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;

namespace Solace.TileRenderer;

internal static partial class TileSourceValidation
{
    public static bool TryValidateTileJsonUrl(string? url, out Uri? uri, out string? error)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            error = "TileJsonUrl must not be empty.";
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(parsed.Host))
        {
            error = "TileJsonUrl must be an absolute HTTP or HTTPS URL.";
            return false;
        }

        uri = parsed;
        error = null;
        return true;
    }

    public static bool TryValidateTileTemplateUrl(string? tileSourceUrl, Uri tileJsonUri, out CompositeFormat? tileUrlFormat, out string? error)
    {
        tileUrlFormat = null;
        if (string.IsNullOrWhiteSpace(tileSourceUrl))
        {
            error = "Tile URL must not be empty.";
            return false;
        }

        var schemeSep = tileSourceUrl.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep <= 0)
        {
            error = "Tile URL must include an absolute scheme.";
            return false;
        }

        var authorityStart = schemeSep + 3;
        var authorityEnd = tileSourceUrl.IndexOfAny(['/', '?', '#'], authorityStart);
        var authoritySpan = authorityEnd >= 0
            ? tileSourceUrl.AsSpan(0, authorityEnd)
            : tileSourceUrl.AsSpan();

        if (authoritySpan.Contains('{') || authoritySpan.Contains('}'))
        {
            error = "Tile URL must not contain template placeholders in the scheme or host.";
            return false;
        }

        var formatString = tileSourceUrl
            .Replace("{z}", "{0}", StringComparison.Ordinal)
            .Replace("{x}", "{1}", StringComparison.Ordinal)
            .Replace("{y}", "{2}", StringComparison.Ordinal);

        CompositeFormat parsedFormat;
        try
        {
            parsedFormat = CompositeFormat.Parse(formatString);
        }
        catch (FormatException)
        {
            error = "Tile URL contains an invalid format template.";
            return false;
        }

        if (parsedFormat.MinimumArgumentCount > 3)
        {
            error = "Tile URL references unsupported format placeholders.";
            return false;
        }

        var sampleUrl = string.Format(CultureInfo.InvariantCulture, parsedFormat, 0, 0, 0);
        if (!Uri.TryCreate(sampleUrl, UriKind.Absolute, out var tileUri)
            || (tileUri.Scheme != Uri.UriSchemeHttp && tileUri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(tileUri.Host))
        {
            error = "Tile URL must resolve to an absolute HTTP or HTTPS URL.";
            return false;
        }

        var sameHost = string.Equals(tileUri.Host, tileJsonUri.Host, StringComparison.OrdinalIgnoreCase);

        if (tileJsonUri.Scheme == Uri.UriSchemeHttps && tileUri.Scheme != Uri.UriSchemeHttps && !sameHost)
        {
            error = "Tile URL cannot downgrade from HTTPS to HTTP on a different host.";
            return false;
        }

        if (!sameHost && IsRestrictedHost(tileUri.Host))
        {
            error = $"Tile URL host '{tileUri.Host}' is not allowed.";
            return false;
        }

        tileUrlFormat = parsedFormat;
        error = null;
        return true;
    }

    public static bool IsRestrictedHost(string host)
    {
        var normalized = host.Trim().Trim('[', ']').TrimEnd('.');
        if (string.IsNullOrEmpty(normalized))
        {
            return true;
        }

        if (normalized.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(normalized, out var ip))
        {
            return IsPrivateOrReservedIp(ip);
        }

        return false;
    }

    public static bool IsPrivateOrReservedIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip)
            || ip.Equals(IPAddress.Any)
            || ip.Equals(IPAddress.IPv6Any)
            || ip.Equals(IPAddress.Broadcast)
            || ip.Equals(IPAddress.None))
        {
            return true;
        }

        if (ip.AddressFamily is AddressFamily.InterNetwork)
        {
            Span<byte> ipBytes = stackalloc byte[4];
            if (!ip.TryWriteBytes(ipBytes, out _))
            {
                return true;
            }

            return (ipBytes[0], ipBytes[1]) switch
            {
                (0, _) => true, // 0.0.0.0/8
                (10, _) => true, // 10.0.0.0/8
                (100, >= 64 and <= 127) => true, // 100.64.0.0/10 (CGNAT)
                (127, _) => true, // 127.0.0.0/8
                (169, 254) => true, // 169.254.0.0/16 (link-local / metadata)
                (172, >= 16 and <= 31) => true, // 172.16.0.0/12
                (192, 168) => true, // 192.168.0.0/16
                ( >= 224, _) => true, // multicast and reserved
                _ => false
            };
        }

        if (ip.AddressFamily is AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6Teredo)
            {
                return true;
            }

            Span<byte> ipBytes = stackalloc byte[16];
            if (!ip.TryWriteBytes(ipBytes, out _))
            {
                return true;
            }

            // Unique local addresses fc00::/7
            return (ipBytes[0] & 0xFE) is 0xFC;
        }

        return true;
    }

    public static string RedactConnectionString(string connectionString)
    {
        if (string.IsNullOrEmpty(connectionString))
        {
            return connectionString;
        }

        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            if (!string.IsNullOrEmpty(builder.Password))
            {
                builder.Password = "***";
            }

            if (!string.IsNullOrEmpty(builder.Passfile))
            {
                builder.Passfile = "***";
            }

            return builder.ConnectionString;
        }
        catch (ArgumentException)
        {
        }
        catch (FormatException)
        {
        }

        var redacted = UriPasswordRegex().Replace(connectionString, "${prefix}***@");
        redacted = KeyValuePasswordRegex().Replace(redacted, "${prefix}***");
        return redacted;
    }

    [GeneratedRegex(@"(?<prefix>[a-zA-Z][a-zA-Z0-9+.\-]*://[^/@:\s]+:)[^/@\s]+@", RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UriPasswordRegex();

    [GeneratedRegex(@"(?<prefix>(?:^|;)\s*(?:Password|Pwd|Passfile|SSL\s*Password)\s*=\s*)(?:""[^""]*""|'[^']*'|[^;]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex KeyValuePasswordRegex();
}
