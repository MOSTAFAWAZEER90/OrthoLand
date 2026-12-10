namespace OrthoFlowAI.Infrastructure.Concurrency;

/// <summary>
/// Lets one piece of work at a time through for each key (a clinic, an email …). Checks such as
/// "is there enough left on the invoice?" or "how many wrong passwords so far?" read first and write
/// after; twenty requests in the same instant all read the old answer unless they queue here.
/// The site runs as one process; the database's own checks stay behind this as a second net.
/// </summary>
public static class KeyedLock
{
    private sealed class Entry
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public int Users;
    }

    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.Ordinal);

    /// <summary>Waits for its turn; null when the wait was longer than <paramref name="patience"/>.</summary>
    public static async Task<IDisposable?> TryEnterAsync(string key, TimeSpan patience, CancellationToken ct = default)
    {
        Entry entry;
        lock (Entries)
        {
            if (!Entries.TryGetValue(key, out entry!)) Entries[key] = entry = new Entry();
            entry.Users++;
        }

        var entered = false;
        try
        {
            entered = await entry.Gate.WaitAsync(patience, ct);
            return entered ? new Releaser(key, entry) : null;
        }
        finally
        {
            if (!entered) Leave(key, entry);
        }
    }

    public static async Task<IDisposable> EnterAsync(string key, CancellationToken ct = default) =>
        await TryEnterAsync(key, TimeSpan.FromSeconds(30), ct)
        ?? throw new TimeoutException($"Waited too long for {key}.");

    /// <summary>Keys in use now; none may stay behind once everybody left.</summary>
    internal static int KeysInUse { get { lock (Entries) return Entries.Count; } }

    private static void Leave(string key, Entry entry)
    {
        lock (Entries)
            if (--entry.Users == 0) Entries.Remove(key);
    }

    private sealed class Releaser(string key, Entry entry) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            entry.Gate.Release();
            Leave(key, entry);
        }
    }
}
