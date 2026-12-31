using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using BitcoderCZ.IO;
using Microsoft.Extensions.Logging;
using Solace.Buildplate.Common;
using Solace.Buildplate.Connector.Model;
using Solace.Common;
using Solace.EventBus.Client;

namespace Solace.Buildplate.Launcher;

internal sealed partial class Starter : IAsyncDisposable
{
    private readonly EventBusClient _eventBusClient;
    public readonly ushort PublicPort;
    private readonly string _eventBusConnectionString;

    private readonly AbsoluteFile _fountainBridgeJar;
    private readonly AbsoluteDirectory _serverTemplateDir;
    private readonly RelativeFile _fabricJarName;
    private readonly AbsoluteFile _connectorPluginJar;
    private readonly ILogger<Starter> _logger;
    private readonly SubprocessLogger _serverLogger;
    private readonly SubprocessLogger _bridgeLogger;

    public const ushort SERVER_INTERNAL_PORT = 25565;
    public const string FABRIC_QUEUE_NAME = "fabric_server";
    public const string BUILDPLATES_QUEUE_NAME = "buildplates";

    private readonly IReadOnlyList<string> _fabricJavaOptions;
    private readonly IReadOnlyList<string> _bridgeJavaOptions;

    private readonly AbsoluteDirectory _baseDir;
    private readonly bool _ownsTempBaseDir;
    private AbsoluteDirectory _serverWorkDir = null!;
    private AbsoluteDirectory _bridgeWorkDir = null!;

    private ConsoleProcess? _serverProcess;
    private ConsoleProcess? _bridgeProcess;
    private bool _shuttingDown;
    private readonly ReentrantAsyncLock.ReentrantAsyncLock _subprocessLock = new();
    private readonly TaskCompletionSource<bool> _serverReadyTcs = new();

    private Subscriber? _fabricSubscriber;

    public string PublicAddress { get; }
    public string JavaCmd { get; }
    public string FountainBridgeJarPath
        => _fountainBridgeJar.Value;
    public string? BedrockAuthPublicKey { get; set; }
    public bool RequireBedrockChainAuth { get; set; }
    public int MaxPlayers { get; set; } = 100;
    public Func<Task>? OnServerUnexpectedExit { get; set; }

    public Starter(EventBusClient eventBusClient, string eventBusConnectionString, string publicAddress, ushort publicPort, string javaCmd, string bridgeJar, AbsoluteDirectory serverTemplateDir, string fabricJarName, string connectorPluginJar, ILoggerFactory loggerFactory, ILogger<Starter> logger, string? runtimeDirectory = null, IReadOnlyList<string>? fabricJavaOptions = null, IReadOnlyList<string>? bridgeJavaOptions = null)
    {
        _eventBusClient = eventBusClient;
        _eventBusConnectionString = eventBusConnectionString;
        PublicAddress = publicAddress;
        PublicPort = publicPort;
        JavaCmd = javaCmd;

        _fountainBridgeJar = new AbsoluteFile(Path.GetFullPath(bridgeJar));
        _serverTemplateDir = serverTemplateDir;
        _fabricJarName = new RelativeFile(fabricJarName);
        _connectorPluginJar = new AbsoluteFile(Path.GetFullPath(connectorPluginJar));
        _logger = logger;
        _serverLogger = new SubprocessLogger(loggerFactory.CreateLogger("FabricServer"));
        _bridgeLogger = new SubprocessLogger(loggerFactory.CreateLogger("FountainBridge"));
        _fabricJavaOptions = fabricJavaOptions ?? [];
        _bridgeJavaOptions = bridgeJavaOptions ?? [];

        if (string.IsNullOrWhiteSpace(runtimeDirectory))
        {
            _baseDir = new AbsoluteDirectory(Directory.CreateTempSubdirectory("solace-server-runtime-").FullName);
            _ownsTempBaseDir = true;
        }
        else
        {
            _baseDir = new AbsoluteDirectory(Path.GetFullPath(runtimeDirectory));
            _ownsTempBaseDir = false;
        }
    }

    [SupportedOSPlatform("android")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("windows")]
    public async Task StartAsync()
    {
        var resolvedFabricJar = Program.ResolveVersionedFile((Program.StaticDataPath / "server_template_dir" / _fabricJarName).Value, Constants.GameVersion, _logger)
            ?? throw new InvalidOperationException("Fabric JAR not found in server template directory");

        var fabricJarFileName = Path.GetFileName(resolvedFabricJar);

        _baseDir.Create();
        _serverWorkDir = _baseDir / "server";
        _bridgeWorkDir = _baseDir / "bridge";
        _serverWorkDir.Create();
        _bridgeWorkDir.Create();

        await SetupServerFilesAsync(fabricJarFileName);
        SetupBridgeFiles();

        _fabricSubscriber = await _eventBusClient.AddSubscriberAsync(FABRIC_QUEUE_NAME,
            HandleFabricServerEvent,
            async exception =>
            {
                LogFabricServerSubscriberError(exception);
            });

        await StartServerProcessAsync(fabricJarFileName);
        await StartBridgeProcessAsync();
    }

    private Task HandleFabricServerEvent(SubscriberEvent @event, CancellationToken cancellationToken)
    {
        if (@event.Type is "started")
        {
            LogFabricServerReady();
            _serverReadyTcs.TrySetResult(true);
        }

        return Task.CompletedTask;
    }

    public async Task WaitForServerReadyAsync()
        => await _serverReadyTcs.Task;

    [SupportedOSPlatform("android")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("windows")]
    private async Task StartServerProcessAsync(string fabricJarName)
    {
        await using (await _subprocessLock.LockAsync(CancellationToken.None))
        {
            if (_shuttingDown || _serverProcess is not null)
            {
                return;
            }

            LogStartingServerProcess();

            try
            {
                _serverProcess = new ConsoleProcess(JavaCmd, useShellExecute: false, redirect: true);
                _serverProcess.StandartTextReceived += (_, e) => _serverLogger.Forward(e.Data, isErrorStream: false);
                _serverProcess.ErrorTextReceived += (_, e) => _serverLogger.Forward(e.Data, isErrorStream: true);

                var serverLogLevel = GetEffectiveLogLevel(_serverLogger).ToLowerInvariant();
                string[] serverArgs =
                [
                    .. _fabricJavaOptions,
                    $"-Dfabric.log.level={serverLogLevel}",
                    "-jar", fabricJarName,
                    "-nogui"
                ];

                _serverProcess.Execute(_serverWorkDir.Value, serverArgs);
                LogServerProcessStarted(_serverProcess.Id);

                _ = Task.Run(async () =>
                {
                    await _serverProcess.WaitForExitAsync();
                    await using (await _subprocessLock.LockAsync(CancellationToken.None))
                    {
                        var exitCode = _serverProcess.ExitCodeText;
                        _serverProcess.Dispose();
                        _serverProcess = null;

                        if (!_shuttingDown)
                        {
                            LogServerProcessUnexpectedExit(exitCode);
                            if (OnServerUnexpectedExit is { } onUnexpectedExit)
                            {
                                try
                                {
                                    await onUnexpectedExit();
                                }
                                catch (Exception exception)
                                {
                                    LogServerUnexpectedExitHandlerError(exception);
                                }
                            }

                            await Task.Delay(2000);
                            if (!_shuttingDown)
                            {
                                await StartServerProcessAsync(fabricJarName);
                            }
                        }
                        else
                        {
                            LogServerProcessFinished(exitCode);
                        }
                    }
                });
            }
            catch (Exception exception)
            {
                LogServerProcessStartError(exception);
            }
        }
    }

    [SupportedOSPlatform("android")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("windows")]
    private async Task StartBridgeProcessAsync()
    {
        await using (await _subprocessLock.LockAsync(CancellationToken.None))
        {
            if (_shuttingDown || _bridgeProcess is not null)
            {
                return;
            }

            LogStartingBridgeProcess();

            try
            {
                var connectorPluginArg = JsonSerializer.Serialize(new ConnectorPluginArg(
                    _eventBusConnectionString,
                    BUILDPLATES_QUEUE_NAME
                ), AppJsonContext.Default.ConnectorPluginArg);

                _bridgeProcess = new ConsoleProcess(JavaCmd, useShellExecute: false, redirect: true);
                _bridgeProcess.StandartTextReceived += (_, e) => _bridgeLogger.Forward(e.Data, isErrorStream: false);
                _bridgeProcess.ErrorTextReceived += (_, e) => _bridgeLogger.Forward(e.Data, isErrorStream: true);

                var bridgeLogLevel = GetEffectiveLogLevel(_bridgeLogger);

                List<string> bridgeArgs = [
                    .. _bridgeJavaOptions,
                    $"-Dfountain.logLevel={bridgeLogLevel}",
                    "-jar", _fountainBridgeJar.Value,
                    "-port", PublicPort.ToString(CultureInfo.InvariantCulture),
                    "-serverAddress", "127.0.0.1",
                    "-serverPort", SERVER_INTERNAL_PORT.ToString(CultureInfo.InvariantCulture),
                    "-connectorPluginJar", _connectorPluginJar.Value,
                    "-connectorPluginClass", "earthrestored.solace.buildplate.connector.plugin.SolaceConnectorPlugin",
                    "-connectorPluginArg", connectorPluginArg,
                    "-useUUIDAsUsername",
                    "-logLevel", bridgeLogLevel,
                ];

                if (!string.IsNullOrWhiteSpace(BedrockAuthPublicKey))
                {
                    bridgeArgs.Add("-authPublicKey");
                    bridgeArgs.Add(BedrockAuthPublicKey);
                }
                else if (RequireBedrockChainAuth)
                {
                    bridgeArgs.Add("-requireChainAuth");
                }

                _bridgeProcess.Execute(_bridgeWorkDir.Value, [.. bridgeArgs]);

                LogBridgeProcessStarted(_bridgeProcess.Id);

                _ = Task.Run(async () =>
                {
                    await _bridgeProcess.WaitForExitAsync();
                    await using (await _subprocessLock.LockAsync(CancellationToken.None))
                    {
                        var exitCode = _bridgeProcess.ExitCodeText;
                        _bridgeProcess.Dispose();
                        _bridgeProcess = null;

                        if (!_shuttingDown)
                        {
                            LogBridgeProcessUnexpectedExit(exitCode);
                            // auto-restart if unexpectedly exited
                            await Task.Delay(2000);
                            if (!_shuttingDown)
                            {
                                await StartBridgeProcessAsync();
                            }
                        }
                        else
                        {
                            LogBridgeProcessFinished(exitCode);
                        }
                    }
                });
            }
            catch (Exception exception)
            {
                LogBridgeProcessStartError(exception);
            }
        }
    }

    private async Task SetupServerFilesAsync(string fabricJarName)
    {
        CopyServerFile(_serverTemplateDir / new RelativeFile(fabricJarName), _serverWorkDir / new RelativeFile(fabricJarName), false);
        CopyServerFile(_serverTemplateDir / ".fabric" / "server", _serverWorkDir / ".fabric" / "server", true);
        CopyServerFile(_serverTemplateDir / "libraries", _serverWorkDir / "libraries", true);
        CopyServerFile(_serverTemplateDir / "versions", _serverWorkDir / "versions", true);
        CopyServerFile(_serverTemplateDir / "mods", _serverWorkDir / "mods", true);

        await (_serverWorkDir / new RelativeFile("eula.txt")).WriteAllTextAsync("eula=true");

        var serverProperties = new StringBuilder()
            .Append("online-mode=false\n")
            .Append("enforce-secure-profile=false\n")
            .Append("sync-chunk-writes=false\n")
            .Append("spawn-protection=0\n")
            .Append("enable-command-block=false\n")
            .Append("allow-nether=false\n")
            .Append("server-ip=127.0.0.1\n")
            .Append(CultureInfo.InvariantCulture, $"server-port={SERVER_INTERNAL_PORT}\n")
            .Append(CultureInfo.InvariantCulture, $"max-players={Math.Max(1, MaxPlayers)}\n")
            .Append("gamemode=survival\n")
            .Append(CultureInfo.InvariantCulture, $"solace-event-bus-address={_eventBusConnectionString}\n")
            .Append(CultureInfo.InvariantCulture, $"solace-event-bus-queue-name={FABRIC_QUEUE_NAME}\n")
            .ToString();

        await (_serverWorkDir / new RelativeFile("server.properties")).WriteAllTextAsync(serverProperties);
    }

    private static void SetupBridgeFiles()
    {
        // empty
    }

    private static bool CopyServerFile(IAbsolutePath src, IAbsolutePath dst, bool directory)
    {
        if (!src.Exists)
        {
            return false;
        }

        if (directory)
        {
            ((AbsoluteDirectory)src).CopyContentsTo((AbsoluteDirectory)dst, true, true);
        }
        else
        {
            ((AbsoluteFile)src).CopyTo((AbsoluteFile)dst, true);
        }

        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await using (await _subprocessLock.LockAsync(CancellationToken.None))
        {
            _shuttingDown = true;

            if (_fabricSubscriber is not null)
            {
                await _fabricSubscriber.DisposeAsync();
            }

            if (_bridgeProcess is not null)
            {
                LogWaitingForBridgeToShutDown();
                await _bridgeProcess.StopAndWaitAsync(_logger);
                _bridgeProcess.Dispose();
                _bridgeProcess = null;
            }

            if (_serverProcess is not null)
            {
                LogAskingTheServerToShutDown();
                await _serverProcess.StopNoWaitAsync(_logger);
                _serverProcess.Dispose();
                _serverProcess = null;
            }

            if (_ownsTempBaseDir && Directory.Exists(_baseDir.Value))
            {
                try
                {
                    Directory.Delete(_baseDir.Value, recursive: true);
                }
                catch
                {
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Fabric server subscriber error")]
    private partial void LogFabricServerSubscriberError(Exception? exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fabric Minecraft server is ready")]
    private partial void LogFabricServerReady();

    [LoggerMessage(Level = LogLevel.Information, Message = "Starting persistent Fabric server process")]
    private partial void LogStartingServerProcess();

    [LoggerMessage(Level = LogLevel.Information, Message = "Persistent Fabric server process started, PID: {Pid}")]
    private partial void LogServerProcessStarted(int Pid);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not start server process")]
    private partial void LogServerProcessStartError(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Persistent Fabric server unexpectedly terminated with exit code {ExitCode}")]
    private partial void LogServerProcessUnexpectedExit(string ExitCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error while invalidating instances after unexpected Fabric server exit")]
    private partial void LogServerUnexpectedExitHandlerError(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Persistent Fabric server has finished with exit code {ExitCode}")]
    private partial void LogServerProcessFinished(string ExitCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Starting persistent Fountain bridge process")]
    private partial void LogStartingBridgeProcess();

    [LoggerMessage(Level = LogLevel.Information, Message = "Persistent Fountain bridge process started, PID: {Pid}")]
    private partial void LogBridgeProcessStarted(int Pid);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not start bridge process")]
    private partial void LogBridgeProcessStartError(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Persistent Fountain bridge unexpectedly terminated with exit code {ExitCode}")]
    private partial void LogBridgeProcessUnexpectedExit(string ExitCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Persistent Fountain bridge has finished with exit code {ExitCode}")]
    private partial void LogBridgeProcessFinished(string ExitCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Waiting for bridge to shut down")]
    private partial void LogWaitingForBridgeToShutDown();

    [LoggerMessage(Level = LogLevel.Information, Message = "Asking the server to shut down")]
    private partial void LogAskingTheServerToShutDown();

    private static string GetEffectiveLogLevel(SubprocessLogger logger)
    {
        if (logger.IsEnabled(LogLevel.Trace))
        {
            return "TRACE";
        }

        if (logger.IsEnabled(LogLevel.Debug))
        {
            return "DEBUG";
        }

        if (logger.IsEnabled(LogLevel.Information))
        {
            return "INFO";
        }

        if (logger.IsEnabled(LogLevel.Warning))
        {
            return "WARN";
        }

        if (logger.IsEnabled(LogLevel.Error))
        {
            return "ERROR";
        }

        if (logger.IsEnabled(LogLevel.Critical))
        {
            return "FATAL";
        }

        return "OFF";
    }
}
