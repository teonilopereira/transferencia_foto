using System.Collections.Concurrent;
using Transferencia.App.Devices;

namespace Transferencia.App.Services;

/// <summary>Miniaturas con caché en memoria. Limita las lecturas simultáneas al teléfono.</summary>
public sealed class ThumbnailService(IDeviceAdapter device)
{
    private const int MaxEntries = 3000;
    private readonly ConcurrentDictionary<string, byte[]?> _cache = new();
    private readonly SemaphoreSlim _slots = new(2);

    public async Task<byte[]?> GetAsync(string path)
    {
        if (_cache.TryGetValue(path, out var hit)) return hit;
        await _slots.WaitAsync();
        try
        {
            if (_cache.TryGetValue(path, out hit)) return hit;
            var bytes = await Task.Run(() => device.GetThumbnail(path));
            if (_cache.Count >= MaxEntries) _cache.Clear();
            _cache[path] = bytes;
            return bytes;
        }
        finally { _slots.Release(); }
    }

    public void Clear() => _cache.Clear();
}
