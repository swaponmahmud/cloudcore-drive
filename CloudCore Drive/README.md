# CloudCore Drive

CloudCore Drive mounts Google Drive, OneDrive, Dropbox, SFTP, and WebDAV on drive letters in Windows File Explorer. The app is free and ad-free. It uses rclone for storage access and WinFsp for the Windows filesystem.

## Install on Windows

Use **Setup.exe** on an x64 PC running Windows 10 or Windows 11. Setup needs administrator approval. It obtains WinFsp from the upstream project when missing or outdated. If a compatible x64 .NET 10 Desktop Runtime is missing, Setup downloads it from Microsoft, verifies the published SHA-512 hash, and installs it before the app. If Setup reports a failure, check the connection and retry. If Setup asks for a restart, restart before mounting a drive.

Launch CloudCore Drive from the Start menu under your normal Windows account. The **About** button shows the publisher, version, and website.

## Add and mount storage

1. Select **Add connection**, choose a provider and an available drive letter, and choose read/write or read-only access.
2. For Google Drive, enable the Google Drive API in a Google Cloud project and create a Desktop app OAuth client. Enter its ID and secret. For Google Drive, OneDrive, and Dropbox, complete browser sign-in and any prompts in the rclone window. OneDrive may ask which drive to mount. [Google Drive OAuth setup](https://rclone.org/drive/#making-your-own-client-id)
3. For SFTP, enter the server address, port, and username. Provide a password or an unencrypted SSH private key. Select an OpenSSH **known_hosts** file or paste the **Server public key** from your server administrator. A pasted key takes precedence. The app saves the trust data in the connection folder. If the key is unknown, check that the file contains the same hostname or IP address you entered and the correct port. A non-default port uses the form `[hostname]:port`. If the key changes, confirm it with your administrator before trusting the replacement. For WebDAV, enter the full HTTPS URL and the server credentials, if required.
4. Select the connection and choose **Mount**. Use **Open in Explorer** to browse the drive.
5. Close files and let uploads finish before choosing **Disconnect** or exiting. If an upload is interrupted, remount the same connection to resume from its cache.

You can also enter the **SSH fingerprint** for SFTP. Copy the full `SHA256:…` fingerprint from your hosting control panel or ask your server administrator. The app uses Windows OpenSSH Client to retrieve the keys offered by the entered server and port, then pins only the key that matches. A fingerprint takes precedence over a pasted public key or a known_hosts file. For servers using host certificates, use a known_hosts file with the verified CA entry.

Configuration, OAuth tokens, and write cache are kept in your Windows profile at **%LOCALAPPDATA%\CloudCoreSoft\CloudCore Drive\Connections**. rclone stores OAuth tokens in the per-user config and obscures server passwords. Treat the directory as private. **Remove** hides the drive and retains its local data for recovery. To recover a removed connection, close the app and rename its *archived.json* file to *connection.json*. Removing or uninstalling the app leaves that local data in place. Revoke a cloud app's access from the provider if you want to invalidate its token.

Cloud provider quotas, file naming rules, network performance, and authentication policies apply. A mounted drive requires the app to stay open. Files are fetched on demand, and writes can temporarily use local disk space.

## Build and verify

Install the .NET 10 SDK for Windows x64 and use PowerShell. The build script downloads pinned, verified rclone and WinFsp artifacts when needed and builds a WiX installer. Run it in an interactive Windows session for the About check.

```powershell
& './Packaging/Build-Setup.ps1'
```

The default output is **artifacts/cloudcore-drive/setup/Setup.exe** at the repository root. The build runs **Verify-Publisher.ps1** against both executables, the application MSI, and the visible About window. The mount smoke project can use the Engine folder from a Release publish. It runs a private loopback test for SFTP and TLS WebDAV and needs WinFsp.

```powershell
dotnet run --project './Packaging/Smoke/Smoke.csproj' -c Release "-p:EngineDirectory=C:\path\to\published\Engine" -- 'C:\path\to\test-output'
```

Before publishing, test Setup and launch on Windows 10 and Windows 11 with both a missing and an installed compatible .NET Desktop Runtime. Log in to each cloud provider with a test account, mount a drive, and verify reading, writing, disconnecting, and remounting.

Third-party source and license information is available from [rclone](https://github.com/rclone/rclone/tree/v1.76.0) and [WinFsp](https://github.com/winfsp/winfsp/tree/v2.2).
