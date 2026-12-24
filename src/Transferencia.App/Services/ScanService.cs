using Transferencia.App.Devices;

namespace Transferencia.App.Services;

public record FileItem(string Path, string Name, long Size, string Kind, DateTime? Modified);

public record FolderInfo(string Path, string Name, int Photos, int Videos, long Bytes, IReadOnlyList<FileItem> Files);

/// <summary>Recorre el teléfono y junta las carpetas que tienen fotos o videos.</summary>
public sealed class ScanService(IDeviceAdapter device)
{
    private readonly object _lock = new();
    private readonly List<FolderInfo> _order = [];
    private readonly Dictionary<string, FolderInfo> _byPath = [];

    public FolderInfo? Get(string path)
    {
        lock (_lock) return _byPath.GetValueOrDefault(path);
    }

    public IReadOnlyList<FolderInfo> All()
    {
        lock (_lock) return _order.ToList();
    }

    public void Clear()
    {
        lock (_lock) { _order.Clear(); _byPath.Clear(); }
    }

    /// <summary>Quita archivos que ya no están en el teléfono (tras moverlos) y recalcula los totales.</summary>
    public void RemoveFiles(IEnumerable<string> paths)
    {
        var gone = paths.ToHashSet();
        if (gone.Count == 0) return;
        lock (_lock)
        {
            for (var i = _order.Count - 1; i >= 0; i--)
            {
                var f = _order[i];
                var keep = f.Files.Where(x => !gone.Contains(x.Path)).ToList();
                if (keep.Count == f.Files.Count) continue;
                if (keep.Count == 0)
                {
                    _order.RemoveAt(i);
                    _byPath.Remove(f.Path);
                    continue;
                }
                var updated = new FolderInfo(f.Path, f.Name, keep.Count(x => x.Kind == "photo"),
                    keep.Count(x => x.Kind == "video"), keep.Sum(x => x.Size), keep);
                _order[i] = updated;
                _byPath[f.Path] = updated;
            }
        }
    }

    /// <summary>Avisa cada carpeta en cuanto termina de listarla. Bloquea hasta terminar.</summary>
    public void Scan(Action<FolderInfo> onFolder, CancellationToken ct)
    {
        Clear();
        var queue = new Queue<(string? Path, string Name, int Depth)>();
        queue.Enqueue((null, "", 0));

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (path, name, depth) = queue.Dequeue();

            IReadOnlyList<DeviceEntry> entries;
            try { entries = device.List(path); }
            catch when (path != null) { continue; } // una carpeta ilegible no frena el resto

            var files = new List<FileItem>();
            int photos = 0, videos = 0;
            long bytes = 0;
            foreach (var e in entries)
            {
                if (e.IsDir)
                {
                    if (!Skip(e.Name, depth)) queue.Enqueue((e.Path, e.Name, depth + 1));
                    continue;
                }
                var kind = MediaTypes.KindOf(e.Name);
                if (kind == null) continue;
                files.Add(new FileItem(e.Path, e.Name, e.Size, kind, e.Modified));
                if (kind == "photo") photos++; else videos++;
                bytes += e.Size;
            }

            if (path == null || files.Count == 0) continue;
            ct.ThrowIfCancellationRequested();
            var info = new FolderInfo(path, name, photos, videos, bytes, files);
            lock (_lock) { _order.Add(info); _byPath[path] = info; }
            onFolder(info);
        }
    }

    // Carpetas ocultas (.thumbnails, .trash) y la carpeta de datos de apps: miles de
    // subcarpetas que no son del usuario y vuelven muy lento el recorrido por USB.
    private static bool Skip(string name, int depth) =>
        name.StartsWith('.') || (depth == 1 && name.Equals("Android", StringComparison.OrdinalIgnoreCase));
}
