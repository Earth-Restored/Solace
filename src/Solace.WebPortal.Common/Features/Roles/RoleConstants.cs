namespace Solace.WebPortal.Common.Features.Roles;

public static class RoleConstants
{
    public const string Owner = "owner";

    public const string Default = "everyone";

    public const string DefaultColor = "#99AAB5";

    public static bool IsValidHexColor(string? color)
    {
        if (color is not { Length: 7 } || color[0] is not '#')
        {
            return false;
        }

        for (var i = 1; i < 7; i++)
        {
            if (!char.IsAsciiHexDigit(color[i]))
            {
                return false;
            }
        }

        return true;
    }

    public static string SanitizeHexColor(string? color)
        => IsValidHexColor(color) ? color! : DefaultColor;
}
