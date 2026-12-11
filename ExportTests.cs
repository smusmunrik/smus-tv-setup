using System.IO.Compression;
using System.Security.Cryptography;

namespace SmusTvSetup;

internal static class ExportTests
{
    internal static async Task Run()
    {
        var filtered = ExportCore.ParsePackages("package:com.example.test\npackage:com.example.system\npackage:ru.ivi.client\npackage:org.smarttube.stable\npackage:com.smusmunrik.proxyvpn\n", "package:com.example.system\n");
        if (filtered.Length != 1 || filtered[0] != "com.example.test") throw new Exception("package filtering failed");
        try { ExportCore.ParsePaths("package:/data/app/../../secret.apk\n"); throw new Exception("invalid path accepted"); } catch (InvalidDataException) { }
        if (ExportCore.InstallArgs("mock", new[] { "base.apk", "split.apk" }).SequenceEqual(new[] { "-s", "mock", "install-multiple", "-r", "base.apk", "split.apk" }) == false) throw new Exception("split install arguments");
        var temp = Path.Combine(Path.GetTempPath(), "smus-tv-mock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string? manifest = null;
        try
        {
            static byte[] FakeApk(string value) {
                using var memory = new MemoryStream();
                using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true)) {
                    var entry = zip.CreateEntry("AndroidManifest.xml");
                    using var writer = new StreamWriter(entry.Open()); writer.Write(value);
                }
                return memory.ToArray();
            }
            var baseBytes = FakeApk("base"); var splitBytes = FakeApk("split");
            string GetHash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Task<string> Fake(params string[] a)
            {
                if (a.Contains("list") && a.Contains("-3")) return Task.FromResult("package:com.example.test\npackage:ru.ivi.client\n");
                if (a.Contains("list") && a.Contains("-s")) return Task.FromResult("package:com.android.settings\n");
                if (a.Contains("path")) return Task.FromResult("package:/data/app/~~abc/com.example.test-x/base.apk\npackage:/data/app/~~abc/com.example.test-x/split_config.en.apk\n");
                if (a.Contains("sha256sum")) return Task.FromResult(GetHash(a[^1].EndsWith("/base.apk") ? baseBytes : splitBytes) + "  " + a[^1]);
                if (a.Contains("pull")) { File.WriteAllBytes(a[^1], a[^2].EndsWith("/base.apk") ? baseBytes : splitBytes); return Task.FromResult("1 file pulled"); }
                throw new InvalidOperationException("unexpected mock command");
            }
            Task<string> FakeBadging(string path) => Task.FromResult("package: name='com.example.test' versionCode='1'\n" + (Path.GetFileName(path) == "base.apk" ? "sdkVersion:'26'\n" : "split='config.en'\n"));
            manifest = await ExportCore.ExportOne(Fake, FakeBadging, "mock", "com.example.test", temp);
            var loaded = await ExportCore.LoadBundle(manifest, FakeBadging);
            if (loaded.Info.Package != "com.example.test" || loaded.Info.MinSdk != 26 || loaded.Parts.Length != 2 || !File.Exists(loaded.Parts[1].Path)) throw new Exception("mock bundle failed");
            try { await ExportCore.ExportOne(Fake, FakeBadging, "mock", "ru.ivi.client", temp); throw new Exception("excluded package exported"); } catch (InvalidDataException) { }
            File.AppendAllText(loaded.Parts[1].Path, "tampered");
            try { await ExportCore.LoadBundle(manifest, FakeBadging); throw new Exception("tampering accepted"); } catch (InvalidDataException) { }
        }
        finally
        {
            if (manifest != null) {
                var directory = Path.GetFullPath(Path.GetDirectoryName(manifest)!);
                var safeParent = Path.GetFullPath(temp).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!directory.StartsWith(safeParent, StringComparison.OrdinalIgnoreCase)) throw new Exception("unsafe test path");
                foreach (var name in new[] { "manifest.json", "base.apk", "split-001.apk" }) {
                    var path = Path.Combine(directory, name); if (File.Exists(path)) File.Delete(path);
                }
                Directory.Delete(directory);
            }
            Directory.Delete(temp);
        }
    }
}
