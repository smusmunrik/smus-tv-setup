# Smus TV Setup

Установщик для Windows x64. Он подключается к Android TV по ADB, устанавливает и обновляет APK и помогает переносить приложения. На совместимых телевизорах он позволяет выбрать, какой экран открывается по кнопке «Домой», а также отдельно отключить, удалить для профиля Android или восстановить штатную оболочку.

Эта публикация содержит исходники Windows-установщика. Android SDK, APK и исходники оболочки Smus TV предоставляются отдельно. Установка обновлением сохраняет данные приложения при совпадающей Android-подписи.

## Сборка

Нужен .NET 10 SDK x64 для Windows.

```powershell
dotnet build .\TVInstaller.csproj -c Release
dotnet .\bin\Release\net10.0-windows\Smusmunrik-TV-Setup.dll --self-test-source
```

Переносимую сборку без APK и Android SDK можно сделать из того же checkout. Она содержит приложение и среду выполнения .NET x64.

```powershell
.\Build-Portable.ps1 -OutputDirectory .\bin\Smus-TV-Setup-Portable -WithoutPayload
.\bin\Smus-TV-Setup-Portable\Smusmunrik-TV-Setup.exe --self-test-source
```

Для подключения к телевизору скопируйте `adb.exe`, `AdbWinApi.dll` и `AdbWinUsbApi.dll` из [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools) в папку `tools` рядом с приложением. В переносимой сборке это `app\tools`. Для загрузки своих APK через интерфейс добавьте туда `aapt.exe` и `libwinpthread-1.dll` из [Android SDK Build-Tools](https://developer.android.com/tools/releases/build-tools).

Запустите установщик, выберите телевизор и нажмите «Добавить свои APK…». Для выбора лаунчера после установки Smus TV откройте **«Домашний экран» → «Выбрать экран для кнопки „Домой“…»**. Отдельные действия отключения и удаления штатного пакета требуют проверенной прошивки и показывают дополнительные предупреждения.

## Проверки

Windows 11 x64 и Starwind с Яндекс ТВ проверены. На Starwind кнопка «Домой» переключалась в обе стороны, открывала Smus TV после перезагрузки и открывала штатную оболочку после её возврата. Приёмка на Sber TV и Windows 10 x64 остаётся открытой.

## Лицензия

Исходники можно изучать, изменять, собирать и распространять для некоммерческих целей. Для коммерческого использования нужно предварительное письменное согласие правообладателя. [Полный текст лицензии](LICENSE.md)
