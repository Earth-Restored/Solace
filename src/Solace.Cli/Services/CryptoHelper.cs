using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Solace.Cli.Services;

internal static class CryptoHelper
{
    private const string AlphanumericChars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
    private const string UpperChars = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string LowerChars = "abcdefghijkmnopqrstuvwxyz";
    private const string DigitChars = "23456789";
    private const string SpecialChars = "!@%^&*_-+=";
    private const string AllPasswordChars = UpperChars + LowerChars + DigitChars + SpecialChars;

    public static string GenerateAlphanumericPassword(int length = 24)
        => RandomNumberGenerator.GetString(AlphanumericChars, length);

    public static string GenerateIdentityPassword(int length = 20)
    {
        var chars = new char[Math.Max(length, 8)];
        chars[0] = RandomNumberGenerator.GetString(UpperChars, 1)[0];
        chars[1] = RandomNumberGenerator.GetString(LowerChars, 1)[0];
        chars[2] = RandomNumberGenerator.GetString(DigitChars, 1)[0];
        chars[3] = RandomNumberGenerator.GetString(SpecialChars, 1)[0];

        var rest = RandomNumberGenerator.GetString(AllPasswordChars, chars.Length - 4);
        rest.CopyTo(chars.AsSpan(4));

        RandomNumberGenerator.Shuffle(chars.AsSpan());
        return new string(chars);
    }

    public static string? ValidateIdentityPassword(string password)
    {
        if (password.Length < 6)
        {
            return "Password must be at least 6 characters long.";
        }

        if (!password.Any(char.IsUpper))
        {
            return "Password must contain at least one uppercase letter (A-Z).";
        }

        if (!password.Any(char.IsLower))
        {
            return "Password must contain at least one lowercase letter (a-z).";
        }

        if (!password.Any(char.IsDigit))
        {
            return "Password must contain at least one digit (0-9).";
        }

        if (password.All(char.IsLetterOrDigit))
        {
            return "Password must contain at least one non-alphanumeric character (e.g. !@#$%).";
        }

        return null;
    }

    public static string GenerateRandomHex(int bytes = 32)
    {
        Span<byte> span = stackalloc byte[bytes];
        RandomNumberGenerator.Fill(span);
        return Convert.ToHexStringLower(span);
    }

    public static void GenerateSelfSignedCert(string subject, string path, string password)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={subject}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var now = TimeProvider.System.GetUtcNow();
        using var cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(5));
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, password));
    }

    public static List<string> DetectLanIPv4Addresses()
    {
        var preferred = new List<string>();
        var fallback = new List<string>();

        try
        {
            foreach (var @interface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (@interface.OperationalStatus is not OperationalStatus.Up ||
                    @interface.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                var nameLower = @interface.Name.ToLowerInvariant();
                var descriptionLower = @interface.Description.ToLowerInvariant();
                if (nameLower.StartsWith("docker", StringComparison.Ordinal) ||
                    nameLower.StartsWith("br-", StringComparison.Ordinal) ||
                    nameLower.StartsWith("veth", StringComparison.Ordinal) ||
                    descriptionLower.Contains("virtual", StringComparison.Ordinal) ||
                    descriptionLower.Contains("wsl", StringComparison.Ordinal))
                {
                    continue;
                }

                var props = @interface.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(gateway =>
                    gateway.Address.AddressFamily is AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(gateway.Address));

                foreach (var unicastAddress in props.UnicastAddresses)
                {
                    if (unicastAddress.Address.AddressFamily is not AddressFamily.InterNetwork || IPAddress.IsLoopback(unicastAddress.Address))
                    {
                        continue;
                    }

                    var ipString = unicastAddress.Address.ToString();
                    if (ipString.StartsWith("169.254.", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (hasGateway)
                    {
                        preferred.Add(ipString);
                    }
                    else
                    {
                        fallback.Add(ipString);
                    }
                }
            }
        }
        catch
        {
        }

        preferred.AddRange(fallback);
        return [.. preferred.Distinct(StringComparer.Ordinal)];
    }
}
