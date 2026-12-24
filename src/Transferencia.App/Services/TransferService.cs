using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Transferencia.App.Devices;

namespace Transferencia.App.Services;

public record TransferItem(string Path, string Name, long Size, DateTime? Modified, string DestDir);

public record ItemIssue(string Name, string Reason);

/// <param name="Deleted">Rutas borradas del teléfono (solo al mover).</param>
public record TransferResult(bool Cancelled, int Copied, List<ItemIssue> Skipped, List<ItemIssue> Failed,
    List<string> Deleted);

/// <summary>
/// Copia o mueve archivos del teléfono a la PC. Cada archivo se escribe como ".part" y se
/// renombra al terminar, así una cancelación o desconexión no deja archivos a medias.
/// Al mover, el original se borra SOLO si la copia en disco tiene la misma huella (SHA-256)
/// que los datos leídos del teléfono; ante cualquier duda, el original se conserva.
/// </summary>
public sealed class TransferService(IDeviceAdapter device)
{
    public TransferResult Run(IReadOnlyList<TransferItem> items,
        Action<int, long, string> onProgress, CancellationToken ct, bool move = false)
    {
        var skipped = new List<ItemIssue>();
        var failed = new List<ItemIssue>();
        var deleted = new List<string>();
        var copied = 0;
        var cancelled = false;
        long doneBytes = 0;
        var buffer = new byte[1024 * 1024];
        var clock = Stopwatch.StartNew();

        // Lee todo el origen; opcionalmente lo escribe y/o acumula su huella.
        long Pump(Stream src, Stream? dst, IncrementalHash? hash, int index, string name, long startBytes)
        {
            long total = 0;
            int n;
            while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                dst?.Write(buffer, 0, n);
                hash?.AppendData(buffer, 0, n);
                total += n;
                doneBytes = startBytes + total;
                if (clock.ElapsedMilliseconds >= 150)
                {
                    clock.Restart();
                    onProgress(index, doneBytes, name);
                }
            }
            return total;
        }

        for (var i = 0; i < items.Count; i++)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            var item = items[i];
            var startBytes = doneBytes;
            onProgress(i, doneBytes, item.Name);
            string? part = null;
            try
            {
                Directory.CreateDirectory(item.DestDir);
                var target = DestinationNamer.Resolve(item.DestDir, item.Name, item.Size, out var existing);
                if (target == null)
                {
                    if (!move)
                    {
                        skipped.Add(new ItemIssue(item.Name, "Ya existía en el destino"));
                    }
                    else
                    {
                        // Ya hay una copia (p. ej. de un intento anterior): se borra el original
                        // solo si su contenido es idéntico al del archivo que está en el destino.
                        byte[] phoneHash;
                        using (var src = device.OpenRead(item.Path))
                        using (var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                        {
                            Pump(src, null, h, i, item.Name, startBytes);
                            phoneHash = h.GetHashAndReset();
                        }
                        if (!phoneHash.AsSpan().SequenceEqual(HashFile(existing!)))
                            throw new IOException("En el destino hay un archivo distinto con el mismo nombre y tamaño");
                        device.Delete(item.Path);
                        deleted.Add(item.Path);
                        skipped.Add(new ItemIssue(item.Name, "Ya estaba en el destino; se borró del teléfono"));
                    }
                    doneBytes = startBytes + item.Size;
                    continue;
                }

                part = target + ".part";
                long written;
                byte[]? sourceHash = null;
                using (var src = device.OpenRead(item.Path))
                using (var dst = File.Create(part))
                using (var h = move ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null)
                {
                    written = Pump(src, dst, h, i, item.Name, startBytes);
                    sourceHash = h?.GetHashAndReset();
                }

                if (item.Size > 0 && written != item.Size)
                    throw new IOException("La copia quedó incompleta");
                if (sourceHash != null && !sourceHash.AsSpan().SequenceEqual(HashFile(part)))
                    throw new IOException("La copia no coincide con el original");

                File.Move(part, target);
                part = null;
                if (item.Modified is { } m)
                {
                    try { File.SetLastWriteTime(target, m); } catch { }
                }
                copied++;
                doneBytes = startBytes + item.Size;

                if (move)
                {
                    try
                    {
                        device.Delete(item.Path);
                        deleted.Add(item.Path);
                    }
                    catch (Exception ex)
                    {
                        failed.Add(new ItemIssue(item.Name,
                            "Se copió bien, pero no se pudo borrar del teléfono: " + ex.Message));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                TryDelete(part);
                cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                TryDelete(part);
                failed.Add(new ItemIssue(item.Name, ex.Message));
                doneBytes = startBytes + item.Size;

                if (device.GetState().Status != DeviceStatus.Connected)
                {
                    for (var j = i + 1; j < items.Count; j++)
                        failed.Add(new ItemIssue(items[j].Name, "El teléfono se desconectó"));
                    break;
                }
            }
        }

        onProgress(Math.Min(items.Count, copied + skipped.Count + failed.Count), doneBytes, "");
        return new TransferResult(cancelled, copied, skipped, failed, deleted);
    }

    private static byte[] HashFile(string path)
    {
        using var fs = File.OpenRead(path);
        return SHA256.HashData(fs);
    }

    private static void TryDelete(string? path)
    {
        if (path == null) return;
        try { File.Delete(path); } catch { }
    }
}
