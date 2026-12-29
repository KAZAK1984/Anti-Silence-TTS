using System.Text;

namespace GameTtsOverlay.Core.Logging;

public interface IAppLogger
{
    string LogsDirectory { get; }
    string LogFilePath { get; }

    void Info(string category, string message);
    void Warn(string category, string message);
    void Error(string category, string message, Exception? ex = null);
}

public sealed class NullAppLogger : IAppLogger
{
    public static readonly NullAppLogger Instance = new();

    public string LogsDirectory => string.Empty;
    public string LogFilePath => string.Empty;

    public void Info(string category, string message) { }
    public void Warn(string category, string message) { }
    public void Error(string category, string message, Exception? ex = null) { }
}

/// <summary>
/// Lightweight thread-safe rolling file logger for meaningful runtime events
/// (model calls, worker lifecycle, parameter changes, and errors).
/// </summary>
public sealed class FileAppLogger : IAppLogger
{
    public const string LogsFolderName = "logs";
    public const string DefaultLogFileName = "anti-silence.log";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private readonly object _sync = new();
    private readonly long _maxBytes;

    public string LogsDirectory { get; }
    public string LogFilePath { get; }

    public FileAppLogger(string? baseDirectory = null, long maxBytes = 2L * 1024 * 1024)
    {
        var dir = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;

        var cleanBase = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        LogsDirectory = Path.Combine(cleanBase, LogsFolderName);
        LogFilePath = Path.Combine(LogsDirectory, DefaultLogFileName);
        _maxBytes = Math.Max(64 * 1024, maxBytes);

        try
        {
            Directory.CreateDirectory(LogsDirectory);
            if (!File.Exists(LogFilePath))
            {
                File.WriteAllText(LogFilePath, string.Empty, Utf8NoBom);
            }
        }
        catch
        {
        }
    }

    public void Info(string category, string message) => Write("INFO", category, message);

    public void Warn(string category, string message) => Write("WARN", category, message);

    public void Error(string category, string message, Exception? ex = null)
    {
        var full = ex is null
            ? message
            : $"{message} | {ex.GetType().Name}: {ex.Message}";
        Write("ERROR", category, full);
    }

    private void Write(string level, string category, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        var cat = string.IsNullOrWhiteSpace(category) ? "App" : category.Trim();
        var singleLine = message.Replace("\r\n", " ").Replace('\n', ' ');
        var line = $"[{timestamp}] [{level}] [{cat}] {singleLine}{Environment.NewLine}";

        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(LogsDirectory);
                RotateIfNeededLocked();
                File.AppendAllText(LogFilePath, line, Utf8NoBom);
            }
            catch
            {
            }
        }
    }

    private void RotateIfNeededLocked()
    {
        try
        {
            if (!File.Exists(LogFilePath)) return;
            var info = new FileInfo(LogFilePath);
            if (info.Length < _maxBytes) return;

            var archivePath = Path.Combine(LogsDirectory, "anti-silence.old.log");
            if (File.Exists(archivePath))
            {
                File.Delete(archivePath);
            }

            File.Move(LogFilePath, archivePath);
        }
        catch
        {
        }
    }
}
