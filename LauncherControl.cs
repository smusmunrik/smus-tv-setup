using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmusTvSetup;

internal enum LauncherChange { DisableHome, UninstallForUser }

internal sealed record TvIdentity(string Model, string Product, string Fingerprint, int User, string Key);
internal sealed record LauncherBackup(TvIdentity Tv, string Stock, string PreviousHome, LauncherChange Change, int StockEnabled);
internal sealed record LauncherStatus(TvIdentity Tv, string Stock, string Current, bool CanUninstall, int StockEnabled, bool CanDisable);
internal sealed record LauncherHomeChoice(TvIdentity Tv, string Stock, string? Current);

internal sealed class LauncherControl(Func<string[], Task<string>> adb, string transport, string backups)
{
    internal const string SmusHome = "com.smus.cleantv/.MainActivity";
    private const string StarwindFingerprint = "STARWIND/SW-LED55UG400.HV550QUB-F70/SW-LED55UG400.HV550QUB-F70:9/PPR2.180905.006.A1/3292832494:user/release-keys";
    private readonly string backups = backups;
    private static readonly string[] RomRoots = ["/system/", "/system_ext/", "/product/", "/vendor/", "/odm/"];
    private static readonly Regex ComponentPattern = new(
        @"^(?<package>[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)+)/(?<class>\.?[A-Za-z_$][A-Za-z0-9_.$]*)$",
        RegexOptions.CultureInvariant);

    internal static async Task<LauncherControl> Connect(Func<string[], Task<string>> adb, string serial, string backups)
    {
        var listing = await adb(["devices", "-l"]);
        var transport = Lines(listing)
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(fields => fields.Length >= 3 && fields[0] == serial && fields[1] == "device")
            .SelectMany(fields => fields.Skip(2))
            .SingleOrDefault(field => Regex.IsMatch(field, @"^transport_id:[0-9]+$"));
        if (transport == null) throw new InvalidOperationException("Переподключите выбранный ТВ и обновите список устройств.");
        return new LauncherControl(adb, transport["transport_id:".Length..], backups);
    }

    internal async Task<TvIdentity> Identify()
    {
        var model = await Shell("getprop", "ro.product.model");
        var product = await Shell("getprop", "ro.product.device");
        var fingerprint = await Shell("getprop", "ro.build.fingerprint");
        var userText = await Shell("am", "get-current-user");
        if (!int.TryParse(userText, NumberStyles.None, CultureInfo.InvariantCulture, out var user) || user < 0 ||
            string.IsNullOrWhiteSpace(fingerprint))
            throw new InvalidOperationException("Не удалось определить прошивку или активный профиль Android.");
        var androidId = await Shell("settings", "--user", UserArgument(user), "get", "secure", "android_id");
        if (!Regex.IsMatch(androidId, @"\A[0-9a-fA-F]{16}\z") || androidId == "0000000000000000")
            throw new InvalidOperationException("Телевизор не сообщил устойчивый идентификатор для восстановления.");
        var serial = await Shell("getprop", "ro.serialno");
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{model}\n{product}\n{user}\n{serial}\n{androidId.ToLowerInvariant()}")));
        return new TvIdentity(model, product, fingerprint, user, key);
    }

    internal IDisposable Acquire(TvIdentity tv)
    {
        Directory.CreateDirectory(backups);
        return new FileStream(Path.Combine(backups, tv.Key + ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    internal LauncherBackup? Load(TvIdentity tv)
    {
        var path = BackupPath(tv);
        if (!File.Exists(path)) return null;
        var backup = JsonSerializer.Deserialize<LauncherBackup>(File.ReadAllBytes(path));
        if (backup == null || backup.Tv != tv || !IsStock(tv, backup.Stock) ||
            Normalize(backup.PreviousHome) != backup.PreviousHome || !Enum.IsDefined(backup.Change) ||
            backup.StockEnabled is not (0 or 1))
            throw new InvalidDataException("Запись восстановления не соответствует выбранному ТВ, прошивке или профилю.");
        return backup;
    }

    internal async Task<LauncherHomeChoice> InspectHomeChoice(TvIdentity tv)
    {
        if (await Identify() != tv) throw ChangedDevice();
        var candidates = await Homes(tv, "query-activities", "--components");
        var stock = candidates.Where(candidate => IsStock(tv, candidate)).Distinct().ToArray();
        if (stock.Length != 1 || !await IsSystemPackage(tv, Package(stock[0]), false))
            throw new InvalidOperationException(Load(tv) == null
                ? "Для этой модели и прошивки не найден доступный штатный домашний экран."
                : "Штатный экран пока недоступен. Сначала запустите «Восстановить штатный экран…».");
        if (!candidates.Contains(SmusHome))
            throw new InvalidOperationException("Сначала установите Smus TV из комплекта и откройте его на телевизоре.");
        var current = (await Homes(tv, "resolve-activity", "--brief")).SingleOrDefault();
        return new LauncherHomeChoice(tv, stock[0], current);
    }

    internal async Task ChooseHome(LauncherHomeChoice choice, bool useSmus)
    {
        if (await InspectHomeChoice(choice.Tv) != choice)
            throw new InvalidOperationException("Назначение кнопки «Домой» изменилось. Откройте выбор ещё раз.");
        await SetHome(choice.Tv, useSmus ? SmusHome : choice.Stock);
    }

    internal async Task<LauncherStatus> Inspect(TvIdentity tv)
    {
        var choice = await InspectHomeChoice(tv);
        if (choice.Current == null || choice.Current != choice.Stock && choice.Current != SmusHome)
            throw new InvalidOperationException("На ТВ выбран другой домашний экран или Android ещё показывает выбор. Выберите штатную оболочку либо Smus TV.");
        await CheckSmus(tv);
        var package = Package(choice.Stock);
        var pathResult = await Shell("pm", "path", "--user", UserArgument(tv.User), package);
        var paths = Lines(pathResult).Where(line => line.StartsWith("package:", StringComparison.Ordinal)).Select(line => line[8..]).ToArray();
        var packageInfo = await Shell("dumpsys", "package", package);
        var enabled = Regex.Match(packageInfo, $@"(?m)^\s*User {UserArgument(tv.User)}:[^\r\n]*\benabled=([01])\b");
        var canDisable = enabled.Success && Regex.IsMatch(packageInfo, @"(?m)^\s*pkgFlags=\[\s*SYSTEM\b") &&
            !Regex.IsMatch(packageInfo, @"\bPERSISTENT\b|(?m)^\s*sharedUser(?:Id)?\s*=");
        var canUninstall = canDisable && paths.Length > 0 &&
            paths.All(path => RomRoots.Any(root => path.StartsWith(root, StringComparison.Ordinal)));
        return new LauncherStatus(tv, choice.Stock, choice.Current, canUninstall, enabled.Success && enabled.Groups[1].Value == "1" ? 1 : 0, canDisable);
    }

    internal async Task<LauncherBackup> Prepare(LauncherStatus status, LauncherChange change)
    {
        if (await Inspect(status.Tv) != status)
            throw new InvalidOperationException("Домашний экран или сведения о штатной оболочке изменились. Запустите проверку ещё раз.");
        if (!status.CanDisable)
            throw new InvalidOperationException("Не удалось подтвердить, что штатный пакет можно отключить и восстановить на этой прошивке.");
        if (change == LauncherChange.UninstallForUser && !status.CanUninstall)
            throw new InvalidOperationException("Для этой прошивки доступно только отключение домашнего экрана.");
        if (Load(status.Tv) != null) throw new InvalidOperationException("Сначала завершите восстановление предыдущей операции.");
        var backup = new LauncherBackup(status.Tv, status.Stock, status.Current, change, status.StockEnabled);
        Save(backup);

        if (change == LauncherChange.UninstallForUser)
        {
            // Exercise the same restore command on this image while the stock APK is still installed.
            await InstallExisting(backup);
            if (!(await Homes(backup.Tv, "query-activities", "--components")).Contains(backup.Stock))
                throw new InvalidOperationException("После проверки восстановления штатный экран недоступен.");
        }
        await SetHome(backup.Tv, SmusHome);
        var result = await Shell("am", "start", "-W", "--user", UserArgument(backup.Tv.User), "-a", "android.settings.SETTINGS");
        if (!Lines(result).Contains("Status: ok") || await SmusInFront(backup.Tv))
            throw new InvalidOperationException("Не удалось открыть настройки ТВ для проверки кнопки «Домой».");
        return backup;
    }

    internal async Task Apply(LauncherBackup backup)
    {
        await CheckBackup(backup);
        var status = await Inspect(backup.Tv);
        if (status.Stock != backup.Stock || !status.CanDisable || status.StockEnabled != backup.StockEnabled ||
            backup.Change == LauncherChange.UninstallForUser && !status.CanUninstall)
            throw new InvalidOperationException("Сведения о штатной оболочке изменились. Выбранное действие отменено.");
        if (status.Current != SmusHome || !await SmusInFront(backup.Tv))
            throw new InvalidOperationException("Кнопка «Домой» ещё не открыла Smus TV. Штатная оболочка сохранена.");
        var user = UserArgument(backup.Tv.User);
        if (backup.Change == LauncherChange.UninstallForUser)
        {
            var result = await Shell("pm", "uninstall", "-k", "--user", user, Package(backup.Stock));
            if (!Lines(result).Contains("Success") || await IsSystemPackage(backup.Tv, Package(backup.Stock), false))
                throw new InvalidOperationException("Android не подтвердил удаление штатного пакета для текущего пользователя.");
        }
        else
        {
            await Shell("pm", "disable-user", "--user", user, Package(backup.Stock));
            var disabled = await Shell("pm", "list", "packages", "--user", user, "-s", "-d", Package(backup.Stock));
            if (!Lines(disabled).Contains("package:" + Package(backup.Stock)))
                throw new InvalidOperationException("Android не подтвердил отключение штатного пакета.");
        }
        if (!await IsHome(backup.Tv, SmusHome) ||
            (await Homes(backup.Tv, "query-activities", "--components")).Contains(backup.Stock))
            throw new InvalidOperationException("Android не подтвердил ожидаемый результат. Восстановите штатную оболочку.");
    }

    internal async Task Restore(LauncherBackup backup, bool restoreStockHome)
    {
        await CheckBackup(backup);
        var tv = backup.Tv;
        var pkg = Package(backup.Stock);
        if (!await IsSystemPackage(tv, pkg, true))
            throw new InvalidOperationException("Штатный APK больше не найден среди системных пакетов. Запись восстановления сохранена.");
        if (!await IsSystemPackage(tv, pkg, false))
            await InstallExisting(backup);
        if (!(await Homes(tv, "query-activities", "--components")).Contains(backup.Stock))
            await Shell("pm", backup.StockEnabled == 0 ? "default-state" : "enable", "--user", UserArgument(tv.User), pkg);
        if (!(await Homes(tv, "query-activities", "--components")).Contains(backup.Stock))
            throw new InvalidOperationException("Не удалось снова включить штатный домашний экран.");
        var destination = restoreStockHome ? backup.Stock : backup.PreviousHome;
        await SetHome(tv, destination);
        var result = await Shell("am", "start", "-W", "--user", UserArgument(tv.User), "-n", destination);
        if (!Lines(result).Contains("Status: ok"))
            throw new InvalidOperationException("Домашний экран выбран, но Android не подтвердил его запуск. Запись восстановления сохранена.");
        File.Delete(BackupPath(tv));
    }

    private async Task CheckSmus(TvIdentity tv)
    {
        var path = Lines(await Shell("pm", "path", "--user", UserArgument(tv.User), Package(SmusHome))).SingleOrDefault();
        if (path == null || !Regex.IsMatch(path, @"\Apackage:/[A-Za-z0-9_~+=./-]+/base\.apk\z"))
            throw new InvalidOperationException("Не удалось проверить установленный APK Smus TV.");
        var digest = await Shell("sha256sum", path[8..]);
        if (!digest.StartsWith(PackagePolicy.Launcher.Sha256 + " ", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Установите ту версию Smus TV, которая входит в этот комплект, затем повторите проверку.");
    }

    private async Task CheckBackup(LauncherBackup backup)
    {
        var tv = await Identify();
        if (tv != backup.Tv) throw ChangedDevice();
        if (Load(tv) != backup) throw new InvalidOperationException("Запись восстановления отсутствует или изменилась.");
    }

    private async Task InstallExisting(LauncherBackup backup)
    {
        var result = await Shell("cmd", "package", "install-existing", "--user", UserArgument(backup.Tv.User), Package(backup.Stock));
        if (!Lines(result).Contains($"Package {Package(backup.Stock)} installed for user: {backup.Tv.User}") ||
            !await IsSystemPackage(backup.Tv, Package(backup.Stock), false))
            throw new InvalidOperationException("Android не подтвердил восстановление штатного APK.");
    }

    private async Task SetHome(TvIdentity tv, string destination)
    {
        if (!await IsHome(tv, destination))
            await Shell("cmd", "package", "set-home-activity", "--user", UserArgument(tv.User), destination);
        if (!await IsHome(tv, destination))
            throw new InvalidOperationException("Прошивка не разрешила выбрать нужный домашний экран.");
    }

    private async Task<bool> IsHome(TvIdentity tv, string component) =>
        (await Homes(tv, "resolve-activity", "--brief")).SequenceEqual([component]);

    private async Task<string[]> Homes(TvIdentity tv, string action, string format) =>
        Lines(await Shell("cmd", "package", action, format, "--user", UserArgument(tv.User),
            "-a", "android.intent.action.MAIN", "-c", "android.intent.category.HOME"))
        .Select(Normalize).OfType<string>().Distinct().ToArray();

    private async Task<bool> IsSystemPackage(TvIdentity tv, string package, bool includeUninstalled)
    {
        var args = new List<string> { "pm", "list", "packages", "--user", UserArgument(tv.User), "-s" };
        if (includeUninstalled) args.Add("-u");
        args.Add(package);
        return Lines(await Shell([.. args])).Contains("package:" + package);
    }

    private async Task<bool> SmusInFront(TvIdentity tv)
    {
        var lines = Lines(await Shell("dumpsys", "activity", "activities"));
        var top = lines.Where(line => Regex.IsMatch(line, @"^topResumedActivity[=:]")).ToArray();
        var resumed = top.Length != 0 ? top : lines.Where(line => Regex.IsMatch(line, @"^mResumedActivity[=:]")).ToArray();
        return resumed.Length == 1 && Regex.IsMatch(resumed[0],
            $@"\su{UserArgument(tv.User)}\s+com\.smus\.cleantv/\.MainActivity\s");
    }

    private Task<string> Shell(params string[] args) => adb(["-t", transport, "shell", .. args]);
    private string BackupPath(TvIdentity tv) => Path.Combine(backups, tv.Key + ".json");

    private void Save(LauncherBackup backup)
    {
        var path = BackupPath(backup.Tv);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, backup);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static string? Normalize(string value)
    {
        var match = ComponentPattern.Match(value);
        if (!match.Success) return null;
        var package = match.Groups["package"].Value;
        var componentClass = match.Groups["class"].Value;
        if (componentClass.StartsWith(package + ".", StringComparison.Ordinal)) componentClass = componentClass[package.Length..];
        return package + "/" + componentClass;
    }

    internal static bool IsStock(TvIdentity tv, string candidate)
    {
        if (Normalize(candidate) != candidate) return false;
        if (tv.Model is "SW-LED55UG400" or "SW_LED55UG400" && tv.Product == "SW-LED55UG400.HV550QUB-F70" &&
            tv.Fingerprint == StarwindFingerprint)
            return candidate == "com.yandex.tv.home/.HomeActivity";
        if (tv.Model == "SaluteTV" && tv.Product == "at30a6" && tv.Fingerprint.Contains("/at30a6:", StringComparison.Ordinal))
            return Package(candidate).StartsWith("ru.sberdevices.", StringComparison.Ordinal) &&
                !Package(candidate).StartsWith("ru.sberdevices.tvinputs", StringComparison.Ordinal);
        return false;
    }

    private static string Package(string component) => component.Split('/')[0];
    private static string UserArgument(int user) => user.ToString(CultureInfo.InvariantCulture);
    private static string[] Lines(string output) => output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private static InvalidOperationException ChangedDevice() => new("Изменился выбранный телевизор, прошивка или профиль Android. Подключите исходный ТВ заново.");
}
