using System.IO;
using System.Text.Json;
using Transferencia.App.Devices;
using Transferencia.App.Services;

namespace Transferencia.App.Bridge;

/// <summary>
/// Une la interfaz (mensajes JSON) con los servicios. Handle() se llama en el hilo de la
/// ventana; "send" debe poder llamarse desde cualquier hilo.
/// </summary>
public sealed class AppController : IDisposable
{
    private static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Transferencia");
    private static readonly string SettingsFile = Path.Combine(DataDir, "settings.json");
    private static readonly string LogDir = Path.Combine(DataDir, "registro");

    private readonly IDeviceAdapter _device;
    private readonly Action<object> _send;
    private readonly Func<string, string?> _pickFolder;
    private readonly Func<string[]> _pickFiles;
    private List<string> _sharedPaths = [];
    private readonly ScanService _scan;
    private readonly TransferService _transfer;
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _scanCts, _jobCts;
    private DeviceState _state = new(DeviceStatus.None);
    private volatile bool _transferring, _scanDone;
    private bool _started;
    private string _dest;
    private bool _heicToJpg = true;
    private bool _byDate = true;
    private TransferLog? _log;
    private WifiReceiver? _wifi;
    private readonly object _wifiLock = new();

    public ThumbnailService Thumbs { get; }

    /// <param name="pickFiles">Diálogo para elegir fotos de la PC que se mandan al teléfono.</param>
    public AppController(IDeviceAdapter device, Action<object> send, Func<string, string?> pickFolder,
        Func<string[]>? pickFiles = null)
    {
        _device = device;
        _send = send;
        _pickFolder = pickFolder;
        _pickFiles = pickFiles ?? (() => []);
        _scan = new ScanService(device);
        _transfer = new TransferService(device);
        Thumbs = new ThumbnailService(device);
        _dest = LoadSettings(out _heicToJpg, out _byDate);
    }

    public void Handle(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            switch (root.GetProperty("type").GetString())
            {
                case "ready":
                    SendDestination();
                    SendOptions();
                    SendWifi();
                    if (!_started) { _started = true; _ = WatchLoop(); }
                    else Replay();
                    break;
                case "setOption":
                    if (root.TryGetProperty("heicToJpg", out var hj)) { _heicToJpg = hj.GetBoolean(); SaveSettings(); }
                    if (root.TryGetProperty("byDate", out var bd)) { _byDate = bd.GetBoolean(); SaveSettings(); }
                    SendOptions();
                    break;
                case "wifiStart":
                    StartWifi();
                    break;
                case "wifiStop":
                    StopWifi();
                    break;
                case "wifiNewCode":
                    lock (_wifiLock) _wifi?.NewPairingCode();
                    SendWifi();
                    break;
                case "wifiShare":
                    var chosen = _pickFiles();
                    if (chosen.Length > 0) ShareFiles(_sharedPaths.Concat(chosen).ToList());
                    break;
                case "wifiUnshare":
                    ShareFiles(root.TryGetProperty("path", out var one) && one.GetString() is { } gone
                        ? _sharedPaths.Where(x => !x.Equals(gone, StringComparison.OrdinalIgnoreCase)).ToList()
                        : []);
                    break;
                case "rescan":
                    if (_state.Status == DeviceStatus.Connected && !_transferring) StartScan();
                    break;
                case "openFolder":
                    OpenFolder(root.GetProperty("folderId").GetString() ?? "");
                    break;
                case "openAll":
                    OpenAll(root.GetProperty("kind").GetString() == "video" ? "video" : "photo");
                    break;
                case "pickDestination":
                    var picked = _pickFolder(_dest);
                    if (picked != null) { _dest = picked; SaveSettings(); SendDestination(); SendWifi(); Replay(); }
                    break;
                case "startTransfer":
                    StartTransfer(Strings(root, "folderIds"), Strings(root, "fileIds"),
                        root.TryGetProperty("fromFolderId", out var from) ? from.GetString() : null,
                        root.TryGetProperty("mode", out var mode) && mode.GetString() == "move");
                    break;
                case "cancelTransfer":
                    _jobCts?.Cancel();
                    break;
            }
        }
        catch (Exception ex) { Error(FriendlyErrors.Describe(ex)); }
    }

    /// <summary>Registro de lo ya pasado a la carpeta de destino actual.</summary>
    private TransferLog Log
    {
        get
        {
            var log = _log;
            if (log == null || !string.Equals(log.Root, Path.GetFullPath(_dest), StringComparison.OrdinalIgnoreCase))
                _log = log = new TransferLog(_dest, LogDir);
            return log;
        }
    }

    private bool AlreadyDone(FileItem x) =>
        Log.Find(new TransferItem(x.Path, x.Name, x.Size, x.Modified, _dest)) != null;

    // ---- dispositivo -------------------------------------------------------

    private async Task WatchLoop()
    {
        var ct = _life.Token;
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            if (!_transferring)
            {
                DeviceState st;
                try { st = await Task.Run(_device.GetState); }
                catch { st = new DeviceState(DeviceStatus.None); }

                if (first || st != _state)
                {
                    var statusChanged = first || st.Status != _state.Status;
                    _state = st;
                    first = false;
                    SendDevice();
                    if (statusChanged)
                    {
                        if (st.Status == DeviceStatus.Connected) StartScan();
                        else { _scanCts?.Cancel(); _scan.Clear(); Thumbs.Clear(); }
                    }
                }
            }
            try { await Task.Delay(2000, ct); } catch { break; }
        }
    }

    private void SendDevice() => _send(new
    {
        type = "device",
        state = _state.Status.ToString().ToLowerInvariant(),
        name = _state.Name,
        kind = _state.Kind,
        usedBytes = _state.UsedBytes,
        totalBytes = _state.TotalBytes
    });

    private void Replay()
    {
        SendDevice();
        if (_state.Status != DeviceStatus.Connected) return;
        _send(new { type = "scanStarted" });
        foreach (var f in _scan.All()) _send(FolderMessage(f));
        if (_scanDone) _send(new { type = "scanDone" });
    }

    // ---- carpetas ----------------------------------------------------------

    private void StartScan()
    {
        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        _scanDone = false;
        _send(new { type = "scanStarted" });
        Task.Run(() =>
        {
            try
            {
                _scan.Scan(f => { if (!cts.IsCancellationRequested) _send(FolderMessage(f)); }, cts.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (cts.IsCancellationRequested) return;
                Error("No se pudo leer el teléfono: " + FriendlyErrors.Describe(ex));
            }
            if (cts.IsCancellationRequested) return;
            _scanDone = true;
            _send(new { type = "scanDone" });
        });
    }

    /// <summary>"fresh" cuenta lo que todavía no se pasó a la carpeta de destino actual.</summary>
    private object FolderMessage(FolderInfo f) => new
    {
        type = "folder",
        id = f.Path,
        name = f.Name,
        path = f.Path.Trim('\\', '/').Replace("\\", " › ").Replace("/", " › "),
        photos = f.Photos,
        videos = f.Videos,
        bytes = f.Bytes,
        preview = f.Files.Where(x => x.Kind == "photo").Take(3).Select(x => x.Path).ToArray(),
        fresh = f.Files.Count(x => !AlreadyDone(x))
    };

    private void OpenFolder(string folderId)
    {
        var f = _scan.Get(folderId);
        if (f == null) { Error("No se encontró la carpeta. Probá volver a buscar."); return; }
        _send(new
        {
            type = "files",
            folderId,
            items = f.Files.Select(x => new { id = x.Path, name = x.Name, bytes = x.Size, kind = x.Kind, done = AlreadyDone(x) }).ToArray()
        });
    }

    /// <summary>Todas las fotos (o todos los videos) del teléfono, sin importar la carpeta.</summary>
    private void OpenAll(string kind) => _send(new
    {
        type = "files",
        folderId = "@" + kind,
        items = _scan.All().SelectMany(f => f.Files).Where(x => x.Kind == kind)
            .Select(x => new { id = x.Path, name = x.Name, bytes = x.Size, kind = x.Kind, done = AlreadyDone(x) }).ToArray()
    });

    // ---- copiar ------------------------------------------------------------

    private void StartTransfer(List<string> folderIds, List<string> fileIds, string? fromFolderId, bool move)
    {
        var modeName = move ? "move" : "copy";
        if (_transferring) return;
        if (_state.Status != DeviceStatus.Connected) { Error("El teléfono no está conectado."); return; }
        if (string.IsNullOrWhiteSpace(_dest)) { Error("Elegí primero una carpeta de destino."); return; }

        var items = new List<TransferItem>();
        foreach (var id in folderIds)
        {
            if (_scan.Get(id) is not { } f) continue;
            // Ordenado por fecha, la subcarpeta se decide al leer la fecha de cada foto.
            var dir = _byDate ? _dest : Path.Combine(_dest, DestinationNamer.Sanitize(f.Name));
            items.AddRange(f.Files.Select(x => new TransferItem(x.Path, x.Name, x.Size, x.Modified, dir)));
        }
        if (fileIds.Count > 0)
        {
            // Los archivos sueltos pueden venir de una carpeta o de las vistas "Fotos" / "Videos".
            var wanted = fileIds.ToHashSet();
            IReadOnlyList<FolderInfo> sources = fromFolderId != null && _scan.Get(fromFolderId) is { } src ? [src] : _scan.All();
            items.AddRange(sources.SelectMany(f => f.Files).Where(x => wanted.Contains(x.Path))
                .Select(x => new TransferItem(x.Path, x.Name, x.Size, x.Modified, _dest)));
        }
        if (items.Count == 0) { Error("No hay nada seleccionado para transferir."); return; }

        var total = items.Sum(x => x.Size);
        // Las copias JPG ocupan más o menos el doble que el HEIC.
        var needed = total + (_heicToJpg ? items.Where(x => HeicConverter.IsHeic(x.Name)).Sum(x => x.Size) * 2 : 0);
        try { Directory.CreateDirectory(_dest); }
        catch (Exception ex) { Error("No se puede usar la carpeta de destino: " + FriendlyErrors.Describe(ex)); return; }
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_dest))!);
            if (drive.AvailableFreeSpace < needed + 50L * 1024 * 1024)
            {
                Error($"No hay espacio suficiente en el disco de destino: hacen falta unos {needed / 1048576 + 50} MB " +
                      $"y quedan {drive.AvailableFreeSpace / 1048576} MB.");
                return;
            }
        }
        catch { /* rutas de red: no se puede medir el espacio, se intenta igual */ }

        _transferring = true;
        var cts = _jobCts = new CancellationTokenSource();
        var log = Log;
        var byDate = _byDate;
        _send(new { type = "transferStarted", mode = modeName, totalFiles = items.Count, totalBytes = total });
        Task.Run(() =>
        {
            TransferResult r;
            try
            {
                r = _transfer.Run(items, (n, b, name) => _send(new
                {
                    type = "transferProgress", doneFiles = n, doneBytes = b, current = name
                }), cts.Token, move, heicToJpg: _heicToJpg, strictSize: _state.Kind != "iphone", byDate: byDate, log: log);
            }
            catch (Exception ex)
            {
                r = new TransferResult(false, 0, [], [new ItemIssue("Transferencia", FriendlyErrors.Describe(ex))], []);
            }
            finally { _transferring = false; }

            // Lo que se movió ya no está en el teléfono: se actualizan las carpetas sin volver a recorrerlo.
            // Lo copiado deja de contar como nuevo.
            if (r.Deleted.Count > 0) _scan.RemoveFiles(r.Deleted);
            if (r.Deleted.Count > 0 || r.Copied > 0) Replay();

            _send(new
            {
                type = "transferDone",
                mode = modeName,
                cancelled = r.Cancelled,
                copied = r.Copied,
                moved = r.Deleted.Count,
                converted = r.Converted,
                skipped = r.Skipped,
                failed = r.Failed,
                warnings = r.Warnings ?? []
            });
        });
    }

    // ---- Wi‑Fi (iPhone sin cable) ------------------------------------------

    /// <summary>Carpeta donde se guarda lo que llega por Wi‑Fi.</summary>
    private string WifiFolder => Path.Combine(_dest, "Recibidas por Wi-Fi");

    private void StartWifi()
    {
        lock (_wifiLock)
        {
            if (_wifi == null)
            {
                var page = Path.Combine(UiFiles.Folder, "telefono.html");
                var rx = new WifiReceiver(() => WifiFolder, () => File.ReadAllText(page), OnWifiFile, _ => SendWifi());
                rx.SetShared(_sharedPaths);
                try { rx.Start(); }
                catch (Exception ex)
                {
                    rx.Dispose();
                    _send(new { type = "wifi", on = false, error = "No se pudo activar la recepción por Wi‑Fi: " + FriendlyErrors.Describe(ex) });
                    return;
                }
                _wifi = rx;
            }
        }
        SendWifi();
    }

    private void StopWifi()
    {
        lock (_wifiLock) { _wifi?.Dispose(); _wifi = null; }
        SendWifi();
    }

    private void SendWifi()
    {
        WifiReceiver? rx;
        lock (_wifiLock) rx = _wifi;
        var shared = (rx?.Shared.Select(f => f.Path) ?? _sharedPaths)
            .Select(p => new { path = p, name = Path.GetFileName(p), bytes = SafeLength(p) }).ToArray();
        if (rx == null) { _send(new { type = "wifi", on = false, shared }); return; }
        var urls = rx.Urls();
        _send(new
        {
            type = "wifi", on = true, url = urls[0], urls, qr = QrDataUrl(urls[0]), folder = WifiFolder,
            paired = rx.PairedCount, shared
        });
    }

    private void ShareFiles(List<string> paths)
    {
        lock (_wifiLock)
        {
            if (_wifi != null) _sharedPaths = _wifi.SetShared(paths).Select(f => f.Path).ToList();
            else _sharedPaths = paths.Where(p => File.Exists(p) && MediaTypes.KindOf(p) != null)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        SendWifi();
    }

    private static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    private void OnWifiFile(ReceivedFile f)
    {
        var jpg = false;
        string? warning = null;
        if (_heicToJpg && HeicConverter.IsHeic(f.Path))
        {
            try { jpg = HeicConverter.MakeJpeg(f.Path) != null; }
            catch (Exception ex) { warning = "No se pudo crear la versión JPG: " + FriendlyErrors.Describe(ex); }
        }
        _send(new { type = "wifiFile", name = f.Name, bytes = f.Bytes, skipped = f.Skipped, jpg, warning });
    }

    private static string QrDataUrl(string text)
    {
        using var gen = new QRCoder.QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCoder.QRCodeGenerator.ECCLevel.M);
        var png = new QRCoder.PngByteQRCode(data).GetGraphic(8);
        return "data:image/png;base64," + Convert.ToBase64String(png);
    }

    // ---- destino y opciones ------------------------------------------------

    private void SendDestination() => _send(new { type = "destination", path = _dest });

    /// <summary>"byDate": guarda en carpetas por año y mes según la fecha de la foto (si no, como en el teléfono).</summary>
    private void SendOptions() => _send(new { type = "options", heicToJpg = _heicToJpg, byDate = _byDate });

    private static string LoadSettings(out bool heicToJpg, out bool byDate)
    {
        heicToJpg = true;
        byDate = true;
        var dest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Teléfono");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            if (doc.RootElement.TryGetProperty("destination", out var d) && d.GetString() is { } p &&
                !string.IsNullOrWhiteSpace(p)) dest = p;
            if (doc.RootElement.TryGetProperty("heicToJpg", out var h) &&
                h.ValueKind is JsonValueKind.True or JsonValueKind.False) heicToJpg = h.GetBoolean();
            if (doc.RootElement.TryGetProperty("byDate", out var b) &&
                b.ValueKind is JsonValueKind.True or JsonValueKind.False) byDate = b.GetBoolean();
        }
        catch { }
        return dest;
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new { destination = _dest, heicToJpg = _heicToJpg, byDate = _byDate }));
        }
        catch { }
    }

    private void Error(string message) => _send(new { type = "error", message });

    private static List<string> Strings(JsonElement root, string name) =>
        root.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
            ? arr.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
            : [];

    public void Dispose()
    {
        lock (_wifiLock) { _wifi?.Dispose(); _wifi = null; }
        _life.Cancel();
        _scanCts?.Cancel();
        _jobCts?.Cancel();
    }
}
