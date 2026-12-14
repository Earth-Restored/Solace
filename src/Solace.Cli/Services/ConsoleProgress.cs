using Spectre.Console;

namespace Solace.Cli.Services;

internal static class ConsoleProgress
{
    public static Progress CreateDownloadProgress()
        => AnsiConsole.Progress()
            .AutoClear(false)
            .Columns(
            [
                new TaskDescriptionColumn(),
                new ProgressBarColumn(),
                new PercentageColumn(),
                new DownloadedColumn(),
                new TransferSpeedColumn(),
                new RemainingTimeColumn(),
                new SpinnerColumn(Spinner.Known.Dots),
            ]);

    public static Progress CreateTaskProgress()
        => AnsiConsole.Progress()
            .AutoClear(false)
            .Columns(
            [
                new TaskDescriptionColumn(),
                new ProgressBarColumn(),
                new PercentageColumn(),
                new RemainingTimeColumn(),
                new SpinnerColumn(Spinner.Known.Dots),
            ]);
}
