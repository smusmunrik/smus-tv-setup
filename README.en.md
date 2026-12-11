# Smus TV

**Make your TV’s home screen your own.** Put your favorite apps and widgets within reach of the remote, pick a theme, and decide what opens when you press Home. Smus TV Setup installs and updates the launcher from Windows and can restore the TV’s original home screen on compatible firmware.

[Русский](README.md) · [Installation guide](docs/INSTALL.en.md) · [All releases](https://github.com/smusmunrik/smus-tv-setup/releases)

## Download Smus TV 0.7.1 Preview

| File | Use it to |
| --- | --- |
| [Windows x64 installer (.exe)](https://github.com/smusmunrik/smus-tv-setup/releases/download/smus-tv-0.7.1-preview/Smus-TV-Setup-0.7.1-r2-Windows-x64.exe) | Install and update from a PC, choose the Home button destination, and restore the stock launcher on compatible firmware. |
| [Smus TV launcher (.apk)](https://github.com/smusmunrik/smus-tv-setup/releases/download/smus-tv-0.7.1-preview/smus-tv.apk) | Install directly on a TV or streaming device running Android 8.0 or later. |

[Preview release notes](https://github.com/smusmunrik/smus-tv-setup/releases/tag/smus-tv-0.7.1-preview) · [SHA-256 checksums](https://github.com/smusmunrik/smus-tv-setup/releases/download/smus-tv-0.7.1-preview/SHA256SUMS-SETUP-r2.txt)

Install this Preview manually from the release assets. The built-in update checker shows stable releases as they become available.

## What you can do

- **Make the most of your remote.** Keep favorite apps, a clock, and widgets accessible from Home. Airo is built into the launcher.
- **All 33 themes and the default theme.** Remote controls, interactive features, theme IDs, and saved preferences are preserved. Artwork cleared for publication remains included. Missing artwork shows the message “Полная версия на https://t.me/soft_by_smusmunrik” (“Full version at …”).
- **Give Home a fresh look.** Rotate themes after a full restart, on wake, or at midnight in the TV’s time zone. Weekly changes start on Monday and monthly changes on the first day of the month.
- **Free resources when space is tight.** Smus TV clears its own caches and can suggest rarely used apps when low storage keeps recurring. The launcher, Airo, and the Smus TV browser are excluded from these suggestions.
- **Choose what Home opens.** Switch between Smus TV and the original home screen from the Windows installer. The regular Home selection keeps both launchers enabled.

![Home screen tab in the Smus TV installer](help/home.jpg)

## Compatibility

The installer targets Windows 10 and 11 x64. The TV or streaming device must run Android 8.0 or later and support APK installation. Windows setup also needs access to ADB. Home button behavior depends on the TV firmware. Home selection and restoration were tested with an earlier installer build on Windows 11 and a Starwind TV running Yandex TV. Acceptance testing for 0.7.1 on Sber TV and Windows 10 is still pending.

## Build the Windows installer

The Windows installer source is available here. It builds with the Windows x64 .NET 10 SDK.

```powershell
dotnet build .\TVInstaller.csproj -c Release
dotnet .\bin\Release\net10.0-windows\Smusmunrik-TV-Setup.dll --self-test-source
```

To build a portable copy without APKs or Android tools, run the following commands. You can add the tools to `app\tools` manually. [Installation and setup guide](docs/INSTALL.en.md)

```powershell
.\Build-Portable.ps1 -OutputDirectory .\bin\Smus-TV-Setup-Portable -WithoutPayload
.\bin\Smus-TV-Setup-Portable\Smusmunrik-TV-Setup.exe --self-test-source
```

Use [`Build-SingleFile.ps1`](Build-SingleFile.ps1) to package a single executable. Pass a verified APK, its published SHA-256 checksum, and an extracted Android SDK Platform-Tools directory containing `NOTICE.txt`. To enable local APK metadata tools, also pass the relevant Android SDK Build-Tools directory as `-AaptToolsDirectory`.

## License

You can study, modify, build, and redistribute the Windows installer source for noncommercial purposes under the license terms. Commercial use requires prior written permission from the copyright holder. Third-party components are governed by their own licenses. [License terms](LICENSE.md) · [Smusmunrik SOFT](https://t.me/soft_by_smusmunrik)
