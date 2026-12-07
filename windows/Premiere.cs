using System.Text.Json;

namespace Capture8K;

internal sealed record CaptureDestination(string Directory, PremiereProject? Project)
{
    internal static CaptureDestination From(Settings settings)
    {
        if (settings.OutputMode != "premiere") return new CaptureDestination(settings.OutputDirectory, null);
        var project = PremiereProject.Find() ?? throw new InvalidOperationException(
            "Ouvrez Creator Bridge dans Premiere Pro avec un projet enregistré, puis réessayez.");
        return new CaptureDestination(Path.Combine(Path.GetDirectoryName(project.Path)!, "Captures Capture8K"), project);
    }
}

internal sealed record PremiereProject(string Path, string DataDirectory, long UpdatedAt)
{
    private const string PluginId = "fr.clipflow.premiere.bridge";
    private static string AdobeRoot => System.IO.Path.Combine(
        Environment.GetEnvironmentVariable("APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Adobe", "UXP");

    internal static PremiereProject? Find()
    {
        string storage = System.IO.Path.Combine(AdobeRoot, "PluginsStorage", "PPRO");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        PremiereProject? latest = null;
        if (!Directory.Exists(storage)) return latest;
        foreach (string version in Directory.EnumerateDirectories(storage))
        {
            foreach (string kind in new[] { "External", "Developer" })
            {
                var dataDirectory = System.IO.Path.Combine(version, kind, PluginId, "PluginData");
                try
                {
                    if (!File.Exists(System.IO.Path.Combine(dataDirectory, "active-project.json"))) continue;
                    var state = LocalFiles.ReadJson<JsonElement>(System.IO.Path.Combine(dataDirectory, "active-project.json"));
                    string? path = state.Text("projectPath");
                    if (!state.TryGetProperty("updatedAt", out var timestamp) || !timestamp.TryGetInt64(out long updatedAt) ||
                        updatedAt < now - 15000 || updatedAt > now + 1000 || updatedAt <= latest?.UpdatedAt ||
                        path is null || !System.IO.Path.IsPathFullyQualified(path) ||
                        !string.Equals(System.IO.Path.GetExtension(path), ".prproj", StringComparison.OrdinalIgnoreCase) ||
                        !File.Exists(path)) continue;
                    latest = new PremiereProject(path, dataDirectory, updatedAt);
                }
                catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { }
            }
        }
        return latest;
    }

    internal static Version? InstalledBridgeVersion()
    {
        var roots = new[]
        {
            System.IO.Path.Combine(AdobeRoot, "Plugins", "External"),
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "Adobe", "UXP", "Plugins", "External")
        };
        Version? current = null;
        foreach (string root in roots.Where(Directory.Exists))
        foreach (string directory in Directory.EnumerateDirectories(root, PluginId + "*"))
        {
            try
            {
                var manifest = LocalFiles.ReadJson<JsonElement>(System.IO.Path.Combine(directory, "manifest.json"));
                if (manifest.Text("id") == PluginId && Version.TryParse(manifest.Text("version"), out var version) &&
                    (current is null || version > current)) current = version;
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { }
        }
        return current;
    }

    internal void QueueImport(string media, string id)
    {
        string queue = System.IO.Path.Combine(DataDirectory, "Imports");
        Directory.CreateDirectory(queue);
        string jobId = "capture8k_" + id;
        LocalFiles.WriteJson(System.IO.Path.Combine(queue, jobId + ".json"), new
        {
            schemaVersion = 1, jobId, producer = "capture8k", producerName = "Capture8K", kind = "still",
            projectPath = Path, mediaPath = media, requestedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        }, overwrite: false);
    }
}
