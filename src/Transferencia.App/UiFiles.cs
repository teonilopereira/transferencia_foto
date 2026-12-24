using System.IO;
using System.Reflection;

namespace Transferencia.App;

/// <summary>
/// La interfaz (carpeta "ui") va dentro del .exe como recurso, así la app es un solo archivo.
/// Al abrir se copia a %LOCALAPPDATA%\Transferencia\ui (solo lo que cambió) y WebView2 la lee de ahí.
/// </summary>
public static class UiFiles
{
    private const string Prefix = "ui/";
    private static readonly Lazy<string> _folder = new(Extract);

    public static string Folder => _folder.Value;

    private static string Extract()
    {
        var asm = Assembly.GetExecutingAssembly();
        var names = asm.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).ToList();
        if (names.Count == 0) return Path.Combine(AppContext.BaseDirectory, "ui"); // compilación sin recursos

        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Transferencia", "ui");
        Directory.CreateDirectory(dir);
        foreach (var name in names)
        {
            using var src = asm.GetManifestResourceStream(name)!;
            using var ms = new MemoryStream();
            src.CopyTo(ms);
            var bytes = ms.ToArray();
            var path = Path.Combine(dir, name[Prefix.Length..]);
            try
            {
                if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) continue;
                File.WriteAllBytes(path, bytes);
            }
            catch (IOException) { /* otra instancia abierta: ya tiene los archivos */ }
        }
        return dir;
    }
}
