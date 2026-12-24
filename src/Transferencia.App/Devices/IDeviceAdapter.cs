using System.IO;

namespace Transferencia.App.Devices;

public enum DeviceStatus { None, Locked, Connected }

/// <param name="Kind">"android" o "iphone": define qué instrucciones muestra la interfaz.</param>
public record DeviceState(DeviceStatus Status, string Name = "", long UsedBytes = 0, long TotalBytes = 0,
    string Kind = "android");

public record DeviceEntry(string Path, string Name, bool IsDir, long Size, DateTime? Modified);

/// <summary>
/// Acceso a un teléfono. Todas las llamadas pueden bloquear: se usan desde hilos de fondo.
/// Más adelante se suma el borrado (para "mover") y otro adaptador para iPhone.
/// </summary>
public interface IDeviceAdapter : IDisposable
{
    DeviceState GetState();

    /// <summary>Lista una carpeta. Con null devuelve la raíz (los almacenamientos).</summary>
    IReadOnlyList<DeviceEntry> List(string? dirPath);

    Stream OpenRead(string filePath);

    /// <summary>Miniatura en JPEG, o null si no hay.</summary>
    byte[]? GetThumbnail(string filePath);

    /// <summary>Borra un archivo del teléfono. Solo se llama tras verificar su copia.</summary>
    void Delete(string filePath);
}
