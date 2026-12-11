namespace SmusTvSetup;

internal static class LauncherTests
{
    private const string Model = "SW-LED55UG400";
    private const string Product = "SW-LED55UG400.HV550QUB-F70";
    private const string Fingerprint = "STARWIND/SW-LED55UG400.HV550QUB-F70/SW-LED55UG400.HV550QUB-F70:9/PPR2.180905.006.A1/3292832494:user/release-keys";
    private const string StockPackage = "com.yandex.tv.home";
    private const string Stock = StockPackage + "/.HomeActivity";
    private const string Smus = LauncherControl.SmusHome;
    private const string Settings = "com.android.settings/.Settings";
    private const string SmusPath = "/data/app/com.smus.cleantv-x/base.apk";

    internal static async Task Run()
    {
        await WithTv(async (tv, control, _) =>
        {
            tv.ModelName = "Other TV";
            await Refused(async () => await control.Inspect(await control.Identify()), "unsupported model");
            tv.ModelName = Model;
            tv.Build = Fingerprint.Replace("3292832494", "9999999999");
            await Refused(async () => await control.Inspect(await control.Identify()), "unsupported build");
            Check(tv.Mutations.Count == 0, "unsupported TV received a mutation");
        });

        await WithTv(async (tv, control, identity) =>
        {
            var stockChoice = await control.InspectHomeChoice(identity);
            Check(stockChoice.Stock == Stock && stockChoice.Current == Stock, "stock Home choice was not detected");
            await control.ChooseHome(stockChoice, useSmus: false);
            Check(tv.Mutations.Count == 0, "selecting the current Home sent a mutation");

            await control.ChooseHome(stockChoice, useSmus: true);
            tv.PressHome();
            Check(tv.Foreground == Smus, "the Home button did not open Smus TV");

            var smusChoice = await control.InspectHomeChoice(identity);
            Check(smusChoice.Current == Smus, "Smus TV Home choice was not detected");
            await control.ChooseHome(smusChoice, useSmus: false);
            tv.PressHome();
            Check(tv.Foreground == Stock, "the Home button did not open the stock launcher");
            Check(tv.StockInstalled && tv.StockEnabled && control.Load(identity) == null,
                "Home choice changed package state or wrote a removal backup");
            Check(tv.Mutations.SequenceEqual([
                "cmd package set-home-activity --user 0 " + Smus,
                "cmd package set-home-activity --user 0 " + Stock
            ]), "Home choice sent unexpected mutations");
        });

        await WithTv(async (tv, control, identity) =>
        {
            var choice = await control.InspectHomeChoice(identity);
            tv.Home = Smus;
            await Refused(() => control.ChooseHome(choice, useSmus: false), "stale Home choice");
            tv.StockEnabled = false;
            await Refused(async () => await control.InspectHomeChoice(identity), "disabled stock Home");
            Check(tv.Home == Smus && tv.StockInstalled && tv.Mutations.Count == 0,
                "a rejected Home choice mutated the TV");
        });

        await WithTv(async (tv, control, identity) =>
        {
            var backup = await control.Prepare(await control.Inspect(identity), LauncherChange.DisableHome);
            Check(control.Load(identity) == backup && tv.Home == Smus && tv.Foreground == Settings,
                "preparation did not persist the backup and set up the Home test");
            await Refused(() => control.Apply(backup), "Smus TV outside foreground");
            tv.PressHome();
            tv.ForegroundUser = 10;
            await Refused(() => control.Apply(backup), "Smus TV foreground in another profile");
            tv.ForegroundUser = 0;
            tv.TopResumed = Settings;
            await Refused(() => control.Apply(backup), "stale resumed Smus TV activity");
            tv.TopResumed = null;
            tv.Home = Stock;
            await Refused(() => control.Apply(backup), "Smus TV outside Home default");
            Check(tv.StockEnabled && !tv.Mutations.Any(command => command.StartsWith("pm disable-user ")),
                "stock component changed before both Home checks passed");
            tv.Home = Smus;
            await control.Restore(backup, restoreStockHome: false);
            Check(tv.StockEnabled && tv.Home == Stock && tv.Foreground == Stock && control.Load(identity) == null,
                "cancel did not restore the previous Home");
        });

        await WithTv(async (tv, control, identity) =>
        {
            tv.Home = Smus;
            var backup = await control.Prepare(await control.Inspect(identity), LauncherChange.DisableHome);
            await control.Restore(backup, restoreStockHome: false);
            Check(tv.StockEnabled && tv.Home == Smus && tv.Foreground == Smus && control.Load(identity) == null,
                "cancel replaced an existing Smus default");
        });

        await WithTv(async (tv, control, identity) =>
        {
            var backup = await control.Prepare(await control.Inspect(identity), LauncherChange.DisableHome);
            tv.PressHome();
            await control.Apply(backup);
            Check(!tv.StockEnabled && tv.StockInstalled && tv.Home == Smus && control.Load(identity) == backup,
                "disable did not preserve the package and recovery data");
            await control.Restore(backup, restoreStockHome: true);
            Check(tv.StockEnabled && tv.Home == Stock && control.Load(identity) == null,
                "restore did not re-enable stock Home");
            Check(tv.Mutations.Contains("pm default-state --user 0 " + StockPackage), "restore did not return the original package state");
        });

        await WithTv(async (tv, control, identity) =>
        {
            LauncherBackup backup;
            using (control.Acquire(identity))
            {
                backup = await control.Prepare(await control.Inspect(identity), LauncherChange.DisableHome);
                tv.PressHome();
                tv.InterruptDisable = true;
                try
                {
                    await control.Apply(backup);
                    throw new Exception("Launcher test: disable transport interruption was ignored");
                }
                catch (IOException) { }
                Check(!tv.StockEnabled && control.Load(identity) == backup, "disable interruption lost the backup");
            }

            tv.Transport = "8";
            var reconnected = await tv.Connect();
            var reconnectedIdentity = await reconnected.Identify();
            using var lease = reconnected.Acquire(reconnectedIdentity);
            var recovered = reconnected.Load(reconnectedIdentity);
            Check(recovered == backup, "reconnect could not load the previous backup");
            await reconnected.Restore(recovered!, restoreStockHome: true);
            Check(tv.StockEnabled && tv.Home == Stock && reconnected.Load(reconnectedIdentity) == null,
                "reconnect did not recover stock Home");
        });

        await WithTv(async (tv, control, identity) =>
        {
            tv.StockPath = "/data/app/com.yandex.tv.home-x/base.apk";
            var updated = await control.Inspect(identity);
            Check(!updated.CanUninstall, "a stock APK in /data was eligible for removal");
            await Refused(() => control.Prepare(updated, LauncherChange.UninstallForUser), "non-ROM stock APK");

            tv.StockPath = "/system/priv-app/YandexHome/YandexHome.apk";
            tv.StockFlags = "SYSTEM PERSISTENT HAS_CODE";
            Check(!(await control.Inspect(identity)).CanUninstall, "persistent stock APK was eligible for removal");
            Check(control.Load(identity) == null && tv.Mutations.Count == 0, "refused removal modified the TV");

            tv.StockFlags = "SYSTEM HAS_CODE";
            var status = await control.Inspect(identity);
            Check(status.CanUninstall, "verified system-image package was ineligible for removal");
            var backup = await control.Prepare(status, LauncherChange.UninstallForUser);
            Check(tv.InstallExistingCount == 1 && tv.StockInstalled, "restore command was not checked before removal");
            tv.PressHome();
            tv.StockPath = "/data/app/com.yandex.tv.home-x/base.apk";
            await Refused(() => control.Apply(backup), "stock APK moved out of ROM after preparation");
            Check(tv.StockInstalled && control.Load(identity) == backup, "stale system-image proof allowed removal");
            tv.StockPath = "/system/priv-app/YandexHome/YandexHome.apk";
            await control.Apply(backup);
            Check(!tv.StockInstalled && tv.Home == Smus && control.Load(identity) == backup,
                "removal did not preserve Smus Home and the backup");
            await control.Restore(backup, restoreStockHome: true);
            Check(tv.StockInstalled && tv.StockEnabled && tv.InstallExistingCount == 2 &&
                tv.Home == Stock && control.Load(identity) == null, "restore did not reinstall stock Home");
        });
    }

    private static async Task WithTv(Func<FakeTv, LauncherControl, TvIdentity, Task> test)
    {
        var path = Path.Combine(Path.GetTempPath(), "smus-tv-launcher-test-" + Guid.NewGuid().ToString("N"));
        var tv = new FakeTv(path);
        var control = await tv.Connect();
        var identity = await control.Identify();
        Directory.CreateDirectory(path);
        try
        {
            await test(tv, control, identity);
        }
        finally
        {
            foreach (var extension in new[] { ".json", ".lock" })
                File.Delete(Path.Combine(path, identity.Key + extension));
            Directory.Delete(path);
        }
    }

    private static async Task Refused(Func<Task> action, string scenario)
    {
        try { await action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Launcher test: accepted " + scenario);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Launcher test: " + message);
    }

    private sealed class FakeTv(string backups)
    {
        private const string Serial = "192.0.2.23:5555";
        internal string ModelName = Model;
        internal string Build = Fingerprint;
        internal string Transport = "7";
        internal string Home = Stock;
        internal string Foreground = Stock;
        internal string? TopResumed;
        internal int ForegroundUser;
        internal string StockPath = "/system/priv-app/YandexHome/YandexHome.apk";
        internal string StockFlags = "SYSTEM HAS_CODE";
        internal bool StockEnabled = true;
        internal bool StockInstalled = true;
        internal bool InterruptDisable;
        internal int InstallExistingCount;
        internal readonly List<string> Mutations = [];

        internal void PressHome() => Foreground = Home;

        internal Task<LauncherControl> Connect() => LauncherControl.Connect(Adb, Serial, backups);

        private Task<string> Adb(string[] args)
        {
            if (args.SequenceEqual(["devices", "-l"]))
                return Task.FromResult($"List of devices attached\n{Serial} device product:test transport_id:{Transport}\n");
            Check(args.Take(3).SequenceEqual(["-t", Transport, "shell"]), "ADB command used the wrong transport");
            var command = string.Join(' ', args.Skip(3));
            var response = command switch
            {
                "getprop ro.product.model" => ModelName,
                "getprop ro.product.device" => Product,
                "getprop ro.build.fingerprint" => Build,
                "getprop ro.serialno" => "tv-test-serial",
                "am get-current-user" => "0",
                "settings --user 0 get secure android_id" => "1020304050607080",
                "cmd package query-activities --components --user 0 -a android.intent.action.MAIN -c android.intent.category.HOME"
                    => StockInstalled && StockEnabled ? $"{Stock}\n{Smus}" : Smus,
                "cmd package resolve-activity --brief --user 0 -a android.intent.action.MAIN -c android.intent.category.HOME" => Home,
                "pm list packages --user 0 -s " + StockPackage => StockInstalled ? "package:" + StockPackage : "",
                "pm list packages --user 0 -s -d " + StockPackage => StockInstalled && !StockEnabled ? "package:" + StockPackage : "",
                "pm list packages --user 0 -s -u " + StockPackage => "package:" + StockPackage,
                "pm path --user 0 " + StockPackage => StockInstalled ? "package:" + StockPath : "",
                "pm path --user 0 com.smus.cleantv" => "package:" + SmusPath,
                "sha256sum " + SmusPath => PackagePolicy.Launcher.Sha256 + "  " + SmusPath,
                "dumpsys package " + StockPackage => $"    pkgFlags=[ {StockFlags} ]\n    User 0: installed=true enabled={(StockEnabled ? 0 : 3)}",
                "dumpsys activity activities" => ActivityDump(),
                _ => Mutate(command, args[^1])
            };
            return Task.FromResult(response);
        }

        private string ActivityDump()
        {
            var resumed = $"    mResumedActivity: ActivityRecord{{1 u{ForegroundUser} {Foreground} t2}}\n";
            return TopResumed == null ? resumed : resumed + $"    topResumedActivity=ActivityRecord{{2 u0 {TopResumed} t3}}\n";
        }

        private string Mutate(string command, string target)
        {
            Mutations.Add(command);
            switch (command)
            {
                case "cmd package set-home-activity --user 0 " + Stock:
                case "cmd package set-home-activity --user 0 " + Smus:
                    Home = target;
                    break;
                case "am start -W --user 0 -a android.settings.SETTINGS":
                    Foreground = Settings;
                    return "Status: ok";
                case "am start -W --user 0 -n " + Stock:
                case "am start -W --user 0 -n " + Smus:
                    Foreground = target;
                    return "Status: ok";
                case "pm disable-user --user 0 " + StockPackage:
                    StockEnabled = false;
                    if (InterruptDisable) throw new IOException("transport disconnected after pm disable");
                    return $"Component {Stock} new state: disabled";
                case "pm default-state --user 0 " + StockPackage:
                    StockEnabled = true;
                    return $"Component {Stock} new state: enabled";
                case "cmd package install-existing --user 0 " + StockPackage:
                    InstallExistingCount++;
                    StockInstalled = true;
                    return $"Package {StockPackage} installed for user: 0";
                case "pm uninstall -k --user 0 " + StockPackage:
                    StockInstalled = false;
                    break;
                default:
                    throw new Exception("Launcher test: unexpected ADB command " + command);
            }
            return "Success";
        }
    }
}
