using System.Diagnostics;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CloudCoreDrive;

if (args.Length != 1)
    throw new ArgumentException("Pass a writable directory for isolated test fixtures.");

string run = Path.Combine(Path.GetFullPath(args[0]), $"mount-smoke-{Guid.NewGuid():N}");
Directory.CreateDirectory(run);
string remote = Path.Combine(run, "remote");
Directory.CreateDirectory(remote);
await File.WriteAllTextAsync(Path.Combine(remote, "existing.txt"), "read from the remote");
string rclone = Path.Combine(AppContext.BaseDirectory, "Engine", "rclone.exe");
char letter = Enumerable.Range('D', 23).Select(value => (char)value).Reverse()
    .First(value => DriveInfo.GetDrives().All(drive => drive.Name[0] != value));

using var key = RSA.Create(2048);
string privateKey = Path.Combine(run, "host.pem");
await File.WriteAllTextAsync(privateKey, key.ExportRSAPrivateKeyPem());
var rsa = key.ExportParameters(false);
using var sshKey = new MemoryStream();
WriteSshField(sshKey, "ssh-rsa"u8, positiveInteger: false);
WriteSshField(sshKey, rsa.Exponent!, positiveInteger: true);
WriteSshField(sshKey, rsa.Modulus!, positiveInteger: true);
string publicKey = $"ssh-rsa {Convert.ToBase64String(sshKey.ToArray())}";

int sftpPort = AvailablePort();
string knownHosts = Path.Combine(run, "known_hosts");
await File.WriteAllTextAsync(knownHosts, $"[127.0.0.1]:{sftpPort} {publicKey}");
using (var server = StartServer("sftp", sftpPort, "--key", privateKey))
{
    try
    {
        await WaitForServer(server, sftpPort);
        await CheckDrive("sftp", "127.0.0.1", knownHosts, sftpPort, false);
        string unmatchedHosts = Path.Combine(run, "unmatched_known_hosts");
        await File.WriteAllTextAsync(unmatchedHosts, $"[127.0.0.1]:{(sftpPort == 22 ? 23 : 22)} {publicKey}");
        var rejected = new Profile(Guid.NewGuid(), "Unknown key", "sftp", letter, true)
            { DirectoryPath = Path.Combine(run, "unknown-host") };
        try
        {
            await Engine.ConfigureAsync(rejected, "127.0.0.1", "smoke", "local-test-only", unmatchedHosts, "", sftpPort);
            throw new InvalidOperationException("SFTP accepted a host key listed for a different port.");
        }
        catch (IOException error) when (error.Message.Contains("knownhosts: key is unknown", StringComparison.Ordinal))
        {
            Console.WriteLine("SFTP refused a known_hosts entry for a different port.");
        }
        await CheckDrive("sftp", "127.0.0.1", unmatchedHosts, sftpPort, true, publicKey + " server-comment");
    }
    finally { Stop(server); }
}

using var alternativeKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
string alternativeKeyFile = Path.Combine(run, "host-ecdsa.pem");
await File.WriteAllTextAsync(alternativeKeyFile, alternativeKey.ExportECPrivateKeyPem());
int fingerprintPort = AvailablePort();
using (var server = StartServer("sftp", fingerprintPort, "--key", privateKey, "--key", alternativeKeyFile))
{
    try
    {
        await WaitForServer(server, fingerprintPort);
        string fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData(sshKey.ToArray())).TrimEnd('=');
        string wrongFingerprint = "SHA256:" + Convert.ToBase64String(new byte[32]).TrimEnd('=');
        try
        {
            await Engine.FindVerifiedHostKeyAsync("127.0.0.1", fingerprintPort, wrongFingerprint);
            throw new InvalidOperationException("SFTP accepted a different SHA256 fingerprint.");
        }
        catch (SftpHostTrustException error) when (error.Message.Contains("did not offer a key matching"))
        {
            Console.WriteLine("SFTP rejected a SHA256 fingerprint that did not match.");
        }
        await CheckDrive("sftp", "127.0.0.1", "", fingerprintPort, true, hostFingerprint: fingerprint);
    }
    finally { Stop(server); }
}

var request = new CertificateRequest("CN=CloudCore Drive local smoke test", key, HashAlgorithmName.SHA256,
    RSASignaturePadding.Pkcs1);
var names = new SubjectAlternativeNameBuilder();
names.AddIpAddress(IPAddress.Loopback);
request.CertificateExtensions.Add(names.Build());
using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
string certificate = Path.Combine(run, "webdav.pem");
await File.WriteAllTextAsync(certificate, cert.ExportCertificatePem());
Environment.SetEnvironmentVariable("RCLONE_CA_CERT", certificate);
int webDavPort = AvailablePort();
using (var server = StartServer("webdav", webDavPort, "--cert", certificate, "--key", privateKey))
{
    try
    {
        await WaitForServer(server, webDavPort);
        await CheckDrive("webdav", $"https://127.0.0.1:{webDavPort}/", "", webDavPort, false);
        await CheckDrive("webdav", $"https://127.0.0.1:{webDavPort}/", "", webDavPort, true);
    }
    finally { Stop(server); }
}

async Task CheckDrive(string backend, string endpoint, string hosts, int port, bool readOnly, string hostKey = "",
    string hostFingerprint = "")
{
    var profile = new Profile(Guid.NewGuid(), "Mount smoke test", backend, letter, readOnly)
        { DirectoryPath = Path.Combine(run, $"{backend}-{readOnly}") };
    await Engine.ConfigureAsync(profile, endpoint, "smoke", "local-test-only", hosts, "", port, hostPublicKey: hostKey,
        hostFingerprint: hostFingerprint);
    Console.WriteLine($"{backend} authentication and connection verification passed.");
    using var session = await DriveSession.StartAsync(profile);
    for (int attempt = 0; attempt < 20 && !Directory.Exists(profile.ExplorerPath); attempt++)
        await Task.Delay(250);
    if (!Directory.Exists(profile.ExplorerPath))
        throw new IOException($"Mount responded but {profile.ExplorerPath} was not visible. {session.LastError}");
    string mountedFile = Path.Combine(profile.ExplorerPath, "existing.txt");
    if (await File.ReadAllTextAsync(mountedFile) != "read from the remote")
        throw new IOException("Read from mounted drive failed.");

    string file = $"{backend}-{readOnly}.txt";
    string path = Path.Combine(profile.ExplorerPath, file);
    if (readOnly)
    {
        bool denied = false;
        try { await File.WriteAllTextAsync(path, "this must be refused"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { denied = true; }
        if (!denied)
            throw new IOException("Read-only mount accepted a write.");
    }
    else
    {
        await using (var stream = File.OpenWrite(path))
        {
            await stream.WriteAsync("write to the remote"u8.ToArray());
            await stream.FlushAsync();
            bool blocked = false;
            try { await session.DisconnectAsync(); }
            catch (IOException error) when (error.Message.Contains("wait for uploads")) { blocked = true; }
            if (!blocked)
                throw new IOException("The drive disconnected while a write handle was open.");
        }

        string serverCopy = Path.Combine(remote, file);
        for (int attempt = 0; attempt < 60 && !File.Exists(serverCopy); attempt++)
            await Task.Delay(200);
        if (await File.ReadAllTextAsync(serverCopy) != "write to the remote")
            throw new IOException("Mount upload did not reach the server.");
    }

    await session.DisconnectAsync();
    if (DriveInfo.GetDrives().Any(drive => drive.Name[0] == letter))
        throw new IOException("The drive letter remained mounted.");
    Console.WriteLine($"{backend} mount, {(readOnly ? "read-only access" : "read/write and open-file protection")}, and disconnect passed.");
}

Process StartServer(string backend, int port, params string[] options)
{
    var command = new ProcessStartInfo(rclone) { CreateNoWindow = true, RedirectStandardError = true };
    foreach (var arg in new[] { "--config", "NUL", "serve", backend, remote,
        "--addr", $"127.0.0.1:{port}", "--user", "smoke", "--pass", "local-test-only" }.Concat(options))
        command.ArgumentList.Add(arg);
    return Process.Start(command) ?? throw new IOException("Could not start loopback server.");
}

static int AvailablePort()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}

static void WriteSshField(Stream stream, ReadOnlySpan<byte> value, bool positiveInteger)
{
    bool pad = positiveInteger && value[0] >= 128;
    Span<byte> length = stackalloc byte[4];
    BinaryPrimitives.WriteInt32BigEndian(length, value.Length + (pad ? 1 : 0));
    stream.Write(length);
    if (pad)
        stream.WriteByte(0);
    stream.Write(value);
}

static async Task WaitForServer(Process server, int port)
{
    for (int attempt = 0; attempt < 40 && !server.HasExited; attempt++)
    {
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port, new CancellationTokenSource(250).Token);
            return;
        }
        catch (Exception error) when (error is SocketException or OperationCanceledException)
        {
            await Task.Delay(100);
        }
    }
    Stop(server);
    throw new IOException("Loopback server did not become reachable. " + await server.StandardError.ReadToEndAsync());
}

static void Stop(Process process)
{
    if (!process.HasExited)
    {
        process.Kill();
        process.WaitForExit();
    }
}
