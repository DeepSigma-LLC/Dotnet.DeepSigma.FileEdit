namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// One async lock per file path, shared by every <see cref="FileEditor"/> in the process. Different paths never
/// wait on each other. An entry exists only while someone holds or is waiting for it, so the collection cannot
/// grow without bound. The small <c>Gate</c> lock guards only the dictionary bookkeeping and is never held during I/O.
/// </summary>
internal static class PathLocks
{
    /// <summary>Paths that differ only in case are the same file on Windows and (by default) macOS.</summary>
    internal static readonly StringComparer Comparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly Dictionary<string, Entry> Entries = new(Comparer);
    private static readonly Lock Gate = new();

    /// <summary>Whether <paramref name="fullPath"/> currently has an entry (is held or awaited). For tests.</summary>
    internal static bool IsTracked(string fullPath)
    {
        lock (Gate) return Entries.ContainsKey(fullPath);
    }

    /// <summary>Waits for exclusive access to <paramref name="fullPath"/>. Dispose the result to release it.</summary>
    public static async ValueTask<Releaser> AcquireAsync(string fullPath, CancellationToken ct)
    {
        Entry entry;
        lock (Gate)
        {
            if (!Entries.TryGetValue(fullPath, out entry!))
                Entries[fullPath] = entry = new Entry();
            entry.Users++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            Leave(fullPath, entry);
            throw;
        }
        return new Releaser(fullPath, entry);
    }

    /// <summary>
    /// Waits for exclusive access to several paths. They are always taken in the same (sorted) order, so two callers
    /// locking overlapping sets cannot deadlock. Dispose the result to release them all.
    /// </summary>
    public static async ValueTask<MultiReleaser> AcquireAllAsync(IEnumerable<string> fullPaths, CancellationToken ct)
    {
        List<Releaser> held = [];
        try
        {
            foreach (string path in fullPaths.Distinct(Comparer).Order(Comparer))
                held.Add(await AcquireAsync(path, ct).ConfigureAwait(false));
        }
        catch
        {
            new MultiReleaser(held).Dispose();
            throw;
        }
        return new MultiReleaser(held);
    }

    private static void Leave(string fullPath, Entry entry)
    {
        lock (Gate)
        {
            if (--entry.Users == 0)
                Entries.Remove(fullPath);
        }
    }

    internal sealed class Entry
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int Users; // holders + waiters; guarded by Gate
    }

    /// <summary>Releases the lock when disposed.</summary>
    public readonly struct Releaser : IDisposable
    {
        private readonly string _fullPath;
        private readonly Entry _entry;

        internal Releaser(string fullPath, Entry entry) => (_fullPath, _entry) = (fullPath, entry);

        public void Dispose()
        {
            _entry.Semaphore.Release();
            Leave(_fullPath, _entry);
        }
    }

    /// <summary>Releases several locks, in reverse order, when disposed.</summary>
    public readonly struct MultiReleaser(List<Releaser> held) : IDisposable
    {
        public void Dispose()
        {
            for (int i = held.Count - 1; i >= 0; i--)
                held[i].Dispose();
        }
    }
}
