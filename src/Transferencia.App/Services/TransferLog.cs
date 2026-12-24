using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Transferencia.App.Services;

/// <summary>
/// Registro de lo que ya se pasó a una carpeta de destino. Evita copiar dos veces la misma foto
/// aunque el iPhone informe otro tamaño cada vez, aunque se haya elegido desde otra vista
/// (carpeta o «Fotos») o aunque ahora se guarde ordenada por fecha.
/// Cada foto se identifica por nombre, tamaño informado y fecha que da el teléfono.
/// Si el archivo guardado ya no está en la PC (el usuario lo borró o lo movió), se vuelve a copiar.
/// El registro vive en la carpeta de datos de la app, uno por carpeta de destino.
/// </summary>
public sealed class TransferLog
{
    private readonly object _lock = new();
    private readonly string _root;
    private readonly string _file;
    private readonly Dictionary<string, string> _saved = new(StringComparer.Ordinal);

    /// <param name="destRoot">Carpeta de destino elegida por el usuario.</param>
    /// <param name="storeDir">Carpeta donde guardar los registros (uno por destino).</param>
    public TransferLog(string destRoot, string storeDir)
    {
        _root = Path.GetFullPath(destRoot);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_root.ToLowerInvariant())))[..16];
        _file = Path.Combine(storeDir, id + ".tsv");
        try
        {
            foreach (var line in File.ReadLines(_file))
            {
                var tab = line.IndexOf('\t');
                if (tab > 0) _saved[line[..tab]] = line[(tab + 1)..];
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch { /* un registro dañado no impide copiar: a lo sumo se repite alguna foto */ }
    }

    /// <summary>Carpeta de destino a la que corresponde este registro.</summary>
    public string Root => _root;

    public static string KeyOf(TransferItem item) =>
        string.Join('|', item.Name.ToLowerInvariant(), item.Size, item.Modified?.Ticks ?? 0);

    /// <summary>Ruta donde se guardó antes esta foto, si todavía existe en la PC.</summary>
    public string? Find(TransferItem item)
    {
        string? rel;
        lock (_lock) if (!_saved.TryGetValue(KeyOf(item), out rel)) return null;
        var full = Path.Combine(_root, rel);
        return File.Exists(full) ? full : null;
    }

    /// <summary>Anota dónde quedó guardada la foto. Se escribe enseguida, así un corte no pierde nada.</summary>
    public void Add(TransferItem item, string savedPath)
    {
        var rel = Path.GetRelativePath(_root, Path.GetFullPath(savedPath));
        if (rel.StartsWith("..") || Path.IsPathRooted(rel)) return; // fuera del destino: no se anota
        var key = KeyOf(item);
        lock (_lock)
        {
            if (_saved.TryGetValue(key, out var old) && old == rel) return;
            _saved[key] = rel;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                File.AppendAllText(_file, key + "\t" + rel + Environment.NewLine);
            }
            catch { }
        }
    }
}
