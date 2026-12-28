using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

internal static class SetupCommand
{
    public static Command CreateCommand()
    {
        var modeOption = new Option<string?>("--mode") { Description = "Setup mode: ip or domain" };
        var hostOption = new Option<string?>("--host") { Description = "Server IP address or domain name" };
        var httpsOption = new Option<string?>("--https") { Description = "HTTPS mode: auto (Let's Encrypt), custom, or none" };
        var certOption = new Option<string?>("--cert") { Description = "Path to SSL certificate (.crt/.pem)" };
        var keyOption = new Option<string?>("--key") { Description = "Path to SSL private key (.key)" };
        var subdomainsOption = new Option<bool?>("--subdomains") { Description = "Use subdomains instead of ports" };
        var buildplatePortOption = new Option<int?>("--buildplate-port") { Description = "Base UDP port for buildplate instances (default: 19132)" };
        var buildplatePortsOption = new Option<int?>("--buildplate-ports") { Description = "Number of buildplate UDP ports to expose (default: 16)" };
        var mcJarOption = new Option<string?>("--mc-jar") { Description = "Optional path to Minecraft Java Edition 1.20.5 .jar (used for 3D buildplate preview textures in the Web Portal)" };
        var acceptEulaOption = new Option<bool?>("--accept-eula") { Description = "Accept the Minecraft EULA (required for buildplates)" };
        var adminPasswordOption = new Option<string?>("--admin-password") { Description = "Initial admin password for admin@solace.com (first boot only)" };
        var regenerateCertsOption = new Option<bool>("--regenerate-certs") { Description = "Force regeneration of self-signed OIDC certificates" };

        var command = new Command("setup", "Run the interactive setup wizard")
        {
            modeOption,
            hostOption,
            httpsOption,
            certOption,
            keyOption,
            subdomainsOption,
            buildplatePortOption,
            buildplatePortsOption,
            mcJarOption,
            acceptEulaOption,
            adminPasswordOption,
            regenerateCertsOption,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var settings = new SetupSettings
            {
                Mode = parseResult.GetValue(modeOption),
                Host = parseResult.GetValue(hostOption),
                Https = parseResult.GetValue(httpsOption),
                CertPath = parseResult.GetValue(certOption),
                KeyPath = parseResult.GetValue(keyOption),
                UseSubdomains = parseResult.GetValue(subdomainsOption),
                BaseBuildplatePort = parseResult.GetValue(buildplatePortOption),
                BuildplatePortCount = parseResult.GetValue(buildplatePortsOption),
                McJarPath = parseResult.GetValue(mcJarOption),
                AcceptEula = parseResult.GetValue(acceptEulaOption),
                AdminPassword = parseResult.GetValue(adminPasswordOption),
                RegenerateCerts = parseResult.GetValue(regenerateCertsOption),
            };

            return await RunAsync(InstallDirectory.Resolve(), settings, cancellationToken);
        });

        return command;
    }

    public static async Task<int> RunAsync(string workingDirectory, SetupSettings settings, CancellationToken cancellationToken, bool showBanner = true)
    {
        if (showBanner)
        {
            AnsiConsole.Write(new FigletText("Solace Setup").LeftJustified().Color(Color.Green));
            AnsiConsole.MarkupLine("[bold cyan]Welcome to the Solace Setup Wizard[/]");
        }
        else
        {
            AnsiConsole.Write(new Rule("[bold cyan]Solace Setup Wizard[/]").LeftJustified().RuleStyle("green"));
        }

        AnsiConsole.WriteLine();

        if (!await DockerComposeService.EnsureDockerReadyAsync(cancellationToken))
        {
            return 1;
        }

        bool useDomain;
        if (!string.IsNullOrWhiteSpace(settings.Mode))
        {
            useDomain = string.Equals(settings.Mode, "domain", StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            var modeChoice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("How are you hosting Solace?")
                    .AddChoices(
                        "Local / LAN (ip, recommended for most users)",
                        "Domain (domain name & optional HTTPS)"));

            useDomain = modeChoice.StartsWith("Domain", StringComparison.Ordinal);
        }

        var domain = "";
        var ip = "";
        var httpsMode = HttpsMode.None;
        var useSubdomains = false;
        var certPath = settings.CertPath;
        var keyPath = settings.KeyPath;

        if (useDomain)
        {
            domain = !string.IsNullOrWhiteSpace(settings.Host)
                ? settings.Host.Trim()
                : AnsiConsole.Ask<string>("What is your [bold green]domain name[/] (e.g. solace.example.com)?").Trim();

            if (!string.IsNullOrWhiteSpace(settings.Https))
            {
                httpsMode = settings.Https.ToLowerInvariant() switch
                {
                    "auto" or "letsencrypt" => HttpsMode.AutomaticLetsEncrypt,
                    "custom" or "cloudflare" => HttpsMode.CustomCertificate,
                    _ => HttpsMode.None,
                };
            }
            else
            {
                var httpsChoice = AnsiConsole.Prompt(
                    new SelectionPrompt<string>()
                        .Title("Choose [bold blue]HTTPS[/] configuration:")
                        .AddChoices(
                            "Automatic HTTPS via Caddy (Let's Encrypt - requires subdomains)",
                            "Custom SSL certificate (.crt/.pem + .key - requires subdomains)",
                            "HTTP only (no HTTPS)"));

                httpsMode = httpsChoice.StartsWith("Automatic", StringComparison.Ordinal)
                    ? HttpsMode.AutomaticLetsEncrypt
                    : httpsChoice.StartsWith("Custom", StringComparison.Ordinal)
                        ? HttpsMode.CustomCertificate
                        : HttpsMode.None;
            }

            if (httpsMode is HttpsMode.CustomCertificate)
            {
                useSubdomains = true;
                certPath = certPath?.Trim().Trim('"');
                keyPath = keyPath?.Trim().Trim('"');

                if (string.IsNullOrWhiteSpace(certPath))
                {
                    certPath = AnsiConsole.Prompt(
                        new TextPrompt<string>("Path to your [bold green]SSL certificate file (.crt/.pem)[/]:")
                            .Validate(path => File.Exists(path.Trim().Trim('"'))
                                ? ValidationResult.Success()
                                : ValidationResult.Error("[red]File does not exist.[/]"))).Trim().Trim('"');
                }
                else if (!File.Exists(certPath))
                {
                    AnsiConsole.MarkupLine($"[bold red]Error:[/] SSL certificate file not found: {Markup.Escape(certPath)}");
                    return 1;
                }

                if (string.IsNullOrWhiteSpace(keyPath))
                {
                    keyPath = AnsiConsole.Prompt(
                        new TextPrompt<string>("Path to your [bold green]SSL private key file (.key)[/]:")
                            .Validate(path => File.Exists(path.Trim().Trim('"'))
                                ? ValidationResult.Success()
                                : ValidationResult.Error("[red]File does not exist.[/]"))).Trim().Trim('"');
                }
                else if (!File.Exists(keyPath))
                {
                    AnsiConsole.MarkupLine($"[bold red]Error:[/] SSL private key file not found: {Markup.Escape(keyPath)}");
                    return 1;
                }
            }
            else if (httpsMode is HttpsMode.AutomaticLetsEncrypt)
            {
                useSubdomains = true;
            }
            else
            {
                useSubdomains = settings.UseSubdomains
                    ?? AnsiConsole.Confirm("Use [bold blue]subdomains[/] instead of ports for routing?", defaultValue: true);
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(settings.Host))
            {
                ip = settings.Host.Trim();
            }
            else
            {
                var detectedIps = CryptoHelper.DetectLanIPv4Addresses();
                if (detectedIps.Count > 0)
                {
                    List<string> choices = [.. detectedIps, "Enter IP address manually..."];

                    var selected = AnsiConsole.Prompt(
                        new SelectionPrompt<string>()
                            .Title("Select your server's [bold green]local IP address[/] (used by your phone to connect):")
                            .AddChoices(choices));

                    ip = string.Equals(selected, "Enter IP address manually...", StringComparison.Ordinal)
                        ? AnsiConsole.Ask<string>("Enter your server [bold green]IP address[/]:").Trim()
                        : selected;
                }
                else
                {
                    ip = AnsiConsole.Ask<string>("What is your server [bold green]IP address[/]?").Trim();
                }
            }
        }

        var endpoints = new List<EndpointConfig>
        {
            new("web-portal", "SHARED_PUBLICENDPOINTS_WEBPORTAL", "", 80),
            new("locator", "SHARED_PUBLICENDPOINTS_LOCATOR", "locator", 8080),
            new("auth-server", "SHARED_PUBLICENDPOINTS_AUTHSERVER", "auth", 8088),
            new("api-server", "SHARED_PUBLICENDPOINTS_APISERVER", "api", 8089),
            new("cdn", "SHARED_PUBLICENDPOINTS_CDN", "cdn", 8090),
            new("buildplate-launcher", "BUILDPLATELAUNCHER_PUBLICENDPOINT", "buildplate", 19132),
        };

        var usedHttpSubdomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedHttpPorts = new HashSet<int>();

        if (useDomain)
        {
            AnsiConsole.MarkupLine("\n[bold cyan]Endpoint Configuration:[/]");

            foreach (var endpoint in endpoints)
            {
                var isBuildplate = endpoint.Name is "buildplate-launcher";

                if (useSubdomains)
                {
                    var prompt = endpoint.Name is "web-portal"
                        ? new TextPrompt<string>("Subdomain for [bold yellow]web-portal[/] (leave empty for root domain):")
                            .AllowEmpty()
                        : new TextPrompt<string>($"Subdomain for [bold yellow]{endpoint.Name}[/]:")
                            .DefaultValue(endpoint.DefaultSubdomain);

                    prompt.Validate(value =>
                    {
                        var normalized = value.Trim().Trim('.');
                        if (normalized.Contains(' ', StringComparison.Ordinal))
                        {
                            return ValidationResult.Error("[red]Subdomain cannot contain spaces.[/]");
                        }

                        if (!isBuildplate && usedHttpSubdomains.Contains(normalized))
                        {
                            var display = string.IsNullOrEmpty(normalized) ? "(root domain)" : normalized;
                            return ValidationResult.Error($"[red]Subdomain '{Markup.Escape(display)}' is already used by another service.[/]");
                        }

                        return ValidationResult.Success();
                    });

                    endpoint.Subdomain = AnsiConsole.Prompt(prompt).Trim().Trim('.');
                    if (!isBuildplate)
                    {
                        usedHttpSubdomains.Add(endpoint.Subdomain);
                    }

                    if (isBuildplate)
                    {
                        endpoint.Port = settings.BaseBuildplatePort ?? PromptPort("Base [bold green]buildplate instance UDP port[/]?", 19132, usedPorts: null);
                    }
                }
                else if (isBuildplate)
                {
                    endpoint.Port = settings.BaseBuildplatePort ?? PromptPort("Base [bold green]buildplate instance UDP port[/]?", 19132, usedPorts: null);
                }
                else
                {
                    endpoint.Port = PromptPort($"Port for [bold yellow]{endpoint.Name}[/]", endpoint.DefaultPort, usedHttpPorts);
                    usedHttpPorts.Add(endpoint.Port);
                }
            }
        }
        else
        {
            var customizePorts = settings.BaseBuildplatePort is null && AnsiConsole.Confirm("Customize default ports? (80, 8080, 8088-8090, 19132 UDP)", defaultValue: false);

            if (customizePorts)
            {
                foreach (var endpoint in endpoints)
                {
                    var isBuildplate = endpoint.Name is "buildplate-launcher";
                    endpoint.Port = PromptPort(
                        isBuildplate ? "Base [bold green]buildplate instance UDP port[/]" : $"Port for [bold yellow]{endpoint.Name}[/]",
                        endpoint.DefaultPort,
                        isBuildplate ? null : usedHttpPorts);

                    if (!isBuildplate)
                    {
                        usedHttpPorts.Add(endpoint.Port);
                    }
                }
            }
            else if (settings.BaseBuildplatePort is { } basePort)
            {
                endpoints.First(e => e.Name is "buildplate-launcher").Port = basePort;
            }
        }

        var hasHttps = httpsMode is not HttpsMode.None;
        foreach (var endpoint in endpoints)
        {
            if (endpoint.Name is "buildplate-launcher")
            {
                endpoint.FinalUrl = useDomain
                    ? (useSubdomains && !string.IsNullOrEmpty(endpoint.Subdomain) ? $"{endpoint.Subdomain}.{domain}" : domain)
                    : ip;
                continue;
            }

            var scheme = hasHttps ? "https" : "http";
            if (useDomain)
            {
                if (useSubdomains)
                {
                    var host = string.IsNullOrEmpty(endpoint.Subdomain) ? domain : $"{endpoint.Subdomain}.{domain}";
                    endpoint.FinalUrl = $"{scheme}://{host}";
                }
                else
                {
                    endpoint.FinalUrl = $"{scheme}://{domain}:{endpoint.Port}";
                }
            }
            else
            {
                endpoint.FinalUrl = endpoint.Port is 80
                    ? $"http://{ip}"
                    : $"http://{ip}:{endpoint.Port}";
            }
        }

        var baseBuildplatePortCheck = endpoints.First(endpoinnt => endpoinnt.Name is "buildplate-launcher").Port;
        if (baseBuildplatePortCheck is < 1 or > 65535)
        {
            AnsiConsole.MarkupLine("[bold red]Error:[/] Base buildplate port must be between 1 and 65535.");
            return 1;
        }

        var maxPortCount = 65535 - baseBuildplatePortCheck + 1;
        var buildplatePortCount = settings.BuildplatePortCount
            ?? (useDomain
                ? AnsiConsole.Prompt(
                    new TextPrompt<int>("How many [bold green]buildplate UDP ports[/] to expose?")
                        .DefaultValue(int.Min(16, maxPortCount))
                        .Validate(portCount => portCount >= 1 && portCount <= maxPortCount
                            ? ValidationResult.Success()
                            : ValidationResult.Error($"[red]Must be between 1 and {maxPortCount}.[/]")))
                : int.Min(16, maxPortCount));

        if (buildplatePortCount < 1 || buildplatePortCount > maxPortCount)
        {
            AnsiConsole.MarkupLine($"[bold red]Error:[/] Buildplate port count must be between 1 and {maxPortCount}.");
            return 1;
        }

        var jarPath = settings.McJarPath;
        if (jarPath is null && string.IsNullOrWhiteSpace(settings.Mode))
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[grey]Used to extract vanilla Minecraft textures & models for 3D buildplate previews in the Web Portal (optional, the game works without it).[/]");
            jarPath = AnsiConsole.Prompt(
                new TextPrompt<string>("(Optional) Path to [bold green]Minecraft Java Edition 1.20.5 .jar[/] (press Enter to skip):")
                    .AllowEmpty()
                    .Validate(path => string.IsNullOrWhiteSpace(path) || File.Exists(path.Trim().Trim('"'))
                        ? ValidationResult.Success()
                        : ValidationResult.Error("[red]File does not exist.[/]"))).Trim().Trim('"');
        }

        bool agreeEula;
        if (settings.AcceptEula is { } eulaFlag)
        {
            agreeEula = eulaFlag;
        }
        else
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("Please read the Minecraft EULA: [link]https://www.minecraft.net/en-us/eula[/]");
            agreeEula = AnsiConsole.Confirm("Do you [bold green]agree[/] to the Minecraft EULA? (Required for buildplates)", defaultValue: false);
        }

        var envPath = Path.Combine(workingDirectory, ".env");
        var env = await EnvFile.LoadOrCreateAsync(envPath, cancellationToken);
        var existingInitialPassword = env.GetOrDefault("WEBPORTAL_INITIALADMINPASSWORD");
        string? configuredAdminPassword = null;

        if (!string.IsNullOrWhiteSpace(settings.AdminPassword))
        {
            var error = CryptoHelper.ValidateIdentityPassword(settings.AdminPassword);
            if (error is not null)
            {
                AnsiConsole.MarkupLine($"[bold red]Invalid admin password:[/] {Markup.Escape(error)}");
                return 1;
            }

            configuredAdminPassword = settings.AdminPassword;
        }
        else if (string.IsNullOrWhiteSpace(existingInitialPassword))
        {
            AnsiConsole.WriteLine();
            var entered = AnsiConsole.Prompt(
                new TextPrompt<string>("Initial [bold green]admin password[/] for [cyan]admin@solace.com[/] (press Enter to auto-generate):")
                    .Secret()
                    .AllowEmpty()
                    .Validate(prompt =>
                    {
                        if (string.IsNullOrEmpty(prompt))
                        {
                            return ValidationResult.Success();
                        }

                        var validationError = CryptoHelper.ValidateIdentityPassword(prompt);
                        return validationError is null
                            ? ValidationResult.Success()
                            : ValidationResult.Error($"[red]{Markup.Escape(validationError)}[/]");
                    }));

            configuredAdminPassword = string.IsNullOrEmpty(entered)
                ? CryptoHelper.GenerateIdentityPassword(20)
                : entered;
        }

        var generatedNewOidcCerts = false;
        var baseBuildplatePort = endpoints.First(endpoint => endpoint.Name is "buildplate-launcher").Port;

        var copyCustomCerts = httpsMode is HttpsMode.CustomCertificate &&
            !string.IsNullOrWhiteSpace(certPath) &&
            !string.IsNullOrWhiteSpace(keyPath);
        var webPortalCertDir = Path.Combine(workingDirectory, "certs", "web-portal");
        var encCertPath = Path.Combine(webPortalCertDir, "oidc-encryption-cert.pfx");
        var signCertPath = Path.Combine(webPortalCertDir, "oidc-signing-cert.pfx");
        var needOidcCerts = settings.RegenerateCerts || !File.Exists(encCertPath) || !File.Exists(signCertPath);

        var setupSteps = 4 + (copyCustomCerts ? 1 : 0) + (needOidcCerts ? 1 : 0);

        await ConsoleProgress.CreateTaskProgress()
            .StartAsync(async ctx =>
            {
                var setupTask = ctx.AddTask("Creating directories...", maxValue: setupSteps);
                CreateDirectories(workingDirectory);
                setupTask.Increment(1);

                string? copiedCertName = null;
                string? copiedKeyName = null;
                if (copyCustomCerts)
                {
                    setupTask.Description = "Copying HTTPS certificates...";
                    var targetCertDir = Path.Combine(workingDirectory, "certs");
                    Directory.CreateDirectory(targetCertDir);

                    copiedCertName = Path.GetFileName(certPath!);
                    copiedKeyName = Path.GetFileName(keyPath!);

                    var destCert = Path.Combine(targetCertDir, copiedCertName);
                    var destKey = Path.Combine(targetCertDir, copiedKeyName);
                    var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

                    if (!string.Equals(Path.GetFullPath(certPath!), Path.GetFullPath(destCert), pathComparison))
                    {
                        File.Copy(certPath!, destCert, overwrite: true);
                    }

                    if (!string.Equals(Path.GetFullPath(keyPath!), Path.GetFullPath(destKey), pathComparison))
                    {
                        File.Copy(keyPath!, destKey, overwrite: true);
                    }

                    setupTask.Increment(1);
                }

                if (!string.IsNullOrWhiteSpace(jarPath))
                {
                    setupTask.Description = "Applying setup configuration...";
                    var assetsTask = ctx.AddTask("Extracting Minecraft 1.20.5 assets...");
                    ExtractMinecraftJarAssets(workingDirectory, jarPath, assetsTask, cancellationToken);
                    assetsTask.Value = assetsTask.MaxValue;
                    assetsTask.Description = "[green]Extracted Minecraft 1.20.5 assets[/]";
                    assetsTask.StopTask();
                }

                if (needOidcCerts)
                {
                    setupTask.Description = "Generating OIDC certificates...";
                    var encPassword = CryptoHelper.GenerateAlphanumericPassword(24);
                    var signPassword = CryptoHelper.GenerateAlphanumericPassword(24);

                    CryptoHelper.GenerateSelfSignedCert("OIDC Encryption", encCertPath, encPassword);
                    CryptoHelper.GenerateSelfSignedCert("OIDC Signing", signCertPath, signPassword);

                    env.Set("SHARED_OIDC_WEBPORTAL_ENCRYPTIONCERTPASSWORD", encPassword);
                    env.Set("SHARED_OIDC_WEBPORTAL_SIGNINGCERTPASSWORD", signPassword);
                    generatedNewOidcCerts = true;
                    setupTask.Increment(1);
                }

                setupTask.Description = "Generating Caddyfile...";
                var caddyfile = CaddyConfigGenerator.GenerateCaddyfile(
                    endpoints,
                    domain,
                    httpsMode,
                    useSubdomains,
                    copiedCertName,
                    copiedKeyName);
                await File.WriteAllTextAsync(Path.Combine(workingDirectory, "Caddyfile"), caddyfile, new UTF8Encoding(false), cancellationToken);
                setupTask.Increment(1);

                setupTask.Description = "Generating docker-compose.solace.yaml...";
                var solaceOverride = CaddyConfigGenerator.GenerateSolaceComposeOverride(
                    endpoints,
                    httpsMode,
                    useSubdomains,
                    baseBuildplatePort,
                    buildplatePortCount);
                await File.WriteAllTextAsync(
                    Path.Combine(workingDirectory, DockerComposeService.GeneratedComposeFile),
                    solaceOverride,
                    new UTF8Encoding(false),
                    cancellationToken);
                setupTask.Increment(1);

                setupTask.Description = "Updating .env...";
                var composeFiles = DockerComposeService.GetComposeFiles(workingDirectory);
                if (composeFiles.Count > 0)
                {
                    env.Set("COMPOSE_PATH_SEPARATOR", ":");
                    env.Set("COMPOSE_FILE", string.Join(":", composeFiles));
                }

                env.SetIfEmpty("POSTGRES_PASSWORD", CryptoHelper.GenerateAlphanumericPassword(24));
                env.SetIfEmpty("SHARED_OIDC_WEBPORTAL_AUTHSERVER_CLIENTSECRET", CryptoHelper.GenerateRandomHex(32));
                env.Set("SHARED_ACCEPTMINECRAFTEULA", agreeEula ? "true" : "false");
                env.Set("SHARED_OIDC_WEBPORTAL_AUTHSERVER_ALLOWINSECURE", hasHttps ? "false" : "true");

                if (!string.IsNullOrWhiteSpace(configuredAdminPassword))
                {
                    env.Set("WEBPORTAL_INITIALADMINPASSWORD", configuredAdminPassword);
                }

                foreach (var endpoint in endpoints)
                {
                    env.Set(endpoint.EnvKey, endpoint.FinalUrl!);
                }

                await env.SaveAsync(envPath, cancellationToken);
                setupTask.Value = setupTask.MaxValue;
                setupTask.Description = "[green]Applied setup configuration[/]";
                setupTask.StopTask();
            });

        AnsiConsole.WriteLine();
        var summary = new StringBuilder();
        summary.AppendLine($"[bold green]Web Portal:[/]   {Markup.Escape(endpoints[0].FinalUrl ?? "")}");
        summary.AppendLine($"[bold green]Locator:[/]      {Markup.Escape(endpoints[1].FinalUrl ?? "")}");
        summary.AppendLine($"[bold green]Auth Server:[/]  {Markup.Escape(endpoints[2].FinalUrl ?? "")}");
        summary.AppendLine(CultureInfo.InvariantCulture, $"[bold green]Buildplates:[/]  {Markup.Escape(endpoints[5].FinalUrl ?? "")}:{baseBuildplatePort}-{baseBuildplatePort + buildplatePortCount - 1}/udp");

        if (!string.IsNullOrWhiteSpace(configuredAdminPassword))
        {
            summary.AppendLine();
            summary.AppendLine("[bold yellow]Initial Admin Account (first boot):[/]");
            summary.AppendLine("  Email:    [cyan]admin@solace.com[/]");
            summary.AppendLine($"  Password: [bold white]{Markup.Escape(configuredAdminPassword)}[/]");
        }

        if (!generatedNewOidcCerts)
        {
            summary.AppendLine();
            var rotateCertsHint = Program.IsInteractiveMenu
                ? "run 'solace setup --regenerate-certs' to rotate"
                : "pass --regenerate-certs to rotate";
            summary.AppendLine($"[grey]Existing OIDC certificates were preserved ({rotateCertsHint}).[/]");
        }

        AnsiConsole.Write(new Panel(summary.ToString().TrimEnd())
        {
            Header = new PanelHeader("[bold green] Setup Complete [/]"),
            Border = BoxBorder.Rounded,
        });

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold yellow]Optional Resource Pack (for clients without a patched pack):[/]");
        AnsiConsole.MarkupLine("- Download [link]https://cdn.mceserv.net/availableresourcepack/resourcepacks/dba38e59-091a-4826-b76a-a08d7de5a9e2-1301b0c257a311678123b9e7325d0d6c61db3c35[/] via Wayback Machine.");
        AnsiConsole.MarkupLine("- Replace the file in [cyan]staticdata/resourcepacks/genoa/[/] with the downloaded file.");

        if (useDomain && string.IsNullOrWhiteSpace(settings.Mode) && SystemdService.IsSystemdAvailable())
        {
            var existingUnit = await SystemdService.FindInstalledUnitAsync(workingDirectory, cancellationToken);
            if (existingUnit is null)
            {
                AnsiConsole.WriteLine();
                if (AnsiConsole.Confirm("Install a [bold cyan]systemd service[/] to manage Solace with systemctl and start on boot?", defaultValue: true))
                {
                    await ServiceCommand.PromptInstallAsync(workingDirectory, cancellationToken);
                }
            }
        }

        AnsiConsole.WriteLine();
        var startInstruction = Program.IsInteractiveMenu
            ? "Select [bold green]Start Server[/] to launch the server!"
            : "Run [bold green]solace start[/] to launch the server!";
        AnsiConsole.MarkupLine(startInstruction);

        return 0;
    }

    private static void CreateDirectories(string workingDirectory)
    {
        var dirs = new[]
        {
            "data",
            "data/object_store",
            "certs",
            "certs/web-portal",
            "staticdata/resourcepacks/genoa_cache",
            "staticdata/server_template_dir",
            "staticdata/server_template_dir/mods",
        };

        foreach (var relative in dirs)
        {
            Directory.CreateDirectory(Path.Combine(workingDirectory, relative));
        }

        EnsureBindMountPermissions(workingDirectory);

        var baseArchivePath = StaticDataMerger.GetBaseJsonArchivePath(workingDirectory);
        if (!File.Exists(baseArchivePath))
        {
            StaticDataMerger.SaveBaseJsonArchive(Path.Combine(workingDirectory, "staticdata"), baseArchivePath);
        }
    }

    public static void EnsureBindMountPermissions(string workingDirectory)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode RwDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                   UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                                   UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        const UnixFileMode RwFile = UnixFileMode.UserRead | UnixFileMode.UserWrite |
                                    UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
                                    UnixFileMode.OtherRead | UnixFileMode.OtherWrite;
        const UnixFileMode RoDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                   UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                   UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        TrySetUnixMode(Path.Combine(workingDirectory, "data"), RwDir);
        TrySetUnixMode(Path.Combine(workingDirectory, "data", "object_store"), RwDir);
        TrySetUnixMode(Path.Combine(workingDirectory, "staticdata", "resourcepacks", "genoa_cache"), RwDir);
        TrySetUnixMode(Path.Combine(workingDirectory, "certs"), RoDir);
        TrySetUnixMode(Path.Combine(workingDirectory, "certs", "web-portal"), RoDir);

        EnsureDirectoryTreeWritable(Path.Combine(workingDirectory, "staticdata", "server_template_dir"), RwDir, RwFile);
    }

    private static void EnsureDirectoryTreeWritable(string rootDirectory, UnixFileMode dirMode, UnixFileMode fileMode)
    {
        if (OperatingSystem.IsWindows() || !Directory.Exists(rootDirectory))
        {
            return;
        }

        var pending = new Stack<string>();
        pending.Push(rootDirectory);

        while (pending.Count > 0)
        {
            var currentDir = pending.Pop();
            TryEnsureUnixModeBits(currentDir, dirMode);

            try
            {
                foreach (var file in Directory.EnumerateFiles(currentDir))
                {
                    TryEnsureUnixModeBits(file, fileMode);
                }

                foreach (var subDirectory in Directory.EnumerateDirectories(currentDir))
                {
                    pending.Push(subDirectory);
                }
            }
            catch
            {
            }
        }
    }

    private static void TryEnsureUnixModeBits(string path, UnixFileMode requiredBits)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var current = File.GetUnixFileMode(path);
            if ((current & requiredBits) != requiredBits)
            {
                File.SetUnixFileMode(path, current | requiredBits);
            }
        }
        catch
        {
        }
    }

    private static void TrySetUnixMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows() || !Path.Exists(path))
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch
        {
        }
    }

    private static void ExtractMinecraftJarAssets(
        string workingDirectory,
        string jarPath,
        ProgressTask progressTask,
        CancellationToken cancellationToken)
    {
        var assetsDest = Path.Combine(workingDirectory, "staticdata", "resourcepacks", "java", "1. minecraft", "assets");
        Directory.CreateDirectory(assetsDest);

        var assetsRoot = Path.GetFullPath(assetsDest);
        if (!assetsRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            assetsRoot += Path.DirectorySeparatorChar;
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        using var archive = ZipFile.OpenRead(jarPath);
        var assetEntries = archive.Entries
            .Where(entry => entry.FullName.StartsWith("assets/", StringComparison.Ordinal) &&
                !entry.FullName.EndsWith('/') &&
                !entry.FullName.EndsWith('\\'))
            .ToList();

        progressTask.MaxValue = int.Max(1, assetEntries.Count);

        foreach (var entry in assetEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var destinationFile = Path.GetFullPath(Path.Combine(assetsRoot, entry.FullName["assets/".Length..]));
            if (!destinationFile.StartsWith(assetsRoot, comparison))
            {
                throw new IOException($"Archive entry '{entry.FullName}' resolves outside assets directory.");
            }

            var destinationDirectory = Path.GetDirectoryName(destinationFile);
            if (!string.IsNullOrEmpty(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            entry.ExtractToFile(destinationFile, overwrite: true);
            progressTask.Increment(1);
        }
    }

    private static int PromptPort(string promptText, int defaultPort, HashSet<int>? usedPorts)
        => AnsiConsole.Prompt(
            new TextPrompt<int>(promptText)
                .DefaultValue(defaultPort)
                .Validate(port =>
                {
                    if (port is < 1 or > 65535)
                    {
                        return ValidationResult.Error("[red]Port must be between 1 and 65535.[/]");
                    }

                    if (usedPorts is not null && usedPorts.Contains(port))
                    {
                        return ValidationResult.Error($"[red]Port {port} is already used by another service.[/]");
                    }

                    return ValidationResult.Success();
                }));
}
