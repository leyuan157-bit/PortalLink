# Portal Link

[中文](README.md) · [Downloads](https://github.com/leyuan157-bit/PortalLink/releases) · Windows x64 · Preview 0.3.2 · [GPL-3.0-only](LICENSE)

**One mouse and keyboard for two PCs.** Move the pointer across the edge where the screens meet and the keyboard follows. To send a file, drag it to the colored strip and release it there.

<p align="center">
  <img src="docs/position-en.png" width="46%" alt="Choose whether this PC is on the left, right, top, or bottom">
  <img src="docs/control-en.png" width="46%" alt="The control panel shows screen positions, connection status, and the round-trip time for each connection">
</p>

## Install

Download the English package from [Releases](https://github.com/leyuan157-bit/PortalLink/releases). Run `PortalLink-Setup-0.3.2-en-x64.exe` on each PC to install the English edition for the current Windows user.

**Choose one language per PC.** You can pair an English PC with a Chinese PC. The English and Chinese editions share a Windows Installer upgrade code and install to the same folder (`%LOCALAPPDATA%\Programs\PortalLink`). You can't install them side by side. To switch languages without changing versions, exit Portal Link, back up `%LOCALAPPDATA%\PortalLink` in a private location, uninstall the current edition, then run the other installer.

This preview is unsigned. Verify where your installer came from. If Windows or your organization blocks it, stop and leave your security settings in place.

## Connect your PCs

1. **Choose a network.** Use a local IPv4 network where the PCs can reach each other, or connect two spare Ethernet ports with a standard cable. For a cable connection, wait for Windows to assign addresses, click **Refresh**, and select the Ethernet adapter on each PC. Portal Link leaves your routes, default gateway, DNS, and firewall settings unchanged.
2. **Choose each PC's position.** Select **Left** and **Right** for side-by-side screens, or **Above** and **Below** for stacked screens. Click **Start pairing** on both PCs. If discovery fails, find the IPv4 address of the selected adapter on the left or upper PC. Enter it in **Other PC IPv4** on the right or lower PC. Leave the field blank on the other PC and try again.
3. **Compare the codes in person.** All eight digits must match. If you recognize and trust the other PC, choose what to share and click **Codes match · Pair PCs** on both screens. **Sync clipboard**, **Receive files**, and **Lock both PCs** are off by default.

Stacked screens require version 0.3.2 or later on both PCs. Move down from the top screen and up to return. If you rearrange your screens, unpair on both PCs, then pair again with the new positions.

## Everyday use

| Task | How it works |
| --- | --- |
| Switch screens | Cross the shared edge. If the screen sizes differ, the pointer lands at the same relative position along the other edge. |
| Take back control | Press **Ctrl + Alt + Esc**. Double-click the tray icon to open the panel and pause sharing or unpair. |
| Sync the clipboard | Enable it on both PCs to share newly copied text and small images, up to 512 KiB per item. |
| Send a file | Turn on **Receive files** on the receiving PC. Drop files on the sender's colored strip and hover over it to check progress. Choose **Open inbox** to find them. New users get **Portal Link Inbox** on the desktop by default. If you already have an inbox, Portal Link keeps using it. |
| Check latency | The panel shows separate round-trip times for input and file transfers. A dash means there's no connection. |

## Before you rely on it

- Use Portal Link only on trusted local networks where you have permission to connect both PCs. One connection carries keyboard, mouse, and clipboard data. A second carries files. Portal Link has no cloud relay or remote sign-in.
- Shared input works on a normal, unlocked Windows desktop. Use local input devices for the lock screen, administrator windows, and Windows permission prompts. Keep a way to control each PC locally during setup.
- Passwords can sync if the app that copied them didn't mark them as private. See the [security notes in Chinese](SECURITY.md).
- Testing so far covers simulations and local loopback. Installation and all four screen positions still need verification on two physical PCs. See the [test checklist in Chinese](docs/TESTING.md).

## Build the English edition

Use **PowerShell 7 x64** on Windows x64 with .NET Framework 4.8, Windows Installer, `makecab`, and `expand`. Run these commands from the root of a clean checkout of [leyuan157-bit/PortalLink](https://github.com/leyuan157-bit/PortalLink).

```powershell
# Build and run the local tests
./build-en.ps1 -Test

# Package the installer, guide, license, source archive, and checksum
./build-en.ps1 -Package
```

The English guide uses `guide.en.html` as its template. Both editions use the same `PortalLink-0.3.2-source.zip` and `LICENSE.txt`. Keep the verified installer for each edition and version. Each rebuild generates new MSI identifiers, so use a fresh working directory for a separate build. See the [installer notes in Chinese](installer/README.md).

## License

Portal Link is licensed under the [GNU General Public License, version 3 only](LICENSE). You may use, modify, and distribute it commercially under that license. When distributing the program or a covered modification, preserve the notices and provide the license and corresponding source as required by GPLv3. Portal Link comes without warranty.
