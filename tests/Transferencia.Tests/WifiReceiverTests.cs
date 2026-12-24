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
    private readonly string _dest = Path.Combine(Path.GetTempPath(), "transf-wifi-" + Guid.NewGuid().ToString("N"));
    private readonly List<ReceivedFile> _received = [];
    private readonly WifiReceiver _rx;
    private readonly HttpClient _http = new();
    private readonly string _base;

    public WifiReceiverTests()
    {
        _rx = new WifiReceiver(() => _dest, () => "<p>clave {{TOKEN}}</p>", f => { lock (_received) _received.Add(f); });
        _rx.Start(0);
        _base = $"http://127.0.0.1:{_rx.Port}/{_rx.Token}";
    }

    public void Dispose()
    {
        _http.Dispose();
        _rx.Dispose();
        try { Directory.Delete(_dest, true); } catch { }
    }

    private Task<HttpResponseMessage> Upload(string name, byte[] data, string? baseUrl = null) =>
        _http.PostAsync((baseUrl ?? _base) + "/upload?name=" + Uri.EscapeDataString(name), new ByteArrayContent(data));

    [Fact]
    public async Task Sirve_la_pagina_solo_con_la_clave()
    {
        Assert.Contains(_rx.Token, await _http.GetStringAsync(_base));
        var other = await _http.GetAsync($"http://127.0.0.1:{_rx.Port}/otra");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task Guarda_el_archivo_identico()
    {
        var data = Enumerable.Range(0, 2_500_000).Select(i => (byte)(i * 31)).ToArray();
        var r = await Upload("IMG_0001.JPG", data);

        Assert.True(r.IsSuccessStatusCode);
        Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(_dest, "IMG_0001.JPG")));
        Assert.False(Assert.Single(_received).Skipped);
    }

    [Fact]
    public async Task Un_reintento_no_duplica_y_otro_tamano_se_renombra()
    {
        await Upload("a.jpg", new byte[100]);
        var again = await Upload("a.jpg", new byte[100]);
        await Upload("a.jpg", new byte[5]);

        Assert.Contains("skipped", await again.Content.ReadAsStringAsync());
        Assert.Equal(100, new FileInfo(Path.Combine(_dest, "a.jpg")).Length);
        Assert.Equal(5, new FileInfo(Path.Combine(_dest, "a (1).jpg")).Length);
    }

    [Fact]
    public async Task No_permite_salir_de_la_carpeta_ni_otros_tipos()
    {
        await Upload("..\\..\\x.jpg", new byte[3]);
        var exe = await Upload("programa.exe", new byte[3]);

        Assert.True(File.Exists(Path.Combine(_dest, "x.jpg")));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, exe.StatusCode);
        Assert.False(File.Exists(Path.Combine(_dest, "programa.exe")));
    }

    [Fact]
    public async Task Sin_la_clave_no_guarda_nada()
    {
        var r = await Upload("a.jpg", new byte[3], $"http://127.0.0.1:{_rx.Port}/mala");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.False(Directory.Exists(_dest) && Directory.EnumerateFiles(_dest).Any());
    }

    [Fact]
    public async Task Un_envio_cortado_no_deja_archivos_a_medias()
    {
        using (var tcp = new TcpClient("127.0.0.1", _rx.Port))
        {
            var s = tcp.GetStream();
            var head = $"POST /{_rx.Token}/upload?name=v.mp4 HTTP/1.1\r\nHost: x\r\nContent-Length: 100000\r\n\r\n";
            await s.WriteAsync(Encoding.ASCII.GetBytes(head));
            await s.WriteAsync(new byte[4000]);
        }
        await Task.Delay(500);
        Assert.False(Directory.Exists(_dest) && Directory.EnumerateFiles(_dest).Any());
        Assert.Empty(_received);
    }

    [Theory]
    [InlineData("../../a.jpg", "a.jpg")]
    [InlineData("c:\\fotos\\b.heic", "b.heic")]
    [InlineData("con<raro>.mov", "con_raro_.mov")]
    [InlineData("..", "archivo")]
    public void SafeName_limpia_rutas_y_caracteres(string raw, string expected) =>
        Assert.Equal(expected, WifiReceiver.SafeName(raw));
}
