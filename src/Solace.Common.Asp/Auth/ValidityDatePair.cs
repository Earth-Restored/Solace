using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Solace.Common.Asp.Auth;

[StructLayout(LayoutKind.Auto)]
public readonly struct ValidityDatePair
{
    [StringSyntax(StringSyntaxAttribute.DateTimeFormat)]
    private const string DateTimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public readonly DateTimeOffset Issued;
    public readonly DateTimeOffset Expires;

    public ValidityDatePair(DateTimeOffset issued, DateTimeOffset expires)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(issued, expires);

        Issued = RoundToSeconds(issued);
        Expires = RoundToSeconds(expires);

        static DateTimeOffset RoundToSeconds(DateTimeOffset dto)
        {
            return new DateTimeOffset(dto.UtcTicks - (dto.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
        }
    }

    public readonly DateTime IssuedDT => Issued.UtcDateTime;

    public readonly DateTime ExpiresDT => Expires.UtcDateTime;

    public readonly string IssuedStr => Issued.ToString(DateTimeFormat, CultureInfo.InvariantCulture);

    public readonly string ExpiresStr => Expires.ToString(DateTimeFormat, CultureInfo.InvariantCulture);

    public static ValidityDatePair Create(int validForMinutes, TimeProvider timeProvider)
        => Create(TimeSpan.FromMinutes(validForMinutes), timeProvider);

    public static ValidityDatePair Create(TimeSpan validFor, TimeProvider timeProvider)
    {
        var now = timeProvider.GetUtcNow();
        return new ValidityDatePair(now, now + validFor);
    }
}