# Install and set up Smus TV

[Русский](INSTALL.ru.md) · [Project overview](../README.en.md) · [Downloads](https://github.com/smusmunrik/smus-tv-setup/releases/tag/smus-tv-0.7.1-preview)

The Windows installer and TV settings use Russian labels. This guide shows the labels so you can find the corresponding controls.

## Requirements

- A TV or streaming device running Android 8.0 or later with APK installation enabled and enough free storage. A TV running Tizen, webOS, or VIDAA needs a separate Android streaming device.
- A PC with Windows 11 x64 or a compatible edition of Windows 10 x64. The EXE includes .NET Desktop Runtime 10. For wireless ADB, the PC and TV must be on the same local network. [Supported Windows editions for .NET](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions)
- Firmware that allows Home selection if you want Smus TV to open with the Home button. Manufacturer services and remote buttons can behave differently across devices.

## Install from Windows

1. Download and run `Smus-TV-Setup-0.7.1-r2-Windows-x64.exe` from the release page. On first run it extracts to your Windows user profile. It includes ADB and the APK and can run as a standard Windows user.
2. On the TV, open **Settings → About**. Press OK on **Build number** repeatedly (usually seven times) to enable Developer options. Enable the available debugging option. Menu names depend on your TV firmware.
3. Connect using a method your device supports.
   - **Wireless debugging with pairing.** On the TV, open **Wireless debugging → Pair with a code**. Enter the pairing address, pairing port, and six-digit code in the installer and click **Сопрячь** (Pair). Then enter the address and port shown on the main wireless debugging screen and click **Подключить** (Connect). Pairing and connection can use different ports.
   - **ADB over the network.** If your firmware has a network debugging option, enable it. Enter the IP address and port shown by the TV. Some older devices use port `5555`. Click **Подключить** (Connect) and approve the debugging prompt on the TV if it appears.
   - **USB.** If the TV supports USB debugging, connect a suitable cable, enable USB debugging, and approve the prompt on the TV. A port designed only for USB storage does not support ADB.
4. Click **Найти устройства** (Find devices), select your TV by model or address, and leave the Smus TV package selected.
5. Click **Установить выбранное** (Install selected), review the device and packages, then confirm. The installer checks compatibility and available storage. After installation, find Smus TV in the TV’s app list.

If you build the portable installer from source, place `adb.exe`, `AdbWinApi.dll`, and `AdbWinUsbApi.dll` in `app\tools`. The installer also uses `aapt.exe` and `libwinpthread-1.dll` from the same directory to read metadata when importing your own APK files. [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools) · [Android SDK Build-Tools](https://developer.android.com/tools/releases/build-tools)

### Vityaz 55LU1204

On the 55LU1204 with the TP.SK706S.PC822 board (CVTE, Android 11), the usual Developer options page may be unavailable. Owners of the LU1204/LU1207 series describe enabling ADB in the service menu. [4PDA device discussion in Russian](https://4pda.to/forum/index.php?showtopic=1021876&st=300)

1. On the original remote, press **Menu**, then press **1**, **1**, **4**, **7** in quick succession.
2. If the service menu opens, go to **Debug**. Set only **ADB Enable** to **On** and press Back to exit. If the menu or this switch is absent, check the instructions for your firmware version.
3. Connect the TV and PC to the same trusted local network. Find the TV’s current IP address in its network settings. In the installer, enter that address with port **5555**, for example `192.168.1.25:5555`.
4. Click **Подключить** (Connect). Approve the debugging prompt on the TV if it appears. The device may appear as **SMART TV**. Check its IP address and continue the standard Smus TV installation.

## Install the APK on the TV

1. Download `smus-tv.apk` from the release page and copy it to the TV, for example with a USB drive.
2. Open it in the TV’s file manager. If Android asks for permission, allow that file manager to install apps from its source. Continue installation and open Smus TV from the app list.
3. If your TV lets you choose the default home app in Android settings, you can select Smus TV there. Use the Windows installer when you want to manage Home selection or restore it from your PC.

You can also install the APK from a computer with ADB. Replace `SERIAL` with the identifier from `adb devices -l`.

```powershell
adb devices -l
adb -s SERIAL install -r .\smus-tv.apk
```

## Set or restore the Home screen

1. Connect the TV in the Windows installer and open **Домашний экран** (Home screen).
2. Click **Выбрать экран для кнопки «Домой»…** (Choose the screen for the Home button). Select **Smus TV** or the stock launcher and click **Назначить** (Set).
3. Test the Home button on the remote. If you plan to keep the new default, restart the TV and check the button once more.
4. If the stock launcher was disabled or removed for the current Android profile, reconnect the TV and click **Восстановить штатный экран…** (Restore stock Home) on the same PC. The installer uses the details saved on that PC. After restoration, check Home on the remote.

> **Keep ADB available until you have tested the result.** The **Отключить штатный экран…** (Disable stock Home) and **Удалить для профиля…** (Remove for this profile) actions can affect the voice assistant, shortcuts, and manufacturer features. They require compatible firmware and a verified recovery path. For a routine Home change, use the picker in step 2.

![Home screen controls in the Smus TV installer](../help/home.jpg)

## Set up Smus TV

- **Themes.** Open **Настройки → Оформление Smus TV** (Settings → Smus TV appearance) for all 33 themes and the default theme. Theme features and IDs are preserved. An element with missing artwork shows “Полная версия на https://t.me/soft_by_smusmunrik” (“Full version at …”). Use **Смена темы после перезагрузки** for rotation after a full restart, **Смена темы при выходе из сна** for each wake, and **Смена темы по расписанию** for scheduled changes at 00:00 in the TV’s time zone. Weekly rotation starts Monday and monthly rotation starts on the first day. If Home is hidden, the next change takes effect when you return to it. Overlapping triggers change the theme once.
- **Memory and storage.** **Защита при нехватке памяти** clears Smus TV’s own caches. When storage repeatedly runs low, Smus TV can suggest rarely used apps if you grant **Доступ к статистике приложений** (Usage access). Android asks you to confirm each removal. Airo and the Smus TV browser are excluded. You can disable automatic protection and still clear the cache manually.
- **Updates.** Download the 0.7.1 Preview APK or use the Windows installer from the same release. Install it over the current app. Android keeps data and settings when the package ID and signing key match. The **Настройки → Обновления** (Settings → Updates) page checks for stable releases as they become available.

## Troubleshoot

| Problem | What to check |
| --- | --- |
| Windows cannot see the TV | Wake the TV, enable debugging, and check the address and port shown by the TV. For wireless debugging, confirm the PC and TV share a local network. |
| `offline` or `unauthorized` | Unlock the TV, approve the debugging prompt, and reconnect. Enter the new address or port if either has changed. |
| Android reports low storage | Free the amount shown in the installer. Use the TV’s app settings to clear cache or remove apps you no longer use. |
| The installed app uses a different signature | Leave it installed and get a compatible APK from its author. Uninstalling the existing app erases its local data. |
| Home continues to open the original screen | Recheck the available Home apps in Android settings or the installer. If the firmware controls the button directly, you can open Smus TV from the app list. |
