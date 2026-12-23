using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using FesticalDoomsday.Client.Models;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// Reads and writes the account files: validates a capture-derived JSON, keeps
/// the remembered account list, and hands out a unique GameServer device id for
/// every newly imported account.
/// </summary>
public sealed class AccountStore
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly string _registryPath;
    private bool _registryUnreadable;

    public AccountStore(string registryPath)
    {
        // Deliberately no directory creation here: an unwritable profile must
        // not kill startup before any window exists. Save creates it on demand.
        _registryPath = registryPath;
    }

    /// <summary>Default location of the remembered account list.</summary>
    public static string DefaultRegistryDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm");

    public static string DefaultAccountsDirectory => Path.Combine(
        DefaultRegistryDirectory, "accounts");

    public static string DefaultRegistryPath => Path.Combine(
        DefaultRegistryDirectory, "accounts.json");

    /// <summary>Validates that the file really is a game login capture.</summary>
    public static void Validate(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Account JSON file was not found.", path);
        string text;
        try
        {
            text = ReadAccountJsonText(path);
        }
        catch (JsonException exception)
        {
            // A file whose root is not a JSON object is not a capture either.
            throw new InvalidDataException("This JSON does not contain the required game login capture.", exception);
        }
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("This JSON does not contain the required game login capture.");
        if (!root.TryGetProperty("ls_request", out var request) ||
            request.ValueKind != JsonValueKind.Object ||
            !HasIdentifier(request, "account") ||
            !HasText(request, "web_session") ||
            !HasText(request, "udid") ||
            !HasText(root, "device_id"))
        {
            throw new InvalidDataException("This JSON does not contain the required game login capture.");
        }
    }

    private static bool HasText(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(value.GetString());

    private static bool HasIdentifier(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) &&
        ((value.ValueKind == JsonValueKind.Number &&
          value.TryGetInt64(out var number) && number > 0) ||
         (value.ValueKind == JsonValueKind.String &&
          !string.IsNullOrWhiteSpace(value.GetString())));

    /// <summary>Reads the remembered account files.</summary>
    public IReadOnlyList<string> Load()
    {
        if (!File.Exists(_registryPath))
            return [];
        try
        {
            var registry = JsonSerializer.Deserialize<AccountRegistry>(File.ReadAllText(_registryPath));
            if (registry?.CaptureFiles is not { } files)
            {
                // A non-object/null registry is corrupt, not "no accounts":
                // set it aside so the next Save cannot silently discard it.
                QuarantineRegistry();
                return [];
            }

            _registryUnreadable = false;
            return files.Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
        }
        catch (JsonException)
        {
            QuarantineRegistry();
            return [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Could not even read it (locked, permissions): remember that so
            // Save refuses to overwrite a registry we never saw.
            _registryUnreadable = true;
            return [];
        }
    }

    private void QuarantineRegistry()
    {
        try
        {
            var quarantinePath = _registryPath + ".corrupt-" +
                DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" +
                Guid.NewGuid().ToString("N")[..8];
            File.Move(_registryPath, quarantinePath);
            _registryUnreadable = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _registryUnreadable = true;
        }
    }

    /// <summary>Stores the account files the window currently shows.</summary>
    public void Save(IEnumerable<AccountSession> accounts)
    {
        if (_registryUnreadable)
        {
            // A transient read failure at startup (AV scan, momentary lock)
            // must not poison saves for the whole process lifetime: retry
            // the read now. Load clears the flag on success and quarantines
            // corrupt content; only a still-unreadable registry blocks Save.
            Load();
            if (_registryUnreadable)
            {
                throw new InvalidDataException(
                    "The saved account list could not be read and could not be set aside; refusing to overwrite it.");
            }
        }
        var directory = Path.GetDirectoryName(_registryPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(
            new AccountRegistry { CaptureFiles = accounts.Select(account => account.CapturePath).ToList() },
            WriteOptions);
        WriteTextAtomic(_registryPath, json);
    }

    /// <summary>Write a whole file and flush it to disk before returning, so a temp+move swap is durable, not just atomic.</summary>
    private static void WriteAllTextDurable(string path, string text, bool userOnly = false)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None
        };
        if (userOnly && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(path, options);
        using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(text);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    private static void WriteTextAtomic(string path, string text, bool userOnly = false)
    {
        path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            WriteAllTextDurable(temporaryPath, text, userOnly);
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
            throw;
        }
    }

    private static readonly ConcurrentDictionary<string, object> AccountJsonLocks = new(StringComparer.Ordinal);

    /// <summary>
    /// Read-modify-write an account JSON under one lock per file, keeping a
    /// valid preventive <c>.bak</c> and replacing the file atomically. Repairs
    /// the known trailing-root-brace corruption and falls back to the backup
    /// when the live file cannot be parsed.
    /// </summary>
    public static bool TryUpdateAccountJson(string path, Action<JsonObject> mutate, bool createIfMissing = false)
    {
        var fullPath = Path.GetFullPath(path);
        lock (AccountJsonLocks.GetOrAdd(fullPath, _ => new object()))
        {
            JsonObject root;
            string? baselineText = null;
            var exists = File.Exists(fullPath);
            if (!exists)
            {
                if (!createIfMissing)
                    return false;
                root = new JsonObject();
            }
            else
            {
                try
                {
                    var raw = File.ReadAllText(fullPath);
                    if (TryParseAccountObject(raw, out var parsed, out var repairedText))
                    {
                        root = parsed;
                        baselineText = repairedText;
                    }
                    else if (TryLoadBackupAccountObject(fullPath, out var backupRoot, out var backupText))
                    {
                        root = backupRoot;
                        baselineText = backupText;
                        PreserveCorruptAccountFile(fullPath, raw);
                    }
                    else
                    {
                        return false;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return false;
                }
            }

            mutate(root);
            try
            {
                var output = root.ToJsonString(WriteOptions);
                if (baselineText is not null)
                    WriteTextAtomic(fullPath + ".bak", baselineText, userOnly: true);
                WriteTextAtomic(fullPath, output, userOnly: true);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Reads an account JSON, repairing the known trailing-root-brace
    /// corruption in place and falling back to the last valid <c>.bak</c>
    /// before surfacing a parse error.
    /// </summary>
    public static string ReadAccountJsonText(string path)
    {
        var fullPath = Path.GetFullPath(path);
        lock (AccountJsonLocks.GetOrAdd(fullPath, _ => new object()))
        {
            var raw = File.ReadAllText(fullPath);
            if (TryParseAccountObject(raw, out _, out var validText))
            {
                if (!string.Equals(validText, raw, StringComparison.Ordinal))
                {
                    try
                    {
                        WriteTextAtomic(fullPath + ".bak", validText, userOnly: true);
                        WriteTextAtomic(fullPath, validText, userOnly: true);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                    }
                }
                return validText;
            }

            if (TryLoadBackupAccountObject(fullPath, out _, out var backupText))
            {
                PreserveCorruptAccountFile(fullPath, raw);
                try
                {
                    WriteTextAtomic(fullPath, backupText, userOnly: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                {
                }
                return backupText;
            }

            throw new JsonException("Account JSON could not be parsed and no valid .bak is available.");
        }
    }

    private static bool TryParseAccountObject(string text, out JsonObject root, out string validText)
    {
        if (TryParseJsonObject(text, out var parsed))
        {
            root = parsed;
            validText = text;
            return true;
        }

        // Older non-atomic writes could leave extra root closing braces at EOF.
        // Peel only trailing braces and only while parsing still fails.
        var trimmed = text.TrimEnd();
        for (var attempt = 0; attempt < 4 && trimmed.EndsWith('}'); attempt++)
        {
            trimmed = trimmed[..^1].TrimEnd();
            if (TryParseJsonObject(trimmed, out parsed))
            {
                root = parsed;
                validText = trimmed;
                return true;
            }
        }

        root = null!;
        validText = string.Empty;
        return false;
    }

    private static bool TryParseJsonObject(string text, out JsonObject root)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject parsed)
            {
                root = parsed;
                return true;
            }
        }
        catch (JsonException)
        {
        }
        root = null!;
        return false;
    }

    private static bool TryLoadBackupAccountObject(string fullPath, out JsonObject root, out string validText)
    {
        var backupPath = fullPath + ".bak";
        try
        {
            if (File.Exists(backupPath) &&
                TryParseAccountObject(File.ReadAllText(backupPath), out root, out validText))
                return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        root = null!;
        validText = string.Empty;
        return false;
    }

    private static void PreserveCorruptAccountFile(string fullPath, string raw)
    {
        try
        {
            var quarantinePath = fullPath + ".corrupt-" +
                DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
            WriteTextAtomic(quarantinePath, raw, userOnly: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    /// <summary>Device ids that are already taken by the listed accounts.</summary>
    public static HashSet<string> CollectAssignedDeviceIds(IEnumerable<AccountSession> accounts)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var account in accounts)
        {
            try
            {
                using var document = JsonDocument.Parse(ReadAccountJsonText(account.CapturePath));
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("device_id", out var deviceId) &&
                    deviceId.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(deviceId.GetString()))
                {
                    ids.Add(deviceId.GetString()!);
                }
            }
            catch (Exception)
            {
                // A broken file simply does not reserve an id.
            }
        }

        return ids;
    }

    /// <summary>
    /// Remove stale credential-bearing temp files left by a killed import
    /// (named <c>&lt;account&gt;.&lt;guid&gt;.tmp</c> next to the account file).
    /// Only files older than ten minutes are touched, so a concurrent import
    /// in this process is never disturbed.
    /// </summary>
    private static void SweepStaleTemporaryFiles(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrEmpty(directory))
                return;
            var cutoff = DateTime.UtcNow.AddMinutes(-10);
            foreach (var stale in Directory.EnumerateFiles(directory, Path.GetFileName(fullPath) + ".*.tmp"))
            {
                if (File.GetLastWriteTimeUtc(stale) < cutoff)
                    File.Delete(stale);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A failed sweep must never block the import itself.
        }
    }

    /// <summary>
    /// Give the account a unique random 40-character hexadecimal GameServer
    /// device id. Only the root device_id changes; the login fields stay as they
    /// were captured.
    /// </summary>
    public static string AssignRandomDeviceId(string path, HashSet<string> assignedIds)
    {
        SweepStaleTemporaryFiles(path);
        var deviceId = string.Empty;
        var saved = TryUpdateAccountJson(path, root =>
        {
            do
            {
                deviceId = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(20))
                    .ToLowerInvariant();
            } while (assignedIds.Contains(deviceId));
            root["device_id"] = deviceId;
        });
        if (!saved)
            throw new InvalidDataException("Account JSON root must be an object.");
        assignedIds.Add(deviceId);
        return deviceId;
    }
}
