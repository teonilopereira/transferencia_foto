using System.IO;

namespace Transferencia.App.Services;

public static class MediaTypes
{
    private static readonly HashSet<string> Photos = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp", ".gif", ".bmp", ".dng" };

    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".mkv", ".3gp", ".avi", ".webm", ".m4v" };

    /// <summary>"photo", "video" o null si no es un archivo multimedia.</summary>
    public static string? KindOf(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (Photos.Contains(ext)) return "photo";
        if (Videos.Contains(ext)) return "video";
        return null;
    }
}
