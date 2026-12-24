using System.IO;
using ImageMagick;

namespace Transferencia.App.Services;

/// <summary>
/// Hace una copia en JPG de las fotos HEIC/HEIF del iPhone, que Windows no siempre puede abrir
/// (necesita extensiones de Microsoft Store). El original HEIC se conserva siempre.
/// Usa Magick.NET, que trae su propio decodificador: no depende de lo que tenga instalado Windows.
/// </summary>
public static class HeicConverter
{
    public static bool IsHeic(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return ext.Equals(".heic", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".heif", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Escribe "nombre.jpg" junto al HEIC. Devuelve la ruta del JPG, o null si ya existía uno.
    /// Lanza una excepción si la foto no se puede convertir.
    /// </summary>
    public static string? MakeJpeg(string heicPath)
    {
        var dir = Path.GetDirectoryName(heicPath)!;
        var jpg = Path.Combine(dir, Path.GetFileNameWithoutExtension(heicPath) + ".jpg");
        if (File.Exists(jpg)) return null;

        var part = jpg + TempFiles.Suffix;
        try
        {
            using (var image = new MagickImage(heicPath))
            {
                image.AutoOrient();     // gira los píxeles según la orientación de la cámara
                image.Quality = 92;
                image.Write(part, MagickFormat.Jpeg);
            }
            File.Move(part, jpg);
            try
            {
                File.SetLastWriteTime(jpg, File.GetLastWriteTime(heicPath));
                File.SetCreationTime(jpg, File.GetCreationTime(heicPath));
            }
            catch { }
            return jpg;
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }
}
