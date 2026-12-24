using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Transferencia.App.Devices;

namespace Transferencia.App.Services;

public record TransferItem(string Path, string Name, long Size, DateTime? Modified, string DestDir);

public record ItemIssue(string Name, string Reason);

/// <param name="Deleted">Rutas borradas del teléfono (solo al mover).</param>
/// <param name="Converted">Copias JPG creadas a partir de fotos HEIC.</param>
/// <param name="Warnings">Avisos que no afectan al original (p. ej. un HEIC que no se pudo pasar a JPG).</param>
public record TransferResult(bool Cancelled, int Copied, List<ItemIssue> Skipped, List<ItemIssue> Failed,
    List<string> Deleted, int Converted = 0, List<ItemIssue>? Warnings = null);

/// <summary>
/// Copia o mueve archivos del teléfono a la PC. Cada archivo se escribe con un final temporal
/// (<see cref="TempFiles.Suffix"/>) y se renombra al terminar, así una cancelación o desconexión
/// no deja archivos a medias. Al mover, el original se borra SOLO si la copia en disco tiene la
/// misma huella (SHA-256) que los datos leídos del teléfono; ante cualquier duda, se conserva.
/// Las copias JPG de los HEIC se hacen en segundo plano, en paralelo, mientras sigue la copia.
/// </summary>
/// <param name="makeJpeg">Crea la copia JPG de un HEIC (por defecto <see cref="HeicConverter.MakeJpeg"/>).</param>
/// <param name="jpegWorkers">Conversiones a JPG simultáneas (por defecto, según los núcleos del procesador).</param>
public sealed class TransferService(IDeviceAdapter device, Func<string, string?>? makeJpeg = null, int jpegWorkers = 0)
{
    private readonly Func<string, string?> _makeJpeg = makeJpeg ?? HeicConverter.MakeJpeg;
    private readonly int _jpegWorkers = jpegWorkers > 0 ? jpegWorkers : Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <param name="heicToJpg">Además del HEIC original, guarda una copia en JPG.</param>
    /// <param name="strictSize">
    /// Exige que lo leído mida lo que informó el teléfono. El iPhone con «Transferir a Mac o PC:
    /// Automático» convierte las fotos al vuelo y el tamaño informado no siempre coincide, así que
    /// para el iPhone se acepta lo leído completo (al mover, la huella SHA-256 sigue protegiendo).
    /// </param>
    /// <param name="byDate">Guarda en subcarpetas por año y mes ("2026\12 diciembre") según la fecha de la foto.</param>
    /// <param name="log">Registro de lo ya pasado: lo que figura ahí y sigue en la PC no se vuelve a copiar.</param>
    public TransferResult Run(IReadOnlyList<TransferItem> items,
        Action<int, long, string> onProgress, CancellationToken ct, bool move = false,
        bool heicToJpg = false, bool strictSize = true, bool byDate = false, TransferLog? log = null)
    {
        var warnings = new List<ItemIssue>();
        var converted = 0;
        var jpegJobs = new List<Task>();
        using var jpegSlots = new SemaphoreSlim(_jpegWorkers);

        // La conversión a JPG va en segundo plano para no frenar la copia desde el teléfono.
        void Jpeg(string savedPath, string name)
        {
            if (!heicToJpg || !HeicConverter.IsHeic(savedPath)) return;
            jpegSlots.Wait();
            jpegJobs.Add(Task.Run(() =>
            {
                try { if (_makeJpeg(savedPath) != null) Interlocked.Increment(ref converted); }
                catch (Exception ex)
                {
                    lock (warnings)
                        warnings.Add(new ItemIssue(name, "Se copió, pero no se pudo crear la versión JPG: " + FriendlyErrors.Describe(ex)));
                }
                finally { jpegSlots.Release(); }
            }));
        }

        var skipped = new List<ItemIssue>();
        var failed = new List<ItemIssue>();
        var deleted = new List<string>();
        var copied = 0;
        var cancelled = false;
        long doneBytes = 0;
        var buffer = new byte[1024 * 1024];
        var clock = Stopwatch.StartNew();

        foreach (var dir in items.Select(x => x.DestDir).Distinct(StringComparer.OrdinalIgnoreCase))
            TempFiles.CleanUp(dir);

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

        byte[] PhoneHash(TransferItem item, int i, long startBytes)
        {
            using var src = device.OpenRead(item.Path);
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Pump(src, null, h, i, item.Name, startBytes);
            return h.GetHashAndReset();
        }

        void DeleteFromPhone(TransferItem item)
        {
            device.Delete(item.Path);
            deleted.Add(item.Path);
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

                // 1) Ya se había pasado antes (según el registro) y sigue en la PC.
                if (log?.Find(item) is { } earlier)
                {
                    if (!move)
                    {
                        skipped.Add(new ItemIssue(item.Name, "Ya se había pasado antes"));
                        Jpeg(earlier, item.Name);
                        doneBytes = startBytes + item.Size;
                        continue;
                    }
                    if (PhoneHash(item, i, startBytes).AsSpan().SequenceEqual(HashFile(earlier)))
                    {
                        Jpeg(earlier, item.Name);
                        DeleteFromPhone(item);
                        skipped.Add(new ItemIssue(item.Name, "Ya estaba en la PC; se borró del teléfono"));
                        doneBytes = startBytes + item.Size;
                        continue;
                    }
                    doneBytes = startBytes; // el contenido cambió: se copia de nuevo, abajo
                }

                // 2) Sin ordenar por fecha: el destino se conoce antes de copiar.
                string? target = null;
                if (!byDate)
                {
                    target = DestinationNamer.Resolve(item.DestDir, item.Name, item.Size, out var existing);
                    if (target == null)
                    {
                        if (!move)
                        {
                            skipped.Add(new ItemIssue(item.Name, "Ya existía en el destino"));
                            log?.Add(item, existing!);
                            Jpeg(existing!, item.Name);
                        }
                        else
                        {
                            // Ya hay una copia (p. ej. de un intento anterior): se borra el original
                            // solo si su contenido es idéntico al del archivo que está en el destino.
                            if (!PhoneHash(item, i, startBytes).AsSpan().SequenceEqual(HashFile(existing!)))
                                throw new IOException("En el destino hay un archivo distinto con el mismo nombre y tamaño");
                            log?.Add(item, existing!);
                            Jpeg(existing!, item.Name);
                            DeleteFromPhone(item);
                            skipped.Add(new ItemIssue(item.Name, "Ya estaba en el destino; se borró del teléfono"));
                        }
                        doneBytes = startBytes + item.Size;
                        continue;
                    }
                }

                // 3) Copia a un archivo temporal y verificación.
                part = (target ?? Path.Combine(item.DestDir, DestinationNamer.Sanitize(item.Name))) + TempFiles.Suffix;
                long written;
                byte[]? sourceHash;
                using (var src = device.OpenRead(item.Path))
                using (var dst = File.Create(part))
                using (var h = move ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null)
                {
                    written = Pump(src, dst, h, i, item.Name, startBytes);
                    sourceHash = h?.GetHashAndReset();
                }

                if (item.Size > 0 && written != item.Size && (strictSize || written == 0))
                    throw new IOException("La copia quedó incompleta");
                var partHash = sourceHash != null ? HashFile(part) : null;
                if (sourceHash != null && !sourceHash.AsSpan().SequenceEqual(partHash))
                    throw new IOException("La copia no coincide con el original");

                var taken = CaptureDate.Read(part, item.Name) ?? item.Modified;

                // 4) Ordenado por fecha: ahora que se leyó la fecha de la foto, se elige la carpeta.
                if (target == null)
                {
                    var dir = Path.Combine(item.DestDir, CaptureDate.Folder(taken));
                    Directory.CreateDirectory(dir);
                    partHash ??= HashFile(part);
                    var same = DestinationNamer.FindIdentical(dir, item.Name, written, partHash);
                    if (same != null)
                    {
                        TryDelete(part);
                        part = null;
                        log?.Add(item, same);
                        Jpeg(same, item.Name);
                        if (move)
                        {
                            DeleteFromPhone(item);
                            skipped.Add(new ItemIssue(item.Name, "Ya estaba en el destino; se borró del teléfono"));
                        }
                        else skipped.Add(new ItemIssue(item.Name, "Ya existía en el destino"));
                        doneBytes = startBytes + item.Size;
                        continue;
                    }
                    target = DestinationNamer.Free(dir, item.Name);
                }

                File.Move(part, target);
                part = null;
                if (taken is { } t)
                {
                    try { File.SetLastWriteTime(target, t); File.SetCreationTime(target, t); } catch { }
                }
                log?.Add(item, target);
                copied++;
                doneBytes = startBytes + item.Size;
                Jpeg(target, item.Name);

                if (move)
                {
                    try { DeleteFromPhone(item); }
                    catch (Exception ex)
                    {
                        failed.Add(new ItemIssue(item.Name,
                            "Se copió bien, pero no se pudo borrar del teléfono: " + FriendlyErrors.Describe(ex)));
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
                failed.Add(new ItemIssue(item.Name, FriendlyErrors.Describe(ex)));
                doneBytes = startBytes + item.Size;

                if (device.GetState().Status != DeviceStatus.Connected)
                {
                    for (var j = i + 1; j < items.Count; j++)
                        failed.Add(new ItemIssue(items[j].Name, "El teléfono se desconectó"));
                    break;
                }
            }
        }

        var done = Math.Min(items.Count, copied + skipped.Count + failed.Count);
        if (jpegJobs.Any(t => !t.IsCompleted)) onProgress(done, doneBytes, "Creando las copias JPG…");
        Task.WaitAll(jpegJobs);

        onProgress(done, doneBytes, "");
        return new TransferResult(cancelled, copied, skipped, failed, deleted, converted, warnings);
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
