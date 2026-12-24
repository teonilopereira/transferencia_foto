using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using ImageMagick;

namespace Transferencia.App.Services;

/// <summary>
/// Fecha en que se sacó la foto o se grabó el video, leída del propio archivo: EXIF en las fotos
/// y los metadatos de MP4/MOV en los videos. Es más confiable que la fecha que informa el
/// teléfono por USB, que en el iPhone suele ser la de hoy.
/// </summary>
public static class CaptureDate
{
    private static readonly string[] Months =
        ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto",
         "septiembre", "octubre", "noviembre", "diciembre"];

    /// <param name="path">Archivo en disco.</param>
    /// <param name="originalName">Nombre original (define si es foto o video; el archivo puede ser temporal).</param>
    public static DateTime? Read(string path, string originalName)
    {
        try
        {
            return MediaTypes.KindOf(originalName) switch
            {
                "photo" => FromExif(path, originalName),
                "video" => FromVideo(path),
                _ => null
            };
        }
        catch { return null; }
    }

    /// <summary>Subcarpeta para esa fecha, por ejemplo "2026\12 diciembre".</summary>
    public static string Folder(DateTime? date) => date is { } d
        ? Path.Combine(d.Year.ToString(CultureInfo.InvariantCulture), $"{d.Month:00} {Months[d.Month - 1]}")
        : "Sin fecha";

    private static DateTime? FromExif(string path, string originalName)
    {
        var settings = new MagickReadSettings();
        var format = Path.GetExtension(originalName).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => MagickFormat.Jpeg,
            ".heic" => MagickFormat.Heic,
            ".heif" => MagickFormat.Heif,
            ".png" => MagickFormat.Png,
            ".webp" => MagickFormat.WebP,
            ".dng" => MagickFormat.Dng,
            _ => MagickFormat.Unknown
        };
        if (format == MagickFormat.Unknown) return null;
        settings.Format = format;
        using var image = new MagickImage();
        image.Ping(path, settings);
        var exif = image.GetExifProfile();
        if (exif == null) return null;
        foreach (var tag in new[] { ExifTag.DateTimeOriginal, ExifTag.DateTimeDigitized, ExifTag.DateTime })
        {
            var text = exif.GetValue(tag)?.Value;
            if (DateTime.TryParseExact(text?.Trim('\0', ' '), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var d) && Plausible(d))
                return d;
        }
        return null;
    }

    /// <summary>Lee "creation_time" del encabezado "mvhd" (segundos desde 1904, en UTC).</summary>
    private static DateTime? FromVideo(string path)
    {
        using var fs = File.OpenRead(path);
        var moov = FindBox(fs, 0, fs.Length, "moov");
        if (moov == null) return null;
        var mvhd = FindBox(fs, moov.Value.Start, moov.Value.End, "mvhd");
        if (mvhd == null) return null;

        fs.Position = mvhd.Value.Start;
        Span<byte> head = stackalloc byte[12];
        if (fs.Read(head) < 12) return null;
        ulong seconds = head[0] == 1
            ? BinaryPrimitives.ReadUInt64BigEndian(head[4..12])
            : BinaryPrimitives.ReadUInt32BigEndian(head[4..8]);
        if (seconds == 0) return null;
        var utc = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds);
        var local = utc.ToLocalTime();
        return Plausible(local) ? DateTime.SpecifyKind(local, DateTimeKind.Unspecified) : null;
    }

    private static (long Start, long End)? FindBox(Stream s, long from, long to, string type)
    {
        Span<byte> h = stackalloc byte[16];
        var pos = from;
        while (pos + 8 <= to)
        {
            s.Position = pos;
            if (s.Read(h[..8]) < 8) return null;
            long size = BinaryPrimitives.ReadUInt32BigEndian(h[..4]);
            var name = System.Text.Encoding.ASCII.GetString(h[4..8]);
            var header = 8L;
            if (size == 1)
            {
                if (s.Read(h[8..16]) < 8) return null;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(h[8..16]);
                header = 16;
            }
            else if (size == 0) size = to - pos;
            if (size < header) return null;
            if (name == type) return (pos + header, Math.Min(pos + size, to));
            pos += size;
        }
        return null;
    }

    private static bool Plausible(DateTime d) => d.Year >= 1990 && d <= DateTime.Now.AddDays(2);
}
