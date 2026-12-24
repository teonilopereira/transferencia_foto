using System.IO;
using System.Runtime.InteropServices;
using ImageMagick;
using Transferencia.App.Devices;
using Transferencia.App.Services;
using Xunit;

namespace Transferencia.Tests;

/// <summary>Registro de lo ya pasado, orden por fecha, JPG en paralelo, errores claros y acceso al teléfono.</summary>
public sealed class MejorasTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "transf-mejoras-" + Guid.NewGuid().ToString("N"));
    private readonly string _phone;
    private readonly string _camera;
    private readonly string _dest;
    private readonly string _logs;

    public MejorasTests()
    {
        _phone = Path.Combine(_root, "phone");
        _camera = Path.Combine(_phone, "DCIM", "Camera");
        _dest = Path.Combine(_root, "dest");
        _logs = Path.Combine(_root, "logs");
        Directory.CreateDirectory(_camera);
        Directory.CreateDirectory(_dest);
        File.WriteAllBytes(Path.Combine(_camera, "a.jpg"), new byte[100]);
        File.WriteAllBytes(Path.Combine(_camera, "b.jpg"), new byte[200]);
        File.WriteAllBytes(Path.Combine(_camera, "c.mp4"), new byte[500]);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private (FakeDeviceAdapter Device, FolderInfo Camera) Scan()
    {
        var device = new FakeDeviceAdapter(_phone);
        var found = new List<FolderInfo>();
        new ScanService(device).Scan(found.Add, CancellationToken.None);
        return (device, Assert.Single(found));
    }

    private static List<TransferItem> Items(FolderInfo f, string dir) =>
        f.Files.Select(x => new TransferItem(x.Path, x.Name, x.Size, x.Modified, dir)).ToList();

    private TransferLog NewLog() => new(_dest, _logs);

    private static void JpegWithDate(string path, string exifDate)
    {
        using var image = new MagickImage(MagickColors.SkyBlue, 8, 8);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.DateTimeOriginal, exifDate);
        image.SetProfile(exif);
        image.Write(path, MagickFormat.Jpeg);
    }

    /// <summary>MP4 mínimo: solo "ftyp" y "moov/mvhd" con la fecha de creación.</summary>
    private static void Mp4WithDate(string path, DateTime utc)
    {
        var secs = (uint)(utc - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        static byte[] Be(uint v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
        static byte[] Box(string type, byte[] body) =>
            [.. Be((uint)(8 + body.Length)), .. System.Text.Encoding.ASCII.GetBytes(type), .. body];
        byte[] mvhd = [0, 0, 0, 0, .. Be(secs), .. Be(secs), .. new byte[92]];
        File.WriteAllBytes(path, [.. Box("ftyp", [.. "isom"u8, 0, 0, 0, 0]), .. Box("moov", Box("mvhd", mvhd))]);
    }

    // ---- duplicados --------------------------------------------------------

    [Fact]
    public void Con_registro_el_iPhone_no_duplica_aunque_informe_otro_tamano()
    {
        var (device, camera) = Scan();
        // El iPhone informa un tamaño distinto del que realmente se lee.
        var items = Items(camera, _dest).Select(x => x with { Size = x.Size + 10 }).ToList();

        var first = new TransferService(device).Run(items, (_, _, _) => { }, CancellationToken.None, strictSize: false, log: NewLog());
        Assert.Equal(3, first.Copied);

        var second = new TransferService(device).Run(items, (_, _, _) => { }, CancellationToken.None, strictSize: false, log: NewLog());
        Assert.Equal(0, second.Copied);
        Assert.Equal(3, second.Skipped.Count);
        Assert.Equal(3, Directory.GetFiles(_dest).Length); // sin "a (1).jpg"
    }

    [Fact]
    public void Sin_registro_el_iPhone_si_duplicaba()
    {
        var (device, camera) = Scan();
        var items = Items(camera, _dest).Select(x => x with { Size = x.Size + 10 }).ToList();
        new TransferService(device).Run(items, (_, _, _) => { }, CancellationToken.None, strictSize: false);
        new TransferService(device).Run(items, (_, _, _) => { }, CancellationToken.None, strictSize: false);
        Assert.Equal(6, Directory.GetFiles(_dest).Length); // el problema que resuelve el registro
    }

    [Fact]
    public void La_misma_foto_elegida_desde_otra_vista_no_se_copia_dos_veces()
    {
        var (device, camera) = Scan();
        new TransferService(device).Run(Items(camera, Path.Combine(_dest, "Camera")), (_, _, _) => { },
            CancellationToken.None, log: NewLog());
        var again = new TransferService(device).Run(Items(camera, _dest), (_, _, _) => { },
            CancellationToken.None, log: NewLog());

        Assert.Equal(0, again.Copied);
        Assert.Empty(Directory.GetFiles(_dest));
    }

    [Fact]
    public void Si_se_borro_de_la_PC_se_vuelve_a_copiar()
    {
        var (device, camera) = Scan();
        new TransferService(device).Run(Items(camera, _dest), (_, _, _) => { }, CancellationToken.None, log: NewLog());
        File.Delete(Path.Combine(_dest, "a.jpg"));

        var r = new TransferService(device).Run(Items(camera, _dest), (_, _, _) => { }, CancellationToken.None, log: NewLog());
        Assert.Equal(1, r.Copied);
        Assert.True(File.Exists(Path.Combine(_dest, "a.jpg")));
    }

    [Fact]
    public void Mover_con_registro_borra_del_telefono_lo_que_ya_estaba_en_la_PC()
    {
        var (device, camera) = Scan();
        new TransferService(device).Run(Items(camera, _dest), (_, _, _) => { }, CancellationToken.None, log: NewLog());

        var r = new TransferService(device).Run(Items(camera, Path.Combine(_dest, "otra")), (_, _, _) => { },
            CancellationToken.None, move: true, log: NewLog());

        Assert.Equal(0, r.Copied);
        Assert.Equal(3, r.Deleted.Count);
        Assert.Empty(Directory.GetFiles(_camera));
        Assert.Equal(3, Directory.GetFiles(_dest).Length);
    }

    // ---- fechas ------------------------------------------------------------

    [Fact]
    public void Lee_la_fecha_de_la_foto_y_del_video()
    {
        var jpg = Path.Combine(_root, "x.jpg");
        JpegWithDate(jpg, "2021:05:03 14:20:00");
        Assert.Equal(new DateTime(2021, 5, 3, 14, 20, 0), CaptureDate.Read(jpg, "x.jpg"));

        var mp4 = Path.Combine(_root, "v.mov");
        var utc = new DateTime(2019, 11, 20, 18, 0, 0, DateTimeKind.Utc);
        Mp4WithDate(mp4, utc);
        Assert.Equal(utc.ToLocalTime(), CaptureDate.Read(mp4, "v.mov"));

        Assert.Null(CaptureDate.Read(Path.Combine(_camera, "a.jpg"), "a.jpg")); // sin EXIF
        Assert.Equal(Path.Combine("2021", "05 mayo"), CaptureDate.Folder(new DateTime(2021, 5, 3)));
        Assert.Equal("Sin fecha", CaptureDate.Folder(null));
    }

    [Fact]
    public void Ordena_por_anio_y_mes_y_conserva_la_fecha_de_la_foto()
    {
        JpegWithDate(Path.Combine(_camera, "a.jpg"), "2021:05:03 14:20:00");
        Mp4WithDate(Path.Combine(_camera, "c.mp4"), new DateTime(2019, 11, 20, 12, 0, 0, DateTimeKind.Utc));
        var (device, camera) = Scan();

        var r = new TransferService(device).Run(Items(camera, _dest), (_, _, _) => { }, CancellationToken.None,
            byDate: true, log: NewLog());

        Assert.Equal(3, r.Copied);
        var photo = Path.Combine(_dest, "2021", "05 mayo", "a.jpg");
        Assert.True(File.Exists(photo));
        Assert.Equal(new DateTime(2021, 5, 3, 14, 20, 0), File.GetLastWriteTime(photo));
        Assert.True(File.Exists(Path.Combine(_dest, CaptureDate.Folder(new DateTime(2019, 11, 20, 12, 0, 0, DateTimeKind.Utc).ToLocalTime()), "c.mp4")));
        // b.jpg no tiene fecha propia: usa la que informa el teléfono.
        Assert.True(File.Exists(Path.Combine(_dest, CaptureDate.Folder(File.GetLastWriteTime(Path.Combine(_camera, "b.jpg"))), "b.jpg")));
        Assert.Empty(Directory.GetFiles(_dest, "*" + TempFiles.Suffix, SearchOption.AllDirectories));
    }

    [Fact]
    public void Por_fecha_no_repite_lo_identico_y_no_pisa_lo_distinto()
    {
        JpegWithDate(Path.Combine(_camera, "a.jpg"), "2021:05:03 14:20:00");
        var (device, camera) = Scan();
        var month = Path.Combine(_dest, "2021", "05 mayo");
        Directory.CreateDirectory(month);
        File.Copy(Path.Combine(_camera, "a.jpg"), Path.Combine(month, "a.jpg"));   // idéntica
        var only = Items(camera, _dest).Where(x => x.Name == "a.jpg").ToList();

        var r = new TransferService(device).Run(only, (_, _, _) => { }, CancellationToken.None, byDate: true);
        Assert.Equal(0, r.Copied);
        Assert.Single(r.Skipped);

        File.WriteAllBytes(Path.Combine(month, "a.jpg"), new byte[new FileInfo(Path.Combine(_camera, "a.jpg")).Length]); // mismo tamaño, otro contenido
        r = new TransferService(device).Run(only, (_, _, _) => { }, CancellationToken.None, byDate: true);
        Assert.Equal(1, r.Copied);
        Assert.True(File.Exists(Path.Combine(month, "a (1).jpg")));
    }

    [Fact]
    public void Mover_por_fecha_borra_el_original_tras_verificar()
    {
        var (device, camera) = Scan();
        var r = new TransferService(device).Run(Items(camera, _dest), (_, _, _) => { }, CancellationToken.None,
            move: true, byDate: true);
        Assert.Equal(3, r.Copied);
        Assert.Equal(3, r.Deleted.Count);
        Assert.Empty(Directory.GetFiles(_camera));
    }

    // ---- JPG en paralelo ---------------------------------------------------

    [Fact]
    public void Las_copias_JPG_se_hacen_en_paralelo_y_se_esperan_al_final()
    {
        foreach (var n in new[] { "a", "b", "c", "d" })
            File.WriteAllBytes(Path.Combine(_camera, n + ".heic"), new byte[10]);
        var (device, camera) = Scan();
        var heics = Items(camera, _dest).Where(x => x.Name.EndsWith(".heic")).ToList();

        int running = 0, peak = 0;
        string? Fake(string path)
        {
            var now = Interlocked.Increment(ref running);
            lock (heics) peak = Math.Max(peak, now);
            Thread.Sleep(150);
            Interlocked.Decrement(ref running);
            return path + ".jpg";
        }

        var r = new TransferService(device, Fake, jpegWorkers: 2).Run(heics, (_, _, _) => { },
            CancellationToken.None, heicToJpg: true);

        Assert.Equal(4, r.Copied);
        Assert.Equal(4, r.Converted);   // terminó de esperar a todas
        Assert.Equal(2, peak);          // de a dos a la vez, sin frenar la copia
    }

    // ---- errores y restos --------------------------------------------------

    [Fact]
    public void Limpia_copias_a_medias_y_deja_lo_demas()
    {
        File.WriteAllText(Path.Combine(_dest, "x.jpg" + TempFiles.Suffix), "");
        var oldPart = Path.Combine(_dest, "y.jpg.part");
        File.WriteAllText(oldPart, "");
        File.SetLastWriteTime(oldPart, DateTime.Now.AddDays(-1));
        File.WriteAllText(Path.Combine(_dest, "z.jpg.part"), "");   // reciente: puede ser una descarga en curso
        File.WriteAllText(Path.Combine(_dest, "notas.part"), "");   // no es una foto
        File.WriteAllText(Path.Combine(_dest, "foto.jpg"), "");

        Assert.Equal(2, TempFiles.CleanUp(_dest));
        Assert.Equal(["foto.jpg", "notas.part", "z.jpg.part"],
            Directory.GetFiles(_dest).Select(f => Path.GetFileName(f)!).Order().ToArray());
    }

    [Fact]
    public void Los_errores_se_explican_en_castellano()
    {
        Assert.Contains("no dejó escribir", FriendlyErrors.Describe(new UnauthorizedAccessException("Access denied")));
        Assert.Contains("se llenó", FriendlyErrors.Describe(new IOException("There is not enough space", unchecked((int)0x80070070))));
        Assert.Contains("ya no está en el teléfono", FriendlyErrors.Describe(new FileNotFoundException("x")));
        Assert.Contains("teléfono", FriendlyErrors.Describe(new COMException("WPD failure", unchecked((int)0x802A0006))));
        Assert.Equal("La copia quedó incompleta", FriendlyErrors.Describe(new IOException("La copia quedó incompleta")));
    }

    [Fact]
    public async Task La_lectura_del_telefono_espera_su_turno()
    {
        var gate = new object();
        using var s = new LockedStream(new MemoryStream(new byte[10]), gate);
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var other = new Thread(() => { lock (gate) { held.Set(); release.Wait(); } }); // otra llamada al teléfono
        other.Start();
        held.Wait();

        var read = Task.Run(() => s.Read(new byte[10], 0, 10));
        Assert.NotSame(read, await Task.WhenAny(read, Task.Delay(150)));   // espera su turno
        release.Set();
        Assert.Equal(10, await read);
        other.Join();
    }
}
