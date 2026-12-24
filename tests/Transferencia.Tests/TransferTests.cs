using System.IO;
using Transferencia.App.Devices;
using Transferencia.App.Services;
using Xunit;

namespace Transferencia.Tests;

public sealed class TransferTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "transf-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _phone;
    private readonly string _dest;

    public TransferTests()
    {
        _phone = Path.Combine(_root, "phone");
        _dest = Path.Combine(_root, "dest");
        Directory.CreateDirectory(Path.Combine(_phone, "DCIM", "Camera"));
        Directory.CreateDirectory(Path.Combine(_phone, "Android", "data"));
        Directory.CreateDirectory(Path.Combine(_phone, ".thumbnails"));
        Directory.CreateDirectory(_dest);
        Write(Path.Combine(_phone, "DCIM", "Camera", "a.jpg"), 100);
        Write(Path.Combine(_phone, "DCIM", "Camera", "b.JPG"), 200);
        Write(Path.Combine(_phone, "DCIM", "Camera", "c.mp4"), 5000);
        Write(Path.Combine(_phone, "DCIM", "Camera", "notas.txt"), 50);
        Write(Path.Combine(_phone, "Android", "data", "x.jpg"), 10);
        Write(Path.Combine(_phone, ".thumbnails", "y.jpg"), 10);
    }

    private static void Write(string path, int size) => File.WriteAllBytes(path, new byte[size]);

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private (FakeDeviceAdapter Device, FolderInfo Camera) ScanCamera()
    {
        var device = new FakeDeviceAdapter(_phone);
        var scan = new ScanService(device);
        var found = new List<FolderInfo>();
        scan.Scan(found.Add, CancellationToken.None);
        return (device, Assert.Single(found));
    }

    private List<TransferItem> Items(FolderInfo f) =>
        f.Files.Select(x => new TransferItem(x.Path, x.Name, x.Size, x.Modified, _dest)).ToList();

    [Fact]
    public void Scan_cuenta_fotos_videos_y_peso_y_omite_carpetas_del_sistema()
    {
        var (_, camera) = ScanCamera();
        Assert.Equal("Camera", camera.Name);
        Assert.Equal(2, camera.Photos);
        Assert.Equal(1, camera.Videos);
        Assert.Equal(5300, camera.Bytes);
    }

    [Fact]
    public void Copia_todo_y_conserva_los_originales()
    {
        var (device, camera) = ScanCamera();
        var r = new TransferService(device).Run(Items(camera), (_, _, _) => { }, CancellationToken.None);

        Assert.False(r.Cancelled);
        Assert.Equal(3, r.Copied);
        Assert.Empty(r.Failed);
        Assert.Equal(5000, new FileInfo(Path.Combine(_dest, "c.mp4")).Length);
        Assert.True(File.Exists(Path.Combine(_phone, "DCIM", "Camera", "c.mp4")));
        Assert.Empty(Directory.GetFiles(_dest, "*" + TempFiles.Suffix));
    }

    [Fact]
    public void No_pisa_archivos_existentes()
    {
        var (device, camera) = ScanCamera();
        Write(Path.Combine(_dest, "a.jpg"), 100);                  // mismo tamaño: se omite
        File.WriteAllBytes(Path.Combine(_dest, "b.JPG"), [1, 2, 3]); // otro tamaño: se renombra

        var r = new TransferService(device).Run(Items(camera), (_, _, _) => { }, CancellationToken.None);

        Assert.Equal(2, r.Copied);
        Assert.Single(r.Skipped);
        Assert.Equal(3, new FileInfo(Path.Combine(_dest, "b.JPG")).Length);
        Assert.Equal(200, new FileInfo(Path.Combine(_dest, "b (1).JPG")).Length);
    }

    [Fact]
    public void Cancelar_no_deja_archivos_a_medias()
    {
        var (device, camera) = ScanCamera();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var r = new TransferService(device).Run(Items(camera), (_, _, _) => { }, cts.Token);

        Assert.True(r.Cancelled);
        Assert.Equal(0, r.Copied);
        Assert.Empty(Directory.GetFiles(_dest));
    }

    [Fact]
    public void Un_archivo_que_falla_no_frena_el_resto()
    {
        var (device, camera) = ScanCamera();
        File.Delete(Path.Combine(_phone, "DCIM", "Camera", "a.jpg")); // desaparece tras el escaneo

        var r = new TransferService(device).Run(Items(camera), (_, _, _) => { }, CancellationToken.None);

        Assert.Equal(2, r.Copied);
        Assert.Equal("a.jpg", Assert.Single(r.Failed).Name);
        Assert.Empty(Directory.GetFiles(_dest, "*" + TempFiles.Suffix));
    }

    [Fact]
    public void Mover_borra_el_original_solo_tras_copiar_y_verificar()
    {
        var (device, camera) = ScanCamera();
        File.WriteAllBytes(Path.Combine(_phone, "DCIM", "Camera", "a.jpg"), [.. Enumerable.Range(0, 100).Select(i => (byte)i)]);

        var r = new TransferService(device).Run(Items(camera), (_, _, _) => { }, CancellationToken.None, move: true);

        Assert.Equal(3, r.Copied);
        Assert.Equal(3, r.Deleted.Count);
        Assert.Empty(r.Failed);
        Assert.Equal(99, File.ReadAllBytes(Path.Combine(_dest, "a.jpg"))[99]);
        Assert.Empty(Directory.GetFiles(Path.Combine(_phone, "DCIM", "Camera"), "*.jpg"));
        Assert.True(File.Exists(Path.Combine(_phone, "DCIM", "Camera", "notas.txt"))); // no era multimedia
    }

    [Fact]
    public void Mover_no_borra_si_la_copia_falla_o_se_cancela()
    {
        var (device, camera) = ScanCamera();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var r = new TransferService(device).Run(Items(camera), (_, _, _) => { }, cts.Token, move: true);

        Assert.Empty(r.Deleted);
        Assert.Equal(3, Directory.GetFiles(Path.Combine(_phone, "DCIM", "Camera")).Count(f => !f.EndsWith(".txt")));
    }

    [Fact]
    public void Mover_con_copia_previa_borra_solo_si_es_identica()
    {
        var (device, camera) = ScanCamera();
        Write(Path.Combine(_dest, "a.jpg"), 100);                                        // idéntica (ceros)
        File.WriteAllBytes(Path.Combine(_dest, "c.mp4"), [.. Enumerable.Repeat((byte)7, 5000)]); // mismo tamaño, otro contenido

        var r = new TransferService(device).Run(Items(camera), (_, _, _) => { }, CancellationToken.None, move: true);

        Assert.False(File.Exists(Path.Combine(_phone, "DCIM", "Camera", "a.jpg")));
        Assert.True(File.Exists(Path.Combine(_phone, "DCIM", "Camera", "c.mp4")));
        Assert.Equal("c.mp4", Assert.Single(r.Failed).Name);
        Assert.Equal(7, File.ReadAllBytes(Path.Combine(_dest, "c.mp4"))[0]); // no se pisó
    }

    [Fact]
    public void Quitar_archivos_movidos_actualiza_los_totales()
    {
        var device = new FakeDeviceAdapter(_phone);
        var scan = new ScanService(device);
        scan.Scan(_ => { }, CancellationToken.None);
        var camera = Assert.Single(scan.All());

        scan.RemoveFiles([camera.Files.First(x => x.Name == "c.mp4").Path]);
        var after = Assert.Single(scan.All());
        Assert.Equal(0, after.Videos);
        Assert.Equal(300, after.Bytes);

        scan.RemoveFiles(after.Files.Select(x => x.Path));
        Assert.Empty(scan.All());
    }

    [Fact]
    public void Heic_guarda_el_original_y_ademas_un_jpg()
    {
        Write(Path.Combine(_phone, "DCIM", "Camera", "IMG_1.HEIC"), 300);
        var (device, camera) = ScanCamera();
        var made = new List<string>();
        var service = new TransferService(device, heic =>
        {
            var jpg = Path.ChangeExtension(heic, ".jpg");
            File.WriteAllBytes(jpg, [1]);
            made.Add(heic);
            return jpg;
        });

        var r = service.Run(Items(camera), (_, _, _) => { }, CancellationToken.None, heicToJpg: true);

        Assert.Equal(4, r.Copied);
        Assert.Equal(1, r.Converted);
        Assert.Equal(300, new FileInfo(Path.Combine(_dest, "IMG_1.HEIC")).Length); // el original intacto
        Assert.True(File.Exists(Path.Combine(_dest, "IMG_1.jpg")));
        Assert.Single(made);
    }

    [Fact]
    public void Si_falla_el_jpg_la_copia_del_heic_igual_cuenta_y_se_avisa()
    {
        Write(Path.Combine(_phone, "DCIM", "Camera", "IMG_1.HEIC"), 300);
        var (device, camera) = ScanCamera();
        var service = new TransferService(device, _ => throw new InvalidOperationException("formato raro"));

        var r = service.Run(Items(camera), (_, _, _) => { }, CancellationToken.None, move: true, heicToJpg: true);

        Assert.Empty(r.Failed);
        Assert.Equal(4, r.Deleted.Count);
        Assert.Equal("IMG_1.HEIC", Assert.Single(r.Warnings!).Name);
    }

    [Fact]
    public void Sin_la_opcion_no_convierte()
    {
        Write(Path.Combine(_phone, "DCIM", "Camera", "IMG_1.HEIC"), 300);
        var (device, camera) = ScanCamera();
        var service = new TransferService(device, _ => throw new InvalidOperationException("no debería llamarse"));

        var r = service.Run(Items(camera), (_, _, _) => { }, CancellationToken.None);

        Assert.Equal(0, r.Converted);
        Assert.Empty(r.Warnings!);
    }

    [Fact]
    public void HeicConverter_convierte_una_foto_real_y_respeta_la_rotacion()
    {
        var heic = Path.Combine(_dest, "rotada.heic");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "samples", "rotada.heic"), heic);

        var jpg = HeicConverter.MakeJpeg(heic);

        Assert.NotNull(jpg);
        using var image = new ImageMagick.MagickImage(jpg!);
        Assert.Equal(ImageMagick.MagickFormat.Jpeg, image.Format);
        Assert.Equal(300u, image.Width);   // la foto original es 400x300 con orientación "girar 90°"
        Assert.Equal(400u, image.Height);
        Assert.Null(HeicConverter.MakeJpeg(heic)); // no pisa un JPG que ya existe
    }

    [Fact]
    public void iPhone_acepta_un_tamano_distinto_al_informado()
    {
        var (device, camera) = ScanCamera();
        var items = Items(camera).Select(x => x with { Size = x.Size + 10 }).ToList();

        var estricto = new TransferService(device).Run(items, (_, _, _) => { }, CancellationToken.None);
        Assert.Equal(3, estricto.Failed.Count);

        Directory.Delete(_dest, true);
        var flexible = new TransferService(device).Run(items, (_, _, _) => { }, CancellationToken.None, strictSize: false);
        Assert.Equal(3, flexible.Copied);
    }

    [Theory]
    [InlineData("foto.jpg", "photo")]
    [InlineData("CLIP.MOV", "video")]
    [InlineData("doc.pdf", null)]
    public void MediaTypes_clasifica_por_extension(string name, string? expected) =>
        Assert.Equal(expected, MediaTypes.KindOf(name));
}
