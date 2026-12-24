using System.IO;
using System.Text.Json;
using System.Web;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Transferencia.App.Bridge;
using Transferencia.App.Devices;

namespace Transferencia.App;

public partial class MainWindow : Window
{
    private const string UiHost = "appassets.example";
    private const string ThumbHost = "thumbs.example";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private IDeviceAdapter? _device;
    private AppController? _controller;

    public MainWindow()
    {
        InitializeComponent();
        Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(8, 8, 11);
        Loaded += async (_, _) => await InitAsync();
        Closed += (_, _) => { _controller?.Dispose(); _device?.Dispose(); };
    }

    private async Task InitAsync()
    {
        try
        {
            // --fake "carpeta": usa una carpeta local como si fuera el teléfono (para probar sin cable).
            var args = Environment.GetCommandLineArgs();
            var fake = Array.IndexOf(args, "--fake");
            _device = fake >= 0 && fake + 1 < args.Length
                ? new FakeDeviceAdapter(args[fake + 1])
                : new MtpDeviceAdapter();

            var dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Transferencia", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await Web.EnsureCoreWebView2Async(env);

            var core = Web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
#if !DEBUG
            core.Settings.AreDevToolsEnabled = false;
#endif
            core.SetVirtualHostNameToFolderMapping(UiHost,
                UiFiles.Folder, CoreWebView2HostResourceAccessKind.Allow);

            _controller = new AppController(_device, Send, PickFolder, PickFiles);

            // Las miniaturas van por un host aparte: WebResourceRequested no se dispara
            // para el host mapeado a la carpeta de la interfaz.
            core.AddWebResourceRequestedFilter($"https://{ThumbHost}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnThumbnailRequested;
            core.WebMessageReceived += (_, e) =>
            {
                if (e.Source.StartsWith($"https://{UiHost}/", StringComparison.OrdinalIgnoreCase))
                    _controller.Handle(e.WebMessageAsJson);
            };
            core.Navigate($"https://{UiHost}/index.html");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(this,
                "Falta el componente \"Microsoft Edge WebView2 Runtime\".\n\nInstalalo desde la página de Microsoft y volvé a abrir la aplicación.",
                "Transferencia de fotos", MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "No se pudo iniciar la aplicación:\n\n" + ex.Message,
                "Transferencia de fotos", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private void Send(object message)
    {
        var json = JsonSerializer.Serialize(message, Json);
        Dispatcher.BeginInvoke(() =>
        {
            try { Web.CoreWebView2?.PostWebMessageAsJson(json); } catch { }
        });
    }

    private string? PickFolder(string current)
    {
        var dialog = new OpenFolderDialog { Title = "Elegí la carpeta de destino" };
        if (Directory.Exists(current)) dialog.InitialDirectory = current;
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private string[] PickFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Elegí fotos y videos para mandar al teléfono",
            Multiselect = true,
            Filter = "Fotos y videos|*.jpg;*.jpeg;*.png;*.heic;*.heif;*.gif;*.webp;*.bmp;*.mp4;*.mov;*.m4v;*.3gp|Todos los archivos|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
        };
        return dialog.ShowDialog(this) == true ? dialog.FileNames : [];
    }

    private async void OnThumbnailRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            var env = Web.CoreWebView2.Environment;
            byte[]? bytes = null;
            try
            {
                var path = HttpUtility.ParseQueryString(new Uri(e.Request.Uri).Query)["p"];
                if (!string.IsNullOrEmpty(path) && _controller != null)
                    bytes = await _controller.Thumbs.GetAsync(path);
            }
            catch { }

            e.Response = bytes == null
                ? env.CreateWebResourceResponse(null, 404, "Not Found", "")
                : env.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK",
                    "Content-Type: image/jpeg\nCache-Control: max-age=3600");
        }
        catch { }
        finally { deferral.Complete(); }
    }
}
