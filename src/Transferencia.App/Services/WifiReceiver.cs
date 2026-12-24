using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.IO;

namespace Transferencia.App.Services;

/// <summary>Un archivo que llegó por Wi‑Fi.</summary>
/// <param name="Skipped">Ya estaba en el destino con el mismo nombre y tamaño.</param>
public record ReceivedFile(string Name, string Path, long Bytes, bool Skipped);

/// <summary>Un archivo de la PC ofrecido para bajar al teléfono.</summary>
public record SharedFile(string Id, string Name, string Path, long Bytes, string Kind);

/// <summary>
/// Servidor web mínimo para pasar fotos con el navegador del teléfono (pensado para el
/// iPhone, que por USB depende de los drivers de Apple). El teléfono abre una página, elige
/// fotos y videos, y cada archivo se sube con un POST cuyo cuerpo es el archivo tal cual.
/// La misma página lista los archivos que la PC comparte para bajarlos al teléfono.
///
/// Seguridad: el QR lleva un código de UN SOLO USO ("/p/código"). El primer teléfono que lo
/// abre lo canjea por una clave secreta propia ("/s/clave/...") y el código deja de servir;
/// la app muestra enseguida un código nuevo para otro teléfono. Todo lo demás exige una clave
/// canjeada, así nadie más en la red puede mandar ni bajar archivos aunque haya visto el QR.
/// Usa TcpListener (no HttpListener) para no pedir permisos de administrador.
/// </summary>
public sealed class WifiReceiver : IDisposable
{
    public const int PreferredPort = 8642;
    private const int MaxHeaderBytes = 16 * 1024;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);

    private readonly Func<string> _destDir;
    private readonly Func<string> _page;
    private readonly Action<ReceivedFile> _onFile;
    private readonly Action<int>? _onPaired;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private readonly HashSet<string> _sessions = [];
    private IReadOnlyList<SharedFile> _shared = [];
    private string _code = NewToken(8);
    private TcpListener? _listener;

    /// <summary>Código de un solo uso que va en el QR. Cambia cada vez que un teléfono lo usa.</summary>
    public string PairingCode { get { lock (_lock) return _code; } }

    /// <summary>Teléfonos que ya canjearon un código.</summary>
    public int PairedCount { get { lock (_lock) return _sessions.Count; } }

    public int Port { get; private set; }

    public IReadOnlyList<SharedFile> Shared { get { lock (_lock) return _shared; } }

    /// <param name="destDir">Carpeta donde guardar (se consulta en cada archivo).</param>
    /// <param name="page">HTML de la página que ve el teléfono. "{{BASE}}" se reemplaza por "/s/clave".</param>
    /// <param name="onFile">Se llama (desde un hilo de fondo) por cada archivo guardado u omitido.</param>
    /// <param name="onPaired">Un teléfono canjeó el código (recibe cuántos hay). Hay que mostrar el QR nuevo.</param>
    public WifiReceiver(Func<string> destDir, Func<string> page, Action<ReceivedFile> onFile, Action<int>? onPaired = null)
    {
        _destDir = destDir;
        _page = page;
        _onFile = onFile;
        _onPaired = onPaired;
    }

    /// <summary>Invalida el código actual y genera otro (los teléfonos ya conectados siguen andando).</summary>
    public string NewPairingCode()
    {
        lock (_lock) return _code = NewToken(8);
    }

    /// <summary>Define los archivos de la PC que el teléfono puede bajar. Ignora los que no existen.</summary>
    public IReadOnlyList<SharedFile> SetShared(IEnumerable<string> paths)
    {
        var list = new List<SharedFile>();
        foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var fi = new FileInfo(p);
                var kind = MediaTypes.KindOf(fi.Name);
                if (!fi.Exists || kind == null) continue;
                list.Add(new SharedFile(NewToken(12), fi.Name, fi.FullName, fi.Length, kind));
            }
            catch { }
        }
        lock (_lock) _shared = list;
        return list;
    }

    /// <summary>Empieza a escuchar en todas las interfaces. Prueba el puerto preferido y si está ocupado usa otro.</summary>
    public void Start(int port = PreferredPort)
    {
        if (_listener != null) return;
        TcpListener listener;
        try
        {
            listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
        }
        catch (SocketException) when (port != 0)
        {
            listener = new TcpListener(IPAddress.Any, 0);
            listener.Start();
        }
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = AcceptLoop(listener, _stop.Token);
    }

    /// <summary>Direcciones para escribir en el teléfono, la más probable primero.</summary>
    public IReadOnlyList<string> Urls()
    {
        var code = PairingCode;
        return LocalAddresses().Select(ip => $"http://{ip}:{Port}/p/{code}").ToList();
    }

    private async Task AcceptLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Task.Run(() => Serve(client, ct), ct);
        }
    }

    private async Task Serve(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(IdleTimeout);

            var (head, leftover) = await ReadHeaders(stream, idle.Token);
            if (head == null) return;
            var req = Request.Parse(head);
            if (req == null) { await Respond(stream, 400, "text/plain", "Pedido inválido", ct); return; }

            var parts = req.Path.Trim('/').Split('/', 3);

            // 1) Canje del código del QR (un solo uso) por una clave propia del teléfono.
            if (req.Method == "GET" && parts.Length == 2 && parts[0] == "p")
            {
                var secret = Redeem(parts[1]);
                if (secret == null)
                {
                    await Respond(stream, 403, "text/html; charset=utf-8", UsedCodePage, ct);
                    return;
                }
                await Redirect(stream, $"/s/{secret}/", ct);
                return;
            }

            // 2) Todo lo demás exige una clave ya canjeada.
            if (parts.Length < 2 || parts[0] != "s" || !IsSession(parts[1]))
            {
                if (req.Method == "GET" && (parts.Length < 3 || parts[2] == ""))
                    await Respond(stream, 403, "text/html; charset=utf-8", UsedCodePage, ct);
                else
                    await Respond(stream, 403, "application/json", Error("Escaneá otra vez el código QR de la computadora"), ct);
                return;
            }
            var basePath = $"/s/{parts[1]}";
            var action = parts.Length > 2 ? parts[2] : "";

            if (req.Method == "GET" && action == "")
            {
                if (!req.Path.EndsWith('/')) { await Redirect(stream, basePath + "/", ct); return; }
                await Respond(stream, 200, "text/html; charset=utf-8", _page().Replace("{{BASE}}", basePath), ct);
                return;
            }
            if (req.Method == "GET" && action == "ping")
            {
                await Respond(stream, 200, "application/json", "{\"ok\":true}", ct);
                return;
            }
            if (req.Method == "GET" && action == "files")
            {
                await Respond(stream, 200, "application/json", SharedJson(), ct);
                return;
            }
            if (req.Method == "GET" && action.StartsWith("dl/", StringComparison.Ordinal))
            {
                await Download(stream, action[3..], req.Query.ContainsKey("inline"), ct); // sin límite de 60 s: un video tarda
                return;
            }
            if (req.Method == "POST" && action == "upload")
            {
                var body = new BodyStream(stream, leftover, req.ContentLength);
                var (status, json) = await Receive(req, body, idle);
                await Respond(stream, status, "application/json", json, ct);
                return;
            }
            await Respond(stream, 404, "text/plain", "No encontrado", ct);
        }
        catch { /* conexión cortada o tiempo agotado: el teléfono reintenta */ }
    }

    private async Task<(int Status, string Json)> Receive(Request req, BodyStream body, CancellationTokenSource idle)
    {
        if (req.ContentLength < 0) return (411, Error("Falta el tamaño del archivo"));

        var name = WithExtension(SafeName(req.Query.GetValueOrDefault("name") ?? ""), req.ContentType);
        if (MediaTypes.KindOf(name) == null) return (415, Error("Solo se aceptan fotos y videos"));

        var dir = _destDir();
        Directory.CreateDirectory(dir);
        try
        {
            var drive = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(dir))!);
            if (drive.AvailableFreeSpace < req.ContentLength + 50L * 1024 * 1024)
                return (507, Error("No hay espacio suficiente en la computadora"));
        }
        catch { /* rutas de red: no se puede medir */ }

        var target = DestinationNamer.Resolve(dir, name, req.ContentLength, out var existing);
        if (target == null)
        {
            // Ya estaba (p. ej. un reintento): se descarta el cuerpo sin guardarlo.
            await body.DrainAsync(idle.Token);
            _onFile(new ReceivedFile(name, existing!, req.ContentLength, true));
            return (200, "{\"ok\":true,\"skipped\":true}");
        }

        var part = target + TempFiles.Suffix;
        try
        {
            long written = 0;
            var buffer = new byte[256 * 1024];
            await using (var dst = File.Create(part))
            {
                int n;
                while ((n = await body.ReadAsync(buffer, idle.Token)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), idle.Token);
                    written += n;
                    idle.CancelAfter(IdleTimeout); // mientras lleguen datos, no se corta
                }
            }
            if (written != req.ContentLength) throw new IOException("El archivo llegó incompleto");

            // Si entre tanto apareció otro archivo con ese nombre, se busca otro.
            target = DestinationNamer.Resolve(dir, name, req.ContentLength, out existing);
            if (target == null)
            {
                File.Delete(part);
                _onFile(new ReceivedFile(name, existing!, written, true));
                return (200, "{\"ok\":true,\"skipped\":true}");
            }
            File.Move(part, target);
            if (long.TryParse(req.Query.GetValueOrDefault("mtime"), out var ms) && ms > 0)
            {
                try { File.SetLastWriteTime(target, DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime); } catch { }
            }
            _onFile(new ReceivedFile(System.IO.Path.GetFileName(target), target, written, false));
            return (200, "{\"ok\":true}");
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }

    private string? Redeem(string code)
    {
        int count;
        string secret;
        lock (_lock)
        {
            if (code.Length == 0 || !CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(code), Encoding.ASCII.GetBytes(_code))) return null;
            _code = NewToken(8); // el código ya no sirve para otro teléfono
            secret = NewToken(24);
            _sessions.Add(secret);
            count = _sessions.Count;
        }
        try { _onPaired?.Invoke(count); } catch { }
        return secret;
    }

    private bool IsSession(string secret)
    {
        lock (_lock) return secret.Length > 0 && _sessions.Contains(secret);
    }

    private string SharedJson()
    {
        var items = Shared.Select(f =>
            $"{{\"id\":\"{f.Id}\",\"name\":\"{JsonText(f.Name)}\",\"bytes\":{f.Bytes},\"kind\":\"{f.Kind}\"}}");
        return "{\"ok\":true,\"files\":[" + string.Join(",", items) + "]}";
    }

    private async Task Download(NetworkStream stream, string id, bool inline, CancellationToken ct)
    {
        var file = Shared.FirstOrDefault(f => f.Id == id);
        if (file == null || !File.Exists(file.Path))
        {
            await Respond(stream, 404, "application/json", Error("Ese archivo ya no está disponible"), ct);
            return;
        }
        await using var src = File.OpenRead(file.Path);
        var ascii = new string(file.Name.Select(c => c is >= ' ' and < (char)127 and not '"' and not '\\' ? c : '_').ToArray());
        var disposition = (inline ? "inline" : "attachment") +
                          $"; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(file.Name)}";
        var head = $"HTTP/1.1 200 OK\r\nContent-Type: {MimeOf(file.Name)}\r\nContent-Length: {src.Length}\r\n" +
                   $"Content-Disposition: {disposition}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        await src.CopyToAsync(stream, 256 * 1024, ct);
        await stream.FlushAsync(ct);
    }

    private static readonly Dictionary<string, string> Mimes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png", [".gif"] = "image/gif",
        [".webp"] = "image/webp", [".heic"] = "image/heic", [".heif"] = "image/heif", [".bmp"] = "image/bmp",
        [".dng"] = "image/x-adobe-dng", [".mov"] = "video/quicktime", [".mp4"] = "video/mp4", [".m4v"] = "video/x-m4v",
        [".3gp"] = "video/3gpp", [".webm"] = "video/webm", [".mkv"] = "video/x-matroska", [".avi"] = "video/x-msvideo",
    };

    private static string MimeOf(string name) =>
        Mimes.GetValueOrDefault(System.IO.Path.GetExtension(name)) ?? "application/octet-stream";

    /// <summary>
    /// Si el navegador manda un nombre sin extensión de foto o video (pasa con algunos videos y
    /// Live Photos del iPhone), la deduce del tipo que informa: video/quicktime → .mov, etc.
    /// </summary>
    public static string WithExtension(string name, string? contentType)
    {
        if (MediaTypes.KindOf(name) != null || string.IsNullOrEmpty(contentType)) return name;
        var type = contentType.Split(';')[0].Trim();
        var ext = type.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/heic" or "image/heic-sequence" => ".heic",
            "image/heif" => ".heif",
            "image/png" => ".png",
            "video/quicktime" => ".mov",
            "video/mp4" => ".mp4",
            "video/x-m4v" => ".m4v",
            _ => Mimes.FirstOrDefault(kv => kv.Value.Equals(type, StringComparison.OrdinalIgnoreCase)).Key
        };
        return ext == null ? name : name + ext;
    }

    private static string JsonText(string text) =>
        System.Text.Json.JsonEncodedText.Encode(text).ToString();

    private const string UsedCodePage =
        "<!doctype html><html lang=\"es\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
        "<title>Código vencido</title><body style=\"background:#08080b;color:#f4f4f7;font:17px/1.5 -apple-system,system-ui,sans-serif;padding:40px 22px\">" +
        "<h2>Este código ya se usó</h2><p style=\"color:#8b8b9a\">Por seguridad, cada código QR sirve para un solo teléfono. " +
        "Escaneá el código que se ve ahora en la computadora.</p></body></html>";

    private static async Task Redirect(NetworkStream stream, string location, CancellationToken ct)
    {
        var head = $"HTTP/1.1 303 See Other\r\nLocation: {location}\r\nContent-Length: 0\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        await stream.FlushAsync(ct);
    }

    /// <summary>Nombre de archivo seguro: sin carpetas ni caracteres inválidos en Windows.</summary>
    public static string SafeName(string raw)
    {
        var name = raw.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        name = DestinationNamer.Sanitize(name);
        return name is "." or ".." ? "archivo" : name;
    }

    private static string Error(string message) =>
        "{\"ok\":false,\"error\":\"" + message.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}";

    private static async Task Respond(NetworkStream stream, int status, string type, string body, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var reason = status switch
        {
            200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 411 => "Length Required",
            415 => "Unsupported Media Type", 507 => "Insufficient Storage", _ => "Error"
        };
        var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\n" +
                   "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    /// <summary>Lee hasta el fin de los encabezados. Devuelve también lo que ya se leyó del cuerpo.</summary>
    private static async Task<(string? Head, ArraySegment<byte> Leftover)> ReadHeaders(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[MaxHeaderBytes];
        var len = 0;
        while (len < buf.Length)
        {
            var n = await stream.ReadAsync(buf.AsMemory(len), ct);
            if (n == 0) return (null, default);
            len += n;
            var end = IndexOfHeaderEnd(buf, len);
            if (end >= 0)
                return (Encoding.ASCII.GetString(buf, 0, end), new ArraySegment<byte>(buf, end + 4, len - end - 4));
        }
        return (null, default);
    }

    private static int IndexOfHeaderEnd(byte[] b, int len)
    {
        for (var i = 0; i + 3 < len; i++)
            if (b[i] == '\r' && b[i + 1] == '\n' && b[i + 2] == '\r' && b[i + 3] == '\n') return i;
        return -1;
    }

    /// <summary>IPv4 de las placas de red activas; primero las que tienen puerta de enlace (la red de casa).</summary>
    public static IReadOnlyList<IPAddress> LocalAddresses()
    {
        var found = new List<(IPAddress Ip, int Rank)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = nic.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                var virtualNic = nic.Description.Contains("virtual", StringComparison.OrdinalIgnoreCase) ||
                                 nic.Description.Contains("vmware", StringComparison.OrdinalIgnoreCase) ||
                                 nic.Description.Contains("hyper-v", StringComparison.OrdinalIgnoreCase);
                foreach (var a in props.UnicastAddresses)
                {
                    if (a.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(a.Address)) continue;
                    var bytes = a.Address.GetAddressBytes();
                    if (bytes[0] == 169 && bytes[1] == 254) continue; // sin DHCP
                    var rank = (hasGateway ? 0 : 2) + (virtualNic ? 1 : 0);
                    found.Add((a.Address, rank));
                }
            }
        }
        catch { }
        if (found.Count == 0) return [IPAddress.Loopback];
        return found.OrderBy(x => x.Rank).Select(x => x.Ip).Distinct().ToList();
    }

    private static string NewToken(int length)
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyz23456789";
        return string.Create(length, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++) span[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        });
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    private sealed record Request(string Method, string Path, Dictionary<string, string> Query, long ContentLength,
        string? ContentType)
    {
        public static Request? Parse(string head)
        {
            var lines = head.Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length < 2) return null;
            var target = first[1];
            var q = target.IndexOf('?');
            var path = Uri.UnescapeDataString(q < 0 ? target : target[..q]);
            var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (q >= 0)
            {
                foreach (var pair in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var eq = pair.IndexOf('=');
                    var k = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
                    var v = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
                    query[k] = v;
                }
            }
            long length = -1;
            string? contentType = null;
            foreach (var line in lines.Skip(1))
            {
                var c = line.IndexOf(':');
                if (c > 0 && line[..c].Trim().Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                    contentType = line[(c + 1)..].Trim();
                if (c > 0 && line[..c].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                    long.TryParse(line[(c + 1)..].Trim(), out var l) && l >= 0)
                    length = l;
                if (c > 0 && line[..c].Trim().Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                    length = -1; // chunked no se admite: la página siempre manda el tamaño
            }
            return new Request(first[0].ToUpperInvariant(), path, query, length, contentType);
        }
    }

    /// <summary>Cuerpo del pedido: primero lo que quedó tras los encabezados, después la red, hasta Content-Length.</summary>
    private sealed class BodyStream(NetworkStream net, ArraySegment<byte> leftover, long length)
    {
        private int _leftPos;
        private long _remaining = Math.Max(0, length);

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
        {
            if (_remaining <= 0) return 0;
            var max = (int)Math.Min(buffer.Length, _remaining);
            int n;
            if (_leftPos < leftover.Count)
            {
                n = Math.Min(max, leftover.Count - _leftPos);
                leftover.AsMemory(_leftPos, n).CopyTo(buffer);
                _leftPos += n;
            }
            else
            {
                n = await net.ReadAsync(buffer[..max], ct);
                if (n == 0) return 0;
            }
            _remaining -= n;
            return n;
        }

        public async Task DrainAsync(CancellationToken ct)
        {
            var buf = new byte[64 * 1024];
            while (await ReadAsync(buf, ct) > 0) { }
        }
    }
}
