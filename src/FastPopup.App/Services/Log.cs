using System.Diagnostics;
using System.IO;
using System.Text;
using FastPopup.Core.Settings;

namespace FastPopup.App.Services;

public enum LogLevel { Debug, Info, Warn, Error }

/// <summary>
/// Small append-only file log.
///
/// What is deliberately absent matters as much as what is here: queries are only written when the
/// app is started with <c>--debug</c>, and clipboard contents, captured text, cookies and response
/// bodies are never written at any level.
/// </summary>
public static class Log
{
    private static readonly Lock Gate = new();
    private static readonly StringBuilder Buffer = new();

    private static string? _path;
    private static LogLevel _minimum = LogLevel.Info;

    /// <summary>True when started with <c>--debug</c>; only then may query text be recorded.</summary>
    public static bool VerboseEnabled { get; private set; }

    public static void Initialise(bool verbose)
    {
        VerboseEnabled = verbose;
        _minimum = verbose ? LogLevel.Debug : LogLevel.Info;

        try
        {
            AppPaths.EnsureCreated();
            _path = Path.Combine(AppPaths.LogDirectory, $"fastpopup-{DateTime.Now:yyyyMMdd}.log");
            Prune();
        }
        catch (Exception)
        {
            _path = null; // Logging must never stop the app from running.
        }
    }

    public static void Debug(string message) => Write(LogLevel.Debug, message);

    public static void Info(string message) => Write(LogLevel.Info, message);

    public static void Warn(string message) => Write(LogLevel.Warn, message);

    public static void Error(string message, Exception? exception = null) =>
        Write(LogLevel.Error, exception is null ? message : $"{message} :: {exception.GetType().Name}: {exception.Message}");

    /// <summary>
    /// Records a query only in verbose mode. Everywhere else the length is logged instead, which
    /// is enough to debug capture problems without keeping a record of what the user read.
    /// </summary>
    public static string Redact(string? query) =>
        string.IsNullOrEmpty(query) ? "(empty)" : VerboseEnabled ? $"\"{query}\"" : $"({query.Length} chars)";

    private static void Write(LogLevel level, string message)
    {
        if (level < _minimum) return;

        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{level.ToString().ToUpperInvariant(),-5}] {message}";
        Trace.WriteLine(line);

        if (_path is null) return;

        lock (Gate)
        {
            try
            {
                Buffer.AppendLine(line);

                // Flush eagerly: a crash is exactly when the last lines matter most.
                File.AppendAllText(_path, Buffer.ToString(), Encoding.UTF8);
                Buffer.Clear();
            }
            catch (Exception)
            {
                // A locked or full disk must not take the app down.
            }
        }
    }

    /// <summary>Keeps a week of logs so the folder cannot grow without bound.</summary>
    private static void Prune()
    {
        try
        {
            var cutoff = DateTime.Now.AddDays(-7);

            foreach (var file in Directory.EnumerateFiles(AppPaths.LogDirectory, "fastpopup-*.log"))
            {
                if (File.GetLastWriteTime(file) < cutoff) File.Delete(file);
            }
        }
        catch (Exception)
        {
            // Housekeeping only.
        }
    }
}
