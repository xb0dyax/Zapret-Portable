using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Collections.Generic;

internal sealed partial class MainWindow
{
    private NetworkProbe[] additionalDnsTargets;
    private CheckBox autoAlt, autoDoh;
    private Label resultAdvice;
    private FlowButton fix;
    private readonly List<FlowButton> helpButtons = new List<FlowButton>();
    private ToolStripMenuItem trayDns, trayCheck, trayRepair, trayState;
    private PresetChoice undoChoice;
    private Reachable undoGames;

    internal void OnInstanceRequest(bool shutdown)
    {
        if (exitRequested) return;
        if (!shutdown) { OpenWindow(); return; }
        exitRequested = true;
        foreach (Form owned in OwnedForms) owned.Close();
        Close();
    }

    private static string Friendly(string name)
    {
        if (name == "general.bat") return "Базовый ALT";
        return name.StartsWith("general (") && name.EndsWith(").bat")
            ? name.Substring(9, name.Length - 14) : name;
    }

    private CheckBox StartupOption(Control card, string title, string key, bool initial, int y)
    {
        var box = Put(card, new SettingToggle { Text = title, Font = Face(11),
            Checked = Preferences.Read(key, initial ? "1" : "0") == "1" }, 14, y, 726, 48);
        box.CheckedChanged += delegate {
            if (!Preferences.Save(key, box.Checked ? "1" : "0"))
                serviceNotice.Text = "Не удалось сохранить выбор. Проверьте права на папку приложения.";
        };
        return box;
    }

    private void AddTrayControls()
    {
        trayState = new ToolStripMenuItem { Enabled = false };
        trayMenu.Items.Insert(0, trayState);
        trayDns = new ToolStripMenuItem();
        trayDns.Click += async delegate { await ToggleDnsAsync(); };
        trayMenu.Items.Add(trayDns);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayCheck = new ToolStripMenuItem("Проверить подключение");
        trayCheck.Click += async delegate { await DiagnoseNetworkAsync(false, true); };
        trayMenu.Items.Add(trayCheck);
        trayRepair = new ToolStripMenuItem("Исправить проблемы");
        trayRepair.Click += async delegate { OpenWindow(); await HelpAsync(null); };
        trayMenu.Items.Add(trayRepair);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Opening += delegate {
            trayState.Text = (activeChoice == null ? status.Text : Friendly(activeChoice.DisplayName)) +
                "  ·  " + dnsState.Text;
            trayAction.Text = run == null ? action.Text : "Остановить ALT";
            trayDns.Text = dnsShortcut.Text;
            trayDns.Enabled = dnsShortcut.Enabled;
            trayCheck.Enabled = repeat.Enabled && diagnosing == null;
            trayRepair.Enabled = fix.Enabled;
        };
    }

    private Icon dotIcon;
    private Color dot;
    private void UpdateTrayIcon()
    {
        if (tray == null) return;
        Color next = status.ForeColor == Error || dnsMismatch || dnsReadError || status.ForeColor == theme.Warning ?
            Color.Gold : run != null || dnsOverride != null ? Color.SpringGreen : Color.Silver;
        if (dot == next) return;
        using (var bitmap = new Bitmap(32,32))
        {
            using (var g = Graphics.FromImage(bitmap))
            using (var brush = new SolidBrush(next))
            {
                Art.Logo(g, 32);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillEllipse(Brushes.Black, 17,17,15,15);
                g.FillEllipse(brush, 19,19,11,11);
            }
            IntPtr h = bitmap.GetHicon();
            try {
                var old = dotIcon;
                dotIcon = (Icon)Icon.FromHandle(h).Clone();
                tray.Icon = dotIcon;
                if (old != null) old.Dispose();
                dot = next;
            }
            finally { DestroyIcon(h); }
        }
    }

    private void UpdateHelpers(bool canEdit)
    {
        UpdateTrayIcon();
        fix.Visible = run != null || readings.Any(r => !r.Passed && r.Probe.IsPrimary);
        fix.Enabled = canEdit && !HasPendingGames;
        foreach (var button in helpButtons) button.Enabled = fix.Enabled;
        resultAdvice.Text = HasPendingGames ? "Сначала примените или отмените выбор игр." :
            readings.Any(r => r.Dns && r.Probe.IsPrimary) && dnsOverride == null && !dnsReadError && DnsNetworkSwitch.CanSetDns ?
                "Адреса не найдены. Попробуйте включить DoH." :
            readings.Any(r => !r.Passed && r.Probe.IsPrimary) ? "Есть проблемы. Проверим, что можно исправить." :
            readings.Length == 0 ? "Результаты появятся после запуска." :
                "Если сайт не открывается, повторите проверку или попробуйте другой ALT.";
    }

    private FlowButton selfCheckButton, selfCheckShortcut;
    private bool checkingSystem;

    private static string FileStatus(string path)
    {
        try { return new FileInfo(path).Length == 0 ? "пуст" : "на месте"; }
        catch (FileNotFoundException) { return "отсутствует"; }
        catch (DirectoryNotFoundException) { return "отсутствует"; }
        catch (IOException) { return "недоступен"; }
        catch (UnauthorizedAccessException) { return "недоступен"; }
    }

    private string CheckPackage(PresetChoice choice)
    {
        bool complete;
        return CheckPackage(choice, out complete);
    }

    private string CheckPackage(PresetChoice choice, out bool complete)
    {
        var problems = new List<string>();
        int total = 0, available = 0;
        using (var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("required-files.txt"))
        using (var reader = new StreamReader(stream))
        {
            string file;
            while ((file = reader.ReadLine()) != null)
            {
                string status = FileStatus(Path.Combine(directory, file));
                if (file.StartsWith("general", StringComparison.OrdinalIgnoreCase))
                {
                    total++;
                    if (status == "на месте") available++;
                }
                if (status != "на месте") problems.Add(file.Replace('/', '\\') + " — " + status);
            }
        }
        string report = "Штатные ALT · " + available + " из " + total;
        if (choice != null)
        {
            report += "\nВыбранный ALT · " + choice.Base + " — " + FileStatus(Path.Combine(directory, choice.Base));
            if (choice.Donor != null)
                report += "\nДонор · " + choice.Donor + " — " + FileStatus(Path.Combine(directory, choice.Donor));
        }
        complete = problems.Count == 0 && (choice == null ||
            (FileStatus(Path.Combine(directory, choice.Base)) == "на месте" &&
            (choice.Donor == null || FileStatus(Path.Combine(directory, choice.Donor)) == "на месте")));
        return report + (complete ? "\nВсе обязательные файлы на месте." :
            "\nПроверьте распаковку архива.\n" + string.Join("\n", problems));
    }

    private PresetChoice SelectedChoice()
    {
        if (activeChoice != null) return activeChoice;
        var named = configuredSelection as NamedProfile;
        if (named != null) return named.Choice;
        return configuredSelection == null || configuredSelection == presets.Items[0] ?
            null : new PresetChoice((string)configuredSelection);
    }

    private static string CheckDnsRecovery()
    {
        var dns = DnsNetworkSwitch.Load();
        if (dns == null) return "Нет незавершённого восстановления.";
        if (!dns.OwnedBySession || !dns.Confirmed)
            return "Обнаружена запись незавершённого восстановления. Проверьте DNS в разделе «Диагностика».";
        if (DnsNetworkSwitch.RequiresShutdown()) return "Защита DNS недоступна. Проверьте состояние DoH.";
        return dns.CurrentAdapter() ? "DoH активен в текущем сеансе. Защита работает." :
            "Адаптер или DNS изменился. Проверьте подключение в разделе «Диагностика».";
    }

    private string SelfCheckReport(PresetChoice choice, EngineRun owner, bool expectedStartup)
    {
        var report = new List<string>();
        report.Add(CheckPackage(choice));
        report.Add("ALT · " + (presetNames.Length == 0 ? "Пресеты не найдены. Распакуйте архив целиком." :
            choice == null ? "Автоподбор · " + presetNames.Length + " вариантов" : choice.DisplayName));
        try
        {
            var external = ExternalFlowseal.Detect(owner);
            bool running = owner != null && !owner.HasExited && owner.HasRunningEngine();
            report.Add("Движок · " + (owner == null ? "Остановлен" : running ? "Работает" : "Процесс не найден"));
            report.Add("Конфликты · " + (external.ActiveServices.Length > 0 ?
                "Активная служба Flowseal. Нажмите «Старт», чтобы переключиться." : external.EngineRunning ?
                "Обнаружен другой движок. Закройте другую копию Flowseal." : "Других движков и активных служб не обнаружено."));
        }
        catch (Exception) { report.Add("Движок и службы · Не удалось проверить состояние Windows."); }
        try { report.Add("DNS · " + CheckDnsRecovery()); }
        catch (Exception) { report.Add("DNS · Не удалось прочитать состояние восстановления. Проверьте раздел «Диагностика»."); }
        try { report.Add("Автозапуск · " + LogonStartup.Inspect(expectedStartup)); }
        catch (Exception) { report.Add("Автозапуск · Не удалось прочитать задачу Windows."); }
        string trace = Preferences.Read("logon");
        report.Add("Последний автозапуск Zapret Portable · местное время и миллисекунды с запуска приложения\n" +
            (trace.Length == 0 ? "Записей пока нет." : trace));
        return string.Join("\n\n", report);
    }

    private async Task ShowSelfCheckAsync()
    {
        if (checkingSystem || !selfCheckButton.Enabled || exitRequested) return;
        var choice = SelectedChoice();
        var owner = run;
        bool expected = startupEnabled;
        checkingSystem = true;
        UpdateAction();
        try
        {
            string report = await Task.Run(() => SelfCheckReport(choice, owner, expected));
            if (!exitRequested && !IsDisposed)
                ShowText("Самопроверка", report);
        }
        finally
        {
            checkingSystem = false;
            if (!exitRequested && !IsDisposed) UpdateAction();
        }
    }

    private FlowButton restoreBackup;
    private bool CanSaveBackup
    {
        get
        {
            return activeChoice != null && run != null && !HasPendingGames && restoreBackup.Enabled &&
                checkedDnsMode != null && checkedDnsMode == CurrentDnsMode &&
                (activeChecks & NetworkDiagnostics.Expected(activeGames)) == NetworkDiagnostics.Expected(activeGames);
        }
    }

    private void ShowHistory()
    {
        string summary = "Сохраните резерв после успешной проверки всех адресов. Для каждой сети хранится один резерв.\n";
        try
        {
            string error;
            var backup = AutoPreset.LoadBackup(AutoPreset.NetworkKey(), presetNames, out error);
            summary += error ?? (backup == null ? "Для этой сети резерв ещё не сохранён." : "Резерв этой сети · " + backup.Summary);
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            summary += "Не удалось определить сеть.";
        }
        ShowText("История", summary + "\n\n" + Preferences.Read("events"), history: true);
    }

    private string SaveBackup()
    {
        try
        {
            string network = AutoPreset.NetworkKey();
            if (!CanSaveBackup || network == null || checkedNetwork != network)
                return "Сначала проверьте текущее подключение.";
            string mode = AutoPreset.DnsMode(DnsNetworkSwitch.Load());
            if (mode == null || mode != checkedDnsMode || mode != AutoPreset.DnsMode(dnsOverride))
                return "DNS изменился. Повторите проверку подключения.";
            if (!AutoPreset.SaveBackup(network, activeChoice, activeGames, mode))
                return "Не удалось записать резерв. Проверьте права на папку приложения.";
            Preferences.Record("Сохранён резерв · " + activeChoice.Base + (GamesAvailable ? " · " + GameProfiles.Names(activeGames) : "") + " · " + mode);
            return "Резерв этой сети сохранён.";
        }
        catch (Exception)
        {
            return "Не удалось проверить сеть или DNS. Повторите проверку подключения.";
        }
    }

    private async Task<bool> ChangeBackupDnsAsync(string network, string mode, RobloxDnsAlternative.Resolver provider)
    {
        if (exitRequested || AutoPreset.NetworkKey() != network) return false;
        if (dnsOverride != null)
            await ToggleDnsAsync();
        if (exitRequested || dnsReadError || AutoPreset.NetworkKey() != network || dnsOverride != null)
            return false;
        if (provider != null)
            await ToggleDnsAsync(provider);
        return !exitRequested && AutoPreset.NetworkKey() == network && AutoPreset.DnsMode(dnsOverride) == mode;
    }

    private async Task RestoreBackupAsync()
    {
        if (!restoreBackup.Enabled || exitRequested) return;
        try
        {
            string network = AutoPreset.NetworkKey();
            string errorMessage;
            var backup = AutoPreset.LoadBackup(network, presetNames, out errorMessage);
            if (errorMessage != null)
            {
                SetStatus("Резерв не применён", errorMessage, Error);
                return;
            }
            if (!GamesAvailable && backup != null && (backup.Games != Reachable.None || backup.Choice.IsRobloxRule))
            {
                ShowText("Резерв", "В резерве есть игровые настройки. Их можно будет вернуть, когда откроется раздел «Игры».", false);
                return;
            }
            if (backup == null)
            {
                ShowText("Резерв", "Для этой сети нет доступного резерва. После успешной проверки откройте «История» и нажмите «Сохранить резерв».", false);
                return;
            }
            if (run == null)
            {
                var external = RefreshExternal();
                if (external == null || external.BlocksStart)
                {
                    SetStatus("Резерв не запущен", "Проверьте другие экземпляры Flowseal и службы Windows.", Error);
                    return;
                }
            }
            string originalMode = AutoPreset.DnsMode(DnsNetworkSwitch.Load());
            if (originalMode == null || originalMode != AutoPreset.DnsMode(dnsOverride))
            {
                SetStatus("Проверьте DNS", "Состояние DNS изменилось. Повторите проверку сети.", theme.Warning);
                return;
            }
            bool changeDns = originalMode != backup.Mode;
            var originalProvider = RobloxDnsAlternative.Resolvers.FirstOrDefault(r => dnsOverride != null && r.Name == dnsOverride.Provider);
            if (changeDns && Ask("Вернуть резерв", backup.Choice.DisplayName + (GamesAvailable ? " · Игры: " + GameProfiles.Names(backup.Games) : "") +
                "\nСменить DNS с «" + originalMode + "» на «" + backup.Mode + "» и проверить резерв?",
                "Изменить DNS и проверить", "Отмена") != 0) return;
            if (exitRequested || AutoPreset.NetworkKey() != network || !restoreBackup.Enabled) return;
            bool applied = false;
            try
            {
                bool ready = !changeDns || await ChangeBackupDnsAsync(network, backup.Mode, backup.Resolver);
                if (ready && run == null)
                    await SelectPresetAsync(backup.Games, backup: backup.Choice);
                else if (ready)
                    await SwitchConfigurationAsync(presets.Items[0], backup.Games, restore: backup.Choice, fromBackup: true);
                applied = run != null && activeChoice == backup.Choice && AutoPreset.NetworkKey() == network;
                if (applied)
                    Preferences.Record("Вернули резерв · " + backup.Choice.Base + " · " + backup.Mode);
            }
            catch (Exception error)
            {
                if (!exitRequested) Preferences.Record("Не удалось применить резерв");
                if (!changeDns) throw;
                if (exitRequested) return;
                SetStatus("Ошибка возврата резерва", error.Message, Error);
            }
            if (!applied && !exitRequested)
            {
                bool restored = !changeDns || AutoPreset.DnsMode(dnsOverride) == originalMode ||
                    await ChangeBackupDnsAsync(network, originalMode, originalProvider);
                SetStatus("Резерв не применён", restored ? "Проверьте доступность адресов в «Проверках»." :
                    "Не удалось вернуть прежний режим DNS. Проверьте раздел «Диагностика».", theme.Warning);
            }
        }
        catch (Exception error)
        {
            if (!exitRequested) SetStatus("Ошибка возврата резерва", error.Message, Error);
        }
    }

    private void ShowSupportReport()
    {
        ShowText("Отчёт для помощи", SupportReport());
    }

    // Share only known diagnostic fields. Raw exceptions, paths and adapter details stay local.
    private static string SupportReading(ProbeResult row)
    {
        var reasons = System.Text.RegularExpressions.Regex.Matches(row.Detail ?? "",
            @"тайм-аут|ошибка TLS|ошибка соединения|неожиданный ответ HTTP \d{3}|HTTP \d{3}")
            .Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value).Distinct();
        string reason = row.Passed || row.Dns ? "" : string.Join(", ", reasons);
        return row.Probe.Name + " — " + row.State + (reason.Length == 0 ? "" : " · " + reason);
    }

    private string SupportReport()
    {
        var build = typeof(MainWindow).Assembly.GetCustomAttributes(
            typeof(System.Reflection.AssemblyConfigurationAttribute), false)
            .Cast<System.Reflection.AssemblyConfigurationAttribute>().FirstOrDefault();
        string dns = changingDns ? "Идёт настройка DNS" : dnsReadError ? "Состояние DNS неизвестно" :
            dnsMismatch ? "Подключение изменилось" : CurrentDnsMode ?? "Состояние DNS не подтверждено";
        var lines = new List<string> {
            "Zapret Portable " + ProductRelease.Version + (build == null ? "" : " · копия " + build.Configuration) +
                "   /   Windows " + Environment.OSVersion.Version,
            "Состояние · " + status.Text,
            "ALT · " + (activeChoice != null ? Friendly(activeChoice.DisplayName) :
                selection != null || run != null ? "Идёт запуск" : "Остановлен"),
            "Игры · " + GameProfiles.Names(activeChoice == null ? SelectedGames() : activeGames),
            "DNS · " + dns
        };
        if (!string.IsNullOrEmpty(dnsOutcome)) lines.Add("Последнее действие с DNS · " + dnsOutcome);
        if (!string.IsNullOrEmpty(saveWarning.Text)) lines.Add(saveWarning.Text);
        if (presetAudit != null) lines.Add("\n" + presetAudit.Summary());
        if (changingDns || networkPending || readings.Length == 0 || checkedDnsMode == null || checkedDnsMode != CurrentDnsMode)
            lines.Add("\nАктуальных результатов HTTPS пока нет.");
        else
        {
            var sites = readings.Where(r => (r.Probe.Check & Reachable.MainSites) != 0).ToArray();
            lines.Add("\nОсновные проверки · " + sites.Count(r => r.Passed) + " из " + sites.Length +
                " · " + measuredAt.ToString("dd.MM.yyyy HH:mm:ss"));
            foreach (var group in new[] { Reachable.DiscordSites, Reachable.YouTubeSites, Reachable.GoogleSites, Reachable.CloudflareSites })
            {
                var rows = sites.Where(r => (r.Probe.Check & group) != 0).ToArray();
                if (rows.Length == 0) continue;
                lines.Add(rows[0].Probe.Name.Split('·')[0].Trim() + " · " + rows.Count(r => r.Passed) + " из " + rows.Length);
                if (group == Reachable.YouTubeSites)
                    lines.Add("Главная страница и воспроизведение видео в оценку не входят.");
                lines.AddRange(rows.Where(r => group == Reachable.YouTubeSites || !r.Passed).Select(SupportReading));
            }
            var games = readings.Where(r => r.Probe.IsPrimary && (r.Probe.Check & Reachable.MainSites) == 0).ToArray();
            if (games.Length != 0)
            {
                lines.Add("\nПроверки игр · " + games.Count(r => r.Passed) + " из " + games.Length);
                lines.AddRange(games.Where(r => !r.Passed).Select(SupportReading));
            }
            lines.Add("\nДополнительные проверки");
            lines.AddRange(readings.Where(r => !r.Probe.IsPrimary).Select(SupportReading));
        }
        return string.Join("\n", lines);
    }

    private int Ask(string title, string note, params string[] answers)
    {
        int selected = -1;
        using (var form = new Form { Text = title, ClientSize = new Size(520, 134 + answers.Length * 48),
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font,
            AutoScaleDimensions = new SizeF(96,96), AutoScaleMode = AutoScaleMode.Dpi })
        {
            Caption(form, note, 23, 8, 474, 103, 11, "");
            for (int i = 0; i < answers.Length; ++i)
            {
                int index = i;
                ButtonAt(form, answers[i], 20, 114 + i * 48, 480, 41,
                    delegate { selected = index; form.Close(); }, i == 0 ? "primary" : "");
            }
            theme.Apply(form);
            form.ShowDialog(this);
        }
        return selected;
    }

    internal static NetworkProbe[] ExtraChecks(GameProfile game, int issue)
    {
        string[] hosts;
        if (game.Name == "Roblox")
            hosts = issue == 6 ? new string[0] : issue == 1 ? new[] { "auth.roblox.com", "users.roblox.com" } :
                new[] { "games.roblox.com", "clientsettingscdn.roblox.com" };
        else if (game.Name == "Apex Legends")
            hosts = issue == 1 ? new[] { "accounts.ea.com" } : game.Exclude.Split(',');
        else if (game.Name == "PUBG")
            hosts = issue == 1 ? new[] { "accounts.krafton.com" } : new[] { "pubg.com", "playbattlegrounds.com" };
        else hosts = issue == 1 ? new[] { "account.battle.net" } : new[] { "battle.net", "us.battle.net" };
        return hosts.Select(h => new NetworkProbe(Reachable.None,h,"https://" + h + "/",null)).ToArray();
    }

    private void StopRepairForDns()
    {
        InvalidateMeasurements();
        SetStatus("Исправление остановлено", dnsMessage == ConsentNetworkChanged ? ConsentNetworkChanged :
            "Проверьте состояние DNS в разделе «Диагностика» перед сменой ALT.", theme.Warning);
        UpdateAction();
    }

    private int RepairAlt()
    {
        return activeChoice == null ? Usage.Names.Length :
            activeChoice.Donor == null ? Usage.Id(activeChoice.Base) : Usage.Names.Length - 1;
    }

    private int RepairDns()
    {
        return changingDns || CurrentDnsMode == null ? 0 : dnsOverride == null ? 1 :
            dnsOverride.Provider == "Cloudflare" ? 2 : dnsOverride.Provider == "Google Public DNS" ? 3 :
            dnsOverride.Provider == "Quad9" ? 4 : 0;
    }

    private async Task HelpAsync(GameProfile game)
    {
        if (!fix.Enabled || exitRequested) return;
        if (game != null) { await CheckConnectionAsync(game); return; }
        int before = RepairAlt(), dns = RepairDns();
        bool passed = false;
        try { await CheckConnectionAsync(null, () => passed = true); }
        finally
        {
            if (!IsDisposed && !portableFolderLost)
                usage.Repair(before, RepairAlt(), dns, RepairDns(), passed);
        }
    }

    private static string RepairNetwork()
    {
        try { return AutoPreset.NetworkKey(); }
        catch (System.Net.NetworkInformation.NetworkInformationException) { return null; }
    }

    // A successful probe cannot confirm playback. Only an explicit answer may change the saved choice.
    private async Task OfferAlternativeAsync()
    {
        var original = activeChoice;
        var owner = run;
        var games = activeGames;
        var mode = configuredSelection;
        var network = RepairNetwork();
        var dns = CurrentDnsMode;
        int count = readings.Count(r => r.Probe.IsPrimary);
        string note = "Все проверки пройдены (" + count + "/" + count + "). Если сайт или видео не открывается, " +
            "можно попробовать другой ALT. Связь временно прервётся. Без подтверждения вернём прежний вариант.";
        if (Ask("Исправить подключение", note, "Попробовать другой ALT", "Оставить текущий") != 0)
        {
            if (owner == run && !exitRequested) resultAdvice.Text = "Оставили текущий ALT. Если проблема повторится, можно попробовать другой ALT.";
            return;
        }
        if (exitRequested || owner != run || activeChoice != original || mode != configuredSelection || !fix.Enabled) return;
        if (network == null || network != RepairNetwork() || dns == null || dns != CurrentDnsMode)
        {
            resultAdvice.Text = "Сеть или DNS изменились. Повторите проверку.";
            return;
        }
        var skipped = new HashSet<string> { original.Base };
        while (!exitRequested && activeChoice != null)
        {
            PresetResult trial = null;
            await SwitchConfigurationAsync(presets.Items[0], games, repair: skipped, previewRepair: x => trial = x);
            if (exitRequested || activeChoice == null) return;
            if (trial == null || run != trial.Run || !Visible || network != RepairNetwork() || dns != CurrentDnsMode) break;
            bool manual = mode != presets.Items[0];
            int answer = Ask("Исправить подключение", "Сейчас работает " + Friendly(activeChoice.Base) +
                ". Проверьте сайт или видео. Проблема решена?" +
                (manual ? " При подтверждении закрепим этот ALT вручную." : " При подтверждении сохраним автоподбор."),
                "Да, всё работает", "Нет, попробовать другой ALT", "Вернуть исходные настройки");
            if (exitRequested || run != trial.Run || activeChoice != trial.Choice) return;
            if (network != RepairNetwork() || dns != CurrentDnsMode) break;
            if (answer == 1) continue;
            if (answer != 0) break;
            try
            {
                CommitConfiguration(manual ? (object)trial.Choice.Base : mode, games);
                if (!manual)
                {
                    try { AutoPreset.Remember(trial, games, presetAudit); }
                    catch (System.Net.NetworkInformation.NetworkInformationException) { presetAudit.SaveFailed("историю ALT"); }
                }
                undoChoice = original;
                undoGames = games;
                UpdateAction();
                Preferences.Record("Исправить подключение · пользователь подтвердил работу");
                return;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is InvalidOperationException ||
                    error is InvalidDataException)) throw;
                Preferences.Record("Исправить подключение · не удалось сохранить выбор");
                break;
            }
        }
        if (!exitRequested && activeChoice != null && activeChoice != original)
            await SwitchConfigurationAsync(presets.Items[0], games, restore: original, previewRepair: x => {});
    }

    private async Task CheckConnectionAsync(GameProfile game, Action passed = null)
    {
        string title = game == null ? "Исправить подключение" : game.Name;
        int issue = -1;
        if (game != null)
        {
            if ((game.Checks & (run == null ? SelectedGames() : activeGames)) == 0)
            {
                SetGameBoxes(SelectedGames() | game.Checks);
                ChangeGames();
                ShowPage(5);
                gamesNote.Text = title + " добавлена к выбору. " +
                    (run == null ? "Нажмите «Старт» на обзоре." : "Нажмите «Применить игры».");
                return;
            }
            string[] issues = { "Не открывается сайт", "Не получается войти", "Игра не запускается",
                "Не удаётся подключиться к матчу", "Высокий пинг или рывки", "Другая проблема" };
            if (game.Name == "Roblox") issues = issues.Concat(new[] { "Не загружаются картинки" }).ToArray();
            issue = Ask(title, "Что не работает? Проверим доступные адреса. Вход и матч можно подтвердить только в игре.", issues);
            if (issue < 0) return;
            Preferences.Record(title + " · " + issues[issue]);
            if (issue == 4) { ShowPage(3); await DiagnoseNetworkAsync(); return; }
        }
        ShowPage(0);
        var baseline = await DiagnoseNetworkAsync(false, true);
        if (baseline != null && !exitRequested && !IsDisposed && CurrentDnsMode == null)
        {
            StopRepairForDns();
            return;
        }
        if (baseline == null || !Visible || exitRequested || !fix.Enabled || readings.Length == 0) return;
        var extra = game == null ? new NetworkProbe[0] : ExtraChecks(game, issue);
        bool addressFailure = false;
        if (extra.Length != 0)
        {
            using (var cancel = new System.Threading.CancellationTokenSource())
            {
                diagnosing = cancel;
                UpdateAction();
                try
                {
                    var first = await NetworkDiagnostics.MeasureAsync(extra, cancel.Token);
                    var second = await NetworkDiagnostics.MeasureAsync(extra, cancel.Token);
                    cancel.Token.ThrowIfCancellationRequested();
                    if (exitRequested || !Visible) return;
                    addressFailure = first.Zip(second, (x,y) => x.DnsFailed && y.DnsFailed).Any(v => v);
                    string details = string.Join("\n", extra.Select((p,i) => p.Name + " · " +
                        first[i].Describe() + " / " + second[i].Describe()));
                    checkDetails += "\n\n" + details;
                    if (Ask(title, details + "\nHTTP 403 и 404 подтверждают только связь с сервером. Вход и матч проверьте в игре.",
                        "Продолжить", "Закрыть") != 0) return;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception) { Preferences.Record("Дополнительная проверка не завершена"); return; }
                finally { diagnosing = null; if (!IsDisposed) UpdateAction(); }
            }
        }
        if (exitRequested || !fix.Enabled) return;
        if ((addressFailure || readings.Any(r => r.Dns && r.Probe.IsPrimary)) && dnsOverride == null && dnsShortcut.Enabled && !dnsReadError)
        {
            int dns = Ask(title, "Windows не нашла часть адресов. Попробуйте DoH. Он изменит DNS текущего подключения до выхода из программы. Проверки повторятся автоматически.",
                "Включить DoH и проверить", "Оставить текущий DNS", "Закрыть");
            if (dns < 0 || dns == 2) return;
            if (dns == 0)
            {
                additionalDnsTargets = extra;
                bool completed;
                try { completed = await ToggleDnsAsync(baseline: baseline); }
                finally { additionalDnsTargets = null; }
                if (exitRequested || IsDisposed) return;
                if (!completed || CurrentDnsMode == null)
                {
                    StopRepairForDns();
                    return;
                }
            }
        }
        if (!Visible || exitRequested || !fix.Enabled) return;
        if (run == null || activeChoice == null) { ShowPage(6); return; }
        var missed = readings.Where(r => !r.Passed && r.Probe.IsPrimary)
            .Select(r => r.Probe.Name).ToArray();
        if (game == null && missed.Length == 0)
        {
            if (passed != null) passed();
            await OfferAlternativeAsync();
            return;
        }
        if (!readings.Any(r => r.Passed && (r.Probe.Check & Reachable.MainSites) != 0) &&
            readings.Where(r => (r.Probe.Check & Reachable.Controls) != 0).All(r => !r.Passed))
        {
            resultAdvice.Text = "Проверьте интернет. Контрольные адреса не отвечают.";
            return;
        }
        string note = missed.Length == 0 ? "Сервисы отвечают. Проверьте работу в приложении." :
            "Не подтверждено · " + string.Join(", ", missed.Take(2)) + ".";
        var options = new List<string> { "Попробовать другие ALT по рейтингу", "Показать проверки" };
        if (undoChoice != null) options.Add("Вернуть " + Friendly(undoChoice.Base) + (GamesAvailable ? " и прежние игры" : ""));
        options.Add("Закрыть");
        int answer = Ask(title, note + " Поиск временно остановит текущий ALT. Если замены нет, вернём его.", options.ToArray());
        if (answer == 1) { ShowPage(6); return; }
        if (answer == 2 && undoChoice != null)
        {
            await SwitchConfigurationAsync(presets.Items[0], undoGames, restore: undoChoice);
            return;
        }
        if (answer != 0 || activeChoice == null) return;
        var original = activeChoice;
        var originalGames = activeGames;
        var skipped = new HashSet<string> { original.Base };
        while (!exitRequested && activeChoice != null)
        {
            var before = activeChoice;
            await SwitchConfigurationAsync(presets.Items[0], activeGames, repair: skipped);
            if (activeChoice == null || exitRequested || !Visible) return;
            if (activeChoice.Base == before.Base)
            {
                if (before.Base != original.Base)
                    await SwitchConfigurationAsync(presets.Items[0], originalGames, restore: original);
                return;
            }
            undoChoice = original;
            undoGames = originalGames;
            int actionIndex = Ask(title, "Сейчас работает " + Friendly(activeChoice.Base) +
                ". Проверьте подключение. Проблема решена?",
                "Да, всё работает", "Нет, попробовать другой ALT", "Вернуть исходные настройки");
            if (actionIndex == 1) continue;
            if (actionIndex == 2)
                await SwitchConfigurationAsync(presets.Items[0], originalGames, restore: original);
            if (actionIndex == 0) Preferences.Record(title + " · пользователь подтвердил работу");
            return;
        }
    }
}
