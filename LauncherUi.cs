namespace SmusTvSetup;

internal sealed partial class MainForm
{
    private static readonly string LauncherBackups = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Smusmunrik", "TVSetup", "LauncherBackups");
    private readonly TextBox launcherLog = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical
    };

    private TabPage BuildLauncherTab()
    {
        var page = new TabPage("Домашний экран");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 6 };
        for (var row = 0; row < 5; row++) layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(710, 0),
            Text = "Подключите телевизор на вкладке «Установка Android TV». Здесь можно выбрать, какой экран будет открываться по кнопке «Домой»."
        }, 0, 0);
        var choose = new Button { AutoSize = true, Anchor = AnchorStyles.Left, Text = "Выбрать экран для кнопки «Домой»…", Name = "ChooseHome" };
        choose.Click += async (_, _) => await RunLauncherAction(ChooseLauncher);
        layout.Controls.Add(choose, 0, 1);
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(710, 0), ForeColor = Color.DarkRed,
            Text = "Отключение или удаление штатной оболочки может повлиять на голосового помощника и функции телевизора. Для восстановления оставьте ADB включённым."
        }, 0, 2);
        var disable = new Button { AutoSize = true, Text = "Отключить штатный экран…", Name = "DisableStockHome" };
        var remove = new Button { AutoSize = true, Text = "Удалить для профиля…", Name = "UninstallStockHome" };
        var restore = new Button { AutoSize = true, Text = "Восстановить штатный экран…", Name = "RestoreStockHome" };
        actions.AddRange([choose, disable, remove, restore]);
        disable.Click += async (_, _) => await RunLauncherAction((controller, tv) => ReplaceLauncher(controller, tv, LauncherChange.DisableHome));
        remove.Click += async (_, _) => await RunLauncherAction((controller, tv) => ReplaceLauncher(controller, tv, LauncherChange.UninstallForUser));
        restore.Click += async (_, _) => await RunLauncherAction(RestoreLauncher);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        buttons.Controls.AddRange([disable, remove, restore]);
        layout.Controls.Add(buttons, 0, 3);
        layout.Controls.Add(new Label { AutoSize = true, Text = "Результат проверки и изменений" }, 0, 4);
        layout.Controls.Add(launcherLog, 0, 5);
        page.Controls.Add(layout);
        return page;
    }

    private Task RunLauncherAction(Func<LauncherControl, TvIdentity, Task> operation) => RunAction(async () =>
    {
        try
        {
            if (devices.SelectedItem is not Device device)
                throw new InvalidOperationException("Сначала выберите телевизор на вкладке «Установка Android TV».");
            var controller = await LauncherControl.Connect(Adb, device.Serial, LauncherBackups);
            var tv = await controller.Identify();
            using var lease = controller.Acquire(tv);
            LauncherLog($"Выбран {tv.Model}, профиль Android {tv.User}.");
            await operation(controller, tv);
        }
        catch (Exception error)
        {
            LauncherLog("Ошибка. " + error.Message);
            MessageBox.Show(this, error.Message, "Домашний экран", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    });

    private async Task ChooseLauncher(LauncherControl controller, TvIdentity tv)
    {
        var choice = await controller.InspectHomeChoice(tv);
        const string smusName = "Smus TV";
        var stockName = choice.Stock.StartsWith("com.yandex.tv.home/", StringComparison.Ordinal)
            ? "Штатная оболочка Яндекс ТВ" : "Штатная оболочка ТВ";
        var current = choice.Current == LauncherControl.SmusHome ? smusName
            : choice.Current == choice.Stock ? stockName : "другой экран или системный выбор";

        using var dialog = new Form
        {
            Text = "Экран для кнопки «Домой»", Name = "HomeChoiceDialog",
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false, MaximizeBox = false, MinimizeBox = false, Font = Font
        };
        var content = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new Padding(16), Dock = DockStyle.Fill
        };
        var smus = new RadioButton { Text = smusName, Name = "ChooseSmusHome", AutoSize = true, Checked = choice.Current == LauncherControl.SmusHome };
        var stock = new RadioButton { Text = stockName, Name = "ChooseStockHome", AutoSize = true, Checked = choice.Current == choice.Stock };
        var apply = new Button { Text = "Назначить", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
        apply.Enabled = smus.Checked || stock.Checked;
        smus.CheckedChanged += (_, _) => apply.Enabled = smus.Checked || stock.Checked;
        stock.CheckedChanged += (_, _) => apply.Enabled = smus.Checked || stock.Checked;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right };
        buttons.Controls.AddRange([apply, cancel]);
        content.Controls.AddRange([
            new Label { Text = $"{tv.Model}, профиль Android {tv.User}", AutoSize = true },
            new Label { Text = $"Сейчас открывается: {current}", AutoSize = true, MaximumSize = new Size(500, 0) },
            new Label { Text = "Обе оболочки останутся включёнными.", AutoSize = true },
            smus, stock, buttons
        ]);
        dialog.Controls.Add(content);
        dialog.AcceptButton = apply;
        dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        await controller.ChooseHome(choice, smus.Checked);
        LauncherLog($"Кнопка «Домой» открывает {(smus.Checked ? smusName : stockName)}.");
    }

    private async Task ReplaceLauncher(LauncherControl controller, TvIdentity tv, LauncherChange change)
    {
        if (controller.Load(tv) != null)
            throw new InvalidOperationException("Для этого телевизора сохранено предыдущее состояние. Воспользуйтесь кнопкой «Восстановить штатный экран…».");
        var status = await controller.Inspect(tv);
        if (!status.CanDisable)
            throw new InvalidOperationException("Не удалось подтвердить, что штатный пакет можно отключить и восстановить на этой прошивке.");
        var remove = change == LauncherChange.UninstallForUser;
        if (remove && !status.CanUninstall)
            throw new InvalidOperationException("Установщик не подтвердил безопасный возврат этой версии штатного APK. Для данного ТВ можно выбрать «Отключить штатный экран…».");

        var changeText = remove
            ? "Штатный системный пакет будет удалён для выбранного профиля Android с запросом сохранения его данных. Работоспособность его функций и возврат настроек зависят от прошивки."
            : "Штатное приложение будет целиком отключено для выбранного профиля Android. Его функции, включая голосовой помощник, ярлыки и дополнительные экраны, могут стать недоступны до восстановления.";
        var details = $"{tv.Model}, профиль Android {tv.User}\n{status.Stock}\n\n{changeText}\n\n" +
            "На этом телевизоре могут измениться работа голосового помощника, кнопки «Домой» и доступ к функциям прошивки. Оставьте ПК и ТВ подключёнными по ADB до завершения проверки.\n\n" +
            "Программа сохранит состояние, назначит Smus TV и откроет настройки телевизора для проверки пульта. Начать проверку?";
        if (!ConfirmLauncher(details, "Проверка перед заменой")) return;

        try
        {
            var backup = await controller.Prepare(status, change);
            LauncherLog("На ТВ открыты настройки. Нажмите кнопку «Домой» на пульте.");
            var check = "Нажмите «Домой» на пульте телевизора. Если открылся главный экран Smus TV, выберите «Да». " +
                "Установщик проверит, что Smus TV на экране, и выполнит выбранное действие.\n\n" + changeText;
            if (!ConfirmLauncher(check, remove ? "Подтвердить удаление для профиля" : "Подтвердить отключение"))
            {
                await controller.Restore(backup, restoreStockHome: false);
                LauncherLog("Отменено. Возвращён исходный домашний экран.");
                return;
            }
            await controller.Apply(backup);
        }
        catch (Exception error)
        {
            try
            {
                if (controller.Load(tv) is { } backup)
                {
                    await controller.Restore(backup, restoreStockHome: false);
                    LauncherLog("Восстановлено состояние до операции.");
                }
            }
            catch (Exception recovery)
            {
                throw new InvalidOperationException($"{error.Message}\n\nВосстановление прервано. Снова подключите этот ТВ и выберите «Восстановить штатный экран…».\n{recovery.Message}", error);
            }
            throw;
        }
        LauncherLog(remove ? "Штатный пакет удалён для выбранного профиля Android." : "Штатный домашний экран отключён.");
        LauncherLog("Перезагрузите ТВ и проверьте «Домой». Для возврата выберите «Восстановить штатный экран…» на этом компьютере.");
    }

    private async Task RestoreLauncher(LauncherControl controller, TvIdentity tv)
    {
        var backup = controller.Load(tv) ??
            throw new InvalidOperationException("На этом ПК нет записи восстановления для выбранного телевизора, прошивки и профиля.");
        if (!ConfirmLauncher($"На ТВ {tv.Model} снова будет открыт штатный домашний экран. Smus TV останется установлен и сохранит свои настройки. Восстановить?", "Вернуть штатный экран")) return;
        await controller.Restore(backup, restoreStockHome: true);
        LauncherLog("Штатный экран восстановлен и открыт. Проверьте кнопку «Домой» на пульте.");
    }

    private bool ConfirmLauncher(string text, string title) =>
        MessageBox.Show(this, text, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void LauncherLog(string text)
    {
        launcherLog.AppendText(text + Environment.NewLine);
        Write(text);
    }
}
