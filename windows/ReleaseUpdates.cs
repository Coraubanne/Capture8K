using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Capture8K;

internal sealed class ReleaseUpdates
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private Version? offeredCapture8K;
    private Version? offeredBridge;

    static ReleaseUpdates() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Capture8K-Windows/1");

    internal async Task<object> Run(string command, string? requested, bool bridge)
    {
        if (bridge && Settings.Read().OutputMode != "premiere")
            return new { ok = false, error = "La destination Premiere Pro est inactive." };

        bool install = command.StartsWith("install-", StringComparison.Ordinal);
        if (install && (requested is null || requested != (bridge ? offeredBridge : offeredCapture8K)?.ToString(3)))
            return new { type = "update-status", ok = false, error = "Vérifiez de nouveau les mises à jour." };

        string repository = bridge ? "CreatorBridge" : "Capture8K";
        Version? current = bridge ? PremiereProject.InstalledBridgeVersion() : Version.Parse(Setup.VersionLabel);
        var (latest, asset) = await LatestRelease(repository, bridge);
        bool available = latest is not null && (current is null || latest > current);
        // A running panel is not proof of the installed version, and the destination can change during the request.
        if (bridge && Settings.Read().OutputMode != "premiere")
            return new { ok = false, error = "La destination Premiere Pro est inactive." };
        if (bridge) offeredBridge = available ? latest : null;
        else offeredCapture8K = available ? latest : null;

        if (install)
        {
            if (!available || latest?.ToString(3) != requested)
                return new { type = "update-status", ok = false, error = "L’offre a changé. Vérifiez de nouveau les mises à jour." };
            string release = $"https://github.com/Coraubanne/{repository}/releases";
            LocalFiles.Open(bridge ? $"{release}/download/v{requested}/{asset}" : $"{release}/tag/v{requested}");
            return new { type = "update-status", ok = true, opened = true };
        }
        return new
        {
            type = "update-status", ok = true, available, updateAvailable = available,
            currentVersion = current?.ToString(3), latestVersion = latest?.ToString(3), manual = true
        };
    }

    private static async Task<(Version? Version, string? Asset)> LatestRelease(string repository, bool bridge)
    {
        string url = $"https://api.github.com/repos/Coraubanne/{repository}/releases?per_page=30";
        using var response = await Http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        await using var content = await response.Content.ReadAsStreamAsync();
        using var json = await JsonDocument.ParseAsync(content);
        string rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        Version? best = null;
        string? asset = null;
        foreach (var release in json.RootElement.EnumerateArray())
        {
            string? tag = release.Text("tag_name");
            if (release.Flag("draft") || release.Flag("prerelease") || tag is null ||
                !Regex.IsMatch(tag, @"\Av[0-9]+\.[0-9]+\.[0-9]+\z") ||
                !Version.TryParse(tag[1..], out var version) || (best is not null && version <= best)) continue;
            string name = bridge ? $"CreatorBridge-{tag}.ccx" : $"Capture8K-Windows-{rid}-{tag}.zip";
            bool hasAsset = release.GetProperty("assets").EnumerateArray().Any(item => item.Text("name") == name);
            if (!hasAsset) continue;
            best = version;
            asset = name;
        }
        return (best, asset);
    }
}
