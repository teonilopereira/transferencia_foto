using System.IO;

namespace Transferencia.App.Services;

public static class DestinationNamer
{
    /// <summary>
    /// Ruta final para guardar un archivo sin pisar nada. Devuelve null si en el destino
    /// ya hay un archivo con el mismo nombre y tamaño (se considera ya copiado).
    /// Si el nombre existe con otro tamaño, usa "nombre (1).ext", "nombre (2).ext"...
    /// </summary>
    public static string? Resolve(string destDir, string name, long size) =>
        Resolve(destDir, name, size, out _);

    /// <summary>Igual, y además indica en "existing" cuál es el archivo que ya estaba.</summary>
    public static string? Resolve(string destDir, string name, long size, out string? existing)
    {
        existing = null;
        name = Sanitize(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 0; ; i++)
        {
            var candidate = Path.Combine(destDir, i == 0 ? name : $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
            if (new FileInfo(candidate).Length == size) { existing = candidate; return null; }
        }
    }

    public static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return clean.Length == 0 ? "archivo" : clean;
    }
}
