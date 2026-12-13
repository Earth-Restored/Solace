using System.Globalization;

namespace Solace.Cli.Models;

internal readonly record struct SemVer(int Major, int Minor, int Patch, string? Prerelease) : IComparable<SemVer>
{
    public bool IsCliCompatible => Major >= 1;

    public static bool TryParse(string? input, out SemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var span = input.AsSpan().Trim();
        if (span.Length > 0 && (span[0] is 'v' or 'V'))
        {
            span = span[1..];
        }

        var plusIndex = span.IndexOf('+');
        if (plusIndex >= 0)
        {
            var buildMeta = span[(plusIndex + 1)..];
            if (!ValidateDotSeparatedIdentifiers(buildMeta, forbidNumericLeadingZero: false))
            {
                return false;
            }

            span = span[..plusIndex];
        }

        string? prerelease = null;
        var dashIndex = span.IndexOf('-');
        if (dashIndex >= 0)
        {
            var preSpan = span[(dashIndex + 1)..];
            if (!ValidateDotSeparatedIdentifiers(preSpan, forbidNumericLeadingZero: true))
            {
                return false;
            }

            prerelease = preSpan.ToString();
            span = span[..dashIndex];
        }

        var firstDot = span.IndexOf('.');
        if (firstDot <= 0)
        {
            return false;
        }

        var rest = span[(firstDot + 1)..];
        var secondDot = rest.IndexOf('.');
        if (secondDot <= 0)
        {
            return false;
        }

        var majorSpan = span[..firstDot];
        var minorSpan = rest[..secondDot];
        var patchSpan = rest[(secondDot + 1)..];

        if (!TryParseNumericCore(majorSpan, out var major) ||
            !TryParseNumericCore(minorSpan, out var minor) ||
            !TryParseNumericCore(patchSpan, out var patch))
        {
            return false;
        }

        version = new SemVer(major, minor, patch, prerelease);
        return true;
    }

    public int CompareTo(SemVer other)
    {
        var comparison = Major.CompareTo(other.Major);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = Minor.CompareTo(other.Minor);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = Patch.CompareTo(other.Patch);
        if (comparison != 0)
        {
            return comparison;
        }

        if (Prerelease is null && other.Prerelease is null)
        {
            return 0;
        }

        if (Prerelease is null)
        {
            return 1;
        }

        if (other.Prerelease is null)
        {
            return -1;
        }

        var leftParts = Prerelease.Split('.');
        var rightParts = other.Prerelease.Split('.');
        var minLen = int.Min(leftParts.Length, rightParts.Length);

        for (var i = 0; i < minLen; i++)
        {
            var left = leftParts[i];
            var right = rightParts[i];
            var leftIsNumber = IsAllAsciiDigits(left);
            var rightIsNumber = IsAllAsciiDigits(right);

            if (leftIsNumber && rightIsNumber)
            {
                comparison = left.Length.CompareTo(right.Length);
                if (comparison == 0)
                {
                    comparison = string.CompareOrdinal(left, right);
                }
            }
            else if (leftIsNumber != rightIsNumber)
            {
                comparison = leftIsNumber ? -1 : 1;
            }
            else
            {
                comparison = string.CompareOrdinal(left, right);
            }

            if (comparison != 0)
            {
                return comparison;
            }
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    public static bool operator <(SemVer left, SemVer right)
        => left.CompareTo(right) < 0;

    public static bool operator <=(SemVer left, SemVer right)
        => left.CompareTo(right) <= 0;

    public static bool operator >(SemVer left, SemVer right)
        => left.CompareTo(right) > 0;

    public static bool operator >=(SemVer left, SemVer right)
        => left.CompareTo(right) >= 0;

    private static bool TryParseNumericCore(ReadOnlySpan<char> span, out int value)
    {
        value = 0;
        if (span.IsEmpty || !IsAllAsciiDigits(span))
        {
            return false;
        }

        if (span.Length > 1 && span[0] is '0')
        {
            return false;
        }

        return int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool ValidateDotSeparatedIdentifiers(ReadOnlySpan<char> span, bool forbidNumericLeadingZero)
    {
        if (span.IsEmpty)
        {
            return false;
        }

        var start = 0;
        while (start <= span.Length)
        {
            var dotOffset = span[start..].IndexOf('.');
            var segment = dotOffset < 0 ? span[start..] : span.Slice(start, dotOffset);

            if (segment.IsEmpty)
            {
                return false;
            }

            var allDigits = true;
            foreach (var @char in segment)
            {
                var isDigit = @char is >= '0' and <= '9';
                var isAllowed = isDigit || @char is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '-';
                if (!isAllowed)
                {
                    return false;
                }

                if (!isDigit)
                {
                    allDigits = false;
                }
            }

            if (forbidNumericLeadingZero && allDigits && segment.Length > 1 && segment[0] == '0')
            {
                return false;
            }

            if (dotOffset < 0)
            {
                break;
            }

            start += dotOffset + 1;
        }

        return true;
    }

    private static bool IsAllAsciiDigits(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty)
        {
            return false;
        }

        foreach (var @char in span)
        {
            if (@char is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}
