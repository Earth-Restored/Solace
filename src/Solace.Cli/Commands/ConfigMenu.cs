using System.Globalization;
using System.Text;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

internal static partial class ConfigMenu
{
    private enum ConfigOption
    {
        SetupReconfigure,
        Captcha,
        Email,
        TileSource,
        AcceptMinecraftEula,
        BuildplateMaxPlayers,
        BuildplateMaxActiveInstances,
        FixUpBuildplatesOnImport,
        BuildplatePreviewEnabled,
        BuildplatePreviewMaxConcurrency,
        ResetDailyLoginStreakOnMissedDay,
        TappableChallengeDropChance,
        SkinPackEncryptionKey,
        Back,
    }

    private const string DefaultCaptchaProvider = "NoOp";
    private const string CloudflareTurnstileProvider = "CloudflareTurnstile";
    private const string DefaultTileJsonUrl = "https://tiles.openfreemap.org/planet";
    private const string DefaultSkinPackEncryptionKey = "EarthRestoredCustomSkinPackKey01";
    private const int DefaultBuildplatePreviewMaxConcurrency = 1;
    private const int DefaultBuildplateMaxPlayers = 100;
    private const int DefaultBuildplateMaxActiveInstances = 64;
    private const double DefaultTappableChallengeDropChance = 0.1;

    public static async Task RunAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        var envPath = Path.Combine(workingDirectory, ".env");
        var emailEnvChanged = false;
        var otherEnvChanged = false;

        while (true)
        {
            var env = await EnvFile.LoadOrCreateAsync(envPath, cancellationToken);

            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<ConfigOption>()
                    .Title("[bold cyan]Configuration[/]")
                    .PageSize(15)
                    .UseConverter(option => FormatOptionChoice(option, env))
                    .AddChoices(
                        ConfigOption.SetupReconfigure,
                        ConfigOption.Captcha,
                        ConfigOption.Email,
                        ConfigOption.TileSource,
                        ConfigOption.AcceptMinecraftEula,
                        ConfigOption.BuildplateMaxPlayers,
                        ConfigOption.BuildplateMaxActiveInstances,
                        ConfigOption.FixUpBuildplatesOnImport,
                        ConfigOption.BuildplatePreviewEnabled,
                        ConfigOption.BuildplatePreviewMaxConcurrency,
                        ConfigOption.ResetDailyLoginStreakOnMissedDay,
                        ConfigOption.TappableChallengeDropChance,
                        ConfigOption.SkinPackEncryptionKey,
                        ConfigOption.Back)
                    .WrapAround()
                    .EnableSearch());

            AnsiConsole.WriteLine();

            if (choice is ConfigOption.Back)
            {
                break;
            }

            if (choice is ConfigOption.SetupReconfigure)
            {
                await SetupCommand.RunAsync(workingDirectory, new SetupSettings(), cancellationToken, showBanner: false);
                AnsiConsole.WriteLine();
                continue;
            }

            if (choice is ConfigOption.Email)
            {
                var (emailSaved, webPortalRecreated) = await ConfigureEmailAsync(
                    workingDirectory,
                    env,
                    envPath,
                    hasPendingWebPortalChanges: emailEnvChanged || otherEnvChanged,
                    cancellationToken);

                if (emailSaved)
                {
                    emailEnvChanged = true;
                }

                if (webPortalRecreated)
                {
                    emailEnvChanged = false;
                }

                AnsiConsole.WriteLine();
                continue;
            }

            var updated = choice switch
            {
                ConfigOption.Captcha => ConfigureCaptcha(env),
                ConfigOption.TileSource => ConfigureTileSource(env),
                ConfigOption.AcceptMinecraftEula => ConfigureAcceptMinecraftEula(env),
                ConfigOption.BuildplateMaxPlayers => ConfigureBuildplateMaxPlayers(env),
                ConfigOption.BuildplateMaxActiveInstances => ConfigureBuildplateMaxActiveInstances(env),
                ConfigOption.FixUpBuildplatesOnImport => ConfigureFixUpBuildplatesOnImport(env),
                ConfigOption.BuildplatePreviewEnabled => ConfigureBuildplatePreviewEnabled(env),
                ConfigOption.BuildplatePreviewMaxConcurrency => ConfigureBuildplatePreviewMaxConcurrency(env),
                ConfigOption.ResetDailyLoginStreakOnMissedDay => ConfigureResetDailyLoginStreak(env),
                ConfigOption.TappableChallengeDropChance => ConfigureTappableChallengeDropChance(env),
                ConfigOption.SkinPackEncryptionKey => ConfigureSkinPackEncryptionKey(env),
                _ => false,
            };

            if (updated)
            {
                await env.SaveAsync(envPath, cancellationToken);
                otherEnvChanged = true;
                AnsiConsole.MarkupLine("[green]Saved configuration.[/]");
            }

            AnsiConsole.WriteLine();
        }

        if (emailEnvChanged || otherEnvChanged)
        {
            await PromptApplyChangesAsync(workingDirectory, cancellationToken);
        }
    }

    private static string FormatOptionChoice(ConfigOption option, EnvFile env)
    {
        switch (option)
        {
            case ConfigOption.SetupReconfigure:
                return "Setup / Reconfigure [grey](Endpoints, Ports & HTTPS)[/]";

            case ConfigOption.Captcha:
                {
                    var provider = env.GetOrDefault("SHARED_CAPTCHA_PROVIDER", DefaultCaptchaProvider)!;
                    if (string.Equals(provider, CloudflareTurnstileProvider, StringComparison.OrdinalIgnoreCase))
                    {
                        var hasKeys = !string.IsNullOrWhiteSpace(env.GetOrDefault("SHARED_CAPTCHA_CLOUDFLARETURNSTILESITEKEY")) && !string.IsNullOrWhiteSpace(env.GetOrDefault("SHARED_CAPTCHA_CLOUDFLARETURNSTILESECRETKEY"));
                        return hasKeys
                            ? "Captcha [grey](Cloudflare Turnstile)[/]"
                            : "Captcha [yellow](Cloudflare Turnstile - missing keys)[/]";
                    }

                    return "Captcha [grey](Disabled)[/]";
                }

            case ConfigOption.Email:
                return FormatEmailOptionChoice(env);

            case ConfigOption.TileSource:
                {
                    var tileJsonUrl = env.GetOrDefault("TILERENDERER_TILESOURCE_TILEJSONURL");
                    var tileDbConn = env.GetOrDefault("TILERENDERER_TILESOURCE_TILEDATABASECONNECTIONSTRING");
                    if (string.IsNullOrWhiteSpace(tileJsonUrl) && !string.IsNullOrWhiteSpace(tileDbConn))
                    {
                        return "Map / Tile Source [grey](PostgreSQL / PostGIS)[/]";
                    }

                    var effectiveUrl = string.IsNullOrWhiteSpace(tileJsonUrl) ? DefaultTileJsonUrl : tileJsonUrl;
                    return $"Map / Tile Source [grey]({Markup.Escape(effectiveUrl)})[/]";
                }

            case ConfigOption.AcceptMinecraftEula:
                {
                    var acceptEula = ParseBool(env.GetOrDefault("SHARED_ACCEPTMINECRAFTEULA"), defaultValue: false);
                    return $"Accept Minecraft EULA [grey]({(acceptEula ? "yes" : "no")})[/]";
                }

            case ConfigOption.BuildplateMaxPlayers:
                {
                    var maxPlayers = ParseInt(env.GetOrDefault("BUILDPLATELAUNCHER_MAXPLAYERS"), DefaultBuildplateMaxPlayers);
                    return $"Buildplate Max Players [grey]({maxPlayers})[/]";
                }

            case ConfigOption.BuildplateMaxActiveInstances:
                {
                    var maxActiveInstances = ParseInt(env.GetOrDefault("BUILDPLATELAUNCHER_MAXACTIVEINSTANCES"), DefaultBuildplateMaxActiveInstances);
                    return $"Buildplate Max Active Instances [grey]({maxActiveInstances})[/]";
                }

            case ConfigOption.FixUpBuildplatesOnImport:
                {
                    var fixUp = ParseBool(env.GetOrDefault("SHARED_FIXUPBUILDPLATESONIMPORT"), defaultValue: false);
                    return $"Fix Up Buildplates on Import [grey]({(fixUp ? "on" : "off")})[/]";
                }

            case ConfigOption.BuildplatePreviewEnabled:
                {
                    var enabled = ParseBool(env.GetOrDefault("WEBPORTAL_BUILDPLATEPREVIEW_ENABLED"), defaultValue: true);
                    return $"3D Buildplate Previews [grey]({(enabled ? "on" : "off")})[/]";
                }

            case ConfigOption.BuildplatePreviewMaxConcurrency:
                {
                    var maxConcurrency = ParseInt(env.GetOrDefault("WEBPORTAL_BUILDPLATEPREVIEW_GENERATIONMAXCONCURRENCY"), DefaultBuildplatePreviewMaxConcurrency);
                    return $"3D Preview Max Concurrency [grey]({maxConcurrency})[/]";
                }

            case ConfigOption.ResetDailyLoginStreakOnMissedDay:
                {
                    var resetStreak = ParseBool(env.GetOrDefault("APISERVER_CHALLENGES_RESETDAILYLOGINSTREAKONMISSEDDAY"), defaultValue: true);
                    return $"Reset Daily Login Streak on Missed Day [grey]({(resetStreak ? "yes" : "no")})[/]";
                }

            case ConfigOption.TappableChallengeDropChance:
                {
                    var dropChance = ParseDouble(env.GetOrDefault("APISERVER_CHALLENGES_TAPPABLECHALLENGEDROPCHANCE"), DefaultTappableChallengeDropChance);
                    return $"Tappable Challenge Drop Chance [grey]({dropChance.ToString("0.####", CultureInfo.InvariantCulture)})[/]";
                }

            case ConfigOption.SkinPackEncryptionKey:
                {
                    var skinPackKey = env.GetOrDefault("AUTHSERVER_SKINPACKENCRYPTIONKEY", DefaultSkinPackEncryptionKey)!;
                    var keyText = string.Equals(skinPackKey, DefaultSkinPackEncryptionKey, StringComparison.Ordinal)
                        ? "Default"
                        : "Custom";
                    return $"Skin Pack Encryption Key [grey]({keyText})[/]";
                }

            case ConfigOption.Back:
                return "Back";

            default:
                return option.ToString();
        }
    }

    private static bool ConfigureCaptcha(EnvFile env)
    {
        var currentProvider = env.GetOrDefault("SHARED_CAPTCHA_PROVIDER", DefaultCaptchaProvider)!;
        var isTurnstile = string.Equals(currentProvider, CloudflareTurnstileProvider, StringComparison.OrdinalIgnoreCase);

        var noOpLabel = isTurnstile ? "Disabled (NoOp)" : "Disabled (NoOp) [green](current)[/]";
        var turnstileLabel = isTurnstile ? "Cloudflare Turnstile [green](current)[/]" : "Cloudflare Turnstile";

        var choice = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("Select [bold cyan]Captcha provider[/]:")
                .AddChoices(
                    noOpLabel,
                    turnstileLabel,
                    "Cancel"));

        if (choice is "Cancel")
        {
            return false;
        }

        if (choice.StartsWith("Disabled", StringComparison.Ordinal))
        {
            env.Set("SHARED_CAPTCHA_PROVIDER", DefaultCaptchaProvider);
            return true;
        }

        AnsiConsole.MarkupLine("[grey]Get your Site Key and Secret Key from the Cloudflare Turnstile dashboard.[/]");

        var existingSiteKey = env.GetOrDefault("SHARED_CAPTCHA_CLOUDFLARETURNSTILESITEKEY");
        var siteKeyPrompt = new TextPrompt<string>("Cloudflare Turnstile [bold green]Site Key[/]:")
            .Validate(value => !string.IsNullOrWhiteSpace(value)
                ? ValidationResult.Success()
                : ValidationResult.Error("[red]Site Key cannot be empty.[/]"));

        if (!string.IsNullOrWhiteSpace(existingSiteKey))
        {
            siteKeyPrompt.DefaultValue(existingSiteKey);
        }

        var siteKey = AnsiConsole.Prompt(siteKeyPrompt).Trim();

        var existingSecretKey = env.GetOrDefault("SHARED_CAPTCHA_CLOUDFLARETURNSTILESECRETKEY");
        var hasExistingSecret = !string.IsNullOrWhiteSpace(existingSecretKey);

        var secretPromptText = hasExistingSecret
            ? "Cloudflare Turnstile [bold green]Secret Key[/] (press Enter to keep existing):"
            : "Cloudflare Turnstile [bold green]Secret Key[/]:";

        var secretPrompt = new TextPrompt<string>(secretPromptText)
            .Secret();

        if (hasExistingSecret)
        {
            secretPrompt.AllowEmpty();
        }
        else
        {
            secretPrompt.Validate(value => !string.IsNullOrWhiteSpace(value)
                ? ValidationResult.Success()
                : ValidationResult.Error("[red]Secret Key cannot be empty.[/]"));
        }

        var secretKey = AnsiConsole.Prompt(secretPrompt).Trim();

        env.Set("SHARED_CAPTCHA_PROVIDER", CloudflareTurnstileProvider);
        env.Set("SHARED_CAPTCHA_CLOUDFLARETURNSTILESITEKEY", siteKey);
        if (!string.IsNullOrWhiteSpace(secretKey))
        {
            env.Set("SHARED_CAPTCHA_CLOUDFLARETURNSTILESECRETKEY", secretKey);
        }

        return true;
    }

    private static bool ConfigureTileSource(EnvFile env)
    {
        var currentUrlRaw = env.GetOrDefault("TILERENDERER_TILESOURCE_TILEJSONURL");
        var currentDbConn = env.GetOrDefault("TILERENDERER_TILESOURCE_TILEDATABASECONNECTIONSTRING");
        var isDatabase = string.IsNullOrWhiteSpace(currentUrlRaw) && !string.IsNullOrWhiteSpace(currentDbConn);

        var tileJsonLabel = isDatabase
            ? "TileJSON URL (e.g. OpenFreeMap or MapTiler)"
            : "TileJSON URL (e.g. OpenFreeMap or MapTiler) [green](current)[/]";
        var dbLabel = isDatabase
            ? "PostgreSQL / PostGIS database (osm2pgsql) [green](current)[/]"
            : "PostgreSQL / PostGIS database (osm2pgsql)";

        var choice = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("Select [bold cyan]Map / Tile Source[/]:")
                .AddChoices(
                    tileJsonLabel,
                    dbLabel,
                    "Reset to default (OpenFreeMap)",
                    "Cancel"));

        if (choice is "Cancel")
        {
            return false;
        }

        if (choice is "Reset to default (OpenFreeMap)")
        {
            env.Set("TILERENDERER_TILESOURCE_TILEJSONURL", DefaultTileJsonUrl);
            env.Set("TILERENDERER_TILESOURCE_TILEDATABASECONNECTIONSTRING", "");
            return true;
        }

        if (choice.StartsWith("TileJSON", StringComparison.Ordinal))
        {
            var currentUrl = env.GetOrDefault("TILERENDERER_TILESOURCE_TILEJSONURL", DefaultTileJsonUrl)!;
            var url = AnsiConsole.Prompt(
                new TextPrompt<string>("[bold green]TileJSON URL[/]:")
                    .DefaultValue(currentUrl)
                    .Validate(value =>
                    {
                        var trimmed = value.Trim();
                        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
                               (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                            ? ValidationResult.Success()
                            : ValidationResult.Error("[red]Enter a valid http:// or https:// URL.[/]");
                    })).Trim();

            env.Set("TILERENDERER_TILESOURCE_TILEJSONURL", url);
            env.Set("TILERENDERER_TILESOURCE_TILEDATABASECONNECTIONSTRING", "");
            return true;
        }

        AnsiConsole.MarkupLine("[grey]Connection string to a PostgreSQL database (PostGIS 3+ enabled) with osm2pgsql imported data.[/]");
        var existingConn = env.GetOrDefault("TILERENDERER_TILESOURCE_TILEDATABASECONNECTIONSTRING");
        var connPrompt = new TextPrompt<string>("PostgreSQL [bold green]connection string[/]:")
            .Validate(value => !string.IsNullOrWhiteSpace(value)
                ? ValidationResult.Success()
                : ValidationResult.Error("[red]Connection string cannot be empty.[/]"));

        if (!string.IsNullOrWhiteSpace(existingConn))
        {
            connPrompt.DefaultValue(existingConn);
        }

        var connString = AnsiConsole.Prompt(connPrompt).Trim();

        env.Set("TILERENDERER_TILESOURCE_TILEJSONURL", " ");
        env.Set("TILERENDERER_TILESOURCE_TILEDATABASECONNECTIONSTRING", connString);
        return true;
    }

    private static bool ConfigureAcceptMinecraftEula(EnvFile env)
    {
        var current = ParseBool(env.GetOrDefault("SHARED_ACCEPTMINECRAFTEULA"), defaultValue: false);
        AnsiConsole.MarkupLine("Minecraft EULA: [link]https://www.minecraft.net/en-us/eula[/]");

        var updated = AnsiConsole.Confirm(
            "Accept [bold green]Minecraft EULA[/]? (Required for buildplates and fix-up on import)",
            defaultValue: current);

        if (updated == current)
        {
            return false;
        }

        env.Set("SHARED_ACCEPTMINECRAFTEULA", updated ? "true" : "false");
        return true;
    }

    private static bool ConfigureFixUpBuildplatesOnImport(EnvFile env)
    {
        var current = ParseBool(env.GetOrDefault("SHARED_FIXUPBUILDPLATESONIMPORT"), defaultValue: false);
        var eulaAccepted = ParseBool(env.GetOrDefault("SHARED_ACCEPTMINECRAFTEULA"), defaultValue: false);

        AnsiConsole.MarkupLine("[grey]When enabled, imported buildplates are opened in a server so fences connect and stairs face correctly, but import takes significantly longer.[/]");
        var updated = AnsiConsole.Confirm("Fix up buildplates on import?", defaultValue: current);

        if (updated && !eulaAccepted)
        {
            AnsiConsole.MarkupLine("[yellow]Note:[/] Fix-up on import also requires accepting the Minecraft EULA.");
        }

        if (updated == current)
        {
            return false;
        }

        env.Set("SHARED_FIXUPBUILDPLATESONIMPORT", updated ? "true" : "false");
        return true;
    }

    private static bool ConfigureBuildplatePreviewEnabled(EnvFile env)
    {
        var current = ParseBool(env.GetOrDefault("WEBPORTAL_BUILDPLATEPREVIEW_ENABLED"), defaultValue: true);
        var updated = AnsiConsole.Confirm("Enable [bold green]3D buildplate previews[/] in the Web Portal?", defaultValue: current);

        if (updated == current)
        {
            return false;
        }

        env.Set("WEBPORTAL_BUILDPLATEPREVIEW_ENABLED", updated ? "true" : "false");
        return true;
    }

    private static bool ConfigureBuildplatePreviewMaxConcurrency(EnvFile env)
    {
        var current = ParseInt(env.GetOrDefault("WEBPORTAL_BUILDPLATEPREVIEW_GENERATIONMAXCONCURRENCY"), DefaultBuildplatePreviewMaxConcurrency);
        var updated = AnsiConsole.Prompt(
            new TextPrompt<int>("Max concurrent [bold green]3D preview generations[/]:")
                .DefaultValue(int.Max(1, current))
                .Validate(value => value >= 1
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]Must be at least 1.[/]")));

        if (updated == current)
        {
            return false;
        }

        env.Set("WEBPORTAL_BUILDPLATEPREVIEW_GENERATIONMAXCONCURRENCY", updated.ToString(CultureInfo.InvariantCulture));
        return true;
    }

    private static bool ConfigureBuildplateMaxPlayers(EnvFile env)
    {
        var current = ParseInt(env.GetOrDefault("BUILDPLATELAUNCHER_MAXPLAYERS"), DefaultBuildplateMaxPlayers);
        var updated = AnsiConsole.Prompt(
            new TextPrompt<int>("Max concurrent [bold green]players on the buildplate server[/]:")
                .DefaultValue(int.Max(1, current))
                .Validate(value => value >= 1
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]Must be at least 1.[/]")));

        if (updated == current)
        {
            return false;
        }

        env.Set("BUILDPLATELAUNCHER_MAXPLAYERS", updated.ToString(CultureInfo.InvariantCulture));
        return true;
    }

    private static bool ConfigureBuildplateMaxActiveInstances(EnvFile env)
    {
        var current = ParseInt(env.GetOrDefault("BUILDPLATELAUNCHER_MAXACTIVEINSTANCES"), DefaultBuildplateMaxActiveInstances);
        var updated = AnsiConsole.Prompt(
            new TextPrompt<int>("Max concurrent [bold green]active buildplate instances[/]:")
                .DefaultValue(int.Max(1, current))
                .Validate(value => value >= 1
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]Must be at least 1.[/]")));

        if (updated == current)
        {
            return false;
        }

        env.Set("BUILDPLATELAUNCHER_MAXACTIVEINSTANCES", updated.ToString(CultureInfo.InvariantCulture));
        return true;
    }

    private static bool ConfigureResetDailyLoginStreak(EnvFile env)
    {
        var current = ParseBool(env.GetOrDefault("APISERVER_CHALLENGES_RESETDAILYLOGINSTREAKONMISSEDDAY"), defaultValue: true);
        var updated = AnsiConsole.Confirm("Reset [bold green]daily login streak[/] when a player misses a day?", defaultValue: current);

        if (updated == current)
        {
            return false;
        }

        env.Set("APISERVER_CHALLENGES_RESETDAILYLOGINSTREAKONMISSEDDAY", updated ? "true" : "false");
        return true;
    }

    private static bool ConfigureTappableChallengeDropChance(EnvFile env)
    {
        var current = ParseDouble(env.GetOrDefault("APISERVER_CHALLENGES_TAPPABLECHALLENGEDROPCHANCE"), DefaultTappableChallengeDropChance);
        var dropChanceText = AnsiConsole.Prompt(
            new TextPrompt<string>("Tappable challenge [bold green]drop chance[/] (0.0 = never, 1.0 = always):")
                .DefaultValue(current.ToString("0.####", CultureInfo.InvariantCulture))
                .Validate(value => double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
                                   !double.IsNaN(parsed) &&
                                   parsed is >= 0.0 and <= 1.0
                    ? ValidationResult.Success()
                    : ValidationResult.Error($"[red]Enter a number between 0.0 and 1.0 (e.g. {DefaultTappableChallengeDropChance}).[/]"))).Trim();

        var updated = double.Parse(dropChanceText, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (updated.Equals(current))
        {
            return false;
        }

        env.Set("APISERVER_CHALLENGES_TAPPABLECHALLENGEDROPCHANCE", updated.ToString("0.####", CultureInfo.InvariantCulture));
        return true;
    }

    private static bool ConfigureSkinPackEncryptionKey(EnvFile env)
    {
        AnsiConsole.MarkupLine("[grey]The skin pack encryption key must be exactly 32 ASCII characters and must match the key patched into the game client.[/]");

        var currentKey = env.GetOrDefault("AUTHSERVER_SKINPACKENCRYPTIONKEY", DefaultSkinPackEncryptionKey)!;
        var isDefault = string.Equals(currentKey, DefaultSkinPackEncryptionKey, StringComparison.Ordinal);

        var defaultLabel = isDefault
            ? $"Use default key ({DefaultSkinPackEncryptionKey}) [green](current)[/]"
            : $"Use default key ({DefaultSkinPackEncryptionKey})";
        var customLabel = isDefault
            ? "Set custom 32-character ASCII key"
            : "Set custom 32-character ASCII key [green](current)[/]";

        var choice = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("Select [bold cyan]Skin Pack Encryption Key[/]:")
                .AddChoices(
                    defaultLabel,
                    customLabel,
                    "Cancel"));

        if (choice is "Cancel")
        {
            return false;
        }

        if (choice.StartsWith("Use default", StringComparison.Ordinal))
        {
            if (isDefault)
            {
                return false;
            }

            env.Set("AUTHSERVER_SKINPACKENCRYPTIONKEY", DefaultSkinPackEncryptionKey);
            return true;
        }

        var customKey = AnsiConsole.Prompt(
            new TextPrompt<string>("Enter [bold green]32-character ASCII encryption key[/]:")
                .DefaultValue(currentKey)
                .Validate(value => value.Length is 32 && Ascii.IsValid(value) && !value.Contains('\0', StringComparison.Ordinal)
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]Key must be exactly 32 non-null ASCII characters.[/]")));

        if (string.Equals(customKey, currentKey, StringComparison.Ordinal))
        {
            return false;
        }

        env.Set("AUTHSERVER_SKINPACKENCRYPTIONKEY", customKey);
        return true;
    }

    private static async Task PromptApplyChangesAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        if (!await DockerComposeService.IsStackRunningAsync(workingDirectory, cancellationToken))
        {
            AnsiConsole.MarkupLine("[grey]Configuration changes will take effect the next time you start the server.[/]");
            return;
        }

        if (!AnsiConsole.Confirm("Recreate affected containers now to apply the new configuration?", defaultValue: true))
        {
            AnsiConsole.MarkupLine("[yellow]Changes saved.[/] Stop and start the server later to apply the new configuration.");
            return;
        }

        AnsiConsole.MarkupLine("[cyan]Applying configuration changes...[/]");
        var exitCode = await DockerComposeService.RunComposeStreamingAsync(workingDirectory, ["up", "-d"], cancellationToken: cancellationToken);
        if (exitCode is 0)
        {
            AnsiConsole.MarkupLine("[green]Containers updated with the new configuration.[/]");
        }
        else
        {
            AnsiConsole.MarkupLine("[bold red]Failed to apply configuration changes.[/]");
        }
    }

    private static bool ParseBool(string? value, bool defaultValue)
        => bool.TryParse(value, out var parsed) ? parsed : defaultValue;

    private static int ParseInt(string? value, int defaultValue)
        => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : defaultValue;

    private static double ParseDouble(string? value, double defaultValue)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : defaultValue;
}
