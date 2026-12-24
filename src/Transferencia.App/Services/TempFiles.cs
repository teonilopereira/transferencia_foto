using System.IO;

namespace Transferencia.App.Services;

/// <summary>Archivos a medio escribir: se guardan con este final y se renombran al terminar.</summary>
public static class TempFiles
{
    public const string Suffix = ".transfiriendo";

    /// <summary>
    /// Borra restos de copias que quedaron a medias (por un corte de luz o si se cerró la app de golpe).
    /// También los ".part" de versiones anteriores, solo si son de fotos o videos y tienen más de una hora.
    /// </summary>
    public static int CleanUp(string dir)
    {
        var removed = 0;
        try
        {
            if (!Directory.Exists(dir)) return 0;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(f);
                var ours = name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase);
                var old = name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) &&
                          MediaTypes.KindOf(name[..^5]) != null &&
                          File.GetLastWriteTime(f) < DateTime.Now.AddHours(-1);
                if (!ours && !old) continue;
                try { File.Delete(f); removed++; } catch { }
            }
        }
        catch { }
        return removed;
    }
}
