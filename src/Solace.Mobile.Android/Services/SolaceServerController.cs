using System;
using System.Collections.Generic;
using Android.Content;
using Microsoft.Extensions.Logging;

namespace Solace.Mobile.Android.Services;

public sealed class SolaceServerController
{
    public static SolaceServerController Instance { get; } = new();

    private const int MaxLogLines = 500;
    private readonly System.Threading.Lock _gate = new();
    private readonly Queue<string> _logs = new(MaxLogLines);

    public sealed class StatusChangedEventArgs(MobileServerState state, string message) : EventArgs
    {
        public MobileServerState State { get; } = state;
        public string Message { get; } = message;
    }

    public sealed class LogAppendedEventArgs(string line) : EventArgs
    {
        public string Line { get; } = line;
    }

    public MobileServerState State
    {
        get
        {
            lock (_gate)
            {
                return field;
            }
        }

        private set;
    } = MobileServerState.Stopped;

    public string StatusMessage
    {
        get
        {
            lock (_gate)
            {
                return field;
            }
        }

        private set;
    } = "Stopped";

    public event EventHandler<StatusChangedEventArgs>? StatusChanged;
    public event EventHandler<LogAppendedEventArgs>? LogAppended;

    public void UpdateStatus(MobileServerState state, string message)
    {
        lock (_gate)
        {
            State = state;
            StatusMessage = message;
        }

        AppendLog($"[status] {message}");
        StatusChanged?.Invoke(this, new StatusChangedEventArgs(state, message));
    }

    public void AppendLog(string line)
    {
        global::Android.Util.Log.Info("Solace", line);
        var stamped = $"{DateTime.Now:HH:mm:ss} {line}";
        lock (_gate)
        {
            if (_logs.Count >= MaxLogLines)
            {
                _logs.Dequeue();
            }

            _logs.Enqueue(stamped);
        }

        LogAppended?.Invoke(this, new LogAppendedEventArgs(stamped));
    }

    public string[] GetLogSnapshot()
    {
        lock (_gate)
        {
            return [.. _logs];
        }
    }

    public void ClearLogs()
    {
        lock (_gate)
        {
            _logs.Clear();
        }
    }

    public static void RequestStart(Context context)
    {
        var intent = new Intent(context, typeof(SolaceForegroundService));
        intent.SetAction(SolaceForegroundService.ActionStart);
        context.StartForegroundService(intent);
    }

    public static void RequestStop(Context context)
    {
        var intent = new Intent(context, typeof(SolaceForegroundService));
        intent.SetAction(SolaceForegroundService.ActionStop);
        context.StartService(intent);
    }

    public ILoggerFactory CreateLoggerFactory()
        => LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddProvider(new ControllerLoggerProvider(this));
        });

    private sealed class ControllerLoggerProvider(SolaceServerController controller) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName)
            => new ControllerLogger(controller, ShortenCategory(categoryName));

        public void Dispose() { }

        private static string ShortenCategory(string category)
        {
            var lastDot = category.LastIndexOf('.');
            return lastDot >= 0 && lastDot < category.Length - 1 ? category[(lastDot + 1)..] : category;
        }
    }

    private sealed class ControllerLogger(SolaceServerController controller, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var level = logLevel switch
            {
                LogLevel.Warning => "WRN",
                LogLevel.Error => "ERR",
                LogLevel.Critical => "CRT",
                _ => "INF",
            };

            var msg = formatter(state, exception);
            controller.AppendLog($"[{level}] {category}: {msg}");
            if (exception is not null)
            {
                controller.AppendLog($"[{level}] {exception.GetType().Name}: {exception.Message}");
            }
        }
    }
}
