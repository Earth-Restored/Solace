using System.Runtime.InteropServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Solace.Host.AllInOne;

var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
    .AddJsonFile("appsettings.Development.json", optional: true, reloadOnChange: false)
    .AddEnvironmentVariables(prefix: "SOLACE_")
    .AddCommandLine(args)
    .Build();

var options = new SolaceAllInOneOptions();
configuration.GetSection("Solace").Bind(options);

using var loggerFactory = LoggerFactory.Create(logging =>
{
    logging.AddConfiguration(configuration.GetSection("Logging"));
    logging.AddSimpleConsole(console =>
    {
        console.TimestampFormat = "HH:mm:ss ";
        console.SingleLine = true;
    });
});

using var shutdownCts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    shutdownCts.Cancel();
};

PosixSignalRegistration? sigIntReg = null;
PosixSignalRegistration? sigTermReg = null;
if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsBrowser() && !OperatingSystem.IsIOS() && !OperatingSystem.IsTvOS())
{
    sigIntReg = PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
    {
        context.Cancel = true;
        shutdownCts.Cancel();
    });

    sigTermReg = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
    {
        context.Cancel = true;
        shutdownCts.Cancel();
    });
}

using var _sigIntDisposable = sigIntReg;
using var _sigTermDisposable = sigTermReg;

await using var host = new SolaceAllInOneHost(options, loggerFactory);

try
{
    await host.StartAsync(shutdownCts.Token);
    await Task.Delay(Timeout.InfiniteTimeSpan, shutdownCts.Token);
}
catch (OperationCanceledException) when (shutdownCts.IsCancellationRequested)
{
    // Normal shutdown
}

await host.StopAsync(CancellationToken.None);
