using System.Buffers;
using Microsoft.Extensions.Logging;

namespace Solace.Buildplate.Launcher;

internal sealed partial class SubprocessLogger
{
    private static readonly SearchValues<string> _levelMarkers = SearchValues.Create(["/FATAL]", "/ERROR]", "/WARN]", "/INFO]", "/DEBUG]", "/TRACE]"], StringComparison.OrdinalIgnoreCase);

    private readonly ILogger _logger;

    public SubprocessLogger(ILogger logger)
    {
        _logger = logger;
    }

    public bool IsEnabled(LogLevel level)
        => _logger.IsEnabled(level);

    public void Forward(string? line, bool isErrorStream)
    {
        if (string.IsNullOrEmpty(line))
        {
            return;
        }

        switch (DetectLogLevel(line, isErrorStream))
        {
            case LogLevel.Critical:
                LogGenericCritical(line);
                break;
            case LogLevel.Error:
                LogGenericError(line);
                break;
            case LogLevel.Warning:
                LogGenericWarning(line);
                break;
            case LogLevel.Debug:
                LogGenericDebug(line);
                break;
            case LogLevel.Trace:
                LogGenericTrace(line);
                break;
            default:
                LogGenericInfo(line);
                break;
        }
    }

    private static LogLevel DetectLogLevel(ReadOnlySpan<char> line, bool isErrorStream)
    {
        switch (line[0])
        {
            case 'S' or 's' when isErrorStream && line.StartsWith("SLF4J:", StringComparison.OrdinalIgnoreCase):
                return LogLevel.Warning;
            case 'F' or 'f' when line.StartsWith("FATAL", StringComparison.OrdinalIgnoreCase):
                return LogLevel.Critical;
            case 'E' or 'e' when line.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase):
                return LogLevel.Error;
            case 'W' or 'w' when line.StartsWith("WARN", StringComparison.OrdinalIgnoreCase):
                return LogLevel.Warning;
            case 'I' or 'i' when line.StartsWith("INFO", StringComparison.OrdinalIgnoreCase):
                return LogLevel.Information;
            case 'D' or 'd' when line.StartsWith("DEBUG", StringComparison.OrdinalIgnoreCase):
                return LogLevel.Debug;
            case 'T' or 't' when line.StartsWith("TRACE", StringComparison.OrdinalIgnoreCase):
                return LogLevel.Trace;
        }

        var markerIndex = line.IndexOfAny(_levelMarkers);
        if (markerIndex >= 0)
        {
            switch (line[markerIndex + 1])
            {
                case 'F' or 'f': return LogLevel.Critical;
                case 'E' or 'e': return LogLevel.Error;
                case 'W' or 'w': return LogLevel.Warning;
                case 'I' or 'i': return LogLevel.Information;
                case 'D' or 'd': return LogLevel.Debug;
                case 'T' or 't': return LogLevel.Trace;
            }
        }

        return isErrorStream ? LogLevel.Error : LogLevel.Information;
    }

    [LoggerMessage(Level = LogLevel.Trace, Message = "{Message}")]
    private partial void LogGenericTrace(string Message);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Message}")]
    private partial void LogGenericDebug(string Message);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Message}")]
    private partial void LogGenericInfo(string Message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Message}")]
    private partial void LogGenericWarning(string Message);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Message}")]
    private partial void LogGenericError(string Message);

    [LoggerMessage(Level = LogLevel.Critical, Message = "{Message}")]
    private partial void LogGenericCritical(string Message);
}
