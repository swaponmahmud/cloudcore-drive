using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CloudCoreDrive;

internal record Provider(string Name, string Backend)
{
    public override string ToString() => Name;

    internal static readonly Provider[] All = [
        new("Google Drive", "drive"), new("OneDrive", "onedrive"), new("Dropbox", "dropbox"),
        new("SFTP", "sftp"), new("WebDAV", "webdav")
    ];
}

internal record Profile(Guid Id, string Name, string Backend, char Letter, bool ReadOnly)
{
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "CloudCoreSoft", "CloudCore Drive", "Connections");

    internal string DirectoryPath { get; init; } = Path.Combine(Root, Id.ToString("N"));
    internal string Config => Path.Combine(DirectoryPath, "rclone.conf");
    internal string MountPoint => $"{Letter}:";
    internal string ExplorerPath => $@"{Letter}:\";
    internal string ProviderName => Provider.All.Single(provider => provider.Backend == Backend).Name;

    internal static List<Profile> Load()
    {
        Directory.CreateDirectory(Root);
        var profiles = new List<Profile>();
        foreach (string path in Directory.EnumerateDirectories(Root))
        {
            string metadata = Path.Combine(path, "connection.json");
            if (!File.Exists(metadata))
                continue;

            var profile = JsonSerializer.Deserialize<Profile>(File.ReadAllText(metadata));
            if (profile is null || !string.Equals(profile.DirectoryPath, path, StringComparison.OrdinalIgnoreCase)
                || profile.Letter is < 'D' or > 'Z' || !Provider.All.Any(provider => provider.Backend == profile.Backend))
                throw new InvalidDataException("A saved connection is invalid.");

            profiles.Add(profile);
        }

        return profiles.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal void Save()
    {
        string temporary = Path.Combine(DirectoryPath, "connection.tmp");
        File.WriteAllText(temporary, JsonSerializer.Serialize(this));
        File.Move(temporary, Path.Combine(DirectoryPath, "connection.json"), overwrite: true);
    }

    internal void Archive() =>
        File.Move(Path.Combine(DirectoryPath, "connection.json"), Path.Combine(DirectoryPath, "archived.json"));
}

internal static class Engine
{
    internal static bool IsHostFingerprint(string value)
    {
        if (value.Length != 50 || !value.StartsWith("SHA256:", StringComparison.Ordinal))
            return false;
        Span<byte> hash = stackalloc byte[32];
        return Convert.TryFromBase64String(value[7..] + "=", hash, out int length) && length == hash.Length
            && HostFingerprint(hash) == value;
    }

    private static string HostFingerprint(ReadOnlySpan<byte> hash) =>
        "SHA256:" + Convert.ToBase64String(hash).TrimEnd('=');

    internal static async Task<string> FindVerifiedHostKeyAsync(string endpoint, int port, string fingerprint)
    {
        if (!IsHostFingerprint(fingerprint))
            throw new SftpHostTrustException("Enter the full SHA256 fingerprint from your hosting panel or administrator.");
        string host = endpoint.Trim('[', ']');
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.StartsWith('-') || port is < 1 or > 65535)
            throw new SftpHostTrustException("Enter the SFTP server address and port.");

        string keyscan = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh-keyscan.exe");
        if (!File.Exists(keyscan))
            throw new SftpHostTrustException("Windows OpenSSH Client is required for fingerprint lookup. You can also use a verified server public key or known_hosts file.");

        var command = new ProcessStartInfo(keyscan)
        {
            ArgumentList = { "-T", "5", "-p", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-t", "rsa,ecdsa,ed25519", host }
        };
        string output;
        try
        {
            output = await ReadAsync(command);
        }
        catch (Exception error) when (error is IOException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            throw new SftpHostTrustException("Could not read the SSH host keys. Check the server address and port, then try again.", error);
        }

        foreach (string line in output.Split('\n'))
        {
            string candidate = line.Trim();
            int endOfHost = candidate.IndexOfAny([' ', '\t']);
            if (endOfHost < 0 || candidate.StartsWith('#')
                || ParseHostPublicKey(candidate[(endOfHost + 1)..]) is not { } key)
                continue;

            byte[] data = Convert.FromBase64String(key[(key.IndexOf(' ') + 1)..]);
            if (HostFingerprint(SHA256.HashData(data)) == fingerprint)
                return key;
        }
        throw new SftpHostTrustException("The server did not offer a key matching your SHA256 fingerprint. Confirm the address, port, and fingerprint with your hosting provider.");
    }

    internal static string? ParseHostPublicKey(string value)
    {
        if (value.Contains('\r') || value.Contains('\n'))
            return null;

        var fields = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 2 || fields[0].Any(character => !char.IsAsciiLetterOrDigit(character)
            && character is not '-' and not '@' and not '.'))
            return null;

        byte[] data = new byte[fields[1].Length];
        if (!Convert.TryFromBase64String(fields[1], data, out int length) || length < 5
            || BinaryPrimitives.ReadUInt32BigEndian(data) != fields[0].Length
            || length <= 4 + fields[0].Length
            || Encoding.ASCII.GetString(data, 4, fields[0].Length) != fields[0])
            return null;

        return $"{fields[0]} {fields[1]}";
    }

    internal static ProcessStartInfo Command(Profile profile, params string[] args)
    {
        string executable = Path.Combine(AppContext.BaseDirectory, "Engine", "rclone.exe");
        if (!File.Exists(executable))
            throw new InvalidOperationException("The rclone engine is missing. Install CloudCore Drive using Setup.exe.");

        var command = new ProcessStartInfo(executable) { WorkingDirectory = profile.DirectoryPath };
        command.ArgumentList.Add("--config");
        command.ArgumentList.Add(profile.Config);
        foreach (string arg in args)
            command.ArgumentList.Add(arg);

        return command;
    }

    internal static async Task<string> ReadAsync(ProcessStartInfo command, string? input = null)
    {
        command.CreateNoWindow = true;
        command.RedirectStandardOutput = true;
        command.RedirectStandardError = true;
        command.RedirectStandardInput = input is not null;
        using Process child = Process.Start(command) ?? throw new IOException("Couldn't start the storage tool.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            Task<string> output = child.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> error = child.StandardError.ReadToEndAsync(timeout.Token);
            if (input is not null)
            {
                await child.StandardInput.WriteAsync(input.AsMemory(), timeout.Token);
                child.StandardInput.Close();
            }

            await child.WaitForExitAsync(timeout.Token);
            string details = await error;
            if (child.ExitCode != 0)
                throw new IOException(string.IsNullOrWhiteSpace(details) ? "The storage connection failed." : details.Trim());

            return (await output).Trim();
        }
        catch (OperationCanceledException)
        {
            if (!child.HasExited)
                child.Kill(entireProcessTree: true);
            throw new TimeoutException("Storage verification timed out. Check the connection and try again.");
        }
    }

    internal static async Task ConfigureAsync(Profile profile, string endpoint, string user, string password,
        string knownHosts, string keyFile, int port, string clientId = "", string clientSecret = "",
        string hostPublicKey = "", string hostFingerprint = "")
    {
        Directory.CreateDirectory(profile.DirectoryPath);
        if (profile.Backend is "sftp" or "webdav")
        {
            var settings = new List<string> { "[storage]", $"type = {profile.Backend}" };
            if (profile.Backend == "sftp")
            {
                string host = endpoint.Trim('[', ']');
                if (hostFingerprint.Length > 0)
                    hostPublicKey = await FindVerifiedHostKeyAsync(host, port, hostFingerprint);
                if (hostPublicKey.Length == 0)
                {
                    string trustedHosts = Path.Combine(profile.DirectoryPath, "known_hosts");
                    File.Copy(knownHosts, trustedHosts);
                    settings.Add($"known_hosts_file = {trustedHosts}");
                }
                else
                {
                    string verifiedKey = ParseHostPublicKey(hostPublicKey)
                        ?? throw new IOException("Enter an OpenSSH server public key.");
                    // A pinned key also limits negotiation to its supported signature algorithms.
                    settings.Add($"host_keys = {verifiedKey}");
                }
                settings.AddRange([$"host = {host}", $"port = {port}"]);
                if (keyFile.Length > 0)
                    settings.Add($"key_file = {keyFile}");
            }
            else
            {
                settings.AddRange([$"url = {endpoint}", "vendor = other"]);
            }

            if (user.Length > 0)
                settings.Add($"user = {user}");
            if (password.Length > 0)
            {
                string obscured = await ReadAsync(Command(profile, "obscure", "-"), password);
                settings.Add($"pass = {obscured}");
            }

            await File.WriteAllLinesAsync(profile.Config, settings);
        }
        else
        {
            string[] arguments = ["config", "create", "storage", profile.Backend];
            if (profile.Backend == "drive")
            {
                string scope = profile.ReadOnly ? "drive.readonly" : "drive";
                await File.WriteAllLinesAsync(profile.Config, ["[storage]", "type = drive",
                    $"client_id = {clientId}", $"client_secret = {clientSecret}", $"scope = {scope}"]);
                arguments = ["config", "reconnect", "storage:"];
            }

            var command = Command(profile, arguments);
            using Process child = Process.Start(command) ?? throw new IOException("Couldn't open the sign-in window.");
            await child.WaitForExitAsync();
            if (child.ExitCode != 0)
                throw new IOException("The sign-in window closed before the account was connected.");
        }

        await ReadAsync(Command(profile, "lsjson", "storage:", "--stat", "--retries", "1",
            "--low-level-retries", "1", "--contimeout", "10s", "--timeout", "20s"));
        profile.Save();
    }
}

internal sealed class SftpHostTrustException(string message, Exception? inner = null) : IOException(message, inner);

internal sealed class DriveSession : IDisposable
{
    private readonly Process child;
    private readonly HttpClient client;
    private readonly Profile profile;
    private string? mountedPath;
    private string? lastError;

    private DriveSession(Process child, HttpClient client, Profile profile)
    {
        this.child = child;
        this.client = client;
        this.profile = profile;
        child.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                lastError = e.Data;
        };
        child.BeginErrorReadLine();
    }

    internal bool IsRunning => !child.HasExited;
    internal string? LastError => lastError;

    internal static async Task<DriveSession> StartAsync(Profile profile)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string address = $"127.0.0.1:{port}";
        var command = Engine.Command(profile, "rcd", "--rc-addr", address, "--rc-user", "cloudcore",
            "--cache-dir", Path.Combine(profile.DirectoryPath, "cache"),
            "--contimeout", "10s", "--timeout", "45s");
        command.Environment["RCLONE_RC_PASS"] = secret;
        command.CreateNoWindow = true;
        command.RedirectStandardError = true;

        var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new Uri($"http://{address}"),
            Timeout = TimeSpan.FromSeconds(50)
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"cloudcore:{secret}")));

        var session = new DriveSession(Process.Start(command) ?? throw new IOException("Couldn't start rclone."),
            client, profile);
        try
        {
            using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (session.IsRunning)
            {
                try
                {
                    using var version = await session.CallAsync("core/version", new { }, startup.Token);
                    break;
                }
                catch (HttpRequestException) when (!startup.IsCancellationRequested)
                {
                    await Task.Delay(150, startup.Token);
                }
            }

            if (!session.IsRunning)
                throw new IOException(session.LastError ?? "The mount engine closed unexpectedly.");

            using var result = await session.CallAsync("mount/mount", new
            {
                fs = "storage:",
                mountPoint = profile.MountPoint,
                read_only = profile.ReadOnly,
                vfs_cache_mode = profile.ReadOnly ? "off" : "writes",
                dir_cache_time = "1m",
                poll_interval = "30s",
                vfs_write_back = "0s"
            });
            session.mountedPath = result.RootElement.GetProperty("mountPoint").GetString();
            if (!await WaitForDriveAsync(profile.Letter, present: true))
                throw new IOException($"{profile.MountPoint} did not appear in this Windows session. {session.LastError}");
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal async Task DisconnectAsync()
    {
        if (!IsRunning || mountedPath is null)
            return;

        using var stats = await CallAsync("vfs/stats", new { });
        var root = stats.RootElement;
        // rclone counts one VFS reference for the mount itself. Its write cache
        // also tracks handles and changes that have not reached the upload queue.
        bool hasOpenFiles = root.GetProperty("inUse").GetInt64() > 1;
        bool hasPendingFiles = !profile.ReadOnly && (!root.TryGetProperty("diskCache", out var disk)
            || disk.GetProperty("uploadsInProgress").GetInt64() > 0
            || disk.GetProperty("uploadsQueued").GetInt64() > 0
            || disk.GetProperty("erroredFiles").GetInt64() > 0
            || await Task.Run(() => HasActiveCacheFiles(disk)));
        if (hasOpenFiles || hasPendingFiles)
            throw new IOException($"Close files on {profile.MountPoint} and wait for uploads before disconnecting.");

        using var result = await CallAsync("mount/unmount", new { mountPoint = mountedPath });
        mountedPath = null;
        await WaitForDriveAsync(profile.Letter, present: false);
    }

    private static async Task<bool> WaitForDriveAsync(char letter, bool present)
    {
        for (int attempt = 0; attempt < 30; attempt++)
        {
            if (DriveInfo.GetDrives().Any(drive => drive.Name[0] == letter) == present)
                return true;
            await Task.Delay(150);
        }

        return false;
    }

    private static bool HasActiveCacheFiles(JsonElement disk)
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(disk.GetProperty("path").GetString()!, "*",
                SearchOption.AllDirectories))
            {
                using var handle = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
            }

            foreach (string file in Directory.EnumerateFiles(disk.GetProperty("pathMeta").GetString()!, "*",
                SearchOption.AllDirectories))
            {
                using var handle = File.OpenRead(file);
                using var metadata = JsonDocument.Parse(handle);
                if (metadata.RootElement.GetProperty("Dirty").GetBoolean())
                    return true;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // An open or changing cache is not safe to disconnect yet.
            return true;
        }

        return false;
    }

    private async Task<JsonDocument> CallAsync(string endpoint, object payload, CancellationToken token = default)
    {
        using var response = await client.PostAsJsonAsync(endpoint, payload, token);
        string body = await response.Content.ReadAsStringAsync(token);
        var json = JsonDocument.Parse(body);
        if (response.IsSuccessStatusCode)
            return json;

        using (json)
            throw new IOException(json.RootElement.TryGetProperty("error", out var error)
                ? error.GetString() : $"Mount engine returned HTTP {(int)response.StatusCode}.");
    }

    public void Dispose()
    {
        if (!child.HasExited)
        {
            child.Kill(entireProcessTree: true);
            child.WaitForExit(3000);
        }

        child.Dispose();
        client.Dispose();
    }
}
