using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Forms;

[assembly: AssemblyTitle("Smus TV Setup")]
[assembly: AssemblyCompany("Smusmunrik SOFT")]
[assembly: AssemblyDescription("Portable Windows x64 installer for Smus TV")]
[assembly: AssemblyFileVersion("0.7.0.0")]
[assembly: AssemblyInformationalVersion("0.7.0")]

internal static class SingleFileLauncher
{
    private const string AppPath = "app\\Smusmunrik-TV-Setup.exe";
    private const string ReadyFile = ".smus-tv-ready";
    private const string SelfTest = "--self-test";

    [STAThread]
    private static int Main(string[] args)
    {
        bool testing = args.Length == 1 && args[0] == SelfTest;
        try
        {
            string root = PreparePayload();
            string target = Path.Combine(root, AppPath);
            string runtime = Path.Combine(root, "runtime");
            var start = new ProcessStartInfo(target)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(target),
                Arguments = testing ? SelfTest : ""
            };
            start.EnvironmentVariables["DOTNET_ROOT"] = runtime;
            start.EnvironmentVariables["DOTNET_ROOT_X64"] = runtime;
            using (var process = Process.Start(start))
            {
                if (process == null) return 3;
                if (!testing) return 0;
                process.WaitForExit();
                return process.ExitCode;
            }
        }
        catch (Exception error)
        {
            if (testing)
                Console.Error.WriteLine(error);
            else
                MessageBox.Show(
                    "Не удалось запустить установщик Smus TV.\nCould not start Smus TV Setup.\n\n" + error.Message,
                    "Smus TV Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 4;
        }
    }

    private static string PreparePayload()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local))
            throw new IOException("The Windows user profile directory was not found.");
        string parent = Path.Combine(local, "Smusmunrik", "TVSetup", "Portable");
        Directory.CreateDirectory(parent);

        using (var payload = typeof(SingleFileLauncher).Assembly.GetManifestResourceStream("SmusTvPayload.zip"))
        {
            if (payload == null) throw new InvalidDataException("The embedded package is missing.");
            string id;
            using (var sha256 = SHA256.Create())
                id = BitConverter.ToString(sha256.ComputeHash(payload)).Replace("-", "").ToLowerInvariant();
            string destination = Path.Combine(parent, id);
            if (IsReady(destination)) return destination;

            string staging = Path.Combine(parent, ".extract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                payload.Position = 0;
                using (var archive = new ZipArchive(payload, ZipArchiveMode.Read, true))
                    archive.ExtractToDirectory(staging);
                if (!HasRequiredFiles(staging))
                    throw new InvalidDataException("The embedded package is incomplete.");
                File.WriteAllText(Path.Combine(staging, ReadyFile), id);

                // Another launcher can finish extraction while this one is still unpacking.
                try { Directory.Move(staging, destination); }
                catch (IOException) { if (!IsReady(destination)) throw; }
                return destination;
            }
            finally
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, true);
            }
        }
    }

    private static bool IsReady(string directory)
    {
        return File.Exists(Path.Combine(directory, ReadyFile)) && HasRequiredFiles(directory);
    }

    private static bool HasRequiredFiles(string directory)
    {
        return File.Exists(Path.Combine(directory, AppPath))
            && File.Exists(Path.Combine(directory, "app", "packages", "smus-tv.apk"))
            && File.Exists(Path.Combine(directory, "app", "tools", "adb.exe"))
            && Directory.Exists(Path.Combine(directory, "runtime", "host", "fxr"));
    }
}
