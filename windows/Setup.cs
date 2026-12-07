using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Capture8K;

internal static class Setup
{
    internal const string HostName = "com.capture8k.native";
    private const string FirefoxId = "capture8k@coraubanne";
    private const string ChromiumKey =
        "MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAuVw3Lvq86bWdjE6wQFyVKcyqAIplDGNBHHw36pPZZZvaRVeqT5ZGx0Ctc0hdLEwtr9XWUBs6tsOz0jhSzS1Y0R1ALhWyC54t08MhblHZi95p5Py9Fj7AcLdHbRaiFnJuytElhx/LKZHJOZnQB1wdchuESMQKujrOsEJWL1CYG9eTn6e9N7GswkbjuEIJeLJpz67LhJEAgzKY5K2sLiXjvjvKRnAZ2HMA8d7PDmlRQt35/oXXpe+OVRy0/9kdRRya5gCWiNjxSGlVY/HI0O9e6H0UZncjYHAIxHvn87pzY6CpRXdbtjognglX6jQjfyVonMZMPsNvShLzDVfNGhgVqwIDAQAB";
    private static string ChromiumId => string.Concat(Convert.ToHexStringLower(
        SHA256.HashData(Convert.FromBase64String(ChromiumKey)).AsSpan(0, 16))
        .Select(character => (char)('a' + Convert.ToInt32(character.ToString(), 16))));

    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Capture8K");
    internal static Version Version => typeof(Setup).Assembly.GetName().Version!;
    internal static string VersionLabel => Version.ToString(3);

    internal static void Install()
    {
        using var installationLock = new Mutex(false, @"Local\Capture8K.Install");
        WaitForMutex(installationLock);
        try { InstallPackage(); }
        finally { installationLock.ReleaseMutex(); }
    }

    internal static void WaitForMutex(Mutex mutex)
    {
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("Capture8K est déjà occupé.");
        }
        catch (AbandonedMutexException) { }
    }

    private static void InstallPackage()
    {
        string source = AppContext.BaseDirectory;
        var chrome = ReadManifest(source, "Chrome");
        var firefox = ReadManifest(source, "Firefox");
        if (chrome["version"]?.GetValue<string>() != VersionLabel || firefox["version"]?.GetValue<string>() != VersionLabel)
            throw new InvalidDataException("Le paquet Capture8K est incomplet ou les versions ne correspondent pas.");

        Directory.CreateDirectory(Root);
        string versionPath = Path.Combine(Root, "Host", VersionLabel);
        string nativeHost = Path.Combine(versionPath, "Capture8K.exe");
        var installed = Path.Combine(Root, "version");
        if (File.Exists(installed) && System.Version.TryParse(File.ReadAllText(installed), out var prior) &&
            prior > System.Version.Parse(VersionLabel))
            throw new InvalidOperationException("Une version plus récente de Capture8K est déjà installée.");
        Directory.CreateDirectory(versionPath);
        if (!File.Exists(nativeHost))
        {
            string stagedHost = nativeHost + ".part";
            try
            {
                File.Copy(Environment.ProcessPath!, stagedHost, overwrite: true);
                File.Move(stagedHost, nativeHost);
            }
            finally { File.Delete(stagedHost); }
        }

        chrome["key"] = ChromiumKey;
        InstallExtension(source, "Chrome", chrome);
        InstallExtension(source, "Firefox", firefox);

        string chromeManifest = Path.Combine(Root, "chromium-host.json");
        string firefoxManifest = Path.Combine(Root, "firefox-host.json");
        LocalFiles.WriteJson(chromeManifest, new
        {
            name = HostName, description = "Capture8K", path = nativeHost, type = "stdio",
            allowed_origins = new[] { $"chrome-extension://{ChromiumId}/" }
        });
        LocalFiles.WriteJson(firefoxManifest, new
        {
            name = HostName, description = "Capture8K", path = nativeHost, type = "stdio",
            allowed_extensions = new[] { FirefoxId }
        });
        Register(@"Software\Google\Chrome", chromeManifest);
        Register(@"Software\Chromium", chromeManifest);
        Register(@"Software\Microsoft\Edge", chromeManifest);
        Register(@"Software\Mozilla", firefoxManifest);
        File.WriteAllText(installed, VersionLabel);
        foreach (string directory in Directory.GetDirectories(Path.Combine(Root, "Host")))
        {
            if (directory == versionPath || !System.Version.TryParse(Path.GetFileName(directory), out var version) ||
                version >= System.Version.Parse(VersionLabel)) continue;
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { } // An open browser can still be using this host.
            catch (UnauthorizedAccessException) { }
        }
    }

    private static JsonObject ReadManifest(string source, string browser) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(source, browser, "manifest.json")))!.AsObject();

    private static void InstallExtension(string source, string browser, JsonObject manifest)
    {
        string from = Path.Combine(source, browser);
        string target = Path.Combine(Root, browser);
        string staging = Path.Combine(Root, $"{browser}-{Guid.NewGuid():N}");
        string backup = target + ".backup";
        try
        {
            foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                string destination = Path.Combine(staging, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }
            File.WriteAllText(Path.Combine(staging, "manifest.json"), manifest.ToJsonString());
            if (Directory.Exists(backup))
            {
                if (!Directory.Exists(target)) Directory.Move(backup, target);
                else Directory.Delete(backup, recursive: true);
            }
            if (Directory.Exists(target)) Directory.Move(target, backup);
            try { Directory.Move(staging, target); }
            catch
            {
                if (Directory.Exists(backup)) Directory.Move(backup, target);
                throw;
            }
            if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static void Register(string browserKey, string manifest)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{browserKey}\NativeMessagingHosts\{HostName}");
        key.SetValue("", manifest, RegistryValueKind.String);
    }
}
