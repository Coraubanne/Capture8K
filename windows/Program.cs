using System.Buffers.Binary;
using System.Diagnostics;
using System.Media;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Capture8K;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.FirstOrDefault() != "--install")
        {
            using var host = new NativeHost(Console.OpenStandardInput(), Console.OpenStandardOutput(), args);
            host.Run();
            return 0;
        }

        try
        {
            Setup.Install();
            if (args.Contains("--quiet")) return 0;
            MessageBox.Show(
                $"Capture8K est installé. Chargez le dossier Chrome ou le fichier Firefox\\manifest.json.\n\n" +
                $"Capture8K is installed. Load the Chrome folder or the Firefox\\manifest.json file.\n\n{Setup.Root}",
                "Capture8K", MessageBoxButtons.OK, MessageBoxIcon.Information);
            LocalFiles.Open(Setup.Root);
            return 0;
        }
        catch (Exception error)
        {
            if (!args.Contains("--quiet"))
                MessageBox.Show(error.Message, "Capture8K", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}

internal static class LocalFiles
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static T? ReadJson<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), JsonOptions);

    internal static void WriteJson(string path, object value, bool overwrite = true)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions));
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    internal static string Downloads()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        int status = SHGetKnownFolderPath(in id, 0, IntPtr.Zero, out IntPtr result);
        try
        {
            return status == 0 ? Marshal.PtrToStringUni(result)!
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
        finally
        {
            Marshal.FreeCoTaskMem(result);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);
}

internal sealed record Settings(string Resolution = "8k", string OutputMode = "downloads",
    string? CustomDirectory = null, bool CompletionSound = false)
{
    private static string FilePath => Path.Combine(Setup.Root, "settings.json");
    private static readonly string DefaultDirectory = Path.Combine(LocalFiles.Downloads(), "Capture8K");
    internal string OutputDirectory => OutputMode == "custom" && CustomDirectory is not null
        ? CustomDirectory : DefaultDirectory;

    internal static Settings Read() => File.Exists(FilePath)
        ? LocalFiles.ReadJson<Settings>(FilePath) ?? new Settings()
        : new Settings();

    internal static Settings Change(Func<Settings, Settings> change)
    {
        using var settingsLock = new Mutex(false, @"Local\Capture8K.Settings");
        Setup.WaitForMutex(settingsLock);
        try
        {
            var settings = change(Read());
            Directory.CreateDirectory(Setup.Root);
            LocalFiles.WriteJson(FilePath, settings);
            return settings;
        }
        finally
        {
            settingsLock.ReleaseMutex();
        }
    }
}

internal sealed class NativeHost(Stream input, Stream output, string[] arguments) : IDisposable
{
    private const int MaxMessage = 1024 * 1024;
    private readonly object writeLock = new();
    private readonly bool firefox = arguments.Contains("capture8k@coraubanne", StringComparer.Ordinal);
    private readonly IntPtr parent = ParentWindow(arguments);
    private CaptureDestination? destination;
    private CaptureJob? job;
    private string? failedJob;
    private int pickingFolder;
    private readonly ReleaseUpdates updates = new();

    internal void Run()
    {
        Span<byte> header = stackalloc byte[4];
        while (input.Read(header[..1]) != 0)
        {
            try
            {
                input.ReadExactly(header[1..]);
                int length = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length <= 0 || length > MaxMessage) return;
                byte[] data = new byte[length];
                input.ReadExactly(data);
                using var document = JsonDocument.Parse(data);
                if (document.RootElement.ValueKind == JsonValueKind.Object) Dispatch(document.RootElement);
            }
            catch (Exception error) when (error is IOException or JsonException)
            {
                return;
            }
        }
    }

    private void Dispatch(JsonElement message)
    {
        string? type = message.Text("type");
        string? id = message.Text("jobId");
        try
        {
            switch (type)
            {
                case "ping":
                case "get-settings":
                    var settings = Settings.Read();
                    string? captureError = null;
                    string? captureId = message.Text("captureId");
                    if (captureId is not null)
                    {
                        destination = null;
                        try { destination = CaptureDestination.From(settings); }
                        catch (Exception error) { captureError = error.Message; }
                    }
                    SendSettings(settings, "settings", captureError, captureId);
                    break;
                case "set-settings":
                    SendSettings(Settings.Change(current => current with
                    {
                        Resolution = message.Text("resolution") is "4k" or "8k" ? message.Text("resolution")! : current.Resolution,
                        OutputMode = message.Text("outputMode") is "downloads" or "premiere" ? message.Text("outputMode")! : current.OutputMode
                    }), "settings-changed");
                    break;
                case "set-completion-sound":
                    if (!message.TryGetProperty("enabled", out var enabled) ||
                        enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new InvalidDataException("Réglage audio invalide.");
                    var saved = Settings.Change(current => current with { CompletionSound = enabled.GetBoolean() });
                    Send(new { type = "completion-sound-status", ok = true, enabled = saved.CompletionSound });
                    break;
                case "choose-folder":
                    ChooseFolder();
                    break;
                case "check-update":
                case "install-update":
                    RunUpdate(type, message.Text("version"), bridge: false);
                    break;
                case "check-bridge-update":
                case "install-bridge-update":
                    RunUpdate(type, message.Text("version"), bridge: true);
                    break;
                case "open-app":
                    LocalFiles.Open(Setup.Root);
                    break;
                case "save-begin":
                    if (job is not null) throw new InvalidOperationException("Une capture est déjà en cours.");
                    if (destination is null) throw new InvalidOperationException("La destination de capture n’a pas été préparée.");
                    job = new CaptureJob(message, destination);
                    destination = null;
                    failedJob = null;
                    Send(new { type = "save-ready", jobId = id, ok = true });
                    break;
                case "save-chunk":
                    if (job is not null && job.Id == id) job.Append(message.Text("kind"), message.Text("data"));
                    break;
                case "save-end":
                    if (id is not null && id == failedJob) break;
                    if (job is null || job.Id != id) throw new InvalidOperationException("Capture inconnue.");
                    using (var completed = job)
                    {
                        job = null;
                        Send(completed.Finish());
                    }
                    if (Settings.Read().CompletionSound) SystemSounds.Asterisk.Play();
                    break;
                case "save-cancel":
                    if (job is not null && job.Id == id) Dispose();
                    break;
            }
        }
        catch (Exception error)
        {
            if (id is not null)
            {
                if (type != "save-begin" && job?.Id == id) Dispose();
                failedJob = id;
                Send(new { type = type == "save-begin" ? "save-ready" : "save-complete", jobId = id, ok = false, error = error.Message });
            }
            else
            {
                if (type == "set-completion-sound")
                    Send(new { type = "completion-sound-status", ok = false, error = error.Message });
                else
                    Send(new { type = "settings-error", ok = false, error = error.Message });
            }
        }
    }

    private void SendSettings(Settings settings, string type, string? captureError = null, string? captureId = null) =>
        Send(new
        {
            type, settings.Resolution, settings.OutputMode, settings.OutputDirectory, settings.CompletionSound,
            browserCaptureModeReady = true, browserName = firefox ? "Firefox" : "Chromium",
            platform = "windows", captureError, captureId
        });

    private static IntPtr ParentWindow(string[] args)
    {
        const string prefix = "--parent-window=";
        var argument = args.FirstOrDefault(value => value.StartsWith(prefix, StringComparison.Ordinal));
        return argument is not null && long.TryParse(argument.AsSpan(prefix.Length), out long handle)
            ? new IntPtr(handle) : IntPtr.Zero;
    }

    private sealed record WindowOwner(IntPtr Handle) : IWin32Window;

    private void ChooseFolder()
    {
        if (Interlocked.Exchange(ref pickingFolder, 1) != 0) return;
        Send(new { type = "folder-picker-opened", ok = true });
        var thread = new Thread(() =>
        {
            try
            {
                using var dialog = new FolderBrowserDialog
                {
                    Description = "Destination des captures / Screenshot destination",
                    UseDescriptionForTitle = true,
                    InitialDirectory = Settings.Read().OutputDirectory
                };
                // Firefox does not supply an owner handle for a native messaging host.
                using var window = parent == IntPtr.Zero ? new Form { TopMost = true, ShowInTaskbar = false } : null;
                IWin32Window owner = window is not null ? window : new WindowOwner(parent);
                if (dialog.ShowDialog(owner) == DialogResult.OK)
                    SendSettings(Settings.Change(current => current with
                    { CustomDirectory = dialog.SelectedPath, OutputMode = "custom" }), "settings-changed");
                else
                    Send(new { type = "folder-picker-closed", cancelled = true });
            }
            catch (Exception error)
            {
                Send(new { type = "folder-picker-closed", error = error.Message });
            }
            finally
            {
                Volatile.Write(ref pickingFolder, 0);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private void RunUpdate(string command, string? version, bool bridge)
    {
        _ = Task.Run(async () =>
        {
            object result;
            try
            {
                result = await updates.Run(command, version, bridge);
            }
            catch (Exception error)
            {
                result = new { type = "update-status", ok = false, error = error.Message };
            }
            Send(bridge ? new { type = "bridge-update-status", result } : result);
        });
    }

    private void Send(object message)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(message, LocalFiles.JsonOptions);
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, data.Length);
        lock (writeLock)
        {
            output.Write(header);
            output.Write(data);
            output.Flush();
        }
    }

    public void Dispose()
    {
        job?.Dispose();
        job = null;
    }
}

internal static class JsonFields
{
    internal static string? Text(this JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static bool Flag(this JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
}
