namespace Solace.WebPortal.Features.Email;

internal sealed record EmailRegistrationResult(
    EmailProvider ConfiguredProvider,
    EmailProvider EffectiveProvider,
    string? ValidationError,
    string? ConfiguredProviderName = null)
{
    public bool IsEnabled => EffectiveProvider is not EmailProvider.NoOp;

    public string DisplayConfiguredProvider => string.IsNullOrWhiteSpace(ConfiguredProviderName)
        ? ConfiguredProvider.ToString()
        : ConfiguredProviderName;
}
