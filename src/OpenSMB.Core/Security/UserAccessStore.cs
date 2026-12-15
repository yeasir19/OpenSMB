using System.Collections.Concurrent;
using System.Text.Json;

namespace OpenSMB.Core.Security;

/// <summary>
/// Persists each user's most recent successful authentication or file access timestamp
/// under ProgramData\OpenSMB so Last Login / Access survives service restarts and updates.
/// </summary>
public sealed class UserAccessStore
{
    private readonly string _filePath;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _timestamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _saveGate = new();
    private long _lastSavedTicks;

    public UserAccessStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "OpenSMB",
            "user-access.json");
        Load();
    }

    public void RecordAccess(string? username, DateTimeOffset? utcNow = null)
    {
        var clean = (username ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean) || clean.StartsWith("(", StringComparison.Ordinal))
        {
            return;
        }

        var stamp = utcNow ?? DateTimeOffset.UtcNow;
        _timestamps.AddOrUpdate(clean, stamp, (_, existing) => stamp > existing ? stamp : existing);

        long nowTicks = Environment.TickCount64;
        if (nowTicks - Interlocked.Read(ref _lastSavedTicks) >= 4000)
        {
            Save();
        }
    }

    public void PruneUsers(IEnumerable<string> validUsernames)
    {
        var valid = validUsernames
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        bool changed = false;
        foreach (var key in _timestamps.Keys)
        {
            if (!valid.Contains(key))
            {
                changed |= _timestamps.TryRemove(key, out _);
            }
        }

        if (changed)
        {
            Save();
        }
    }

    public Dictionary<string, DateTimeOffset> GetSnapshot()
    {
        var copy = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _timestamps)
        {
            copy[kv.Key] = kv.Value;
        }
        return copy;
    }

    public void Flush() => Save();

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return;
            }

            var json = File.ReadAllText(_filePath);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(json);
            if (parsed is null)
            {
                return;
            }

            foreach (var kv in parsed)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                {
                    _timestamps[kv.Key.Trim()] = kv.Value;
                }
            }
        }
        catch
        {
            // Corrupted history should never break server startup
        }
    }

    private void Save()
    {
        lock (_saveGate)
        {
            try
            {
                var dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var snapshot = GetSnapshot();
                var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
                var tempPath = _filePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _filePath, overwrite: true);
                Interlocked.Exchange(ref _lastSavedTicks, Environment.TickCount64);
            }
            catch
            {
                // Best-effort persistence
            }
        }
    }
}
