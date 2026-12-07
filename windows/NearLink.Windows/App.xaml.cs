using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.ShareTarget;
using Windows.Storage;

namespace NearLink_Windows;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    private const string PipeName = "NearLink_IPC_Pipe";
    private Window? _window;
    private static Mutex? _singleInstanceMutex;
    private static EventWaitHandle? _showWindowEvent;

    /// <summary>
    /// File paths supplied via Windows Share Sheet or Explorer "Send to Phone via NearLink" (--send-file).
    /// Consumed by MainPage once the server is connected.
    /// </summary>
    internal static ConcurrentQueue<string> PendingSendFiles { get; } = new();

    /// <summary>
    /// Text or links supplied via Windows Share Sheet.
    /// </summary>
    internal static ConcurrentQueue<string> PendingShareTexts { get; } = new();

    internal static event Action<string>? ExternalFileRequested;
    internal static event Action<string>? ExternalTextRequested;

    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _singleInstanceMutex = new Mutex(true, "Local\\NearLink_SingleInstance_Mutex", out bool createdNew);
        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\NearLink_ShowWindow_Event");

        var appArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
        var (sharedFiles, sharedTexts, shareOp) = await ExtractLaunchPayloadAsync(appArgs);

        if (!createdNew)
        {
            if (sharedFiles.Count > 0 || sharedTexts.Count > 0)
            {
                await SendToRunningInstanceAsync(sharedFiles, sharedTexts);
            }
            else
            {
                _showWindowEvent.Set();
            }
            shareOp?.ReportCompleted();
            Exit();
            return;
        }

        foreach (var f in sharedFiles)
        {
            PendingSendFiles.Enqueue(f);
        }
        foreach (var t in sharedTexts)
        {
            PendingShareTexts.Enqueue(t);
        }
        shareOp?.ReportCompleted();

        bool startMinimized = Environment.GetCommandLineArgs().Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        _ = Task.Run(() => RunIpcPipeServerAsync(_showWindowEvent));

        var mainWin = new MainWindow(_showWindowEvent);
        _window = mainWin;
        if (startMinimized && sharedFiles.Count == 0 && sharedTexts.Count == 0)
        {
            mainWin.AppWindow.Hide();
        }
        else
        {
            mainWin.Activate();
        }
    }

    private static async Task<(List<string> files, List<string> texts, ShareOperation? shareOp)> ExtractLaunchPayloadAsync(
        AppActivationArguments appArgs)
    {
        var files = new List<string>();
        var texts = new List<string>();
        ShareOperation? shareOp = null;

        if (appArgs.Kind == ExtendedActivationKind.ShareTarget &&
            appArgs.Data is ShareTargetActivatedEventArgs shareArgs)
        {
            shareOp = shareArgs.ShareOperation;
            try
            {
                shareOp.ReportStarted();
                var data = shareOp.Data;

                if (data.Contains(StandardDataFormats.StorageItems))
                {
                    var items = await data.GetStorageItemsAsync();
                    string tempDir = Path.Combine(Path.GetTempPath(), "NearLink", "ShareTemp");
                    foreach (var item in items)
                    {
                        if (item is StorageFile sf)
                        {
                            if (!string.IsNullOrEmpty(sf.Path) && File.Exists(sf.Path))
                            {
                                files.Add(sf.Path);
                            }
                            else
                            {
                                Directory.CreateDirectory(tempDir);
                                var tempFolder = await StorageFolder.GetFolderFromPathAsync(tempDir);
                                var copied = await sf.CopyAsync(tempFolder, sf.Name, NameCollisionOption.GenerateUniqueName);
                                if (!string.IsNullOrEmpty(copied.Path))
                                {
                                    files.Add(copied.Path);
                                }
                            }
                        }
                    }
                }

                if (files.Count == 0)
                {
                    if (data.Contains(StandardDataFormats.WebLink))
                    {
                        var uri = await data.GetWebLinkAsync();
                        if (uri is not null)
                        {
                            texts.Add(uri.AbsoluteUri);
                        }
                    }
                    else if (data.Contains(StandardDataFormats.Text))
                    {
                        string text = await data.GetTextAsync();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            texts.Add(text);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        string[] cliArgs = Environment.GetCommandLineArgs();
        for (int i = 0; i < cliArgs.Length - 1; i++)
        {
            if (string.Equals(cliArgs[i], "--send-file", StringComparison.OrdinalIgnoreCase))
            {
                string candidate = cliArgs[i + 1].Trim('"');
                if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
                {
                    files.Add(candidate);
                }
            }
        }

        return (files, texts, shareOp);
    }

    private static async Task SendToRunningInstanceAsync(List<string> files, List<string> texts)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            await client.ConnectAsync(2000);
            await using var writer = new StreamWriter(client);
            foreach (var f in files)
            {
                await writer.WriteLineAsync($"FILE|{f}");
            }
            foreach (var t in texts)
            {
                await writer.WriteLineAsync($"TEXT|{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(t))}");
            }
            await writer.FlushAsync();
        }
        catch
        {
            _showWindowEvent?.Set();
        }
    }

    private static async Task RunIpcPipeServerAsync(EventWaitHandle showWindowEvent)
    {
        while (true)
        {
            try
            {
                await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync();
                using var reader = new StreamReader(server);
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (line.StartsWith("FILE|", StringComparison.Ordinal))
                    {
                        string path = line[5..];
                        if (File.Exists(path))
                        {
                            ExternalFileRequested?.Invoke(path);
                        }
                    }
                    else if (line.StartsWith("TEXT|", StringComparison.Ordinal))
                    {
                        string text = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(line[5..]));
                        ExternalTextRequested?.Invoke(text);
                    }
                }
                showWindowEvent.Set();
            }
            catch
            {
                await Task.Delay(500);
            }
        }
    }
}
