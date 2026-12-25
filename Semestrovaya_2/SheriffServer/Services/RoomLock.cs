namespace SheriffServer.Services;

// Один ход включает изменение состояния и рассылку. Следующая команда ждёт конца рассылки.
internal sealed class RoomLock
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IDisposable> EnterAsync()
    {
        await _gate.WaitAsync();
        return new Lease(_gate);
    }

    // using освобождает очередь и при continue, break или ошибке соединения.
    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
