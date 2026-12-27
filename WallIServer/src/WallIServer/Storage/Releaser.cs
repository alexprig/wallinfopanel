namespace WallIServer.Storage;

/// <summary>Releases a semaphore once, however often it is disposed.</summary>
internal sealed class Releaser(SemaphoreSlim sem) : IDisposable
{
    private int _disposed;
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) sem.Release();
    }
}
