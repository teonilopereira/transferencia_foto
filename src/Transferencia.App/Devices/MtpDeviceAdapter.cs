// Único archivo que usa la librería MediaDevices (2.0.0). API usada, verificada en el paquete:
//   MediaDeviceManager.Instance.GetDevices(); MediaDevice: Connect(), IsConnected, DeviceId, FriendlyName, Model, Description
//   GetDrives() -> MediaDriveInfo { TotalSize, AvailableFreeSpace }
//   GetRootDirectory() / GetDirectoryInfo(path) -> MediaDirectoryInfo.EnumerateFileSystemInfos()
//   MediaFileSystemInfo { FullName, Name, Length, LastWriteTime }
//   GetFileInfo(path) -> MediaFileInfo.OpenRead(), OpenThumbnail(); MediaDevice.DeleteFile(path)
using System.Collections.Concurrent;
using System.IO;
using MediaDevices;

namespace Transferencia.App.Devices;

public sealed class MtpDeviceAdapter : IDeviceAdapter
{
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, MediaFileInfo> _files = new();
    private MediaDevice? _dev;

    public DeviceState GetState()
    {
        lock (_gate)
        {
            List<MediaDevice> found;
            try { found = MediaDeviceManager.Instance.GetDevices()?.ToList() ?? []; }
            catch { Drop(); return new DeviceState(DeviceStatus.None); }

            if (found.Count == 0) { Drop(); return new DeviceState(DeviceStatus.None); }

            var current = _dev;
            if (current != null && found.Any(d => d.DeviceId == current.DeviceId))
            {
                foreach (var d in found) d.Dispose();
            }
            else
            {
                Drop();
                _dev = current = found[0];
                foreach (var d in found.Skip(1)) d.Dispose();
            }

            var name = "Teléfono";
            var kind = "android";
            try
            {
                if (!current.IsConnected) current.Connect();
                name = FirstText(current.FriendlyName, current.Model, current.Description) ?? name;
                // El iPhone también se ve por WPD (carpeta DCIM); solo cambian las instrucciones.
                var id = string.Join(' ', Text(() => current.Manufacturer), Text(() => current.Model),
                    Text(() => current.FriendlyName), Text(() => current.Description));
                if (id.Contains("apple", StringComparison.OrdinalIgnoreCase) ||
                    id.Contains("iphone", StringComparison.OrdinalIgnoreCase) ||
                    id.Contains("ipad", StringComparison.OrdinalIgnoreCase))
                    kind = "iphone";

                var drives = current.GetDrives()?.ToList();
                if (drives == null || drives.Count == 0) return new DeviceState(DeviceStatus.Locked, name, Kind: kind);

                long total = 0, free = 0;
                foreach (var d in drives)
                {
                    total += Convert.ToInt64(d.TotalSize);
                    free += Convert.ToInt64(d.AvailableFreeSpace);
                }
                return new DeviceState(DeviceStatus.Connected, name, Math.Max(0, total - free), total, kind);
            }
            catch
            {
                // El dispositivo aparece pero no deja leer: bloqueado o sin permiso.
                return new DeviceState(DeviceStatus.Locked, name, Kind: kind);
            }
        }
    }

    public IReadOnlyList<DeviceEntry> List(string? dirPath)
    {
        lock (_gate)
        {
            var dev = _dev ?? throw new IOException("El teléfono está desconectado.");
            var dir = dirPath == null ? dev.GetRootDirectory() : dev.GetDirectoryInfo(dirPath);
            var list = new List<DeviceEntry>();
            foreach (var e in dir.EnumerateFileSystemInfos())
            {
                var path = e.FullName ?? "";
                var isDir = e is MediaDirectoryInfo;
                if (e is MediaFileInfo f) _files[path] = f;
                DateTime? modified = e.LastWriteTime;
                list.Add(new DeviceEntry(path, e.Name ?? "", isDir, isDir ? 0 : Convert.ToInt64(e.Length), modified));
            }
            return list;
        }
    }

    /// <summary>
    /// Cada lectura toma el mismo candado que el resto de las llamadas: así la copia, las miniaturas
    /// y la búsqueda no hablan con el teléfono al mismo tiempo (WPD/MTP no lo soporta bien).
    /// </summary>
    public Stream OpenRead(string filePath)
    {
        lock (_gate) return new LockedStream(FileInfo(filePath).OpenRead(), _gate);
    }

    public byte[]? GetThumbnail(string filePath)
    {
        try
        {
            lock (_gate)
            {
                using var s = FileInfo(filePath).OpenThumbnail();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return ms.Length > 0 ? ms.ToArray() : null;
            }
        }
        catch { return null; }
    }

    public void Delete(string filePath)
    {
        lock (_gate)
        {
            var dev = _dev ?? throw new IOException("El teléfono está desconectado.");
            dev.DeleteFile(filePath);
            _files.TryRemove(filePath, out _);
        }
    }

    private MediaFileInfo FileInfo(string path)
    {
        if (_files.TryGetValue(path, out var f)) return f;
        var dev = _dev ?? throw new IOException("El teléfono está desconectado.");
        return dev.GetFileInfo(path);
    }

    private static string Text(Func<string?> read)
    {
        try { return read() ?? ""; } catch { return ""; }
    }

    private static string? FirstText(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private void Drop()
    {
        _files.Clear();
        try { _dev?.Dispose(); } catch { }
        _dev = null;
    }

    public void Dispose() { lock (_gate) Drop(); }
}
