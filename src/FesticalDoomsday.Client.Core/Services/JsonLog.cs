using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using FesticalDoomsday.Client.Backend;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// Structured JSONL session log. Messages go to
/// <c>logs/session-&lt;utc&gt;-&lt;pid&gt;.jsonl</c>; raw wire frames, the noisy
/// stream (around 80% of the bytes: repeated server notices), go to the
/// sibling <c>session-&lt;utc&gt;-&lt;pid&gt;-frames.jsonl</c> so it can be
/// rotated or deleted on its own. Both files share one process-wide sequence
/// counter assigned under the same lock, so a frame and a message line can be
/// ordered across the two files by their <c>seq</c> even when their timestamps
/// tie.
///
/// Enabled with <c>--json-log</c> (every message category) or
/// <c>--json-log=farm,help</c>; <c>--json-log=all</c> or <c>*</c> adds the
/// frame file too, which <c>--log-frames</c> opens on its own (frames alone,
/// or on top of any category list). <c>FESTICAL_JSON_LOG</c> carries the same
/// list for the CLI, whose arguments belong to the command protocol. With no
/// switch nothing is opened and every call returns immediately.
///
/// Line shape: {"seq","ts","account_id","category","event","details"}.
/// </summary>
public static class JsonLog
{
    public const string Farm = "farm";
    public const string FarmNodes = "farm-nodes";
    public const string Help = "help";
    public const string Frames = "frames";
    public const string Log = "log";

    /// <summary>What a bare --json-log turns on: every message category.</summary>
    private static readonly string[] MessageCategories = { Farm, FarmNodes, Help, Log };

    /// <summary>Accepted category tokens, including the frame stream.</summary>
    private static readonly string[] KnownCategories = { Farm, FarmNodes, Help, Log, Frames };

    /// <summary>An explicit all / * means everything, frame file included.</summary>
    private static readonly string[] EveryCategory = { Farm, FarmNodes, Help, Log, Frames };

    /// <summary>Frames carry only the head of the body: one big push must not bloat the file.</summary>
    private const int FrameBodyLimitBytes = 4096;

    private static readonly object Sync = new();
    private static bool _initialized;
    private static HashSet<string>? _categories;
    private static bool _frames;
    private static StreamWriter? _writer;
    private static StreamWriter? _frameWriter;
    private static long _sequence;

    public static bool Enabled(string category)
    {
        var categories = Categories();
        if (categories is null)
            return false;
        return category == Frames ? _frames : categories.Contains(category);
    }

    public static void Write(string category, string accountId, string eventName,
        JsonObject? details = null)
    {
        var categories = Categories();
        if (categories is null || !categories.Contains(category))
            return;

        lock (Sync)
        {
            var writer = _writer;
            if (writer is null)
                return;
            WriteEntry(writer, category, accountId, eventName, details);
        }
    }

    /// <summary>One game frame on the wire (direction "in" or "out"), body capped, own file.</summary>
    public static void WriteFrame(string accountId, string direction, ushort opcode, byte[] body)
    {
        if (!Enabled(Frames))
            return;
        var head = body.Length > FrameBodyLimitBytes ? body[..FrameBodyLimitBytes] : body;
        var details = new JsonObject
        {
            ["opcode"] = $"0x{opcode:X4}",
            ["name"] = Protocol.Name(opcode),
            ["body_hex"] = Convert.ToHexString(head),
            ["body_bytes"] = body.Length
        };
        if (head.Length < body.Length)
            details["truncated"] = true;

        lock (Sync)
        {
            var writer = _frameWriter;
            if (writer is null)
                return;
            WriteEntry(writer, Frames, accountId, direction, details);
        }
    }

    /// <summary>Caller holds <see cref="Sync"/>: the sequence number is the cross-file order.</summary>
    private static void WriteEntry(StreamWriter writer, string category, string accountId,
        string eventName, JsonObject? details)
    {
        var entry = new JsonObject
        {
            ["seq"] = ++_sequence,
            ["ts"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            ["account_id"] = accountId,
            ["category"] = category,
            ["event"] = eventName
        };
        if (details is not null)
            entry["details"] = details;

        string line;
        try
        {
            line = entry.ToJsonString();
        }
        catch (Exception)
        {
            // A detail value that cannot be serialized must never break the
            // account or reader thread that produced it.
            return;
        }

        try
        {
            writer.WriteLine(line);
        }
        catch (Exception exception) when (exception is IOException
            or ObjectDisposedException or UnauthorizedAccessException)
        {
            Disable($"could not write {category} event: {exception.Message}");
        }
    }

    /// <summary>Closes the session files. Safe to call more than once.</summary>
    public static void Shutdown()
    {
        lock (Sync)
        {
            CloseWriters();
            _categories = null;
            _frames = false;
            _initialized = true;
        }
    }

    private static HashSet<string>? Categories()
    {
        if (Volatile.Read(ref _initialized))
            return _categories;
        lock (Sync)
        {
            if (!_initialized)
                Initialize();
            return _categories;
        }
    }

    private static void Initialize()
    {
        _initialized = true;
        var categories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in RequestedTokens())
        {
            if (token is "all" or "*")
            {
                categories.UnionWith(EveryCategory);
                continue;
            }

            var match = KnownCategories.FirstOrDefault(name =>
                string.Equals(name, token, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                Console.Error.WriteLine(
                    $"--json-log: unknown category \"{token}\"; known: {string.Join(", ", KnownCategories)}.");
                continue;
            }

            categories.Add(match);
        }

        if (categories.Count == 0)
            return;

        try
        {
            var directory = Path.Combine(AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(directory);
            var baseName = Path.Combine(directory,
                $"session-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Environment.ProcessId}");
            var frames = categories.Remove(Frames);
            if (categories.Count > 0)
                _writer = OpenWriter(baseName + ".jsonl");
            if (frames)
            {
                _frameWriter = OpenWriter(baseName + "-frames.jsonl");
                _frames = true;
            }

            _categories = categories;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Disable($"could not open the session files: {exception.Message}");
        }
    }

    private static StreamWriter OpenWriter(string path) =>
        new(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true
        };

    private static IEnumerable<string> RequestedTokens()
    {
        var args = Environment.GetCommandLineArgs();
        for (var index = 1; index < args.Length; index++)
        {
            var arg = args[index];
            if (string.Equals(arg, "--json-log", StringComparison.OrdinalIgnoreCase))
            {
                // Bare switch: every message category, raw frames stay opt-in.
                foreach (var category in MessageCategories)
                    yield return category;
                continue;
            }

            if (string.Equals(arg, "--log-frames", StringComparison.OrdinalIgnoreCase))
            {
                yield return Frames;
                continue;
            }

            const string prefix = "--json-log=";
            if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var token in Split(arg[prefix.Length..]))
                    yield return token;
            }
        }

        foreach (var token in Split(Environment.GetEnvironmentVariable("FESTICAL_JSON_LOG")))
            yield return token;
    }

    private static IEnumerable<string> Split(string? list)
    {
        if (string.IsNullOrWhiteSpace(list))
            yield break;
        foreach (var token in list.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = token.Trim();
            if (trimmed.Length > 0)
                yield return trimmed;
        }
    }

    private static void Disable(string message)
    {
        CloseWriters();
        _categories = null;
        _frames = false;
        Console.Error.WriteLine($"--json-log disabled: {message}");
    }

    private static void CloseWriters()
    {
        try
        {
            _writer?.Dispose();
        }
        catch (IOException)
        {
        }

        try
        {
            _frameWriter?.Dispose();
        }
        catch (IOException)
        {
        }

        _writer = null;
        _frameWriter = null;
    }
}
