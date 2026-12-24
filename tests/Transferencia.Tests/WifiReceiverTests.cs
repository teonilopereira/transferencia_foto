using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Transferencia.App.Services;
using Xunit;

namespace Transferencia.Tests;

public sealed class WifiReceiverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "transf-wifi-" + Guid.NewGuid().ToString("N"));
    private readonly string _dest;
    private readonly List<ReceivedFile> _received = [];
    private readonly List<int> _paired = [];
    private readonly WifiReceiver _rx;
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly string _host;

    public WifiReceiverTests()
    {
        _dest = Path.Combine(_root, "dest");
        _rx = new WifiReceiver(() => _dest, () => "<p>base {{BASE}}</p>",
            f => { lock (_received) _received.Add(f); }, n => { lock (_paired) _paired.Add(n); });
        _rx.Start(0);
        _host = $"http://127.0.0.1:{_rx.Port}";
    }

    public void Dispose()
    {
        _http.Dispose();
        _rx.Dispose();
        try { Directory.Delete(_root, true); } catch { }
    }

    /// <summary>Canjea el código del QR como lo haría el iPhone y devuelve la base "/s/clave".</summary>
    private async Task<string> Pair(string? code = null)
    {
        var r = await _http.GetAsync($"{_host}/p/{code ?? _rx.PairingCode}");
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
        return _host + r.Headers.Location!.OriginalString.TrimEnd('/');
    }

    private Task<HttpResponseMessage> Upload(string session, string name, byte[] data, string? type = null)
    {
        var content = new ByteArrayContent(data);
        if (type != null) content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
        return _http.PostAsync(session + "/upload?name=" + Uri.EscapeDataString(name), content);
    }

    [Fact]
    public async Task El_codigo_del_qr_sirve_una_sola_vez()
    {
        var code = _rx.PairingCode;
        var session = await Pair(code);

        Assert.NotEqual(code, _rx.PairingCode);                       // apareció otro código
        Assert.Equal([1], _paired);
        var again = await _http.GetAsync($"{_host}/p/{code}");
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);       // el viejo ya no sirve
        Assert.Contains("/s/", await _http.GetStringAsync(session + "/"));
    }

    [Fact]
    public async Task Sin_canjear_el_codigo_no_se_puede_subir_ni_bajar()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await Upload($"{_host}/s/inventada", "a.jpg", new byte[3])).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync($"{_host}/s/inventada/files")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Upload($"{_host}/p/{_rx.PairingCode}", "a.jpg", new byte[3])).StatusCode);
        Assert.False(Directory.Exists(_dest));
    }

    [Fact]
    public async Task Nuevo_codigo_invalida_el_anterior_pero_no_las_sesiones()
    {
        var session = await Pair();
        var old = _rx.PairingCode;
        _rx.NewPairingCode();

        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync($"{_host}/p/{old}")).StatusCode);
        Assert.True((await Upload(session, "a.jpg", new byte[3])).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Guarda_el_archivo_identico()
    {
        var session = await Pair();
        var data = Enumerable.Range(0, 2_500_000).Select(i => (byte)(i * 31)).ToArray();
        var r = await Upload(session, "IMG_0001.JPG", data);

        Assert.True(r.IsSuccessStatusCode);
        Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(_dest, "IMG_0001.JPG")));
        Assert.False(Assert.Single(_received).Skipped);
    }

    [Fact]
    public async Task Acepta_videos_y_deduce_la_extension_si_falta()
    {
        var session = await Pair();
        await Upload(session, "IMG_0002.MOV", new byte[50], "video/quicktime");
        await Upload(session, "IMG_0003", new byte[40], "video/quicktime"); // Live Photo / video sin extensión
        await Upload(session, "IMG_0004", new byte[30], "image/heic");

        Assert.True(File.Exists(Path.Combine(_dest, "IMG_0002.MOV")));
        Assert.True(File.Exists(Path.Combine(_dest, "IMG_0003.mov")));
        Assert.True(File.Exists(Path.Combine(_dest, "IMG_0004.heic")));
    }

    [Fact]
    public async Task Un_reintento_no_duplica_y_otro_tamano_se_renombra()
    {
        var session = await Pair();
        await Upload(session, "a.jpg", new byte[100]);
        var again = await Upload(session, "a.jpg", new byte[100]);
        await Upload(session, "a.jpg", new byte[5]);

        Assert.Contains("skipped", await again.Content.ReadAsStringAsync());
        Assert.Equal(100, new FileInfo(Path.Combine(_dest, "a.jpg")).Length);
        Assert.Equal(5, new FileInfo(Path.Combine(_dest, "a (1).jpg")).Length);
    }

    [Fact]
    public async Task No_permite_salir_de_la_carpeta_ni_otros_tipos()
    {
        var session = await Pair();
        await Upload(session, "..\\..\\x.jpg", new byte[3]);
        var exe = await Upload(session, "programa.exe", new byte[3], "application/octet-stream");

        Assert.True(File.Exists(Path.Combine(_dest, "x.jpg")));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, exe.StatusCode);
        Assert.False(File.Exists(Path.Combine(_dest, "programa.exe")));
    }

    [Fact]
    public async Task Un_envio_cortado_no_deja_archivos_a_medias()
    {
        var session = new Uri(await Pair());
        using (var tcp = new TcpClient("127.0.0.1", _rx.Port))
        {
            var s = tcp.GetStream();
            var head = $"POST {session.AbsolutePath}/upload?name=v.mp4 HTTP/1.1\r\nHost: x\r\nContent-Length: 100000\r\n\r\n";
            await s.WriteAsync(Encoding.ASCII.GetBytes(head));
            await s.WriteAsync(new byte[4000]);
        }
        await Task.Delay(500);
        Assert.False(Directory.Exists(_dest) && Directory.EnumerateFiles(_dest).Any());
        Assert.Empty(_received);
    }

    [Fact]
    public async Task El_telefono_baja_los_archivos_que_comparte_la_pc()
    {
        var pc = Path.Combine(_root, "pc");
        Directory.CreateDirectory(pc);
        var photo = Path.Combine(pc, "vacaciones ñ.jpg");
        var data = Enumerable.Range(0, 300_000).Select(i => (byte)i).ToArray();
        File.WriteAllBytes(photo, data);
        File.WriteAllText(Path.Combine(pc, "notas.txt"), "no");
        var shared = _rx.SetShared([photo, Path.Combine(pc, "notas.txt"), Path.Combine(pc, "no-existe.jpg")]);

        var file = Assert.Single(shared); // solo fotos y videos que existen
        var session = await Pair();
        var list = await _http.GetStringAsync(session + "/files");
        Assert.Contains(file.Id, list);
        Assert.Contains("vacaciones", list);

        var r = await _http.GetAsync($"{session}/dl/{file.Id}");
        Assert.Equal("image/jpeg", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", r.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal(data, await r.Content.ReadAsByteArrayAsync());

        var inline = await _http.GetAsync($"{session}/dl/{file.Id}?inline=1");
        Assert.Equal("inline", inline.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"{session}/dl/otro")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync($"{_host}/s/inventada/dl/{file.Id}")).StatusCode);
    }

    [Theory]
    [InlineData("../../a.jpg", "a.jpg")]
    [InlineData("c:\\fotos\\b.heic", "b.heic")]
    [InlineData("con<raro>.mov", "con_raro_.mov")]
    [InlineData("..", "archivo")]
    public void SafeName_limpia_rutas_y_caracteres(string raw, string expected) =>
        Assert.Equal(expected, WifiReceiver.SafeName(raw));

    [Theory]
    [InlineData("IMG_1.JPG", "image/jpeg", "IMG_1.JPG")]
    [InlineData("IMG_1", "video/quicktime", "IMG_1.mov")]
    [InlineData("IMG_1", "image/heic", "IMG_1.heic")]
    [InlineData("IMG_1", "application/pdf", "IMG_1")]
    [InlineData("IMG_1", null, "IMG_1")]
    public void WithExtension_usa_el_tipo_del_navegador(string name, string? type, string expected) =>
        Assert.Equal(expected, WifiReceiver.WithExtension(name, type));
}
