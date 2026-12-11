using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SmusTvSetup;

internal record Device(string Serial, string Description) { public override string ToString() => Description; }
internal record Apk(string Name, string FileName, string Package, int MinSdk, string Sha256, string? ExternalPath = null, ApkPart[]? BundleParts = null);
internal record SettingsFile(string Path, string Sha256);

internal static class SettingsPolicy
{
    internal static void Validate(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length == 0 || bytes.Length > 1_048_576) throw new InvalidDataException("Размер файла настроек должен быть не более 1 МиБ.");
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != "smus-cleantv-settings" ||
            !root.TryGetProperty("version", out var version) || !version.TryGetInt32(out var v) || v != 1 ||
            !root.TryGetProperty("shell", out var shell) || shell.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("web", out var web) || web.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Это не поддерживаемый файл настроек Чистого ТВ версии 1.");
    }
}

internal static class PackagePolicy
{
    private static readonly string LauncherSha256 = typeof(PackagePolicy).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(item => item.Key == "SmusTvApkSha256")?.Value
        ?? new string('0', 64);
    internal static readonly Apk Launcher = new("Smus TV 0.7.1 — домашний экран", "smus-tv.apk", "com.smus.cleantv", 26, LauncherSha256);
    // Our own Gecko browser: armeabi-v7a only, about 153 MiB installed.
    internal static readonly Apk Browser = new("Smus TV Browser (Gecko) — экспериментальный, около 153 МБ, не проверен на ТВ", "smus-tv-browser-gecko.apk", "com.smus.tvbrowser.gecko", 26,
        "40B8AFA485D28453813ED0F2E6D94C8C67E5CC51F43B07174DA9CDE2133B0ACF");
    internal static readonly Apk[] Catalog = {
        Launcher,
        Browser,
        new("Lampa 1.13.5 — официальный GitHub", "lampa.apk", "top.rootu.lampa", 16, "4D53F2038CB99DC7A05F346E943DD6EC7CEDD25E42B878CE383CB4E31D6C24C8"),
        new("Happ 4.9.0 — официальный GitHub, предварительная версия", "happ-4.9.0-beta.apk", "su.happ.proxyutility", 24, "47AAC2A2310553CA85EF390C2AE1674D79D9D70C215EF36A35CDF433F5B8323D"),
        new("TV Bro 2.1.6 — официальный GitHub", "tvbro-2.1.6.apk", "com.phlox.tvwebbrowser", 24, "D8634EDFE8D94B4FB9A52005D68A090A7F1E85B7F39C2CF01A25DC9DD60942B2"),
        new("LazyMedia Deluxe 3.473 — оригинальная версия, без PRO-активации", "lazymedia-3.473.apk", "com.lazycatsoftware.lmd", 17, "A91A6E1BDD84F9829CB56FBBD252EECF9B8DA16E512B3B0BBCE4A0D0DF0D15CE")
    };
    internal static bool HashMatches(string path, string expected)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file)).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }
    internal static string[] NativeAbis(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        return archive.Entries.Select(e => e.FullName.Split('/'))
            .Where(p => p.Length >= 3 && p[0] == "lib" && p[2].EndsWith(".so", StringComparison.Ordinal))
            .Select(p => p[1]).Distinct(StringComparer.Ordinal).ToArray();
    }
    internal static bool Compatible(int deviceSdk, IEnumerable<string> deviceAbis, int minSdk, IEnumerable<string> packageAbis)
    {
        var abis = packageAbis.ToArray();
        return deviceSdk >= minSdk && (abis.Length == 0 || abis.Intersect(deviceAbis, StringComparer.Ordinal).Any());
    }
    // Never plan to leave less than this, even on a small /data partition.
    internal const long ReserveBytes = 200L * 1024 * 1024;
    /** Total and available KiB on /data from `df -k /data`; null when the output cannot be read. */
    internal static (long TotalKb, long AvailableKb)? ParseDf(string output)
    {
        foreach (var line in output.Split('\n').Select(l => l.Trim()).Reverse())
        {
            var bits = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (bits.Length >= 6 && bits[^1] == "/data" && long.TryParse(bits[1], out var total) && long.TryParse(bits[3], out var kb) && kb >= 0 && total > 0) return (total, kb);
        }
        return null;
    }
    internal static long? ParseDfAvailableKb(string output) => ParseDf(output)?.AvailableKb;
    /** Uncompressed native libraries for the first device ABI the APK has: Android counts them in the install size. */
    internal static long NativeLibBytes(string path, IEnumerable<string> deviceAbis)
    {
        using var archive = ZipFile.OpenRead(path);
        foreach (var abi in deviceAbis)
        {
            var libs = archive.Entries.Where(e => e.FullName.StartsWith("lib/" + abi + "/", StringComparison.Ordinal) && e.FullName.EndsWith(".so", StringComparison.Ordinal)).ToArray();
            if (libs.Length > 0) return libs.Sum(e => e.Length);
        }
        return 0;
    }
    /**
     * Measured on an Android 9 TV: a 153 MiB APK with 131 MiB of libraries was refused with
     * 581 MiB free and accepted with about 680 MiB. Android counts APK + libraries and keeps
     * a cache reserve of about 10% of /data, so plan for that and never less than 200 MiB.
     */
    internal static long RequiredBytes(IEnumerable<long> installSizes, long dataTotalBytes) =>
        installSizes.Sum() + Math.Max(ReserveBytes, dataTotalBytes / 10);
    internal static bool IsEndpoint(string input) =>
        Regex.IsMatch(input.Trim(), @"^(?:(?:[0-9]{1,3}\.){3}[0-9]{1,3}|[A-Za-z0-9][A-Za-z0-9.-]{0,251}):[0-9]{1,5}$") &&
        int.TryParse(input.Trim().Split(':').Last(), out var port) && port is >= 1 and <= 65535;
    internal static (string Package, int MinSdk) ParseBadging(string badging)
    {
        var sdk = Regex.Match(badging, @"(?m)^sdkVersion:'([0-9]+)'");
        if (!sdk.Success || !int.TryParse(sdk.Groups[1].Value, out var min) || min < 1)
            throw new InvalidDataException("Не удалось определить имя пакета и минимальную версию Android. Возможно, это не обычный APK.");
        return (ParsePackage(badging), min);
    }
    internal static string ParsePackage(string badging)
    {
        var pkg = Regex.Match(badging, @"(?m)^package:\s+name='([A-Za-z0-9_.]+)'");
        if (!pkg.Success || !ExportCore.IsPackage(pkg.Groups[1].Value)) throw new InvalidDataException("Не удалось определить имя пакета APK.");
        return pkg.Groups[1].Value;
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--self-test")) return SelfTest(requireLauncher: true);
        if (args.Contains("--self-test-source")) return SelfTest(requireLauncher: false);
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
        return 0;
    }
    private static int SelfTest(bool requireLauncher)
    {
        try
        {
            foreach (var item in PackagePolicy.Catalog) {
                var path = Path.Combine(AppContext.BaseDirectory, "packages", item.FileName);
                if (!File.Exists(path))
                {
                    if (requireLauncher && item == PackagePolicy.Launcher) return 1;
                    continue;
                }
                if (!PackagePolicy.HashMatches(path, item.Sha256)) return 1;
                _ = PackagePolicy.NativeAbis(path);
            }
            if (!PackagePolicy.Compatible(28, new[] { "armeabi-v7a" }, 26, Array.Empty<string>())) return 2;
            if (PackagePolicy.Compatible(25, new[] { "armeabi-v7a" }, 26, Array.Empty<string>())) return 3;
            if (PackagePolicy.Compatible(28, new[] { "armeabi-v7a" }, 26, new[] { "arm64-v8a" })) return 4;
            if (PackagePolicy.ParseDfAvailableKb("Filesystem     1K-blocks    Used Available Use% Mounted on\n/dev/block/mmcblk0p32 3565432 2968120 597312  84% /data\n") != 597312) return 8;
            if (PackagePolicy.ParseDfAvailableKb("Filesystem Size Used Free Blksize\n/data 3.4G 2.7G 583M 4096\n") != null) return 9;
            if (PackagePolicy.RequiredBytes(new[] { 10L, 20L }, 1000) != 30 + PackagePolicy.ReserveBytes) return 11;
            // The measured refusal: 581 MiB free on a 3.4 GiB /data could not take the 153+131 MiB browser.
            if (PackagePolicy.RequiredBytes(new[] { (152L + 131) * 1048576 }, 3595408L * 1024) <= 581L * 1048576) return 12;
            if (!PackagePolicy.IsEndpoint("192.0.2.23:5555") || PackagePolicy.IsEndpoint("x:0") || PackagePolicy.IsEndpoint("; rm")) return 5;
            var parsed = PackagePolicy.ParseBadging("package: name='com.example.test' versionCode='1'\nsdkVersion:'26'\n");
            if (parsed.Package != "com.example.test" || parsed.MinSdk != 26) return 6;
            SettingsPolicy.Validate(Encoding.UTF8.GetBytes("{\"format\":\"smus-cleantv-settings\",\"version\":1,\"shell\":{},\"groups\":{},\"web\":{}}"));
            try { SettingsPolicy.Validate(Encoding.UTF8.GetBytes("{\"format\":\"other\"}")); return 7; } catch (InvalidDataException) { }
            ExportTests.Run().GetAwaiter().GetResult();
            LauncherTests.Run().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 10; }
    }
}

internal sealed partial class MainForm : Form
{
    private readonly ComboBox devices = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox endpoint = new() { Dock = DockStyle.Fill, PlaceholderText = "IP телевизора:порт, например 192.168.1.25:5555" };
    private readonly TextBox pairEndpoint = new() { Dock = DockStyle.Fill, PlaceholderText = "IP:порт сопряжения" };
    private readonly TextBox pairCode = new() { Dock = DockStyle.Fill, PlaceholderText = "Код сопряжения с экрана ТВ" };
    private readonly CheckedListBox packages = new() { Dock = DockStyle.Fill, CheckOnClick = true, Height = 125 };
    private readonly TextBox log = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Minimum = 0, Maximum = 1 };
    private readonly Button refresh = new() { Text = "Найти устройства", AutoSize = true };
    private readonly Button connect = new() { Text = "Подключить", AutoSize = true };
    private readonly Button pair = new() { Text = "Сопрячь", AutoSize = true };
    private readonly Button install = new() { Text = "Установить выбранное", AutoSize = true };
    private readonly Button addApks = new() { Text = "Добавить свои APK…", AutoSize = true };
    private readonly Button exportApps = new() { Text = "Скопировать приложения с ТВ…", AutoSize = true };
    private readonly Button openBundle = new() { Text = "Открыть набор APK…", AutoSize = true };
    private readonly Button chooseSettings = new() { Text = "Файл настроек…", AutoSize = true };
    private readonly Button clearSettings = new() { Text = "Убрать файл", AutoSize = true };
    private readonly Label selectedSettings = new() { Text = "Не выбран", AutoSize = true, Anchor = AnchorStyles.Left };
    private SettingsFile? settingsFile;
    private readonly List<Apk> availablePackages = PackagePolicy.Catalog
        .Where(apk => File.Exists(Path.Combine(AppContext.BaseDirectory, "packages", apk.FileName)))
        .ToList();
    private readonly List<Control> actions;
    private readonly string adb = Path.Combine(AppContext.BaseDirectory, "tools", "adb.exe");
    private readonly string aapt = Path.Combine(AppContext.BaseDirectory, "tools", "aapt.exe");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathName(string path, StringBuilder shortPath, uint length);

    public MainForm()
    {
        Text = "Smus TV — установка на телевизор"; Width = 930; Height = 800; MinimumSize = new(760, 620);
        Font = new Font("Segoe UI", 10); StartPosition = FormStartPosition.CenterScreen;
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var setup = new TabPage("Установка Android TV"); var guide = new TabPage("Инструкции по ОС");
        tabs.TabPages.Add(setup); tabs.TabPages.Add(guide); Controls.Add(tabs);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 13 };
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.Percent, 100));
        setup.Controls.Add(layout);
        layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(850, 0), Text = "1. Подготовьте Android TV по инструкции. 2. Найдите и выберите именно свой ТВ. 3. Отметьте приложения и нажмите «Установить выбранное»." }, 0, 0);
        layout.Controls.Add(Row(refresh, devices), 0, 1);
        layout.Controls.Add(new Label { AutoSize = true, Text = "Подключение по сети (если поддерживается прошивкой):" }, 0, 2);
        layout.Controls.Add(Row(endpoint, connect), 0, 3);
        layout.Controls.Add(new Label { AutoSize = true, Text = "Android 11+: сначала сопряжение по коду; затем подключение к порту отладки." }, 0, 4);
        layout.Controls.Add(Row(pairEndpoint, pairCode, pair), 0, 5);
        layout.Controls.Add(Row(new Label { AutoSize = true, Text = "Выберите пакеты:" }, addApks, exportApps, openBundle), 0, 6);
        foreach (var item in availablePackages) packages.Items.Add(item.Name, item == PackagePolicy.Launcher);
        layout.Controls.Add(packages, 0, 7);
        layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(850, 0), Text = availablePackages.Contains(PackagePolicy.Launcher)
            ? "Smus TV отмечен для установки или обновления. Перед установкой программа проверит свободное место на ТВ."
            : "Выберите доступный пакет или добавьте свой APK. Перед установкой программа проверит свободное место на ТВ." }, 0, 8);
        layout.Controls.Add(Row(chooseSettings, selectedSettings, clearSettings), 0, 9);
        layout.Controls.Add(Row(install, progress), 0, 10);
        layout.Controls.Add(new Label { AutoSize = true, Text = "Ход работы:" }, 0, 11); layout.Controls.Add(log, 0, 12);
        actions = new() { refresh, connect, pair, install, addApks, exportApps, openBundle, chooseSettings, clearSettings };
        refresh.Click += async (_, _) => await RunAction(() => RefreshDevices());
        connect.Click += async (_, _) => await RunAction(async () =>
        {
            var address = endpoint.Text.Trim();
            if (!PackagePolicy.IsEndpoint(address)) throw new InvalidOperationException("Укажите IP или имя и порт, например 192.168.1.25:5555.");
            Write(await Adb("connect", address));
            await RefreshDevices(address);
        });
        pair.Click += async (_, _) => await RunAction(async () => { if (!PackagePolicy.IsEndpoint(pairEndpoint.Text) || !Regex.IsMatch(pairCode.Text.Trim(), @"^\d{6}$")) throw new InvalidOperationException("Укажите адрес:порт сопряжения и шестизначный код с ТВ."); Write(await Adb("pair", pairEndpoint.Text.Trim(), pairCode.Text.Trim())); pairCode.Clear(); });
        install.Click += async (_, _) => await RunAction(InstallSelected);
        addApks.Click += async (_, _) => await RunAction(AddLocalApks);
        exportApps.Click += async (_, _) => await RunAction(ExportSelectedApps);
        openBundle.Click += async (_, _) => await RunAction(AddLocalBundles);
        chooseSettings.Click += (_, _) => ChooseSettings();
        clearSettings.Click += (_, _) => { settingsFile = null; selectedSettings.Text = "Не выбран"; };
        var guideLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 2 };
        guideLayout.RowStyles.Add(new(SizeType.AutoSize));
        guideLayout.RowStyles.Add(new(SizeType.Percent, 100));
        var illustratedHelp = new Button { Text = "Открыть справку с иллюстрациями", AutoSize = true };
        illustratedHelp.Click += (_, _) =>
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "help", "index.html");
                if (!File.Exists(path)) throw new FileNotFoundException("Справка отсутствует. Распакуйте комплект целиком.");
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "Справка Smus TV", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };
        guideLayout.Controls.Add(illustratedHelp, 0, 0);
        guideLayout.Controls.Add(new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Text = Guides.Text }, 0, 1);
        guide.Controls.Add(guideLayout);
        tabs.TabPages.Insert(1, BuildLauncherTab());
        Shown += (_, _) =>
        {
            Write("Программа не устанавливает приложения и не копирует файлы до вашего выбора и подтверждения.");
            if (!File.Exists(adb)) Write("Добавьте adb.exe и его библиотеки из Android SDK Platform-Tools в папку tools рядом с приложением.");
            if (availablePackages.Count == 0) Write("Готовых пакетов нет. Добавьте свой APK или откройте сохранённый набор.");
        };
    }
    private static Control Row(params Control[] controls)
    {
        var row = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = controls.Length, Margin = new Padding(0, 4, 0, 4) };
        foreach (var c in controls) { row.ColumnStyles.Add(new(c is TextBox || c is ComboBox || c is ProgressBar ? SizeType.Percent : SizeType.AutoSize, c is TextBox || c is ComboBox || c is ProgressBar ? 100 : 0)); row.Controls.Add(c); }
        return row;
    }
    private void Write(string text) => log.AppendText(text.Trim() + Environment.NewLine);
    private async Task RunAction(Func<Task> action)
    {
        foreach (var a in actions) a.Enabled = false;
        try { await action(); } catch (Exception e) { Write("Ошибка: " + e.Message); }
        finally { foreach (var a in actions) a.Enabled = true; }
    }
    private Task<string> Adb(params string[] args) => RunTool(adb, args);
    private async Task<string> RunTool(string executable, params string[] args)
    {
        if (!File.Exists(executable)) throw new FileNotFoundException("Не найден инструмент в папке tools: " + Path.GetFileName(executable));
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить инструмент.");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try { await process.WaitForExitAsync(timeout.Token); } catch (OperationCanceledException) { try { process.Kill(); } catch { } throw new TimeoutException("ADB не ответил. Проверьте подключение; сервер ADB не останавливался."); }
        var text = (await stdout + Environment.NewLine + await stderr).Trim();
        if (process.ExitCode != 0) throw new InvalidOperationException(text.Length == 0 ? "ADB завершился с ошибкой." : text);
        return text;
    }
    private string InspectPath(string path)
    {
        if (path.All(c => c <= 127)) return path;
        var shortPath = new StringBuilder(32768);
        var length = GetShortPathName(path, shortPath, (uint)shortPath.Capacity);
        if (length == 0 || length >= shortPath.Capacity || shortPath.ToString().Any(c => c > 127))
            throw new InvalidOperationException("Инструмент чтения APK не поддерживает этот путь. Скопируйте файлы в папку с латинскими именами и повторите.");
        return shortPath.ToString();
    }
    private Task<string> ReadBadging(string path) => RunTool(aapt, "dump", "badging", InspectPath(path));
    private async Task AddLocalApks()
    {
        using var dialog = new OpenFileDialog { Title = "Выберите локальные APK", Filter = "Android APK (*.apk)|*.apk", Multiselect = true, CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        foreach (var path in dialog.FileNames)
        {
            try {
                var parsed = PackagePolicy.ParseBadging(await ReadBadging(path));
                if (ExportCore.Forbidden(parsed.Package)) throw new InvalidDataException("Это приложение исключено пользователем из переноса.");
                var abis = PackagePolicy.NativeAbis(path);
                string hash;
                using (var file = File.OpenRead(path)) hash = Convert.ToHexString(SHA256.HashData(file));
                var detail = $"Файл: {Path.GetFileName(path)}\nПакет: {parsed.Package}\nМинимальный Android API: {parsed.MinSdk}\nАрхитектуры: {(abis.Length == 0 ? "универсальный / без native-библиотек" : string.Join(", ", abis))}\nSHA-256: {hash}\n\nИсточник и издатель этого файла автоматически не подтверждены. Цифровую подпись проверит Android при установке. Добавляйте только APK, происхождению которого доверяете. Добавить в список?";
                if (MessageBox.Show(this, detail, "Проверка локального APK", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) continue;
                var apk = new Apk($"{Path.GetFileName(path)} — {parsed.Package} (локальный источник)", Path.GetFileName(path), parsed.Package, parsed.MinSdk, hash, path);
                availablePackages.Add(apk); packages.Items.Add(apk.Name, false);
                Write($"Добавлен локальный APK: {apk.Package}; API {apk.MinSdk}; SHA-256 {apk.Sha256}.");
            } catch (Exception e) { Write($"Не добавлен {Path.GetFileName(path)}: {e.Message}"); }
        }
    }
    private async Task ExportSelectedApps()
    {
        if (devices.SelectedItem is not Device source) throw new InvalidOperationException("Выберите исходный ТВ в списке устройств.");
        Write("Запрашиваю список пользовательских приложений исходного ТВ…");
        var appIds = await ExportCore.UserPackages(Adb, source.Serial);
        if (appIds.Length == 0) { Write("На исходном ТВ не найдено доступных пользовательских приложений."); return; }
        using var pick = new SourceAppsDialog(source.Description, appIds);
        if (pick.ShowDialog(this) != DialogResult.OK || pick.Selected.Length == 0) { Write("Копирование отменено."); return; }
        using var folder = new FolderBrowserDialog { Description = "Выберите папку на ПК для выбранных приложений", UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (folder.ShowDialog(this) != DialogResult.OK) { Write("Копирование отменено."); return; }
        Write("Будут скопированы только отмеченные APK. Данные, настройки и аккаунты приложений не копируются.");
        foreach (var id in pick.Selected) {
            try {
                var manifestPath = await ExportCore.ExportOne(Adb, ReadBadging, source.Serial, id, folder.SelectedPath);
                var loaded = await ExportCore.LoadBundle(manifestPath, ReadBadging);
                var entry = new Apk($"{id} — с исходного ТВ ({loaded.Parts.Length} APK)", "base.apk", id, loaded.Info.MinSdk, loaded.Parts[0].Sha256, null, loaded.Parts);
                availablePackages.Add(entry); packages.Items.Add(entry.Name, false);
                Write($"Скопировано {id}: {loaded.Parts.Length} APK. Набор: {manifestPath}");
            } catch (Exception e) { Write($"Не удалось скопировать {id}: {e.Message}. Следующие выбранные приложения продолжают обрабатываться."); }
        }
        Write("Выберите новое устройство и отметьте сохранённые наборы для установки. Для переноса на другой ПК скопируйте созданные папки целиком.");
    }
    private async Task AddLocalBundles()
    {
        using var dialog = new OpenFileDialog { Title = "Выберите файлы manifest.json из сохранённых наборов", Filter = "Набор APK (manifest.json)|manifest.json", Multiselect = true, CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        foreach (var path in dialog.FileNames) {
            try {
                var loaded = await ExportCore.LoadBundle(path, ReadBadging);
                var abis = loaded.Parts.SelectMany(p => PackagePolicy.NativeAbis(p.Path)).Distinct(StringComparer.Ordinal).ToArray();
                var description = $"Пакет: {loaded.Info.Package}\nМинимальный Android API: {loaded.Info.MinSdk}\nАрхитектуры: {(abis.Length == 0 ? "универсальный / без native-библиотек" : string.Join(", ", abis))}\nФайлов APK: {loaded.Parts.Length}\n\n{string.Join("\n", loaded.Parts.Select(p => Path.GetFileName(p.Path) + ": " + p.Sha256))}\n\nКонтрольные суммы совпадают. Издатель и исходный ТВ автоматически не подтверждены; доверяйте только собственному проверенному набору. Добавить?";
                if (MessageBox.Show(this, description, "Проверка набора APK", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) continue;
                var entry = new Apk($"{loaded.Info.Package} — сохранённый набор ({loaded.Parts.Length} APK)", "base.apk", loaded.Info.Package, loaded.Info.MinSdk, loaded.Parts[0].Sha256, null, loaded.Parts);
                availablePackages.Add(entry); packages.Items.Add(entry.Name, false); Write("Набор добавлен: " + loaded.Info.Package);
            } catch (Exception e) { Write("Набор не добавлен: " + e.Message); }
        }
    }
    private static string Mib(long bytes) => $"{bytes / 1048576.0:0} МБ";
    private static ApkPart[] Parts(Apk apk) => apk.BundleParts ?? new[] { new ApkPart(apk.ExternalPath ?? Path.Combine(AppContext.BaseDirectory, "packages", apk.FileName), apk.Sha256) };
    private void ChooseSettings()
    {
        using var dialog = new OpenFileDialog { Title = "Выберите экспорт настроек Чистого ТВ", Filter = "Файл настроек JSON (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try {
            using var file = new FileStream(dialog.FileName, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length == 0 || file.Length > 1_048_576) throw new InvalidDataException("Размер файла настроек должен быть не более 1 МиБ.");
            using var data = new MemoryStream(); file.CopyTo(data); var bytes = data.ToArray();
            SettingsPolicy.Validate(bytes);
            settingsFile = new SettingsFile(dialog.FileName, Convert.ToHexString(SHA256.HashData(bytes)));
            selectedSettings.Text = Path.GetFileName(dialog.FileName);
            Write("Файл настроек выбран. После установки оболочка на ТВ попросит подтвердить перенос.");
        } catch (Exception e) { Write("Файл настроек не выбран: " + e.Message); }
    }
    private async Task RefreshDevices(string? requestedDevice = null)
    {
        var selected = requestedDevice ?? (devices.SelectedItem as Device)?.Serial;
        var output = await Adb("devices", "-l"); devices.Items.Clear();
        foreach (var line in output.Split('\n').Skip(1))
        {
            var bits = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (bits.Length >= 2 && bits[1] == "device") devices.Items.Add(new Device(bits[0], line.Trim()));
        }
        if (selected != null)
        {
            var exact = devices.Items.Cast<Device>().FirstOrDefault(device => device.Serial.Equals(selected, StringComparison.OrdinalIgnoreCase));
            if (exact != null) devices.SelectedItem = exact;
        }
        Write(output); Write("Проверьте выбранный телевизор. При offline или unauthorized подтвердите отладку на экране ТВ.");
    }
    private async Task InstallSelected()
    {
        if (devices.SelectedItem is not Device device) throw new InvalidOperationException("Выберите устройство из списка.");
        var selected = availablePackages.Where((_, index) => packages.GetItemChecked(index)).ToArray();
        if (selected.Length == 0 && settingsFile == null) throw new InvalidOperationException("Выберите приложение или файл настроек.");
        if (selected.GroupBy(a => a.Package, StringComparer.Ordinal).Any(g => g.Count() > 1)) throw new InvalidOperationException("Выбрано несколько версий одного приложения; оставьте одну.");
        var sdkText = await Adb("-s", device.Serial, "shell", "getprop", "ro.build.version.sdk");
        if (!int.TryParse(sdkText.Trim(), out var sdk)) throw new InvalidOperationException("Не удалось определить Android API ТВ.");
        var abiText = await Adb("-s", device.Serial, "shell", "getprop", "ro.product.cpu.abilist");
        if (string.IsNullOrWhiteSpace(abiText)) abiText = await Adb("-s", device.Serial, "shell", "getprop", "ro.product.cpu.abi");
        var deviceAbis = abiText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var apk in selected) {
            if (ExportCore.Forbidden(apk.Package)) throw new InvalidOperationException($"{apk.Name}: приложение исключено пользователем.");
            var parts = Parts(apk);
            if (parts.Any(p => !File.Exists(p.Path) || !PackagePolicy.HashMatches(p.Path, p.Sha256))) throw new InvalidOperationException($"{apk.Name}: APK отсутствует или SHA-256 отличается от сохранённой суммы. Установка отменена.");
            var packageAbis = parts.SelectMany(p => PackagePolicy.NativeAbis(p.Path)).Distinct(StringComparer.Ordinal).ToArray();
            if (!PackagePolicy.Compatible(sdk, deviceAbis, apk.MinSdk, packageAbis)) throw new InvalidOperationException($"{apk.Name}: версия Android или архитектура несовместима. Установка отменена.");
        }
        string spaceLine = "";
        if (selected.Length > 0) {
            var df = PackagePolicy.ParseDf(await Adb("-s", device.Serial, "shell", "df", "-k", "/data"));
            var installSizes = selected.SelectMany(Parts).Select(p => new FileInfo(p.Path).Length + PackagePolicy.NativeLibBytes(p.Path, deviceAbis)).ToArray();
            var neededBytes = PackagePolicy.RequiredBytes(installSizes, (df?.TotalKb ?? 0) * 1024);
            var freeKb = df?.AvailableKb;
            if (freeKb == null) {
                if (MessageBox.Show(this, "Не удалось узнать свободное место на ТВ. Android сам откажет в установке при нехватке места, но часть пакетов может успеть установиться. Продолжить?", "Свободное место", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) { Write("Установка отменена."); return; }
                spaceLine = "\nСвободное место: неизвестно";
            } else {
                var freeBytes = freeKb.Value * 1024;
                if (freeBytes < neededBytes)
                    throw new InvalidOperationException($"На ТВ свободно {Mib(freeBytes)}, а для выбранных APK с запасом для системы нужно {Mib(neededBytes)}. Освободите {Mib(neededBytes - freeBytes)} или выберите меньше приложений. Программа сама ничего не удаляет.");
                spaceLine = $"\nСвободно на ТВ: {Mib(freeBytes)}, нужно с запасом: {Mib(neededBytes)}";
            }
        }
        if (settingsFile != null && !selected.Any(a => a.Package == "com.smus.cleantv")) {
            var existing = await Adb("-s", device.Serial, "shell", "pm", "path", "com.smus.cleantv");
            if (!existing.Contains("package:", StringComparison.Ordinal)) throw new InvalidOperationException("Для импорта настроек установите оболочку на выбранный ТВ.");
        }
        var settingsMessage = settingsFile == null ? "" : $"\nФайл настроек {Path.GetFileName(settingsFile.Path)} может содержать личные настройки и адреса сайтов. Он будет передан в личную папку оболочки; оболочка откроется, сразу удалит файл и попросит подтвердить перенос на экране ТВ.";
        var prompt = $"Устройство: {device.Description}\nAndroid API: {sdk}\nАрхитектура: {abiText}{spaceLine}\n\nБудут установлены:\n{(selected.Length == 0 ? "нет" : string.Join("\n", selected.Select(a => a.Name)))}{settingsMessage}\n\nПри обновлении сохраняются данные приложений. Android отклонит несовместимую подпись. Продолжить?";
        if (MessageBox.Show(this, prompt, "Проверка перед установкой", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) { Write("Установка отменена."); return; }
        progress.Maximum = selected.Length + (settingsFile == null ? 0 : 1); progress.Value = 0; Write("SHA-256, версия Android и архитектура проверены. Выполняю выбранные действия…");
        foreach (var apk in selected) {
            Write("Установка: " + apk.Name);
            var lockedParts = new List<FileStream>();
            try {
                var parts = Parts(apk);
                foreach (var part in parts) {
                    var locked = new FileStream(part.Path, FileMode.Open, FileAccess.Read, FileShare.Read); lockedParts.Add(locked);
                    if (!Convert.ToHexString(SHA256.HashData(locked)).Equals(part.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Файл изменился после проверки; установка отменена.");
                }
                var output = await Adb(ExportCore.InstallArgs(device.Serial, parts.Select(p => p.Path).ToArray()));
                if (!output.Contains("Success", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(output);
                progress.Value++; Write("Установлено: " + apk.Name);
            } catch (Exception e) { throw new InvalidOperationException($"Не удалось установить {apk.Name}. Ранее установленные пакеты сохранены; следующие не ставились. {e.Message}", e); }
            finally { foreach (var stream in lockedParts) stream.Dispose(); }
        }
        if (settingsFile != null) {
            using var locked = new FileStream(settingsFile.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Convert.ToHexString(SHA256.HashData(locked)).Equals(settingsFile.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Файл настроек изменился после выбора; копирование отменено.");
            // The shell picks the file up on its next start, deletes it and asks the user.
            const string dir = "/sdcard/Android/data/com.smus.cleantv/files/import";
            const string target = dir + "/settings-import.json";
            string? permissionError = null;
            try
            {
                await Adb("-s", device.Serial, "shell", "mkdir", "-p", dir);
                await Adb("-s", device.Serial, "push", settingsFile.Path, target);
            }
            catch (InvalidOperationException error) when (
                error.Message.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ||
                error.Message.Contains("Operation not permitted", StringComparison.OrdinalIgnoreCase))
            {
                permissionError = error.Message;
            }
            if (permissionError == null)
            {
                var launch = await Adb("-s", device.Serial, "shell", "am", "start", "-W", "--activity-clear-top", "-n", LauncherControl.SmusHome);
                progress.Value++;
                Write(launch.Split('\n', StringSplitOptions.TrimEntries).Contains("Status: ok")
                    ? "Настройки переданы оболочке. На экране ТВ подтвердите «Перенести настройки с компьютера?». Если окно не появилось, откройте оболочку вручную."
                    : "Файл передан. Откройте Smus TV на телевизоре, чтобы подтвердить импорт.");
            } else {
                if (MessageBox.Show(this, "Прошивка ограничивает доступ к папке оболочки. Скопировать файл в общую папку Download для ручного импорта?",
                    "Передача настроек", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    Write("Файл настроек не перенесён. Установленные APK сохранены.");
                    return;
                }
                await Adb("-s", device.Serial, "shell", "mkdir", "-p", "/sdcard/Download");
                var fallback = "/sdcard/Download/smus-settings-" + Guid.NewGuid().ToString("N") + ".json";
                await Adb("-s", device.Serial, "push", settingsFile.Path, fallback);
                progress.Value++; Write("Файл скопирован в " + fallback + ". Откройте «Настройки оболочки → Перенести настройки оболочки», выберите файл, затем удалите его из Download.");
            }
        }
        Write("Android подтвердил установку. Для замены штатной оболочки откройте вкладку «Домашний экран».");
    }
}

internal sealed class SourceAppsDialog : Form
{
    private sealed record Item(string Package, string Label) { public override string ToString() => Label + "  (" + Package + ")"; }
    private readonly CheckedListBox list = new() { Dock = DockStyle.Fill, CheckOnClick = true, HorizontalScrollbar = true };
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase) {
        ["com.smus.cleantv"] = "Чистый ТВ", ["top.rootu.lampa"] = "Lampa", ["su.happ.proxyutility"] = "Happ",
        ["com.phlox.tvwebbrowser"] = "TV Bro", ["com.lazycatsoftware.lmd"] = "LazyMedia Deluxe",
        ["io.github.virresh.matvt"] = "Виртуальная мышь MATVT", ["org.chromium.chrome"] = "Chromium",
        ["mobi.zona"] = "Zona", ["ru.rutube.app"] = "RUTUBE", ["com.vk.tv"] = "VK Видео",
        ["gpm.tnt_premier"] = "Premier", ["com.psiphon3"] = "Psiphon", ["io.github.romanvht.byedpi"] = "ByeDPI"
    };
    public string[] Selected => list.CheckedItems.Cast<Item>().Select(i => i.Package).ToArray();
    public SourceAppsDialog(string source, IEnumerable<string> ids)
    {
        Text = "Приложения исходного ТВ"; Width = 760; Height = 600; MinimumSize = new(550, 400); StartPosition = FormStartPosition.CenterParent;
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        panel.RowStyles.Add(new(SizeType.AutoSize)); panel.RowStyles.Add(new(SizeType.Percent, 100)); panel.RowStyles.Add(new(SizeType.AutoSize)); Controls.Add(panel);
        panel.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(700, 0), Text = "Исходное устройство: " + source + "\nОтметьте только свои приложения. Системные и исключённые пользователем приложения скрыты. Скопируются только APK, без данных, аккаунтов и подписок. Защищённые или недоступные пакеты могут не извлечься." }, 0, 0);
        foreach (var id in ids) list.Items.Add(new Item(id, Known.TryGetValue(id, out var label) ? label : id), false);
        panel.Controls.Add(list, 0, 1);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { AutoSize = true, Text = "Отмена", DialogResult = DialogResult.Cancel };
        var save = new Button { AutoSize = true, Text = "Скопировать выбранные", DialogResult = DialogResult.OK };
        buttons.Controls.Add(cancel); buttons.Controls.Add(save); panel.Controls.Add(buttons, 0, 2); AcceptButton = save; CancelButton = cancel;
    }
}

internal static class Guides
{
    internal const string Text = """
КОРОТКО: КУДА МОЖНО ПОСТАВИТЬ НАШУ ПРОГРАММУ
МОЖНО — телевизоры и приставки на Android: Android TV, Google TV, Яндекс ТВ (YaOS), Салют ТВ (Сбер), Xiaomi / Mi TV, Haier, Hyundai, TCL и другие Android-модели, Amazon Fire TV.
НЕЛЬЗЯ — Samsung (Tizen), LG (webOS), Hisense и Toshiba (VIDAA), Philips Saphi, Roku, Apple TV, Huawei на HarmonyOS NEXT. На этих телевизорах Android-приложения не работают вообще, никакой настройкой это не обойти.
ЧТО ДЕЛАТЬ, ЕСЛИ НЕЛЬЗЯ — купите любую Android TV-приставку (например, Xiaomi Mi Box, Яндекс Модуль, Google TV Streamer), подключите её к телевизору по HDMI и ставьте программу на приставку.

Как узнать систему телевизора: Настройки → «Об устройстве» (или «Информация», «О телевизоре»). Если там есть «Версия Android» — телевизор подходит.

ЧТО НУЖНО НА КОМПЬЮТЕРЕ
Для связи с ТВ нужен ADB. Если программа сообщает, что он отсутствует, добавьте Android SDK Platform-Tools в папку tools рядом с приложением. Для чтения метаданных собственного APK нужен aapt из Android SDK Build-Tools.
Дополнительно понадобится только при подключении ТВ кабелем USB: драйвер Google USB Driver — https://developer.android.com/studio/run/win-usb
Компьютер и телевизор должны быть в одной домашней сети (один роутер). В кафе, гостинице и других общих сетях установку не делайте.

ВИТЯЗЬ 55LU1204 (TP.SK706S.PC822, CVTE, ANDROID 11)
Если в обычных настройках нет раздела «Для разработчиков», для прошивок серии LU1204/LU1207 владельцы описывают включение ADB через сервисное меню.
1. На штатном пульте нажмите Menu, затем без пауз 1, 1, 4, 7.
2. Если открылось сервисное меню с разделом Debug, установите только ADB Enable в On и выйдите кнопкой «Назад». Если такого меню или пункта нет, уточните инструкцию для своей версии прошивки.
3. Подключите ПК и ТВ к одной доверенной локальной сети. Посмотрите текущий IP-адрес в настройках сети телевизора.
4. На вкладке «Установка Android TV» введите адрес ТВ с портом 5555, например 192.168.1.25:5555, и нажмите «Подключить». Если ТВ запросит разрешение на отладку, подтвердите его на экране.
5. Нажмите «Найти устройства». Телевизор может отображаться как SMART TV. Сверьте адрес, выберите его, оставьте Smus TV отмеченным и нажмите «Установить выбранное».

ШАГ 1. ВКЛЮЧИТЕ НА ТЕЛЕВИЗОРЕ РЕЖИМ РАЗРАБОТЧИКА
1. Откройте Настройки → «Об устройстве» (на Яндекс ТВ: Настройки → Устройство → Об устройстве).
2. Найдите строку «Сборка» (или «Номер сборки») и нажмите на неё ОК 7 раз подряд. Появится надпись «Вы стали разработчиком».
3. Вернитесь в Настройки — появился пункт «Для разработчиков».
Если строки «Сборка» нет, поищите её в разделе «Система» или «Информация о ПО». У некоторых производителей режим разработчика закрыт — тогда поможет только приставка.

ШАГ 2. РАЗРЕШИТЕ ОТЛАДКУ
1. Откройте «Для разработчиков».
2. Включите «Отладка по USB» (называется так, даже если кабель не нужен).
3. Если есть пункт «Отладка по сети» или «ADB по сети» — включите и его.
4. Android 11 и новее: включите «Беспроводная отладка» → «Подключить с кодом». На экране появятся адрес (например 192.168.1.25:37123) и 6 цифр. Впишите их в программе в строку «Android 11+» и нажмите «Сопрячь». Потом впишите адрес из строки «IP-адрес и порт» в поле подключения и нажмите «Подключить».

ШАГ 3. ПОДКЛЮЧИТЕ ТЕЛЕВИЗОР В ПРОГРАММЕ
1. Узнайте адрес ТВ: Настройки → Сеть → ваше подключение → «IP-адрес» (например 192.168.1.25).
2. Впишите в программе адрес и порт 5555, например 192.168.1.25:5555, и нажмите «Подключить».
3. На телевизоре появится вопрос «Разрешить отладку?». Отметьте «Всегда разрешать с этого компьютера» и нажмите «Разрешить».
4. Нажмите «Найти устройства» и выберите в списке именно свой телевизор (телефон, если он подключён, тоже может появиться — его не выбирайте).
Если написано offline или unauthorized — посмотрите на экран ТВ и подтвердите разрешение, затем снова нажмите «Найти устройства».

ШАГ 4. УСТАНОВКА
1. В комплекте отмечен «Smus TV 0.7.1». При необходимости добавьте другие APK из доверенного источника.
2. При желании выберите «Файл настроек…», чтобы перенести оформление и группы с другого телевизора.
3. Нажмите «Установить выбранное». Программа сама проверит, хватит ли места, совместима ли версия Android и не подменены ли файлы, и покажет итог — подтвердите.
4. Если места не хватает, программа скажет, сколько освободить. Сама она ничего не удаляет. Освободить место можно так: Настройки → Приложения → удалите ненужное или нажмите «Очистить кэш» у больших приложений.
5. Если пришёл файл настроек, на экране ТВ появится вопрос «Перенести настройки с компьютера?» — нажмите «Перенести».
6. Для замены штатного экрана откройте вкладку «Домашний экран». Если прошивка предлагает выбор по кнопке «Домой», можно также выбрать Smus TV вручную.

ДОМАШНИЙ ЭКРАН И ВОССТАНОВЛЕНИЕ
• Для смены назначения нажмите «Выбрать экран для кнопки “Домой”…», отметьте Smus TV или штатную оболочку и нажмите «Назначить». Обе оболочки останутся включены. Если штатный экран отключён или удалён, сначала восстановите его.
• «Отключить штатный экран» отключает штатный пакет для текущего пользователя Android. «Удалить для профиля» требует заводского системного APK и проверки команды возврата на выбранном ТВ. Оба режима могут затронуть голос, ярлыки и функции производителя.
• Программа покажет выбранное устройство и действие, сохранит запись на компьютере и откроет настройки ТВ. Нажмите «Домой» на пульте. Подтвердите действие, когда увидите Smus TV.
• Проверьте «Домой» после перезагрузки. Чтобы вернуть заводской домашний экран, оставьте ADB доступным и выберите «Восстановить штатный экран…» на этом же ПК. Если связь прервалась, восстановите подключение и запустите восстановление снова.

ОСОБЕННОСТИ РАЗНЫХ ТЕЛЕВИЗОРОВ
Яндекс ТВ (YaOS): всё как выше. Своя оболочка Яндекса остаётся, вернуться к ней можно из нашей оболочки.
Салют ТВ (Сбер), Xiaomi / Mi TV (PatchWall), TCL, Haier, Hyundai и другие на Android: шаги те же, названия пунктов меню могут немного отличаться.
Amazon Fire TV: Настройки → My Fire TV → «About» → 7 раз нажмите на название устройства → появится «Developer options» → включите «ADB debugging» и «Apps from Unknown Sources». Справка Amazon: https://developer.amazon.com/docs/fire-tv/connecting-adb-to-device.html
Старые Android-телевизоры (Android 8–10) без пункта «Отладка по сети»: подключите ТВ к компьютеру кабелем USB (нужен кабель USB A–A или переходник, поддерживается не всеми моделями) и установите Google USB Driver по ссылке выше.

Samsung (Tizen) — НЕЛЬЗЯ. Режим разработчика Samsung позволяет ставить только приложения для Tizen, Android-программы он не запускает. Используйте Android-приставку.
LG (webOS) — НЕЛЬЗЯ. Режим разработчика LG (приложение Developer Mode) работает только с приложениями webOS. Используйте Android-приставку.
Hisense, Toshiba и другие на VIDAA — НЕЛЬЗЯ. Установки Android-приложений в VIDAA нет. Используйте Android-приставку. Онлайн-кинотеатр Lampa (не нашу оболочку) на VIDAA, Tizen и webOS можно открыть через бесплатное приложение Media Station X из магазина телевизора: https://msx.benzac.de/info/
Philips Saphi, Roku, Apple TV, Huawei HarmonyOS NEXT — НЕЛЬЗЯ, только через Android-приставку.

ЧТО НЕ ПЕРЕНОСИТСЯ
Программа ставит приложения и переносит оформление, расположение, группы и ярлыки сайтов нашей оболочки. Не переносятся: входы в аккаунты, пароли, подписки, VPN-ключи, PRO-версии и данные других приложений — в них нужно войти заново. Если на телевизоре уже стоит приложение из другого источника (с другой подписью), Android не даст его обновить; программа такое приложение не трогает.
Своё приложение можно добавить кнопкой «Добавить свои APK…». Ставьте только файлы из источников, которым доверяете: программа покажет контрольную сумму, но не может знать, кто сделал файл.
Перенос приложений с другого телевизора: подключите старый ТВ, нажмите «Скопировать приложения с ТВ…», отметьте нужные и выберите папку на компьютере. Потом подключите новый ТВ и отметьте сохранённые наборы (после перезапуска программы — кнопка «Открыть набор APK…»).

ЕСЛИ ЧТО-ТО НЕ ПОЛУЧАЕТСЯ
• Телевизор не находится — проверьте, что ТВ и компьютер в одной сети, ТВ включён (не в режиме ожидания), отладка включена; выключите и включите отладку заново.
• «unauthorized» — на экране ТВ не подтвердили разрешение. Нажмите «Найти устройства» ещё раз и посмотрите на телевизор.
• «Недостаточно места» — освободите столько, сколько написала программа.
• «Подпись не совпадает» — на ТВ уже стоит такое же приложение из другого источника. Удалите его в настройках ТВ (его данные пропадут) или оставьте как есть.
Подробнее про отладку Android (английский): https://developer.android.com/studio/run/device
""";
}
