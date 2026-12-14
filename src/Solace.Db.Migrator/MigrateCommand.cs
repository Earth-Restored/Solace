using System.Reflection;
using Solace.Db.Migrator.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Solace.Db.Migrator;

public sealed class MigrateCommand : AsyncCommand<MigrationSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, MigrationSettings settings, CancellationToken cancellationToken)
    {
        var migratorVersion = Assembly.GetExecutingAssembly().GetName().Version!;
        var supportedVersion = typeof(Solace.Db.Earth.EarthDbContext).Assembly.GetName().Version!;

        if (!settings.SkipIntro)
        {
            AnsiConsole.Write(
                new Rule($"[bold blue]Solace Database Migrator[/] v{migratorVersion.ToString(3)}")
                    .RuleStyle("grey")
                    .LeftJustified());
            AnsiConsole.WriteLine();

            AnsiConsole.Write(
                new Panel(
                    new Markup(
                        $"""
                    1. Stop any running instance of the old Solace version ([bold cyan]v0.X.X[/]).
                    2. Run the new Solace version ([bold cyan]v{supportedVersion.ToString(3)}[/]) normally at least once to initialize the database schema.
                    3. 
                        a) If using Docker, start only [bold cyan]postgres[/] and [bold cyan]object-store[/].
                        b) If using AppHost, run [bold white on gray]dotnet run -- --migration-mode=true[/].
                    """
                    )
                )
                {
                    Header = new PanelHeader("[bold yellow] Prerequisites [/]"),
                    Border = BoxBorder.Rounded,
                    BorderStyle = new Style(Color.Yellow),
                    Padding = new Padding(1, 0, 1, 0)
                });
            AnsiConsole.WriteLine();

            AnsiConsole.MarkupLine("[grey]Press any key to continue...[/]");
            Console.ReadKey(intercept: true);

            AnsiConsole.WriteLine();
        }

        var oldPath = settings.OldPath;
        if (string.IsNullOrWhiteSpace(oldPath))
        {
            oldPath = AnsiConsole.Prompt(
                new TextPrompt<string>("[yellow]Enter path to old installation (folder with components, data, launcher, staticdata):[/]")
                    .Validate(path => Directory.Exists(path)
                        ? ValidationResult.Success()
                        : ValidationResult.Error("[red]Directory does not exist![/]")));
        }
        else if (!Directory.Exists(oldPath))
        {
            AnsiConsole.MarkupLine($"[red]Error: Specified old path directory '{oldPath}' does not exist![/]");
            return 1;
        }

        var postgresHost = settings.PostgresHost
            ?? AnsiConsole.Prompt(new TextPrompt<string>("[yellow]PostgreSQL Host:[/]").DefaultValue("localhost"));

        var postgresPort = settings.PostgresPort
            ?? AnsiConsole.Prompt(new TextPrompt<int>("[yellow]PostgreSQL Port:[/]"));

        var postgresUser = settings.PostgresUser
            ?? AnsiConsole.Prompt(new TextPrompt<string>("[yellow]PostgreSQL User:[/]").DefaultValue("postgres"));

        var postgresPassword = settings.PostgresPassword
            ?? AnsiConsole.Prompt(new TextPrompt<string>("[yellow]PostgreSQL Password:[/]").Secret());

        var objectStoreEndpoint = settings.ObjectStoreEndpoint
            ?? AnsiConsole.Prompt(new TextPrompt<string>("[yellow]Object Store Endpoint (http://localhost:XXXX/):[/]"));

        AnsiConsole.WriteLine();

        var confirmed = settings.AutoConfirm || AnsiConsole.Confirm("[bold green]Start migration with these settings?[/]", defaultValue: true);
        if (!confirmed)
        {
            AnsiConsole.MarkupLine("[bold red]Migration canceled by user.[/]");
            return 0;
        }

        AnsiConsole.WriteLine();

        var options = new SolaceMigrationOptions
        {
            OldPath = oldPath,
            PostgresHost = postgresHost,
            PostgresPort = postgresPort,
            PostgresUsername = postgresUser,
            PostgresPassword = postgresPassword,
            ObjectStoreEndpoint = objectStoreEndpoint,
        };

        try
        {
            await AnsiConsole.Progress()
                .AutoClear(false)
                .Columns(
                [
                    new TaskDescriptionColumn(),
                    new ProgressBarColumn(),
                    new PercentageColumn(),
                    new RemainingTimeColumn(),
                    new SpinnerColumn(),
                ])
                .StartAsync(async ctx =>
                {
                    ProgressTask? currentTask = null;
                    SolaceMigrationStage? currentStage = null;

                    var progress = new SynchronousProgress<SolaceMigrationProgress>(report =>
                    {
                        if (report.Stage != currentStage)
                        {
                            if (currentTask is not null)
                            {
                                currentTask.IsIndeterminate = false;
                                currentTask.Value = currentTask.MaxValue;
                                currentTask.Description = currentStage switch
                                {
                                    SolaceMigrationStage.Connecting => "[bold green]Connected to databases & services[/]",
                                    SolaceMigrationStage.MigratingWebDatabase => "[bold green]Migrated Web Database[/]",
                                    SolaceMigrationStage.MigratingEarthDatabase => "[bold green]Migrated Earth Database[/]",
                                    SolaceMigrationStage.MigratingObjectStore => "[bold green]Migrated Object Store Files[/]",
                                    SolaceMigrationStage.Committing => "[bold green]Committed Database Transactions[/]",
                                    _ => currentTask.Description,
                                };
                            }

                            currentStage = report.Stage;

                            if (report.Stage is SolaceMigrationStage.Completed)
                            {
                                currentTask = null;
                                return;
                            }

                            var max = report.TotalItems is > 0 ? report.TotalItems.Value : 100;
                            currentTask = ctx.AddTask($"[bold cyan]{Markup.Escape(report.Message)}[/]", maxValue: max);
                            currentTask.IsIndeterminate = report.TotalItems is null;
                        }

                        if (currentTask is not null && report.CompletedItems is { } completed && report.TotalItems is { } total)
                        {
                            if (total == 0)
                            {
                                currentTask.IsIndeterminate = false;
                                currentTask.MaxValue = 1;
                                currentTask.Value = 1;
                                currentTask.Description = $"[yellow]{Markup.Escape(report.Message)}[/]";
                            }
                            else
                            {
                                currentTask.IsIndeterminate = false;
                                currentTask.MaxValue = total;
                                currentTask.Value = completed;
                            }
                        }
                    });

                    var engine = new SolaceMigrationEngine();
                    await engine.MigrateAsync(options, progress, cancellationToken);
                });

            AnsiConsole.WriteLine();
            AnsiConsole.Write(new Panel(new Markup("""
                [bold green]Migration completed successfully![/]
                [bold gray]Note: user roles need to be migrated manually[/]
                """))
            {
                Border = BoxBorder.Rounded,
                Padding = new Padding(1, 1, 1, 1),
            });

            return 0;
        }
        catch (Exception exception)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.Write(new Rule("[bold red]Migration Failed[/]").RuleStyle("red"));
            AnsiConsole.WriteException(exception, ExceptionFormats.ShortenEverything | ExceptionFormats.ShowLinks);
            return 1;
        }
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value)
            => handler(value);
    }
}
