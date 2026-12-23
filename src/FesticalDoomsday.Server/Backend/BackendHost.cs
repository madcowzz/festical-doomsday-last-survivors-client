using System.Text.Json;
using FesticalDoomsday.Server.Events;

namespace FesticalDoomsday.Server.Backend;

public sealed class BackendUnavailableException : InvalidOperationException
{
    public BackendUnavailableException() : base("The shared backend is not running.") { }
}

public sealed record AccountConnectionState(bool Connected, bool Connecting);

public sealed record BackendStatus(
    bool Running,
    DateTimeOffset StartedAtUtc,
    long EventCount,
    DateTimeOffset? LastEventAtUtc,
    IReadOnlyDictionary<string, AccountConnectionState> Accounts);

/// <summary>
/// Owns the one in-process backend session and tracks connection state from
/// its events. Every event is also published to the <see cref="EventHub"/>.
/// </summary>
public sealed class BackendHost : IDisposable
{
    private readonly IBackendSession _session;
    private readonly EventHub _events;
    private readonly object _stateLock = new();
    private readonly Dictionary<string, AccountConnectionState> _accounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonElement> _farmStates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskCompletionSource<JsonElement>> _farmStateWaiters = new(StringComparer.Ordinal);
    private bool _disposed;

    public BackendHost(IBackendSession session, EventHub events)
    {
        _session = session;
        _events = events;
        _session.EventReceived += OnEventReceived;
    }

    public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;

    public bool IsRunning => !_disposed && _session.IsRunning;

    public void Start()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(BackendHost));
        _session.Start();
    }

    /// <summary>Queues one backend command. Returns false when the backend is not running.</summary>
    public bool TrySend(object command)
    {
        if (!IsRunning)
            return false;

        try
        {
            _session.Send(command);
            return true;
        }
        catch (InvalidOperationException)
        {
            // Covers ObjectDisposedException and the disposed queue in the bridge.
            return false;
        }
    }

    public void Send(object command)
    {
        if (!TrySend(command))
            throw new BackendUnavailableException();
    }

    public async Task<JsonElement?> RequestFarmStateAsync(string account, TimeSpan timeout)
    {
        lock (_stateLock)
        {
            if (_farmStates.TryGetValue(account, out var cached))
            {
                _ = TrySend(new { action = "farm_state", account });
                return cached.Clone();
            }
        }

        TaskCompletionSource<JsonElement> completion;
        lock (_stateLock)
        {
            if (_farmStateWaiters.TryGetValue(account, out var existing))
                completion = existing;
            else
            {
                completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
                _farmStateWaiters.Add(account, completion);
            }
        }

        if (!TrySend(new { action = "farm_state", account }))
        {
            lock (_stateLock)
            {
                if (_farmStateWaiters.TryGetValue(account, out var pending) && ReferenceEquals(pending, completion))
                    _farmStateWaiters.Remove(account);
            }
            return null;
        }

        var completed = await Task.WhenAny(completion.Task, Task.Delay(timeout));
        if (completed != completion.Task)
        {
            lock (_stateLock)
            {
                if (_farmStateWaiters.TryGetValue(account, out var pending) && ReferenceEquals(pending, completion))
                    _farmStateWaiters.Remove(account);
            }
            return null;
        }

        return await completion.Task;
    }

    public JsonElement? GetFarmState(string account)
    {
        lock (_stateLock)
            return _farmStates.TryGetValue(account, out var state) ? state.Clone() : null;
    }

    public void ForgetAccount(string account)
    {
        lock (_stateLock)
            _accounts.Remove(account);
    }

    public BackendStatus GetStatus()
    {
        Dictionary<string, AccountConnectionState> accounts;
        lock (_stateLock)
            accounts = new Dictionary<string, AccountConnectionState>(_accounts, StringComparer.Ordinal);

        return new BackendStatus(
            IsRunning,
            StartedAtUtc,
            _events.EventCount,
            _events.LastEventAtUtc,
            accounts);
    }

    private void OnEventReceived(string line)
    {
        UpdateConnectionState(line);
        UpdateFarmState(line);
        _events.Publish(line);
    }

    private void UpdateFarmState(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var typeElement) ||
                typeElement.GetString() != "farm_state" ||
                !root.TryGetProperty("account", out var accountElement) ||
                accountElement.ValueKind != JsonValueKind.String ||
                accountElement.GetString() is not { } account ||
                !root.TryGetProperty("data", out var dataElement))
            {
                return;
            }

            var snapshot = dataElement.Clone();
            TaskCompletionSource<JsonElement>? waiter;
            lock (_stateLock)
            {
                _farmStates[account] = snapshot;
                _farmStateWaiters.Remove(account, out waiter);
            }
            waiter?.TrySetResult(snapshot);
        }
        catch (JsonException)
        {
        }
    }

    private void UpdateConnectionState(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var typeElement) ||
                typeElement.GetString() != "connection" ||
                !root.TryGetProperty("account", out var accountElement) ||
                accountElement.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var account = accountElement.GetString();
            if (string.IsNullOrEmpty(account))
                return;

            var connecting = root.TryGetProperty("connecting", out var connectingElement) &&
                             connectingElement.ValueKind == JsonValueKind.True;
            var connected = root.TryGetProperty("connected", out var connectedElement) &&
                            connectedElement.ValueKind == JsonValueKind.True;

            lock (_stateLock)
                _accounts[account] = new AccountConnectionState(connected, connecting && !connected);
        }
        catch (JsonException)
        {
            // A non-JSON line is still forwarded to subscribers.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _session.EventReceived -= OnEventReceived;
        _session.Dispose();
    }
}
