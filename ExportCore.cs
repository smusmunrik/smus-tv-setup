using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmusTvSetup;

internal record ApkPart(string Path, string Sha256);
internal record BundlePart(string Name, string Sha256);
internal record BundleInfo(string Format, int Version, string Package, int MinSdk, BundlePart[] Files);
internal delegate Task<string> ToolCall(params string[] args);

internal static class ExportCore
{
    private static readonly Regex PackageId = new(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$", RegexOptions.Compiled);
    private static readonly Regex RemoteApk = new(@"^/data/app/(?:[A-Za-z0-9_.+=~@-]+/)+[A-Za-z0-9_.+=~@-]+\.apk$", RegexOptions.Compiled);
    private static readonly Regex Hash = new(@"^[A-Fa-f0-9]{64}$", RegexOptions.Compiled);

    internal static bool Forbidden(string p) =>
        p.Equals("ru.ivi.client", StringComparison.OrdinalIgnoreCase) || p.StartsWith("ru.ivi.", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("ru.rt.video.app", StringComparison.OrdinalIgnoreCase) || p.StartsWith("ru.wink.", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("org.smarttube", StringComparison.OrdinalIgnoreCase) || p.Equals("com.teamsmart.videomanager.tv", StringComparison.OrdinalIgnoreCase) ||
        p.Equals("com.yandex.aliceapp", StringComparison.OrdinalIgnoreCase) || p.Equals("com.smusmunrik.proxyvpn", StringComparison.OrdinalIgnoreCase);

    internal static bool IsPackage(string p) => PackageId.IsMatch(p);
    internal static string[] ParsePackages(string thirdParty, string system)
    {
        static IEnumerable<string> Lines(string s) => s.Split('\n').Select(x => x.Trim()).Where(x => x.StartsWith("package:", StringComparison.Ordinal)).Select(x => x[8..]);
        var excluded = new HashSet<string>(Lines(system), StringComparer.OrdinalIgnoreCase);
        return Lines(thirdParty).Where(x => IsPackage(x) && !Forbidden(x) && !excluded.Contains(x))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal static async Task<string[]> UserPackages(ToolCall adb, string serial)
    {
        var third = await adb("-s", serial, "shell", "pm", "list", "packages", "-3");
        var system = await adb("-s", serial, "shell", "pm", "list", "packages", "-s");
        return ParsePackages(third, system);
    }
    internal static string[] ParsePaths(string output)
    {
        var paths = output.Split('\n').Select(s => s.Trim()).Where(s => s.StartsWith("package:", StringComparison.Ordinal)).Select(s => s[8..]).ToArray();
        if (paths.Length is < 1 or > 100 || paths.Any(p => !RemoteApk.IsMatch(p)) || paths.Distinct(StringComparer.Ordinal).Count() != paths.Length)
            throw new InvalidDataException("Пути APK не удалось безопасно проверить; этот пакет не извлечён.");
        var baseApks = paths.Where(p => p.EndsWith("/base.apk", StringComparison.Ordinal)).ToArray();
        if (baseApks.Length != 1) throw new InvalidDataException("Не найден единственный base.apk; этот пакет не извлечён.");
        return baseApks.Concat(paths.Where(p => p != baseApks[0])).ToArray();
    }
    internal static string[] InstallArgs(string serial, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) throw new ArgumentException("Нет APK для установки.");
        var args = new List<string> { "-s", serial, paths.Count == 1 ? "install" : "install-multiple", "-r" };
        args.AddRange(paths); return args.ToArray();
    }
    internal static async Task<string> ExportOne(ToolCall adb, Func<string, Task<string>> readBadging, string serial, string package, string destination)
    {
        if (!IsPackage(package) || Forbidden(package)) throw new InvalidDataException("Этот пакет исключён из переноса.");
        if (!(await UserPackages(adb, serial)).Contains(package, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("Пакет не входит в список пользовательских приложений исходного ТВ.");
        var remote = ParsePaths(await adb("-s", serial, "shell", "pm", "path", package));
        var directory = Path.Combine(destination, "SmusTV-" + package + "-" + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(directory)) throw new IOException("Папка уже существует.");
        Directory.CreateDirectory(directory);
        var files = new List<BundlePart>();
        for (var i = 0; i < remote.Length; i++)
        {
            var output = (await adb("-s", serial, "shell", "sha256sum", remote[i])).Trim();
            var digest = output.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (!Hash.IsMatch(digest)) throw new InvalidDataException("ТВ не предоставил контрольную сумму файла; извлечение не подтверждено.");
            var fileName = i == 0 ? "base.apk" : $"split-{i:000}.apk";
            var local = Path.Combine(directory, fileName);
            if (File.Exists(local)) throw new IOException("Файл назначения уже существует.");
            await adb("-s", serial, "pull", remote[i], local);
            if (!File.Exists(local) || !PackagePolicy.HashMatches(local, digest)) throw new InvalidDataException("Контрольная сумма скачанного APK отличается от исходного файла.");
            var apkPackage = PackagePolicy.ParsePackage(await readBadging(local));
            if (!apkPackage.Equals(package, StringComparison.Ordinal)) throw new InvalidDataException("Имя пакета в APK не совпало; извлечение не подтверждено.");
            files.Add(new BundlePart(fileName, digest.ToUpperInvariant()));
        }
        var baseMeta = PackagePolicy.ParseBadging(await readBadging(Path.Combine(directory, "base.apk")));
        var manifest = new BundleInfo("smus-tv-apk-bundle", 1, package, baseMeta.MinSdk, files.ToArray());
        var target = Path.Combine(directory, "manifest.json");
        await using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(stream, manifest, new JsonSerializerOptions { WriteIndented = true });
        return target;
    }
    internal static async Task<(BundleInfo Info, ApkPart[] Parts)> LoadBundle(string manifestPath, Func<string, Task<string>> readBadging)
    {
        var info = new FileInfo(manifestPath);
        if (!info.Exists || info.Length is <= 0 or > 1_048_576) throw new InvalidDataException("Неверный размер файла набора.");
        var manifest = JsonSerializer.Deserialize<BundleInfo>(await File.ReadAllTextAsync(manifestPath)) ?? throw new InvalidDataException("Неверный файл набора.");
        var package = manifest.Package ?? "";
        if (manifest.Format != "smus-tv-apk-bundle" || manifest.Version != 1 || !IsPackage(package) || Forbidden(package) ||
            manifest.MinSdk is < 1 or > 1000 || manifest.Files is null || manifest.Files.Length is < 1 or > 100 || manifest.Files[0] is null || manifest.Files[0].Name != "base.apk")
            throw new InvalidDataException("Неподдерживаемый или исключённый набор APK.");
        var folder = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
        var parts = new List<ApkPart>();
        for (var i = 0; i < manifest.Files.Length; i++)
        {
            var item = manifest.Files[i];
            var expected = item?.Sha256 ?? "";
            if (item is null || item.Name != (i == 0 ? "base.apk" : $"split-{i:000}.apk") || !Hash.IsMatch(expected))
                throw new InvalidDataException("Неверные имена или контрольные суммы в наборе.");
            var path = Path.Combine(folder, item.Name);
            if (!File.Exists(path) || !PackagePolicy.HashMatches(path, expected)) throw new InvalidDataException("Файл набора отсутствует или изменился: " + item.Name);
            var badging = await readBadging(path);
            if (PackagePolicy.ParsePackage(badging) != package || (i == 0 && PackagePolicy.ParseBadging(badging).MinSdk != manifest.MinSdk)) throw new InvalidDataException("Метаданные APK не совпадают с набором.");
            _ = PackagePolicy.NativeAbis(path);
            parts.Add(new ApkPart(path, expected));
        }
        return (manifest, parts.ToArray());
    }
}
