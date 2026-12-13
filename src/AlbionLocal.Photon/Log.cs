namespace AlbionLocal.Photon;

public enum LogLevel { Trace, Debug, Info, Warn, Error }

/// <summary>
/// Minimal console logger (no external packages); <see cref="SetFile"/> also appends every line to a file. The file gets each line at once,
/// in order, under the logger's lock; the console gets it from a writer thread of its own through a bounded queue
/// (<see cref="ConsoleQueue"/> lines), so a console that stops taking output (a Windows console with a QuickEdit selection, a paused
/// terminal, a slow one) never holds up a thread that logs, the world thread under the world lock included (public issue #28). When the
/// queue is full a line is dropped from the console only, counted, and the count is printed once the console takes lines again;
/// <see cref="Flush"/> (at <see cref="SetFile"/> null, at process exit) waits for the queue.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _file;
    private static FileStream? _fileLock;
    private static string? _filePath;
    private static long _fileBytes;
    private static long _rotateBytes = RotateBytes;

    public static LogLevel Level { get; set; } = LogLevel.Info;

    public static void Write(LogLevel level, string source, string message)
    {
        if (level < Level) return;
        Emit(level, source, message);
    }

    /// <summary>An info line written whatever <see cref="Level"/> says (replies to console commands).</summary>
    public static void Always(string source, string message) => Emit(LogLevel.Info, source, message);

    /// <summary>
    /// Size (counted in characters while running) at which the log file is renamed to "&lt;file&gt;.1", replacing an
    /// older one, and started anew: at <see cref="SetFile"/> and while running, so long -v/-vv runs (a dump per request)
    /// cannot fill the disk.
    /// </summary>
    public const long RotateBytes = 16 << 20;

    /// <summary>
    /// Appends every following line to <paramref name="path"/> too (created with its folder; one writer, shared for
    /// reading, so it can be followed with tail -F while the server runs); null closes the file. A file that cannot be
    /// opened, e.g. the one a server already running here writes, is reported on the console and logging goes on
    /// without it. <paramref name="rotateBytes"/>: see <see cref="RotateBytes"/>.
    /// </summary>
    public static void SetFile(string? path, long rotateBytes = RotateBytes)
    {
        Flush(TimeSpan.FromSeconds(2)); // the console has had what was logged before (a shutdown closes the file with null)
        lock (Gate)
        {
            CloseFile();
            _filePath = null;
            if (path is null) return;
            _rotateBytes = rotateBytes;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                // FileShare.None on a separate lock file provides exclusive
                // ownership on Windows and Linux, including during rotation.
                // Never delete the lock file: another process may hold it.
                _fileLock = new FileStream(path + ".lock",
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                OpenFile(path);
                var header = $"---- {DateTime.Now:yyyy-MM-dd HH:mm:ss} log opened";
                _file!.WriteLine(header);
                _fileBytes += header.Length + Environment.NewLine.Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                CloseFile();
                _filePath = null;
                ToConsole($"{DateTime.Now:HH:mm:ss.fff} Warn  [log] cannot write {path}: {e.Message}; console only", ConsoleColor.Yellow);
            }
        }
    }

    /// <summary>
    /// Opens the file for appending, renamed first when it has reached the limit. Write sharing is denied: two appending
    /// handles each keep their own offset and write over each other's lines (a second server started next to a running
    /// one opens the log before it fails on the port).
    /// </summary>
    private static void OpenFile(string path)
    {
        FileStream Open() => new(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
        var stream = Open();
        if (stream.Length >= _rotateBytes)
        {
            stream.Dispose();
            try { File.Move(path, path + ".1", overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ToConsole($"{DateTime.Now:HH:mm:ss.fff} Warn  [log] cannot rename {path}: {e.Message}; it keeps growing", ConsoleColor.Yellow);
            }
            stream = Open();
        }
        _file = new StreamWriter(stream) { AutoFlush = true };
        _filePath = path;
        // A file that could not be renamed is tried again after another limit's worth of lines.
        _fileBytes = stream.Length < _rotateBytes ? stream.Length : 0;
    }

    // Release ownership only when file logging ends, not during rotation.
    private static void CloseFile()
    {
        try { _file?.Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ToConsole($"{DateTime.Now:HH:mm:ss.fff} Warn  [log] closing file: {e.Message}", ConsoleColor.Yellow);
        }
        finally
        {
            _file = null;
            _fileLock?.Dispose();
            _fileLock = null;
        }
    }

    private static long _writingSince; // Environment.TickCount64 + 1 while a line is being written under the lock, 0 otherwise
    private static long _consoleSince; // the same for the console writer's line

    /// <summary>
    /// How long the line being written under the logger's lock (its file write) has taken so far (zero when none is): every thread that logs
    /// waits behind it, the world thread too while it holds the world lock. The server's watchdog reads this without the lock. The console
    /// no longer counts here (<see cref="ConsoleWritingFor"/>): it has a writer of its own.
    /// </summary>
    public static TimeSpan WritingFor => Since(ref _writingSince);

    /// <summary>How long the console writer has been on its line (a paused console: it waits there; nobody else does).</summary>
    public static TimeSpan ConsoleWritingFor => Since(ref _consoleSince);

    private static TimeSpan Since(ref long stamp) => Interlocked.Read(ref stamp) is var since and > 0
        ? TimeSpan.FromMilliseconds(Environment.TickCount64 + 1 - since) : TimeSpan.Zero;

    /// <summary>The lines the console's queue holds at most; more are dropped from the console (never from the file) and counted.</summary>
    public const int ConsoleQueue = 10000;

    /// <summary>The console lines dropped so far because its queue was full (the file has them).</summary>
    public static long ConsoleDropped => Interlocked.Read(ref _dropped);

    private static long _dropped, _droppedTold, _pending;

    private readonly record struct ConsoleLine(string Text, ConsoleColor Color, TextWriter To);

    private static readonly System.Collections.Concurrent.BlockingCollection<ConsoleLine> Console_ = new(ConsoleQueue);

    private static readonly Lazy<Thread> ConsoleWriter = new(() =>
    {
        var t = new Thread(WriteConsole) { Name = "log console", IsBackground = true };
        t.Start();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush(TimeSpan.FromSeconds(2));
        return t;
    });

    /// <summary>The console writer: each queued line to the console it was logged for, in order, with its colour.</summary>
    private static void WriteConsole()
    {
        foreach (var line in Console_.GetConsumingEnumerable())
        {
            Interlocked.Exchange(ref _consoleSince, Environment.TickCount64 + 1);
            try
            {
                if (Interlocked.Read(ref _dropped) is var dropped && dropped != _droppedTold)
                {
                    line.To.WriteLine($"{DateTime.Now:HH:mm:ss.fff} Warn  [log] {dropped - _droppedTold} line(s) left out here: the console did not keep up (they are in the log file)");
                    _droppedTold = dropped;
                }
                var old = Console.ForegroundColor;
                Console.ForegroundColor = line.Color;
                line.To.WriteLine(line.Text);
                Console.ForegroundColor = old;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { /* a closed console: the file has the line */ }
            finally
            {
                Interlocked.Exchange(ref _consoleSince, 0);
                Interlocked.Decrement(ref _pending);
            }
        }
    }

    /// <summary>A line for the console writer; dropped (and counted) when its queue is full, never waited for.</summary>
    private static void ToConsole(string line, ConsoleColor color)
    {
        _ = ConsoleWriter.Value;
        Interlocked.Increment(ref _pending);
        if (Console_.TryAdd(new ConsoleLine(line, color, Console.Out))) return;
        Interlocked.Decrement(ref _pending);
        Interlocked.Increment(ref _dropped);
    }

    /// <summary>Waits until the console writer has written every queued line, at most <paramref name="timeout"/> (a stuck console must not stop the exit).</summary>
    public static void Flush(TimeSpan timeout)
    {
        var end = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Interlocked.Read(ref _pending) > 0 && Environment.TickCount64 < end) Thread.Sleep(5);
    }

    /// <summary>
    /// <paramref name="line"/> appended to "&lt;log file&gt;.watchdog.txt" without the logger's lock (it may be the one that is stuck); nothing
    /// without a log file. For the server's watchdog.
    /// </summary>
    public static void WriteAside(string line)
    {
        if (Volatile.Read(ref _filePath) is not { } path) return;
        try { File.AppendAllText(path + ".watchdog.txt", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Emit(LogLevel level, string source, string message)
    {
        lock (Gate)
        {
            Interlocked.Exchange(ref _writingSince, Environment.TickCount64 + 1);
            try
            {
                var line = $"{DateTime.Now:HH:mm:ss.fff} {level,-5} [{source}] {message}";
                ToConsole(line, level switch
                {
                    LogLevel.Trace => ConsoleColor.DarkGray,
                    LogLevel.Debug => ConsoleColor.Gray,
                    LogLevel.Warn => ConsoleColor.Yellow,
                    LogLevel.Error => ConsoleColor.Red,
                    _ => ConsoleColor.White,
                });
                if (_file is null) return;
                try
                {
                    _file.WriteLine(line);
                    if ((_fileBytes += line.Length + Environment.NewLine.Length) >= _rotateBytes)
                    {
                        _file.Dispose();
                        _file = null;
                        OpenFile(_filePath!);
                    }
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException)
                {
                    // A full disk or a removed drive: say so once and go on with the console.
                    CloseFile();
                    ToConsole($"{DateTime.Now:HH:mm:ss.fff} Warn  [log] writing {_filePath} failed: {e.Message}; console only", ConsoleColor.Yellow);
                }
            }
            finally { Interlocked.Exchange(ref _writingSince, 0); }
        }
    }

    public static void Trace(string src, string msg) => Write(LogLevel.Trace, src, msg);
    public static void Debug(string src, string msg) => Write(LogLevel.Debug, src, msg);

    /// <summary>
    /// <c>Log.Trace(src, $"...")</c>: the message is formatted only when <see cref="Level"/> lets Trace through. The hot paths log at Trace and
    /// Debug (every ENet command, every event sent, every bot and mob decision), and a string built for a level that is off was most of
    /// their garbage. The holes are not evaluated when it is off, so a hole must have no side effect.
    /// </summary>
    public static void Trace(string src, ref TraceMessage msg)
    {
        if (msg.Enabled) Emit(LogLevel.Trace, src, msg.ToStringAndClear());
    }

    /// <summary><c>Log.Debug(src, $"...")</c>: formatted only when <see cref="Level"/> lets Debug through (see <see cref="Trace(string, ref TraceMessage)"/>).</summary>
    public static void Debug(string src, ref DebugMessage msg)
    {
        if (msg.Enabled) Emit(LogLevel.Debug, src, msg.ToStringAndClear());
    }

    /// <summary>The interpolated message of <see cref="Trace(string, ref TraceMessage)"/>: built only at <see cref="LogLevel.Trace"/>.</summary>
    [System.Runtime.CompilerServices.InterpolatedStringHandler]
    public ref struct TraceMessage
    {
        private System.Runtime.CompilerServices.DefaultInterpolatedStringHandler _inner;
        internal readonly bool Enabled;

        public TraceMessage(int literalLength, int formattedCount, out bool enabled)
        {
            Enabled = enabled = Level <= LogLevel.Trace;
            _inner = enabled ? new(literalLength, formattedCount) : default;
        }

        public void AppendLiteral(string s) => _inner.AppendLiteral(s);
        public void AppendFormatted<T>(T value) => _inner.AppendFormatted(value);
        public void AppendFormatted<T>(T value, string? format) => _inner.AppendFormatted(value, format);
        public void AppendFormatted<T>(T value, int alignment) => _inner.AppendFormatted(value, alignment);
        public void AppendFormatted<T>(T value, int alignment, string? format) => _inner.AppendFormatted(value, alignment, format);
        public void AppendFormatted(string? value) => _inner.AppendFormatted(value);
        internal string ToStringAndClear() => _inner.ToStringAndClear();
    }

    /// <summary>The interpolated message of <see cref="Debug(string, ref DebugMessage)"/>: built only at <see cref="LogLevel.Debug"/> or below.</summary>
    [System.Runtime.CompilerServices.InterpolatedStringHandler]
    public ref struct DebugMessage
    {
        private System.Runtime.CompilerServices.DefaultInterpolatedStringHandler _inner;
        internal readonly bool Enabled;

        public DebugMessage(int literalLength, int formattedCount, out bool enabled)
        {
            Enabled = enabled = Level <= LogLevel.Debug;
            _inner = enabled ? new(literalLength, formattedCount) : default;
        }

        public void AppendLiteral(string s) => _inner.AppendLiteral(s);
        public void AppendFormatted<T>(T value) => _inner.AppendFormatted(value);
        public void AppendFormatted<T>(T value, string? format) => _inner.AppendFormatted(value, format);
        public void AppendFormatted<T>(T value, int alignment) => _inner.AppendFormatted(value, alignment);
        public void AppendFormatted<T>(T value, int alignment, string? format) => _inner.AppendFormatted(value, alignment, format);
        public void AppendFormatted(string? value) => _inner.AppendFormatted(value);
        internal string ToStringAndClear() => _inner.ToStringAndClear();
    }
    public static void Info(string src, string msg) => Write(LogLevel.Info, src, msg);
    public static void Warn(string src, string msg) => Write(LogLevel.Warn, src, msg);
    public static void Error(string src, string msg) => Write(LogLevel.Error, src, msg);
}
