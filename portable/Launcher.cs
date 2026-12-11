using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

internal static class Launcher
{
    [STAThread]
    private static int Main(string[] args)
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string target = Path.Combine(root, "app", "Smusmunrik-TV-Setup.exe");
        string runtime = Path.Combine(root, "runtime");
        if (!File.Exists(target) || !Directory.Exists(runtime))
        {
            MessageBox.Show("Рядом с программой должны находиться папки app и runtime. Скопируйте весь комплект целиком.", "Smusmunrik TV", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 2;
        }
        try
        {
            bool selfTest = args.Length == 1 && (args[0] == "--self-test" || args[0] == "--self-test-source");
            var info = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target), Arguments = selfTest ? args[0] : "" };
            info.EnvironmentVariables["DOTNET_ROOT"] = runtime;
            info.EnvironmentVariables["DOTNET_ROOT_X64"] = runtime;
            var process = Process.Start(info);
            if (process == null) return 3;
            if (selfTest) { process.WaitForExit(); return process.ExitCode; }
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось запустить установщик: " + ex.Message, "Smusmunrik TV", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 4;
        }
    }
}
