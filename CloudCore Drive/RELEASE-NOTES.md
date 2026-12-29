# Release notes

## 1.0.2

- SFTP accepts a SHA256 host key fingerprint from the hosting provider. The app retrieves the server’s public keys and pins the matching key before authenticating.

## 1.0.1

- SFTP connections accept a server public key verified with the server administrator as an alternative to a known_hosts file.
- SFTP setup explains unknown or changed host keys and returns to the connection form for correction.

## 1.0.0

- Added Windows drive-letter mounts for Google Drive, OneDrive, Dropbox, SFTP, and WebDAV.
- Added browser-based cloud sign-in, verified SFTP server keys, HTTPS WebDAV, read-only mounts, and opening drives in File Explorer.
- Added an x64 Setup.exe that installs WinFsp and obtains the Microsoft .NET Desktop Runtime when needed.
- Added About and installer publisher checks.

See the [installation and usage guide](README.md). Public release requires the Windows installation and live-provider verification listed there.
