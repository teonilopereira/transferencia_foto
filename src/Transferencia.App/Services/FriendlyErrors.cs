using System.IO;
using System.Runtime.InteropServices;

namespace Transferencia.App.Services;

/// <summary>Convierte errores técnicos (a menudo en inglés) en mensajes que se entienden.</summary>
public static class FriendlyErrors
{
    public static string Describe(Exception ex)
    {
        if (ex is AggregateException { InnerException: { } inner }) ex = inner;
        var code = ex.HResult & 0xFFFF;
        var win32 = (ex.HResult & 0xFFFF0000) == 0x80070000;

        switch (ex)
        {
            case UnauthorizedAccessException:
                return "Windows no dejó escribir en la carpeta de destino. Elegí otra carpeta o revisá los permisos.";
            case PathTooLongException:
                return "La ruta del archivo es demasiado larga. Elegí una carpeta de destino más corta (por ejemplo, C:\\Fotos).";
            case FileNotFoundException:
                return "El archivo ya no está en el teléfono. Volvé a buscar las fotos.";
            case DirectoryNotFoundException:
                return "No se encontró la carpeta de destino. ¿Se desconectó un disco externo?";
        }

        if (win32)
        {
            switch (code)
            {
                case 0x70: case 0x27: return "El disco de destino se llenó. Liberá espacio y probá de nuevo.";
                case 0x20: case 0x21: return "Otro programa está usando el archivo. Cerralo y probá de nuevo.";
                case 0x05: return "El teléfono no dejó leer el archivo. Desbloquealo y aceptá el permiso en la pantalla.";
                case 0x15: case 0x1F: case 0x48F: case 0x79:
                    return "El teléfono dejó de responder. Revisá el cable y que siga desbloqueado.";
                case 0xAA: return "El teléfono está ocupado. Esperá unos segundos y probá de nuevo.";
                case 0x13: return "El disco de destino está protegido contra escritura.";
            }
        }

        if (ex is COMException)
            return "El teléfono no respondió bien. Desconectalo, desbloquealo y volvé a conectarlo.";

        return ex.Message;
    }
}
