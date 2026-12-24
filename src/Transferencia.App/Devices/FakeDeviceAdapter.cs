using System.IO;
using System.Windows.Media.Imaging;

namespace Transferencia.App.Devices;

/// <summary>
/// Teléfono de prueba: muestra una carpeta local como si fuera el almacenamiento.
/// Se activa con: Transferencia.exe --fake "C:\ruta\a\carpeta"
/// </summary>
public sealed class FakeDeviceAdapter(string root) : IDeviceAdapter
{
    private readonly string _root = Path.GetFullPath(root);

    public DeviceState GetState()
    {
        if (!Directory.Exists(_root)) return new DeviceState(DeviceStatus.None);
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(_root)!);
            return new DeviceState(DeviceStatus.Connected, "Teléfono de prueba",
                drive.TotalSize - drive.AvailableFreeSpace, drive.TotalSize);
        }
        catch { return new DeviceState(DeviceStatus.Connected, "Teléfono de prueba"); }
    }

    public IReadOnlyList<DeviceEntry> List(string? dirPath)
    {
        if (dirPath == null)
            return [new DeviceEntry(_root, "Almacenamiento interno", true, 0, null)];

        var list = new List<DeviceEntry>();
        foreach (var d in Directory.EnumerateDirectories(dirPath))
            list.Add(new DeviceEntry(d, Path.GetFileName(d), true, 0, null));
        foreach (var f in Directory.EnumerateFiles(dirPath))
        {
            var fi = new FileInfo(f);
            list.Add(new DeviceEntry(f, fi.Name, false, fi.Length, fi.LastWriteTime));
        }
        return list;
    }

    public Stream OpenRead(string filePath) => File.OpenRead(filePath);

    public byte[]? GetThumbnail(string filePath)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 240;
            bmp.UriSource = new Uri(filePath);
            bmp.EndInit();
            bmp.Freeze();
            var enc = new JpegBitmapEncoder { QualityLevel = 80 };
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    public void Delete(string filePath) => File.Delete(filePath);

    public void Dispose() { }
}
