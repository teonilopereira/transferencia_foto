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

/// <summary>
/// Servidor web mínimo para recibir fotos desde el navegador del teléfono (pensado para el
/// iPhone, que por USB depende de los drivers de Apple). El teléfono abre una página, elige
/// fotos y videos, y cada archivo se sube con un POST cuyo cuerpo es el archivo tal cual.
///
/// Solo acepta pedidos que traen la clave aleatoria de la sesión en la ruta, así otro equipo
/// de la misma red no puede mandar archivos. Usa TcpListener (no HttpListener) para no pedir
/// permisos de administrador al escuchar en la red local.
/// </summary>
public sealed class WifiReceiver : IDisposable
{
    public const int PreferredPort = 8642;
    private const int MaxHeaderBytes = 16 * 1024;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);

    private readonly Func<string> _destDir;
    private readonly Func<string> _page;
    private readonly Action<ReceivedFile> _onFile;
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;

    public string Token { get; } = NewToken();
    public int Port { get; private set; }

    /// <param name="destDir">Carpeta donde guardar (se consulta en cada archivo).</param>
    /// <param name="page">HTML de la página que ve el teléfono. "{{TOKEN}}" se reemplaza por la clave.</param>
    /// <param name="onFile">Se llama (desde un hilo de fondo) por cada archivo guardado u omitido.</param>
    public WifiReceiver(Func<string> destDir, Func<string> page, Action<ReceivedFile> onFile)
    {
        _destDir = destDir;
        _page = page;
        _onFile = onFile;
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
    public IReadOnlyList<string> Urls() =>
        LocalAddresses().Select(ip => $"http://{ip}:{Port}/{Token}").ToList();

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

            var parts = req.Path.Trim('/').Split('/', 2);
            if (parts[0] != Token || parts[0].Length == 0)
            {
                await Respond(stream, 404, "text/plain", "No encontrado", ct);
                return;
            }
            var action = parts.Length > 1 ? parts[1] : "";

            if (req.Method == "GET" && action == "")
            {
                await Respond(stream, 200, "text/html; charset=utf-8", _page().Replace("{{TOKEN}}", Token), ct);
                return;
            }
            if (req.Method == "GET" && action == "ping")
            {
                await Respond(stream, 200, "application/json", "{\"ok\":true}", ct);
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

        var name = SafeName(req.Query.GetValueOrDefault("name") ?? "");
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

        var part = target + ".part";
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
            200 => "OK", 400 => "Bad Request", 404 => "Not Found", 411 => "Length Required",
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

    private static string NewToken()
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyz23456789";
        return string.Create(10, 0, (span, _) =>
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

    private sealed record Request(string Method, string Path, Dictionary<string, string> Query, long ContentLength)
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
            foreach (var line in lines.Skip(1))
            {
                var c = line.IndexOf(':');
                if (c > 0 && line[..c].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                    long.TryParse(line[(c + 1)..].Trim(), out var l) && l >= 0)
                    length = l;
                if (c > 0 && line[..c].Trim().Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                    length = -1; // chunked no se admite: la página siempre manda el tamaño
            }
            return new Request(first[0].ToUpperInvariant(), path, query, length);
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
