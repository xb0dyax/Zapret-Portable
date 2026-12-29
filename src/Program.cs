using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class LogonTrace
{
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly List<string> stages = new List<string>();

    internal void Mark(string stage)
    {
        stages.Add(string.Format("{0:dd.MM.yyyy HH:mm:ss.fff}   +{1} мс   {2}", DateTime.Now, clock.ElapsedMilliseconds, stage));
        Preferences.Save("logon", string.Join("\r\n", stages));
    }
}

internal static class Program
{
    internal static ReleasePackage PendingUpdate;
    private const string UpdateReceipt = "ZAPRET_PORTABLE_PREVIOUS_IMAGE";

    internal static void ConfigureInstallation(string action)
    {
        bool remove = action == "--remove-startup";
        bool enable = action == "--setup-startup-on";
        if (!remove && action != "--setup-startup-off" && !enable)
            throw new ArgumentException("Неизвестный параметр установки.");
        if (!remove && !Preferences.Save("startup", enable ? "1" : "0"))
            throw new IOException("Не удалось сохранить выбор автозапуска.");
        LogonStartup.Configure(enable, false);
    }

    private static void ApplyUpdate(ReleasePackage package)
    {
        string exe = Application.ExecutablePath;
        if (DnsNetworkSwitch.Load() != null || !string.Equals(Path.GetFileName(exe), ReleasePackage.Launcher, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Проверьте возврат DNS и имя файла программы.");
        package.Install(Path.GetDirectoryName(exe), false, delegate(string staged)
        {
            if (System.Reflection.AssemblyName.GetAssemblyName(staged).Version.ToString(3) != package.Version)
                throw new InvalidDataException("Версия файла не совпадает с версией выпуска.");
        }, delegate
        {
            var start = new System.Diagnostics.ProcessStartInfo(exe, "--after-update")
                { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
            if (package.PreviousLauncher != null)
                start.EnvironmentVariables[UpdateReceipt] = package.PreviousLauncher;
            using (var next = System.Diagnostics.Process.Start(start))
                if (next == null) throw new IOException("Не удалось запустить обновление.");
        });
    }

    [STAThread]
    private static void Main(string[] args)
    {
        bool startInTray = args.Length == 1 && args[0] == LogonStartup.Argument;
        bool firstInstance;
        using (var instance = new Mutex(true, @"Local\FlowsealPortable-Launcher", out firstInstance))
        {
            if (args.Length == 1 && (args[0] == "--setup-startup-on" ||
                args[0] == "--setup-startup-off" || args[0] == "--remove-startup"))
            {
                try
                {
                    if (!firstInstance) throw new InvalidOperationException("Сначала выйдите из Zapret Portable.");
                    ConfigureInstallation(args[0]);
                }
                catch (Exception error)
                {
                    Environment.ExitCode = 1;
                    MessageBox.Show(error.Message, "Автозапуск Zapret Portable", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally { if (firstInstance) instance.ReleaseMutex(); }
                return;
            }
            if (!firstInstance && args.Length == 1 && args[0] == "--after-update")
            {
                try { if (!instance.WaitOne(30000)) return; }
                catch (AbandonedMutexException) { }
            }
            else if (!firstInstance && (startInTray || !Session.Acquire(instance))) return;
            Task cleanup = null;
            if (args.Length == 1 && args[0] == "--after-update")
            {
                string receipt = Environment.GetEnvironmentVariable(UpdateReceipt);
                Environment.SetEnvironmentVariable(UpdateReceipt, null, EnvironmentVariableTarget.Process);
                string root = Path.GetDirectoryName(Application.ExecutablePath);
                cleanup = Task.Run(() => ReleasePackage.CleanPrevious(root, receipt));
            }
            var trace = startInTray ? new LogonTrace() : null;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                using (var window = new MainWindow(startInTray, trace))
                using (var session = new Session(window))
                    Application.Run(window);
            }
            finally
            {
                try
                {
                    DnsNetworkSwitch.EndSession();
                    if (cleanup != null) cleanup.Wait(2500);
                    if (PendingUpdate != null) ApplyUpdate(PendingUpdate);
                }
                catch (Exception error)
                {
                    MessageBox.Show(error.Message, "Завершение работы Zapret Portable", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally { instance.ReleaseMutex(); }
            }
        }
    }
}

internal sealed partial class MainWindow : Form
{
    private WindowTheme theme;
    private Color Muted { get { return theme.Muted; } }
    private Color Error { get { return theme.Error; } }
    private readonly string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "flowseal");
    private readonly NotifyIcon tray;
    private readonly ToolStripMenuItem trayAction;
    private readonly System.Windows.Forms.Timer monitor;
    private readonly ContextMenuStrip trayMenu;
    private readonly string[] presetNames;
    private readonly List<NamedProfile> profiles = new List<NamedProfile>();
    private CancellationTokenSource selection;
    private CancellationTokenSource diagnosing;
    private readonly System.Windows.Forms.Timer dnsSafety = new System.Windows.Forms.Timer { Interval = 2000 };
    private bool changingDns;
    private EngineRun run;
    private readonly Usage usage = new Usage();
    private DateTime benchmarkAt, pingAt;
    private DateTime startedAt;
    private bool stopping;
    private bool driverCleanupNeeded;
    private bool switchingService;
    private bool switchingConfiguration;
    private bool restoringConfiguration;
    private bool exitRequested;
    private bool hideOnStartup;
    private bool startupEnabled;
    private bool updatingStartup;
    private string checkDetails;
    private string networkDetails;
    private string activeDohDetails;
    private DnsNetworkSwitch dnsOverride;
    private PresetAudit presetAudit;
    private string profileStoreError;
    private object configuredSelection;
    private bool applyingProfile;
    private PresetChoice lastWorkingChoice;
    private Reachable lastWorkingGames;
    private EngineRun lastWorkingRun;
    private PresetChoice activeChoice;
    private Reachable activeGames;
    private Reachable activeChecks;


    // Adopt only ordinary settings. Never import DNS state or executable files.
    private static void ImportPreviousSettings()
    {
        string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlowsealPortable");
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FlowsealPortable");
        if (!Directory.Exists(old) || Directory.Exists(folder)) return;
        try
        {
            foreach (string file in new[] { "games.txt", "theme.txt", "profiles.xml" })
            {
                string source = Path.Combine(old, file);
                if (!File.Exists(source) || new FileInfo(source).Length > 1048576 ||
                    (File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) continue;
                Directory.CreateDirectory(folder);
                File.Copy(source, Path.Combine(folder, file), false);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private readonly LogonTrace logonTrace;

    internal MainWindow(bool startInTray, LogonTrace trace = null)
    {
        logonTrace = trace;
        ImportPreviousSettings();
        if (logonTrace != null) logonTrace.Mark("Запуск Zapret Portable при входе");
        hideOnStartup = startInTray;
        Text = ProductRelease.Title;
        StartPosition = FormStartPosition.CenterScreen;
        theme = WindowTheme.Load();
        BuildWindow();
        readyGames = GamesAvailable ? GameProfiles.Load(out gamesWarning) : Reachable.None;
        if (logonTrace != null) logonTrace.Mark("Настройки загружены");
        SetGameBoxes(readyGames);
        ResetGameResults();
        RefreshDnsMode(restoreInterrupted: true);
        if (logonTrace != null) logonTrace.Mark(dnsReadError ? "Ошибка проверки DNS" : "Проверка DNS завершена");
        dnsSafety.Tick += delegate { CheckDnsSafety(); };

        trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Открыть", null, delegate { OpenWindow(); });
        trayAction = new ToolStripMenuItem();
        trayAction.Click += async delegate { await ToggleRunAsync(); };
        trayMenu.Items.Add(trayAction);
        AddTrayControls();
        AddUpdateTrayItem();
        trayMenu.Items.Add("Выход", null, delegate { ConfirmExit(); });
        tray = new NotifyIcon { Icon = Icon, ContextMenuStrip = trayMenu, Visible = true };
        tray.MouseClick += TrayMouseClick;
        monitor = new System.Windows.Forms.Timer { Interval = 400 };
        networkDelay.Tick += async delegate { await CheckNetworkChangeAsync(); };
        monitor.Tick += delegate { Poll(); };
        var usageTimer = new System.Windows.Forms.Timer { Interval = 900000 };
        usageTimer.Tick += delegate { usage.Tick(); };
        Disposed += delegate { usageTimer.Dispose(); };
        usageTimer.Start();

        presetNames = Directory.Exists(directory)
            ? Directory.GetFiles(directory, "general*.bat").Select(Path.GetFileName)
                .Where(name => Regex.IsMatch(name, @"\Ageneral(?: \([A-Z0-9 ]+\))?\.bat\z"))
                .OrderBy(name => name == "general.bat" ? 0 : 1)
                .ThenBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray()
            : new string[0];
        if (presetNames.Length > 0)
        {
            presets.Items.Add("Автоподбор");
            presets.Items.AddRange(presetNames);
            presets.SelectedIndex = 0;
        }
        configuredSelection = presets.SelectedItem;
        LoadNamedProfiles();
        SetStatus(presetNames.Length > 0 ? "Остановлен" : "Нет пресетов",
            InitialStatus(), Muted);
        startup.Enabled = presetNames.Length > 0;
        if (startup.Enabled)
        {
            UpdateLogonSetting(startInTray ? (bool?)null : Preferences.Read("startup", "1") != "0", startInTray);
            WatchPortableFolder();
        }
        ShowPage(0);
        UpdateAction();
        if (!IsHandleCreated) CreateHandle();
        StartUpdateCheck();
        if (logonTrace != null) logonTrace.Mark(startupEnabled ? "Автозапуск подтверждён" : "Автозапуск недоступен");
    }

    private void ToggleTheme()
    {
        WindowTheme previous = theme;
        theme = new WindowTheme(!previous.Dark);
        status.ForeColor = status.ForeColor == previous.Good ? theme.Good :
            status.ForeColor == previous.Warning ? theme.Warning :
            status.ForeColor == previous.Error ? Error : Muted;
        serviceNotice.ForeColor = serviceNotice.ForeColor == previous.Error ? Error : Muted;

        foreach (Label label in cells.Values.Concat(new[] { dnsFeedback }))
            label.ForeColor = label.ForeColor == previous.Good ? theme.Good : label.ForeColor == previous.Error ? Error :
                label.ForeColor == previous.Warning ? theme.Warning : label.ForeColor == previous.Accent ? theme.Accent : Muted;
        railState.ForeColor = status.ForeColor;
        ShowPage(currentPage, false);
        try { theme.Save(); }
        catch (IOException) { ShowThemeSaveError(); }
        catch (UnauthorizedAccessException) { ShowThemeSaveError(); }
    }

    private void ShowThemeSaveError()
    {
        MessageBox.Show(this, "Тема изменена. Сохранить выбор для следующего запуска не удалось.", Text,
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void ShowText(string title, string content, bool allowCopy = true, bool history = false)
    {
        using (var dialog = new Form { Text = title, ClientSize = new Size(732, 510),
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, ShowInTaskbar = false, Font = Font,
            MinimumSize = new Size(465, 300), AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi })
        {
            var report = Put(dialog, new RichTextBox { ReadOnly = true, DetectUrls = false,
                BorderStyle = BorderStyle.None, Tag = "input", Text = (content ?? "").Replace("\r\n", "\n"),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom }, 18, 18, 696, 423);
            var copy = ButtonAt(dialog, "Скопировать", 18, 455, 205, 38, delegate(object sender, EventArgs args) {
                try { Clipboard.SetText(report.Text); ((Control)sender).Text = "Скопировано"; }
                catch (System.Runtime.InteropServices.ExternalException) { ((Control)sender).Text = "Повторить"; }
            });
            copy.Visible = allowCopy;
            copy.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            if (history)
            {
                var save = ButtonAt(dialog, "Сохранить резерв", 236, 455, 205, 38, delegate
                {
                    report.Text = SaveBackup() + "\n\n" + Preferences.Read("events");
                    report.Select(0, 0);
                });
                save.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
                save.Enabled = CanSaveBackup;
                hints.SetToolTip(save, "Сохраните ALT и DNS после успешной проверки.");
            }
            var close = ButtonAt(dialog, "Закрыть", 574, 455, 140, 38, delegate { dialog.Close(); }, "primary");
            close.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            dialog.ActiveControl = close;
            dialog.CancelButton = close;
            theme.Apply(dialog);
            report.Select(0, 0);
            dialog.ShowDialog(this);
        }
    }

    private void ShowConfiguration()
    {
        using (var dialog = new Form { Text = "Просмотр конфигураций", ClientSize = new Size(675, 510),
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi })
        {
            var choices = new PresetPicker { Left = 18, Top = 18, Width = 639, FormattingEnabled = true };
            choices.Format += delegate(object sender, ListControlConvertEventArgs e)
            {
                var choice = e.ListItem as PresetChoice;
                if (choice != null)
                    e.Value = "Активный · " + choice.DisplayName;
            };
            if (activeChoice != null)
                choices.Items.Add(activeChoice);
            choices.Items.AddRange(profiles.ToArray());
            choices.Items.AddRange(presetNames);
            var summary = new Label { Left = 18, Top = 53, Width = 639, Height = 85, AutoEllipsis = true, Tag = "muted" };
            var script = new TextBox { Left = 18, Top = 141, Width = 639, Height = 307, Multiline = true,
                WordWrap = false, ScrollBars = ScrollBars.Both, ReadOnly = true, Tag = "input",
                Font = new Font("Consolas", 9) };
            var close = new FlowButton { Left = 549, Top = 463, Width = 108, Height = 30, Text = "Закрыть",
                DialogResult = DialogResult.OK };
            choices.SelectedIndexChanged += delegate
            {
                if (choices.SelectedItem == null)
                    return;
                var named = choices.SelectedItem as NamedProfile;
                var current = choices.SelectedItem as PresetChoice;
                PresetChoice choice = named != null ? named.Choice :
                    current ?? new PresetChoice((string)choices.SelectedItem);
                Reachable games = named != null ? named.Games : current != null ? activeGames : SelectedGames();
                summary.Text = "База · " + choice.Base + (GamesAvailable ? "\nИгровые профили · " + GameProfiles.Names(games) : "") +
                    (choice.Donor == null ? "" : "\nБлок «" + choice.Block + "» взят из " + choice.Donor);
                try
                {
                    string source = choice.Donor == null ? File.ReadAllText(Path.Combine(directory, choice.Base)) :
                        choice.Compose(directory);
                    script.Text = source ?? "Не удалось прочитать персональную конфигурацию.";
                    script.Select(0, 0);
                }
                catch (IOException) { script.Text = "Файл конфигурации недоступен."; }
                catch (UnauthorizedAccessException) { script.Text = "Нет доступа к файлу конфигурации."; }
            };
            object initial = (object)activeChoice ?? configuredSelection;
            choices.SelectedIndex = choices.Items.IndexOf(initial ?? "");
            if (choices.SelectedIndex < 0 && choices.Items.Count != 0)
                choices.SelectedIndex = 0;
            if (choices.Items.Count == 0)
                script.Text = "Доступных конфигураций нет.";
            dialog.Controls.AddRange(new Control[] { choices, summary, script, close });
            dialog.CancelButton = close;
            theme.Apply(dialog);
            dialog.ShowDialog(this);
        }
    }

    private string InitialStatus()
    {
        if (presetNames.Length == 0)
            return "Распакуйте ZIP целиком и откройте приложение снова.";
        if (profileStoreError != null)
            return "Не удалось открыть каталог именованных профилей.";
        if (missingManual) return "Сохранённый ALT недоступен. Выберите другой ALT или нажмите «Старт» для автоподбора.";
        if (ManualPreset != null) return "Нажмите «Старт», чтобы запустить " + Friendly(ManualPreset) + ".";
        if (configuredSelection is NamedProfile) return "Нажмите «Старт», чтобы запустить выбранный профиль.";
        return "Нажмите «Старт». Программа сама подберёт подходящий ALT и проверит связь.";
    }

    protected override void SetVisibleCore(bool value)
    {
        if (value && hideOnStartup)
        {
            hideOnStartup = false;
            if (!IsHandleCreated)
                CreateHandle();
            if (logonTrace != null) logonTrace.Mark("Значок в трее готов");
            if (startupEnabled)
                BeginInvoke(new Action(async () => await StartAtLogonAsync()));
            base.SetVisibleCore(false);
            return;
        }
        bool enteringTray = Visible && !value;
        base.SetVisibleCore(value);
        if (enteringTray) BufferedGraphicsManager.Current.Invalidate();
    }

    private bool portableFolderLost;
    private FileSystemWatcher portableFiles;
    private void WatchPortableFolder()
    {
        try
        {
            portableFiles = new FileSystemWatcher(AppDomain.CurrentDomain.BaseDirectory);
            portableFiles.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName;
            portableFiles.Deleted += delegate { QueueFolderCheck(); };
            portableFiles.Renamed += delegate { QueueFolderCheck(); };
            portableFiles.Error += delegate { QueueFolderCheck(); };
            portableFiles.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                ex is System.ComponentModel.Win32Exception)) throw;
            // DNS has independent monitoring. Logon cleanup works without notifications.
        }
    }

    private void QueueFolderCheck()
    {
        try { BeginInvoke(new Action(CheckPortableFolder)); }
        catch (InvalidOperationException) { }
    }

    private void CheckPortableFolder()
    {
        if (exitRequested || IsDisposed) return;
        try
        {
            File.GetAttributes(Application.ExecutablePath);
            File.GetAttributes(directory);
            return;
        }
        catch (FileNotFoundException) {}
        catch (DirectoryNotFoundException) {}
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        // Exit through normal cancellation and Job cleanup. The logon task
        // independently verifies the drive and path before unregistering.
        exitRequested = true;
        portableFolderLost = true;
        if (!changingDns) DnsNetworkSwitch.EndSession();
        Close();
    }

    private bool UpdateLogonSetting(bool? enabled, bool background)
    {
        updatingStartup = true;
        try
        {
            startupEnabled = LogonStartup.Configure(enabled, background);
            startup.Text = "Запускать программу в трее";
            if (enabled.HasValue)
            {
                string choice = startupEnabled ? "1" : "0";
                bool saved = Preferences.Read("startup") == choice || Preferences.Save("startup", choice);
                startupWarning = saved ? null : "Выбор автозапуска не сохранён.";
                if (!saved) startup.Text += " · выбор не сохранён";
                UpdateSaveWarning();
            }
            return true;
        }
        catch (Exception error)
        {
            startup.Text = "Не удалось настроить автозапуск";
            hints.SetToolTip(startup, error.Message);
            Preferences.Record("Не удалось настроить автозапуск");
            return false;
        }
        finally
        {
            startup.Checked = startupEnabled;
            autoAlt.Enabled = startupEnabled;
            autoDoh.Enabled = startupEnabled && DnsNetworkSwitch.CanSetDns;
            updatingStartup = false;
        }
    }

    private readonly System.Windows.Forms.Timer networkDelay = new System.Windows.Forms.Timer { Interval = 3000 };
    private bool watchingNetwork, networkPending, resumed, waitingForLogon;
    private string checkedNetwork;
    private string checkedDnsMode;
    private DateTime measuredAt;
    private string CurrentDnsMode
    {
        get
        {
            return dnsReadError || dnsMismatch || (dnsOverride != null && (!dnsOverride.Confirmed || dnsOverride.Plain))
                ? null : AutoPreset.DnsModeLabel(dnsOverride);
        }
    }

    private void InvalidateMeasurements()
    {
        activeChecks = Reachable.None;
        lastWorkingRun = null;
        checkedDnsMode = null;
        checkDetails = null;
        ResetGameResults();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (watchingNetwork || theme == null) return;
        try
        {
            NetworkChange.NetworkAddressChanged += AddressChanged;
            watchingNetwork = true;
        }
        catch (NetworkInformationException)
        {
            Preferences.Record("Недоступны уведомления о смене сети");
        }
    }

    protected override void WndProc(ref Message message)
    {
        // WM_POWERBROADCAST / PBT_APMRESUMEAUTOMATIC also covers unattended wake.
        if (message.Msg == 0x218 && message.WParam.ToInt64() == 0x12)
            QueueNetworkCheck(true);
        base.WndProc(ref message);
    }

    private void AddressChanged(object sender, EventArgs e)
    {
        try { BeginInvoke(new Action(() => QueueNetworkCheck(false))); }
        catch (InvalidOperationException) { }
    }

    private void QueueNetworkCheck(bool wake)
    {
        if (retryOnConnection && !wake && !exitRequested && !IsDisposed)
            BeginInvoke(new Action(async () => await CheckUpdatesAsync(false)));
        if (exitRequested || IsDisposed || (!waitingForLogon && run == null && dnsOverride == null && selection == null))
            return;
        resumed |= wake;
        if (presetAudit != null) presetAudit.RankingPings.Clear();
        networkPending = true;
        networkDelay.Stop();
        networkDelay.Start();
    }

    private async Task CheckNetworkChangeAsync()
    {
        networkDelay.Stop();
        if (exitRequested || IsDisposed || !networkPending) return;
        if (selection != null || diagnosing != null || changingDns || switchingService || switchingConfiguration || stopping)
            return; // UpdateAction rearms the one-shot timer when the operation finishes.
        networkPending = false;
        bool wake = resumed;
        resumed = false;
        if (waitingForLogon && (!startupEnabled || (!autoAlt.Checked && !AutoDohRequested)))
            waitingForLogon = false;
        if (!waitingForLogon && run == null && dnsOverride == null) return;
        string network;
        try { network = AutoPreset.NetworkKey(); }
        catch (NetworkInformationException)
        {
            Preferences.Record("Не удалось определить подключение. Проверьте сеть вручную.");
            return;
        }
        if (network == null)
        {
            checkedNetwork = null;
            InvalidateMeasurements();
            SetStatus("Ждём сеть", "Проверим подключение после появления сети.", Muted);
            UpdateAction();
            return;
        }
        if (waitingForLogon)
        {
            await StartAtLogonAsync();
            return;
        }
        if (!wake && network == checkedNetwork) return;
        string reason = wake ? "После выхода из сна" : "После смены сети";
        Preferences.Record(reason + " · проверка подключения");
        await DiagnoseNetworkAsync(quick: true, backgroundReason: reason);
    }

    private bool AutoDohRequested { get { return DnsNetworkSwitch.CanSetDns && autoDoh.Checked; } }

    private async Task StartAtLogonAsync()
    {
        if (exitRequested || !startupEnabled || run != null || selection != null || switchingService)
            return;
        waitingForLogon = false;
        if (!autoAlt.Checked && !AutoDohRequested)
        {
            if (logonTrace != null) logonTrace.Mark("Автозапуск ALT и DoH выключен");
            return;
        }
        if (logonTrace != null) logonTrace.Mark("Проверка подключения");
        string network;
        try { network = AutoPreset.NetworkKey(); }
        catch (NetworkInformationException)
        {
            if (logonTrace != null) logonTrace.Mark("Ошибка определения сети");
            SetStatus("Автозапуск пропущен", "Не удалось определить подключение. Нажмите «Старт».", Muted);
            return;
        }
        if (network == null)
        {
            waitingForLogon = true;
            if (logonTrace != null) logonTrace.Mark("Ожидание сети");
            SetStatus("Ждём сеть", "Автозапуск продолжится после подключения к сети.", Muted);
            return;
        }
        if (logonTrace != null) logonTrace.Mark("Сеть доступна");
        if (AutoDohRequested && dnsOverride == null && !dnsReadError)
        {
            if (logonTrace != null) logonTrace.Mark("Запуск DoH");
            await ToggleDnsAsync();
            if (logonTrace != null) logonTrace.Mark(dnsOverride != null && dnsOverride.Confirmed ? "DoH включён" : "DoH не включён");
        }
        if (exitRequested || !startupEnabled || !autoAlt.Checked || run != null || selection != null) return;
        if (missingManual || profileStoreError != null)
        {
            SetStatus("Автозапуск пропущен", InitialStatus(), theme.Warning);
            return;
        }
        if (logonTrace != null) logonTrace.Mark("Проверка служб и движка");
        ExternalFlowseal external = RefreshExternal();
        if (external == null || external.BlocksStart)
        {
            if (logonTrace != null) logonTrace.Mark(external == null ? "Ошибка проверки служб" : "Конфликт с другим движком или службой");
            SetStatus("Автозапуск пропущен", external == null ? "Не удалось проверить службы Windows. Откройте «Самопроверка»." :
                external.ActiveServices.Length > 0 ? "Работает служба Flowseal. Нажмите «Старт», чтобы переключиться." :
                "Работает другой движок. Закройте другую копию Flowseal.", external == null ? Error : theme.Warning);
            return;
        }
        if (logonTrace != null) logonTrace.Mark("Поиск сохранённого ALT");
        if (ManualPreset != null)
        {
            if (stopping || changingDns || switchingConfiguration || driverCleanupNeeded || diagnosing != null) return;
            try
            {
                ShowCheckingResults(SelectedGames());
                StartManual(ManualPreset, SelectedGames());
            }
            catch (Exception error)
            {
                ResetGameResults();
                SetStatus("Ошибка запуска", StartupMessage(error), Error);
                if (presetAudit != null) presetAudit.Complete(detail.Text);
            }
            UpdateAction();
            return;
        }
        await SelectPresetAsync(SelectedGames(), true, configuredSelection as NamedProfile);
        if (logonTrace != null) logonTrace.Mark(run == null ? "ALT не запущен" :
            (activeChecks & NetworkDiagnostics.Expected(activeGames)) == NetworkDiagnostics.Expected(activeGames) ?
                "ALT запущен, все проверки пройдены" : "ALT запущен, часть проверок не пройдена");
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (run == null && selection == null && !switchingService)
            RefreshExternal();
    }

    private ExternalFlowseal RefreshExternal()
    {
        try
        {
            ExternalFlowseal external = ExternalFlowseal.Detect();
            bool hasServices = external.ActiveServices.Length + external.StoppedServices.Length != 0;
            serviceNotice.ForeColor = external.BlocksStart ? Error : Muted;
            if (external.ActiveServices.Length != 0)
                serviceNotice.Text = "Активная служба Flowseal · " + string.Join(", ", external.ActiveServices);
            else if (external.EngineRunning)
                serviceNotice.Text = "Уже запущен другой экземпляр Flowseal.";
            else if (hasServices)
                serviceNotice.Text = "Служба Flowseal остановлена · " + string.Join(", ", external.StoppedServices);
            else
                serviceNotice.Text = "Других служб Flowseal не обнаружено.";
            if (!external.BlocksStart && (status.Text == "Активна служба Flowseal" ||
                status.Text == "Работает другой движок" || status.Text == "Службы недоступны"))
                SetStatus("Остановлен", InitialStatus(), Muted);
            if (external.BlocksStart && run == null && selection == null && !waitingForLogon)
            {
                if (external.ActiveServices.Length > 0)
                    SetStatus("Активна служба Flowseal", "Нажмите «Старт», чтобы переключиться на портативную копию.", theme.Warning);
                else
                    SetStatus("Работает другой движок", "Закройте другую копию Flowseal через «Выход» в трее.", theme.Warning);
            }
            return external;
        }
        catch (Exception)
        {
            serviceNotice.ForeColor = Error;
            serviceNotice.Text = "Не удалось проверить службы Windows.";
            if (run == null && selection == null && !waitingForLogon)
                SetStatus("Службы недоступны", "Откройте «Самопроверка», чтобы проверить состояние Windows.", Error);
            return null;
        }
    }

    private static bool CanUseProfile(NamedProfile profile)
    {
        return GamesAvailable || profile == null || (profile.StoredGames == Reachable.None && !profile.Choice.IsRobloxRule);
    }

    private Reachable SelectedGames()
    {
        if (!GamesAvailable) return Reachable.None;
        Reachable games = Reachable.None;
        for (int i = 0; i < gameBoxes.Length; i++)
        {
            if (gameBoxes[i].Checked)
                games |= GameProfiles.Catalog[i].Checks;
        }
        return games;
    }

    private bool missingManual;
    private string ManualPreset
    {
        get { return configuredSelection == null || configuredSelection == presets.Items[0] ? null : configuredSelection as string; }
    }

    private void LoadNamedProfiles()
    {
        try
        {
            string selected, manual;
            profiles.AddRange(NamedProfiles.Load(presetNames, out selected, out manual));
            if (manual != null)
            {
                string available = presetNames.FirstOrDefault(name => string.Equals(name, manual, StringComparison.OrdinalIgnoreCase));
                missingManual = available == null;
                if (available != null) ApplyPresetSelection(available);
            }
            profileList.Items.AddRange(profiles.ToArray());
            NamedProfile active = profiles.FirstOrDefault(profile => profile.Name == selected);
            if (active != null && CanUseProfile(active))
            {
                ApplyPresetSelection(active);
                profileList.SelectedItem = active;
            }
            else if (profileList.Items.Count != 0)
                profileList.SelectedIndex = 0;
        }
        catch (Exception error)
        {
            profileStoreError = error.Message;
        }
    }

    private void ApplyPresetSelection(object item)
    {
        configuredSelection = item;
        SyncPresetSelection();
        var profile = item as NamedProfile;
        if (profile != null)
        {
            readyGames = profile.Games;
            SetGameBoxes(readyGames);
            ResetGameResults();
        }
    }

    private void SetGameBoxes(Reachable games)
    {
        if (!GamesAvailable) return;
        applyingProfile = true;
        try
        {
            for (int i = 0; i < gameBoxes.Length; i++)
                gameBoxes[i].Checked = (games & GameProfiles.Catalog[i].Checks) != 0;
        }
        finally
        {
            applyingProfile = false;
        }
    }

    private void SyncPresetSelection()
    {
        // A selected profile also has a visible label in the mode picker.
        if (presets.Items.Count > presetNames.Length + 1)
            presets.Items.RemoveAt(presets.Items.Count - 1);
        if (configuredSelection is NamedProfile)
            presets.Items.Add(configuredSelection);
        presets.SelectedItem = configuredSelection;
    }

    private async Task ChangePresetAsync(object next)
    {
        SyncPresetSelection();
        if (!CanUseProfile(next as NamedProfile) || next == null || !missingManual && next == configuredSelection && (run != null || SelectedGames() == readyGames))
            return;
        var named = next as NamedProfile;
        Reachable games = named != null ? named.Games : run != null ? activeGames : SelectedGames();
        if ((HasPendingGames || (run == null && named != null && SelectedGames() != readyGames && games != SelectedGames())) &&
            MessageBox.Show(this, "При переключении несохранённый выбор игр будет сброшен. Продолжить?",
            "Изменения игр", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        ShowPage(0);
        if (run != null)
        {
            await SwitchConfigurationAsync(next, games);
            return;
        }
        try
        {
            CommitConfiguration(next, games);
            SetStatus("Готов к запуску", "Настройки выбраны. Нажмите «Старт», чтобы их проверить.", Muted);
            ResetGameResults();
            UpdateAction();
        }
        catch (Exception error)
        {
            ShowProfileError(error.Message);
        }
    }

    private bool HasPendingGames
    {
        get { return run != null && activeChoice != null && SelectedGames() != activeGames; }
    }

    private void ChangeGames()
    {
        if (run == null)
            ResetGameResults();
        UpdateAction();
    }

    private string gamesWarning, startupWarning, resolverWarning, dnsRecoveryError;
    private bool dnsRestoreFailed;

    private void CommitConfiguration(object item, Reachable games)
    {
        var named = item as NamedProfile;
        if (item != configuredSelection || missingManual)
        {
            if (profileStoreError != null) throw new InvalidDataException(profileStoreError);
            NamedProfiles.Save(profiles, named, item == presets.Items[0] ? null : item as string);
            missingManual = false;
        }
        if (named == null && GamesAvailable)
            gamesWarning = GameProfiles.Save(games) ? null : "Настройки игр не сохранены.";
        readyGames = games;
        configuredSelection = item;
        SyncPresetSelection();
        SetGameBoxes(games);
    }

    private async Task SwitchConfigurationAsync(object next, Reachable games, bool onlyGamesChanged = false,
        ISet<string> repair = null, PresetChoice restore = null, bool full = false, bool fromBackup = false,
        Action<PresetResult> previewRepair = null)
    {
        if (activeChoice == null || diagnosing != null || changingDns || switchingConfiguration || stopping || selection != null)
            return;

        PresetChoice previousChoice = activeChoice;
        Reachable previousGames = activeGames;
        Reachable required = activeChecks & NetworkDiagnostics.Expected(previousGames);
        if (onlyGamesChanged || fromBackup) required &= NetworkDiagnostics.Expected(games);
        Reachable probeGames = NetworkDiagnostics.IncludeProtectedGames(games, required);
        var named = next as NamedProfile;
        bool automatic = next == presets.Items[0];
        bool rankOnly = full && configuredSelection != presets.Items[0];
        bool searching = repair != null || (automatic && restore == null && !onlyGamesChanged);
        if (searching && !CanSearchPresets()) return;

        PresetChoice requested = named != null ? named.Choice : automatic ? null : new PresetChoice((string)next);
        switchingConfiguration = true;
        presetAudit = new PresetAudit(games, full ? "Полный тест ALT" : repair != null ? "Исправить" :
            fromBackup ? "Возврат резерва" : restore != null ? "Возврат ALT" : "Смена настроек");
        if (activeDohDetails == null) networkNotice.Visible = false;
        UpdateAction();
        try
        {
            await FinishRunAsync("Смена настроек", "Готовим проверку новой конфигурации.", false);
            if (exitRequested || driverCleanupNeeded)
                return;

            string reason = automatic && required != Reachable.None
                ? "Подбор не подтвердил прежнюю доступность."
                : "Новая конфигурация не прошла проверку.";
            string launchFailure = null;
            PresetResult measuredCandidate = null;
            int bestPreserved = -1;
            NetworkProbe[] comparisonProbes = NetworkDiagnostics.SelectedProbes(probeGames);
            Action<PresetResult> remember = candidate =>
            {
                int preserved = comparisonProbes.Count(probe => (candidate.Checks & required & probe.Check) != 0);
                if (preserved > bestPreserved)
                {
                    measuredCandidate = candidate;
                    bestPreserved = preserved;
                }
            };
            bool networkPause = false;
            using (var cancellation = new CancellationTokenSource())
            {
                selection = cancellation;
                SetGameBoxes(games);
                UpdateAction();
                try
                {
                    ShowCheckingResults(games);
                    SetStatus("Проверяем новые настройки", next.ToString(), Muted);
                    Action<string, string> progress = (title, message) => SetStatus(title, message, Muted);
                    Action engineStarting = () => driverCleanupNeeded = true;
                    PresetResult result = null;
                    if (repair != null)
                        result = await AutoPreset.RepairAsync(directory, presetNames, games, repair, progress,
                            engineStarting, cancellation.Token, presetAudit);
                    else if (restore != null || onlyGamesChanged)
                    {
                        result = await AutoPreset.StartChoiceAsync(directory, restore ?? previousChoice,
                            games, probeGames, fromBackup ? NetworkDiagnostics.Expected(games) : required,
                            restore != null && !fromBackup, engineStarting, cancellation.Token, presetAudit);
                        if (result != null) remember(result);
                    }
                    else if (automatic)
                        result = await AutoPreset.PickAsync(directory, presetNames, games, false, progress,
                            engineStarting, cancellation.Token, required, required == Reachable.None ? null : remember,
                            presetAudit, full: full, step: ShowStep, rankOnly: rankOnly,
                            offerDns: (report, network) => OfferDnsAsync(report, probeGames, network, cancellation.Token),
                            incumbent: previousChoice.Donor == null ? previousChoice.Base : null,
                            resetMeasured: () =>
                            {
                                measuredCandidate = null;
                                bestPreserved = -1;
                            });
                    else
                    {
                        // For a manually selected BAT the measurements are informational.
                        // Profiles still protect the services available before the switch.
                        result = await AutoPreset.StartChoiceAsync(directory, requested,
                            games, probeGames, required, named == null, engineStarting, cancellation.Token, presetAudit);
                    }
                    if (result != null)
                        run = result.Run;
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (run != null)
                    {
                        if (previewRepair != null)
                        {
                            StartMonitoring(result, games);
                            previewRepair(result);
                            return;
                        }
                        CommitConfiguration(next, games);
                        undoChoice = previousChoice;
                        undoGames = previousGames;
                        if (automatic && (repair != null || restore != null || onlyGamesChanged))
                            AutoPreset.Remember(result, games, presetAudit);
                        StartMonitoring(result, games);
                        return;
                    }
                    if (rankOnly)
                    {
                        measuredCandidate = null;
                        reason = "Сравнение завершено. Выбор не изменён.";
                    }
                    else if (result != null && result.Diagnostic != null && result.PausedForNetwork)
                    {
                        networkPause = true;
                        reason = result.Diagnostic.Summary;
                        ShowNetworkReport(result.Diagnostic, "Проверка без нашего пресета при смене настроек");
                    }
                    else if (result != null && result.Report != null &&
                        (result.Report.CdnWithoutAddress & required) != 0)
                    {
                        reason = "DNS CDN Roblox не вернул адрес ранее доступных картинок.";
                    }
                    else if (!automatic && result != null && (result.Checks & required) != required)
                    {
                        measuredCandidate = result;
                        reason = "Новые настройки не подтвердили доступность части прежних адресов.";
                    }
                }
                catch (OperationCanceledException)
                {
                    measuredCandidate = null;
                    reason = full ? "Полный тест отменён." : "Смена настроек отменена.";
                }
                catch (Exception error)
                {
                    measuredCandidate = null;
                    reason = error.Message;
                    launchFailure = StartupMessage(error);
                    if (!rankOnly) usage.Failure();
                }
                finally
                {
                    selection = null;
                }
            }

            if (run != null || driverCleanupNeeded)
                await FinishRunAsync("Смена настроек", reason, false);
            if (exitRequested || driverCleanupNeeded)
                return;

            if (repair != null && measuredCandidate == null && reason.Contains("Подбор"))
                reason = "Лучшего варианта не нашлось.";
            SetStatus("Возвращаем прежние настройки", reason, Muted);
            presetAudit.Record("Возврат к предыдущему пресету", reason, null);
            SetGameBoxes(previousGames);
            ShowCheckingResults(previousGames);
            using (var restoration = new CancellationTokenSource())
            {
                restoringConfiguration = true;
                selection = restoration;
                UpdateAction();
                string restorationFailure = null;
                try
                {
                    PresetResult restored = await AutoPreset.StartChoiceAsync(directory, previousChoice,
                        previousGames, previousGames, required, true, () => driverCleanupNeeded = true,
                        restoration.Token, presetAudit);
                    if (restored != null)
                        run = restored.Run;
                    restoration.Token.ThrowIfCancellationRequested();
                    if (run == null)
                        throw new InvalidOperationException("Прежний движок не запустился.");

                    StartMonitoring(restored, previousGames);
                    bool confirmed = required != Reachable.None && (restored.Checks & required) == required;
                    Reachable lost = measuredCandidate == null ? Reachable.None : required & ~measuredCandidate.Checks;
                    string failedProbes = string.Join("\n", comparisonProbes.Where(probe => (lost & probe.Check) != 0)
                        .Select(probe => probe.Name + ((restored.Checks & probe.Check) != 0
                            ? " — снова доступен" : " — пока не подтвердился")));
                    string comparison = "Попытка смены настроек\n" + reason +
                        "\nВыбранные игры: " + GameProfiles.Names(games) +
                        "\nВозвращённые игры: " + GameProfiles.Names(previousGames);
                    if (lost != Reachable.None)
                        comparison += "\nПроверенный вариант: " + measuredCandidate.Preset +
                            "\nАдреса, которые не подтвердились с ним\n" + failedProbes;
                    bool possibleConflict = !networkPause && (lost & restored.Checks) != 0;
                    string[] missing = comparisonProbes.Where(p => (p.Check & NetworkDiagnostics.Expected(previousGames) &
                        ~restored.Checks) != 0).Select(p => p.Name).ToArray();
                    string outcome = missing.Length == 0 ? "Все прежние адреса снова отвечают." :
                        "Не подтверждено · " + string.Join(", ", missing) + ".";
                    checkDetails = "Возвращён пресет · " + previousChoice.DisplayName + "\n" + outcome + "\n\n" +
                        comparison + "\n\nПовторная проверка\n" + checkDetails;
                    if (rankOnly && launchFailure == null)
                        SetStatus("Вернули " + Friendly(previousChoice.Base), reason + (missing.Length == 0 ? "" : " Есть ошибки проверок."),
                            missing.Length == 0 ? Muted : theme.Warning);
                    else SetStatus("Вернули прежние настройки", launchFailure ?? ((possibleConflict ? "Возможный конфликт. " : "") +
                        outcome), launchFailure == null && confirmed && missing.Length == 0 ? theme.Good : theme.Warning);
                    if (launchFailure != null) presetAudit.Complete("Вернули прежние настройки. " + launchFailure);
                }
                catch (Exception error)
                {
                    restorationFailure = error.Message;
                }
                finally
                {
                    selection = null;
                    restoringConfiguration = false;
                }
                if (restorationFailure != null)
                {
                    if (run != null || driverCleanupNeeded)
                        await FinishRunAsync("Не удалось вернуть пресет", restorationFailure, true, !exitRequested);
                    else if (!exitRequested)
                        ReportFailure("Не удалось вернуть пресет", restorationFailure);
                    ResetGameResults();
                }
            }
        }
        finally
        {
            presetAudit.Complete(status.Text);
            SetGameBoxes(activeChoice == null ? readyGames : activeGames);
            switchingConfiguration = false;
            UpdateAction();
            if (exitRequested)
                Close();
        }
    }

    private void SaveNamedProfile(PresetChoice draft = null)
    {
        if (draft == null && lastWorkingChoice == null)
            return;
        using (var dialog = new Form { Text = "Сохранить профиль", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
            ShowInTaskbar = false, ClientSize = new Size(455, 205), Font = Font,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi })
        {
            PresetChoice choice = draft ?? lastWorkingChoice;
            Reachable games = draft == null ? lastWorkingGames : SelectedGames();
            Subtitle(dialog, "Имя профиля", 19, 12);
            var field = Put(dialog, new Sheet { Tag = "input" }, 21, 48, 413, 40);
            var name = Put(field, new TextBox { MaxLength = NamedProfiles.NameLimit, Font = Face(12),
                BorderStyle = BorderStyle.None, Tag = "input" }, 10, 8, 393, 26);
            Caption(dialog, choice.DisplayName + (GamesAvailable ? "\nИгры · " + GameProfiles.Names(games) : ""), 20, 84, 415, 59);
            var cancel = ButtonAt(dialog, "Отмена", 172, 150, 117, 38, delegate { dialog.Close(); });
            cancel.DialogResult = DialogResult.Cancel;
            var save = ButtonAt(dialog, "Сохранить", 301, 150, 133, 38, delegate {}, "primary");
            save.Click += delegate
            {
                string value = name.Text.Trim();
                if (!NamedProfiles.ValidName(value) || ProfileNameUsed(value))
                {
                    MessageBox.Show(dialog, "Введите непустое имя, которое ещё не занято.", dialog.Text);
                    return;
                }
                try
                {
                    AddNamedProfile(new NamedProfile(value, choice, games));
                    dialog.DialogResult = DialogResult.OK;
                }
                catch (Exception error)
                {
                    MessageBox.Show(dialog, error.Message, dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            dialog.AcceptButton = save;
            dialog.CancelButton = cancel;
            dialog.ActiveControl = name;
            theme.Apply(dialog);
            dialog.ShowDialog(this);
        }
    }

    private bool ProfileNameUsed(string name)
    {
        return profiles.Any(profile => string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private void AddNamedProfile(NamedProfile profile)
    {
        NamedProfiles.Save(profiles.Concat(new[] { profile }), configuredSelection as NamedProfile, ManualPreset);
        profiles.Add(profile);
        profileList.Items.Add(profile);
        profileList.SelectedItem = profile;
        UpdateAction();
    }

    private void ImportNamedProfile()
    {
        if (profileStoreError != null)
        {
            ShowProfileError(profileStoreError);
            return;
        }
        using (var dialog = new OpenFileDialog { Filter = "Профиль Zapret (*.flowseal-profile)|*.flowseal-profile",
            CheckFileExists = true })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            try
            {
                NamedProfile imported = NamedProfiles.Import(dialog.FileName, presetNames);
                string name = imported.Name;
                for (int i = 2; ProfileNameUsed(name); i++)
                {
                    string suffix = " (" + i + ")";
                    int count = Math.Min(imported.Name.Length, NamedProfiles.NameLimit - suffix.Length);
                    if (char.IsHighSurrogate(imported.Name[count - 1]))
                        count--;
                    name = imported.Name.Substring(0, count) + suffix;
                }
                AddNamedProfile(new NamedProfile(name, imported.Choice, imported.Games));
            }
            catch (Exception error)
            {
                ShowProfileError(error.Message);
            }
        }
    }

    private void ExportNamedProfile()
    {
        var profile = profileList.SelectedItem as NamedProfile;
        if (profile == null)
            return;
        char[] invalid = Path.GetInvalidFileNameChars();
        string file = string.Concat(profile.Name.Select(character =>
            invalid.Contains(character) ? '_' : character)).TrimEnd(' ', '.');
        using (var dialog = new SaveFileDialog { Filter = "Профиль Zapret (*.flowseal-profile)|*.flowseal-profile",
            DefaultExt = "flowseal-profile", FileName = "Zapret " + (file.Length == 0 ? "Profile" : file),
            AddExtension = true })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            try { NamedProfiles.Export(dialog.FileName, profile); }
            catch (Exception error) { ShowProfileError(error.Message); }
        }
    }

    private void ShowProfileError(string message)
    {
        MessageBox.Show(this, message, "Именованные профили", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void ResetGameResults()
    {
        PaintResults(SelectedGames(), false, null, null);
    }

    private void ShowCheckingResults(Reachable games)
    {
        PaintResults(games, true, null, null);
    }

    private void ShowEndpointResults(Reachable games, Reachable checks, NetworkReport report = null)
    {
        if (checkedDnsMode != null && checkedDnsMode != CurrentDnsMode && presetAudit != null)
            presetAudit.RankingPings.Clear();
        checkedDnsMode = CurrentDnsMode;
        measuredAt = DateTime.Now;
        PaintResults(games, false, report != null ? report.Stable : checks, report);
    }

    private void ShowCheckDetails(string preset, Reachable games, Reachable checks, NetworkReport report = null)
    {
        checkDetails = (preset ?? "Проверка без пресета") + " · " + DateTime.Now.ToString("HH:mm") +
            "\n\n" + (report != null ? report.DescribeReadings(true) :
                checks == Reachable.None ? "Нет подтверждённых результатов." :
                string.Join("\n", NetworkDiagnostics.SelectedProbes(games)
                    .Where(probe => probe.IsPrimary).Select(probe =>
                        probe.Name + " — " + ((checks & probe.Check) != 0 ? "прошла" : "не подтверждена")))) +
            "\n\nВход в игры, голос и воспроизведение не проверялись. Дополнительные адреса доступны в разделе «Диагностика».";
        if (report != null && report.CdnWithoutAddress != Reachable.None)
            checkDetails += "\n\nDNS Windows не получил IP-адрес CDN. Проверьте другие DNS в разделе «Диагностика».";
        checksLink.Enabled = true;
    }

    private void ShowNetworkReport(NetworkReport report, string context, string pingDetails = null,
        RobloxDnsAlternative alternative = null)
    {
        string time = DateTime.Now.ToString("HH:mm");
        bool selectingDns = alternative != null && changingDns;
        if (selectingDns)
            activeDohDetails = dnsOverride != null && dnsOverride.Confirmed && alternative.CanSuggest
                ? "Подбор при включении DoH · " + time + "\n" + alternative.Details : null;
        networkDetails = context + " · " + time + "\nWindows " + Environment.OSVersion.Version +
            " · " + AutoPreset.DnsLabel() + "\n\n" +
            (alternative == null ? "" : alternative.Details + "\n\n") +
            (selectingDns ? "До включения DoH\n" : "") +
            (alternative != null && alternative.CanSuggest && dnsOverride == null
                ? "Для переключения нажмите «Включить DoH».\n\n" : "") +
            report.Describe() +
            (pingDetails == null ? "" : "\n\n" + pingDetails) +
            (!selectingDns && activeDohDetails != null ? "\n\n" + activeDohDetails : "");
        networkNotice.Text = alternative != null && alternative.CanSuggest
            ? dnsOverride == null ? "Альтернативный DNS загрузил обе картинки Roblox" : "DNS включён · " + dnsOverride.Name
            : report.Summary;
        networkNotice.Visible = true;
    }

    private bool dnsMismatch;

    private void CheckDnsSafety()
    {
        if (exitRequested || IsDisposed) return;
        if (changingDns) { dnsSafety.Start(); return; }
        if (!DnsNetworkSwitch.RequiresShutdown()) return;
        if (diagnosing != null) diagnosing.Cancel();
        if (selection != null && !restoringConfiguration) selection.Cancel();
        DnsNetworkSwitch.EndSession();
        RefreshDnsMode();
        InvalidateMeasurements();
        dnsMessage = dnsOutcome = dnsOverride == null ? "Защита DNS недоступна. Сеанс DoH завершён." :
            "Восстановление DNS ещё не подтверждено.";
        SetStatus("Проверьте подключение", dnsOutcome, theme.Warning);
        UpdateAction();
    }

    private void QueueDnsSafetyCheck()
    {
        try { BeginInvoke(new Action(CheckDnsSafety)); }
        catch (InvalidOperationException) { }
    }

    private void RefreshDnsMode(bool restoreInterrupted = false)
    {
        try
        {
            dnsOverride = DnsNetworkSwitch.Load();
            if (restoreInterrupted && dnsOverride != null)
            {
                bool restored = dnsOverride.Restore();
                dnsOverride = null;
                dnsRestored = true;
                dnsMessage = dnsOutcome = restored ? "Возвращены настройки DNS предыдущего сеанса." : "Сохранены изменения DNS, сделанные вне программы.";
            }
            dnsMismatch = dnsOverride != null && dnsOverride.Confirmed && !dnsOverride.CurrentAdapter();
            if (dnsOverride == null)
            {
                dnsRestoreFailed = false;
                activeDohDetails = null;
            }
            dnsReadError = dnsRestoreFailed;
            if (!dnsReadError) dnsRecoveryError = null;
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is InvalidDataException ||
                error is InvalidOperationException || error is System.ComponentModel.Win32Exception ||
                error is TimeoutException || error is System.Net.NetworkInformation.NetworkInformationException))
                throw;
            dnsReadError = true;
            if (restoreInterrupted && dnsOverride != null) { dnsRestoreFailed = true; usage.DnsError(); }
            dnsRecoveryError = dnsRestoreFailed ?
                "Не удалось восстановить DNS предыдущего сеанса. " + error.Message :
                "Не удалось прочитать состояние DNS. " + error.Message;
        }
        if (readings.Length != 0 && (CurrentDnsMode == null || checkedDnsMode != CurrentDnsMode))
        {
            InvalidateMeasurements();
            if (run != null || !changingDns)
                SetStatus("Проверьте подключение", "Состояние DNS изменилось. Нажмите «Проверить».", theme.Warning);
        }
        dnsSafety.Enabled = (dnsOverride != null || dnsReadError) && !DnsRecovery.Watch(QueueDnsSafetyCheck);
        if (!changingDns && dnsOverride != null && DnsNetworkSwitch.RequiresShutdown()) QueueDnsSafetyCheck();
    }

    // Keep exception text in networkDetails. dnsOutcome is also used in the shareable report.
    private string dnsOutcome;
    private const string ConsentNetworkChanged = "Сеть изменилась. DoH не включён. Повторите проверку подключения.";

    private async Task<DnsVerification> OfferDnsAsync(NetworkReport report, Reachable games, string network, CancellationToken token)
    {
        if (exitRequested || !Visible || dnsOverride != null || dnsReadError || !DnsNetworkSwitch.CanSetDns)
            return null;
        string missed = string.Join(", ", report.Results.Where(row => row.Dns && row.Probe.IsPrimary)
            .Select(row => new Uri(row.Probe.Url).Host).Take(3));
        if (Ask("Ошибка DNS", "Windows не нашла адреса: " + missed +
            ". Включить DoH для текущего подключения до выхода из программы и проверить снова?",
            "Включить DoH и проверить", "Продолжить без DoH") != 0)
        {
            presetAudit.DnsEvent = "Ошибка DNS · выбрано продолжение без DoH.";
            return null;
        }
        token.ThrowIfCancellationRequested();
        AutoPreset.CheckNetwork(network);
        DnsVerification verified = null;
        changingDns = true;
        dnsProgress = "Проверяем DoH…";
        UpdateAction();
        try
        {
            if (DnsNetworkSwitch.Load() != null) return null;
            var alternative = await RobloxDnsAlternative.InspectAsync(report, token, async resolver =>
            {
                var outcome = await ActivateDnsAsync(resolver, report, games, network, token, duringSelection: true);
                if (outcome.Accepted) verified = outcome;
                return outcome;
            }, ChosenProvider);
            ShowNetworkReport(report, "Подбор DoH", null, alternative);
            dnsMessage = verified == null ? "DoH не включён. Причина в разделе «Диагностика»." : "DoH включён.";
            presetAudit.DnsEvent = verified == null ? "Ошибка DNS · DoH не включён." :
                "Ошибка DNS · DoH включён, адреса проверены повторно.";
            networkNotice.Text = verified == null ? "Почему DoH не включён →" : "DoH включён · подробности";
            return verified;
        }
        catch (OperationCanceledException) { throw; }
        catch (SafeDnsFailure error)
        {
            token.ThrowIfCancellationRequested();
            if (network != AutoPreset.NetworkKey() || DnsNetworkSwitch.Load() != null)
                throw;
            DnsError(error.Message);
            dnsOutcome = "DoH не включён. Прежние настройки DNS сохранены.";
            presetAudit.DnsEvent = "DoH не включён. Подбор продолжен с прежним DNS.";
            return null;
        }
        catch (Exception error)
        {
            DnsError(error.Message);
            throw new StartupIssue("Не удалось подтвердить настройки DNS. Проверьте раздел «Диагностика».", error);
        }
        finally
        {
            changingDns = false;
            RefreshDnsMode();
            UpdateAction();
        }
    }

    // A repair may proceed only after a completed attempt with a known DNS state.
    private async Task<bool> ToggleDnsAsync(RobloxDnsAlternative.Resolver provider = null, QuickCheck baseline = null)
    {
        if (diagnosing != null || changingDns || selection != null || stopping || switchingService || switchingConfiguration)
            return false;
        waitingForLogon = false;
        dnsMessage = null;
        dnsRestored = false;
        dnsProgress = dnsOverride == null ? "Проверка сети…" : "Возврат настроек…";
        changingDns = true;
        UpdateAction();
        try
        {
            bool requestedEnable = dnsOverride == null && !dnsReadError;
            dnsOverride = DnsNetworkSwitch.Load();
            if (requestedEnable != (dnsOverride == null) || (baseline != null && !requestedEnable))
            {
                dnsMessage = "Состояние DNS изменилось. Проверьте текущий режим.";
                return false;
            }
            if (dnsOverride == null)
            {
                return await DiagnoseNetworkAsync(enableDns: true, provider: provider ?? ChosenProvider, baseline: baseline) != null;
            }
            DnsNetworkSwitch previous = dnsOverride;
            bool restored;
            try { restored = await Task.Run(() => previous.Restore()); }
            catch { usage.DnsError(); throw; }
            RefreshDnsMode();
            networkDetails = restored ? "Вернули прежние настройки DNS." :
                "DNS уже изменён в Windows. Сохранены текущие настройки.";
            dnsRestored = true;
            dnsMessage = dnsOutcome = networkDetails;
            networkNotice.Text = networkDetails;
            networkNotice.Visible = true;
            using (var cancellation = new CancellationTokenSource())
            {
                diagnosing = cancellation;
                try
                {
                    if (!exitRequested && run == null)
                    {
                        Reachable selected = SelectedGames();
                        var report = await NetworkDiagnostics.InspectAfterDnsChangeAsync(selected, cancellation.Token);
                        ShowEndpointResults(selected, report.Stable, report);
                        ShowCheckDetails(null, selected, report.Stable, report);
                    }
                    else if (!exitRequested && run != null && activeChoice != null)
                    {
                        EngineRun measuredRun = run;
                        NetworkReport refreshed = await NetworkDiagnostics.InspectAfterDnsChangeAsync(activeGames, cancellation.Token);
                        if (!exitRequested && run == measuredRun && activeChoice != null)
                            ShowRunningChecks(activeChoice, activeGames, refreshed.Stable, refreshed);
                    }
                }
                finally { diagnosing = null; }
            }
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            DnsError(error.Message);
            return false;
        }
        finally
        {
            changingDns = false;
            Preferences.Record(dnsOverride != null && dnsOverride.Confirmed ? "DoH включён · " + dnsOverride.Name :
                dnsRestored ? "Возвращены настройки DNS" : "DoH не включён");
            if (!IsDisposed)
            {
                RefreshDnsMode();
                UpdateAction();
                if (exitRequested)
                    Close();
            }
        }
    }

    private void DnsError(string reason)
    {
        dnsMessage = reason;
        dnsOutcome = "Ошибка при смене DNS. Подробности в разделе «Диагностика».";
        networkDetails = reason;
        networkNotice.Text = "Ошибка DNS · подробнее";
        networkNotice.Visible = true;
    }

    private async Task<DnsVerification> ActivateDnsAsync(RobloxDnsAlternative.Resolver resolver, NetworkReport baseline,
        Reachable games, string measuredNetwork, CancellationToken token, bool duringSelection = false)
    {
        token.ThrowIfCancellationRequested();
        if (measuredNetwork != AutoPreset.NetworkKey())
            throw new InvalidOperationException("Подключение изменилось. Повторите подбор DNS.");
        dnsProgress = "Проверяем " + resolver.Name + "…";
        UpdateAction();
        DnsNetworkSwitch change;
        EngineRun measuredRun = run;
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (measuredNetwork != AutoPreset.NetworkKey() || run != measuredRun)
                throw new InvalidOperationException("Подключение или пресет изменились. Повторите подбор DNS.");
            try
            {
                change = await Task.Run(() => DnsNetworkSwitch.Apply(resolver));
                break;
            }
            catch (System.Net.WebException ex)
            {
                if (ex.Response != null) ex.Response.Close();
                if (attempt != 0 || ex.Status == System.Net.WebExceptionStatus.TrustFailure ||
                    ex.Status == System.Net.WebExceptionStatus.SecureChannelFailure)
                {
                    dnsOutcome = "DoH недоступен · " + ex.Status;
                    return new DnsVerification(false, dnsOutcome);
                }
            }
            dnsProgress = resolver.Name + " · повтор соединения…";
            UpdateAction();
            await Task.Delay(1000, token);
        }
        string rejection = null;
        Exception failure = null;
        string retryNote = "";
        NetworkReport verified = null;
        const Reachable images = Reachable.RobloxAvatar | Reachable.RobloxCover;
        Reachable targets = baseline.DnsFailures & NetworkDiagnostics.Expected(games);
        if ((targets & images) != 0) targets |= images;
        Reachable regressed = Reachable.None;
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await Task.Delay(attempt == 0 ? 650 : 1500, token);
                if (measuredNetwork != AutoPreset.NetworkKey() || run != measuredRun)
                    throw new InvalidOperationException("Подключение или пресет изменились. Повторите подбор DNS.");
                await Task.Run(() => change.PrepareVerification(), token);
                verified = await NetworkDiagnostics.InspectAfterDnsChangeAsync(games, token);
                token.ThrowIfCancellationRequested();
                if (measuredNetwork != AutoPreset.NetworkKey() || run != measuredRun)
                    throw new InvalidOperationException("Подключение или пресет изменились. Повторите подбор DNS.");
                regressed = verified.RegressionsFrom(baseline);
                bool extraFailed = false;
                if (additionalDnsTargets != null && additionalDnsTargets.Length != 0)
                {
                    var extra = await NetworkDiagnostics.MeasureAsync(additionalDnsTargets, token);
                    token.ThrowIfCancellationRequested();
                    if (measuredNetwork != AutoPreset.NetworkKey() || run != measuredRun)
                        throw new InvalidOperationException("Подключение изменилось.");
                    extraFailed = extra.Any(x => x.DnsFailed);
                }
                if (extraFailed)
                    rejection = "Адреса игровых сервисов по-прежнему не найдены.";
                else if (!change.RelayReady)
                    rejection = "Windows ещё не использовала локальный DoH.";
                else if ((verified.Stable & Reachable.Controls) == 0)
                    rejection = "Ни один контрольный сайт не ответил в обеих попытках.";
                else if ((verified.Stable & targets) != targets)
                    rejection = "Не все адреса с ошибкой DNS прошли повторную проверку.";
                else if (regressed != Reachable.None)
                    rejection = "Перестали стабильно отвечать: " + string.Join(", ", verified.Results
                        .Where(row => (row.Probe.Check & regressed) != 0).Select(row => row.Probe.Name)) + ".";
                else
                {
                    change.Confirm();
                    rejection = null;
                    break;
                }
                if (attempt == 0)
                {
                    retryNote = "Первая проверка · " + rejection + "\n";
                    dnsProgress = resolver.Name + " · повтор проверки…";
                    UpdateAction();
                }
            }
        }
        catch (Exception error)
        {
            failure = error;
        }
        if (rejection != null || failure != null)
        {
            bool rolledBack;
            try { rolledBack = await Task.Run(() => change.Restore()); }
            catch { usage.DnsError(); throw; }
            if (!rolledBack)
                throw new InvalidOperationException("Настройки DNS на адаптере изменились во время проверки.", failure);
            if (failure != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            dnsOutcome = resolver.Name + " · " + rejection + " Прежние настройки DNS восстановлены.";
            return new DnsVerification(false, retryNote + rejection + " Прежние настройки DNS восстановлены.\n" +
                verified.DescribeChecks(targets | Reachable.MainSites | Reachable.Controls | regressed));
        }

        RefreshDnsMode();
        if (!duringSelection && run == measuredRun && run != null && activeChoice != null)
            ShowRunningChecks(activeChoice, activeGames, verified.Stable, verified);
        else if (!duringSelection && run == null && measuredRun == null)
        {
            ShowEndpointResults(games, verified.Stable, verified);
            ShowCheckDetails(null, games, verified.Stable, verified);
        }
        dnsOutcome = "DoH включён · " + resolver.Name + ". " + verified.Summary;
        return new DnsVerification(true, retryNote + "После включения DoH · " + change.Name + "\n" +
            verified.DescribeChecks(targets | Reachable.MainSites | Reachable.Controls), verified);
    }

    private sealed class QuickCheck
    {
        internal readonly NetworkReport Report;
        internal readonly string Network;
        private readonly EngineRun engine;
        private readonly Reachable games;
        private readonly System.Diagnostics.Stopwatch age = System.Diagnostics.Stopwatch.StartNew();

        internal QuickCheck(NetworkReport report, string network, EngineRun engine, Reachable games)
        {
            Report = report;
            Network = network;
            this.engine = engine;
            this.games = games;
        }

        internal bool IsCurrent(string currentNetwork, EngineRun currentEngine, Reachable currentGames)
        {
            return Network != null && Network == currentNetwork && engine == currentEngine &&
                (engine == null || !engine.HasExited) && games == currentGames && age.Elapsed.TotalSeconds <= 30;
        }
    }

    private async Task<QuickCheck> DiagnoseNetworkAsync(bool enableDns = false, bool quick = false,
        string backgroundReason = null, RobloxDnsAlternative.Resolver provider = null, QuickCheck baseline = null)
    {
        if (diagnosing != null)
        {
            if (!changingDns) diagnosing.Cancel();
            return null;
        }
        if (selection != null || stopping || switchingService)
            return null;
        using (var cancellation = new CancellationTokenSource())
        {
            diagnosing = cancellation;
            if (activeDohDetails == null) networkNotice.Visible = false;
            UpdateAction();
            EngineRun measuredRun = run;
            try
            {
                string measuredNetwork = AutoPreset.NetworkKey();
                Reachable games = run == null ? SelectedGames() : activeGames;
                if (enableDns && baseline != null && (measuredNetwork == null || baseline.Network != measuredNetwork))
                {
                    DnsError(ConsentNetworkChanged);
                    dnsOutcome = ConsentNetworkChanged;
                    return null;
                }

                bool reuse = enableDns && baseline != null && dnsOverride == null && !dnsReadError &&
                    baseline.IsCurrent(measuredNetwork, measuredRun, games);
                Task<NetworkReport> https = reuse ? Task.FromResult(baseline.Report) :
                    NetworkDiagnostics.InspectAsync(games, enableDns || quick ? 2 : 3, cancellation.Token,
                        includeDiagnosticSites: !enableDns && !quick && backgroundReason == null);
                var pingSummary = new PingDiagnostics.Summary();
                Task<string> icmp = quick || enableDns ? Task.FromResult<string>(null) : PingDiagnostics.InspectAsync(cancellation.Token, pingSummary);
                NetworkReport report = await https;
                cancellation.Token.ThrowIfCancellationRequested();
                Func<RobloxDnsAlternative.Resolver, Task<DnsVerification>> activate = enableDns
                    ? (Func<RobloxDnsAlternative.Resolver, Task<DnsVerification>>)(resolver =>
                        ActivateDnsAsync(resolver, report, games, measuredNetwork, cancellation.Token))
                    : null;
                RobloxDnsAlternative alternative = null;
                try
                {
                    if (backgroundReason == null && (!quick || dnsOverride != null))
                        alternative = await RobloxDnsAlternative.InspectAsync(report, cancellation.Token, activate, provider);
                }
                catch (SafeDnsFailure error)
                {
                    if (!enableDns || measuredNetwork != AutoPreset.NetworkKey() || DnsNetworkSwitch.Load() != null ||
                        measuredRun != run || cancellation.IsCancellationRequested || exitRequested) throw;
                    DnsError(error.Message);
                    dnsOutcome = "DoH не включён. Прежние настройки DNS сохранены.";
                    if (measuredRun != null && activeChoice != null)
                        ShowRunningChecks(activeChoice, games, report.Stable, report);
                    return new QuickCheck(report, measuredNetwork, measuredRun, games);
                }
                string ping = await icmp;
                if (!IsDisposed && !cancellation.IsCancellationRequested && run == measuredRun)
                {
                    if (measuredNetwork != AutoPreset.NetworkKey())
                    {
                        if (enableDns) DnsError("Подключение изменилось. Повторите проверку сети.");
                        else SetStatus("Сеть изменилась", "Повторите проверку подключения.", theme.Warning);
                        return null;
                    }
                    if ((!enableDns || dnsOverride == null) && measuredRun != null && activeChoice != null)
                        ShowRunningChecks(activeChoice, activeGames, report.Stable, report);
                    if ((!enableDns || dnsOverride == null) && measuredRun == null && games == SelectedGames())
                    {
                        ShowEndpointResults(games, report.Stable, report);
                        ShowCheckDetails(null, games, report.Stable, report);
                    }
                    if (!enableDns && !quick)
                    {
                        feedbackPing = pingSummary;
                        pingAt = DateTime.Now;
                        if (pingSummary != null) pingSummary.SaveTo(usage);
                    }
                    if (quick)
                    {
                        checkedNetwork = measuredNetwork;
                        if (backgroundReason != null)
                            ShowNetworkReport(report, backgroundReason, null, alternative);
                        if (alternative != null)
                        {
                            checkDetails += "\n\nОтдельная проверка через DoH без смены DNS Windows\n" + alternative.Details;
                            if (backgroundReason == null) ShowNetworkReport(report, "Быстрая проверка", null, alternative);
                        }
                        return new QuickCheck(report, measuredNetwork, measuredRun, games);
                    }
                    string context = measuredRun == null ? "Текущее подключение" : "С активным пресетом";
                    if (enableDns) context += " · подбор DoH";
                    ShowNetworkReport(report, context,
                        ping, alternative);
                    if (enableDns && dnsOverride != null && dnsOverride.Confirmed)
                        networkNotice.Text = "DoH включён · " + dnsOverride.Provider + " · подробности";
                    if (enableDns)
                    {
                        dnsMessage = dnsOverride != null && dnsOverride.Confirmed ?
                            ((report.DnsFailures & NetworkDiagnostics.Expected(games)) != 0 ?
                            "DoH включён. Адреса с ошибкой DNS прошли повторную проверку." :
                            "DoH включён. При выходе вернём прежний DNS.") :
                            "DoH не включён. Ни один вариант не прошёл проверку. Подробнее в разделе «Диагностика».";
                        networkNotice.Text = dnsOverride == null ? "Почему DoH не включён →" : networkNotice.Text;
                        return new QuickCheck(report, measuredNetwork, measuredRun, games);
                    }
                    else if (!exitRequested && Visible)
                        ShowText("Диагностика сети", networkDetails);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!IsDisposed && !exitRequested && !cancellation.IsCancellationRequested)
                {
                    if (enableDns) DnsError(error.Message);
                    else SetStatus("Проверка прервана", error.Message, Error);
                }
            }
            finally
            {
                diagnosing = null;
                if (!IsDisposed)
                {
                    RefreshDnsMode();
                    UpdateAction();
                }
            }
        }
        return null;
    }

    private void ShowRunningChecks(PresetChoice choice, Reachable games, Reachable checks, NetworkReport report = null)
    {
        string preset = choice.DisplayName;
        activeChoice = choice;
        activeGames = games;
        activeChecks = checks;
        if (!networkPending) checkedNetwork = AutoPreset.NetworkKey();

        ShowEndpointResults(games, checks, report);
        ShowCheckDetails(preset, games, checks, report);
        Reachable expected = NetworkDiagnostics.Expected(games);
        if ((checks & expected) != 0)
        {
            lastWorkingChoice = choice;
            lastWorkingGames = games;
            lastWorkingRun = run;
        }
        bool full = (checks & expected) == expected;
        Reachable missing = expected & ~checks;
        const Reachable images = Reachable.RobloxAvatar | Reachable.RobloxCover;
        bool dnsOnly = !full && report != null && (missing & ~report.DnsFailures) == 0;
        bool imagesOnly = dnsOnly && (missing & ~images) == 0;
        string partial = PresetResult.Describe(checks) + " · " +
            string.Join(", ", NetworkDiagnostics.SelectedProbes(games)
                .Where(probe => (probe.Check & missing) != 0).Select(probe => new Uri(probe.Url).Host).Distinct().Take(2));
        SetStatus(full ? "Основные проверки прошли" : imagesOnly ? "Не загрузились картинки Roblox" :
            dnsOnly ? "Не найдены адреса" : (checks & expected) == 0
                ? "Проверки не прошли" : "Часть проверок не прошла",
            full ? "Проверьте главную YouTube и запуск видео в браузере." :
                dnsOnly && dnsOverride == null && !dnsReadError && DnsNetworkSwitch.CanSetDns ?
                partial + " · Включите DoH." :
                report != null && (report.DnsFailures & expected) != 0 ?
                partial + " · Ошибка DNS." : ManualPreset != null ?
                PresetResult.Describe(checks) + " · Попробуйте другой ALT в «Расширенных»." :
                partial + " · Подробнее в разделе «Диагностика».",
            full ? theme.Good : theme.Warning);
        UpdateAction();
    }

    private void StartMonitoring(PresetResult result, Reachable games)
    {
        startedAt = DateTime.UtcNow;
        usage.Begin(result.Choice);
        ShowRunningChecks(result.Choice, games, result.Checks, result.Report);
        WatchEngine();
    }

    private bool CanSearchPresets()
    {
        try
        {
            if (AutoPreset.NetworkKey() != null) return true;
        }
        catch (NetworkInformationException)
        {
            SetStatus("Подбор приостановлен",
                "Не удалось определить подключение. Проверьте сеть и повторите попытку.", Muted);
            return false;
        }

        SetStatus("Подбор приостановлен",
            "Сетевой шлюз не найден. Подключитесь к сети и повторите попытку.", Muted);
        return false;
    }

    private static string StartupMessage(Exception error)
    {
        if (error is StartupIssue) return error.Message;
        if (error is NetworkInformationException) return "Не удалось определить сеть. Проверьте подключение.";
        var missing = error as FileNotFoundException;
        if (missing != null)
        {
            if (missing.FileName == "winws2.exe") return "Нет bin\\winws2.exe. Проверьте комплект файлов.";
            if (missing.FileName != null && missing.FileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
                return "Выбранный ALT отсутствует в папке программы. Проверьте комплект файлов.";
            return "Не найден файл запуска. Откройте «Самопроверка».";
        }
        if (error is DirectoryNotFoundException) return "Папка программы недоступна. Проверьте расположение файлов.";
        if (error is UnauthorizedAccessException) return "Нет доступа к файлам программы. Проверьте права на папку.";
        return "Откройте «Самопроверка», чтобы проверить файлы и службы.";
    }

    private async Task ToggleRunAsync(bool full = false)
    {
        if (stopping || changingDns || switchingService || restoringConfiguration || (switchingConfiguration && selection == null))
            return;
        if (full && (selection != null || (driverCleanupNeeded && run == null) || configuredSelection == null || missingManual || diagnosing != null))
            return;
        waitingForLogon = false;
        if (diagnosing != null)
            diagnosing.Cancel();
        if (selection != null)
        {
            SetStatus("Отмена…", "Останавливаем проверку.", Muted);
            selection.Cancel();
            UpdateAction();
            return;
        }
        try
        {
            if (full && run != null)
            {
                if (activeChoice == null || HasPendingGames || diagnosing != null) return;
                await SwitchConfigurationAsync(presets.Items[0], activeGames, full: true);
                return;
            }
            if (run != null || driverCleanupNeeded)
            {
                if (HasPendingGames)
                    SetGameBoxes(activeGames);
                await FinishRunAsync("Остановлен", "Нажмите «Старт», чтобы снова подключиться и проверить доступность сервисов.", false);
                return;
            }
            else
            {
                object selected = full ? presets.Items[0] : configuredSelection;
                if (selected == null)
                    return;
                var named = selected as NamedProfile;
                if (named != null && SelectedGames() != named.Games) selected = presets.Items[0];
                if (selected == presets.Items[0] && !CanSearchPresets()) return;

                ExternalFlowseal external = RefreshExternal();
                if (external != null && external.ActiveServices.Length != 0)
                {
                    if (!await ConfirmServiceStopAsync(external.ActiveServices))
                        return;
                    external = RefreshExternal();
                }
                if (external == null || external.BlocksStart)
                {
                    OpenWindow();
                    if (external != null && external.ActiveServices.Length != 0)
                        SetStatus("Служба активна", "Служба снова активна. Нажмите «Старт» для новой проверки.", Error);
                    else if (external != null)
                        SetStatus("Движок уже запущен", "Закройте другой экземпляр Flowseal и снова нажмите «Старт».", Error);
                    else
                        SetStatus("Службы Windows недоступны", "Повторите попытку после проверки служб.", Error);
                    return;
                }
                Reachable games = SelectedGames();
                if (activeDohDetails == null) networkNotice.Visible = false;
                ShowCheckingResults(games);
                if (named != null && selected == named)
                {
                    await SelectPresetAsync(named.Games, false, named);
                    return;
                }
                if (selected == presets.Items[0])
                {
                    await SelectPresetAsync(games, full: full);
                    return;
                }
                StartManual((string)selected, games);
            }
        }
        catch (Exception error)
        {
            if (run == null) { usage.Failure(); ResetGameResults(); }
            SetStatus(run == null ? "Ошибка запуска" : "Ошибка остановки",
                run == null ? StartupMessage(error) : error.Message, Error);
            if (run == null && presetAudit != null) presetAudit.Complete(detail.Text);
            hints.SetToolTip(detail, error.Message);
            OpenWindow();
        }
        UpdateAction();
    }

    private void StartManual(string preset, Reachable games)
    {
        presetAudit = new PresetAudit(games, "Ручной запуск");
        presetAudit.StartAttempt(preset);
        run = EngineRun.Start(directory, preset, games);
        driverCleanupNeeded = true;
        manualStarting = true;
        startedAt = DateTime.UtcNow;
        SetStatus("Запуск…", preset, Muted);
        monitor.Start();
    }

    private async Task<bool> ConfirmServiceStopAsync(string[] names)
    {
        switchingService = true;
        UpdateAction();
        try
        {
            OpenWindow();
            bool complete;
            CheckPackage(SelectedChoice(), out complete);
            if (!complete)
            {
                SetStatus("Переключение отменено", "Проверьте файлы через самопроверку. Служба Flowseal продолжает работать.", Error);
                return false;
            }
            string services = string.Join(", ", names);
            string message = "Для запуска Zapret Portable нужно остановить " +
                (names.Length == 1 ? "службу " : "службы ") + services + ".\n\n" +
                "Если запуск не удастся или вы выйдете из программы, прежний Flowseal придётся запустить вручную.\n\nПродолжить?";
            if (MessageBox.Show(this, message, "Переключение Flowseal", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                SetStatus("Запуск отменён", "Текущий Flowseal продолжает работать.", Muted);
                return false;
            }
            SetStatus("Остановка службы…", string.Join(", ", names), Muted);
            await Task.Run(() => ExternalFlowseal.StopConfirmedServices(names));
            stoppedExternal = services;
            return !exitRequested;
        }
        catch (Exception error)
        {
            ReportFailure("Не удалось переключиться", error.Message + " Проверьте состояние прежнего Flowseal.");
            RefreshExternal();
            return false;
        }
        finally
        {
            switchingService = false;
            UpdateAction();
            if (exitRequested)
                Close();
        }
    }

    private async Task SelectPresetAsync(Reachable games, bool logon = false, NamedProfile named = null,
        bool full = false, PresetChoice backup = null)
    {
        bool rankOnly = full && configuredSelection != presets.Items[0];
        presetAudit = new PresetAudit(games, logon ? "Вход в Windows" : full ? "Полный тест ALT" :
            named != null ? "Запуск профиля" : backup != null ? "Возврат резерва" : "Автоподбор");
        using (var cancellation = new CancellationTokenSource())
        {
            selection = cancellation;
            ShowCheckingResults(games);
            UpdateAction();
            try
            {
                Action<string, string> progress = (title, message) => SetStatus(title, message, Muted);
                Action engineStarting = () =>
                {
                    driverCleanupNeeded = true;
                    if (logon && logonTrace != null) logonTrace.Mark("Запуск движка и проверка адресов");
                };
                PresetResult result = backup != null
                    ? await AutoPreset.StartChoiceAsync(directory, backup, games, games, NetworkDiagnostics.Expected(games),
                        false, engineStarting, cancellation.Token, presetAudit)
                    : named == null
                    ? await AutoPreset.PickAsync(directory, presetNames, games, logon, progress, engineStarting,
                        cancellation.Token, audit: presetAudit, full: full, step: ShowStep, rankOnly: rankOnly,
                        offerDns: (report, network) => OfferDnsAsync(report, games, network, cancellation.Token))
                    : await AutoPreset.StartNamedAsync(directory, named, progress, engineStarting,
                        cancellation.Token, presetAudit);
                if (cancellation.IsCancellationRequested)
                {
                    if (result != null && result.Run != null)
                        result.Run.Dispose();
                    cancellation.Token.ThrowIfCancellationRequested();
                }
                if (rankOnly)
                {
                    ResetGameResults();
                    SetStatus("Остановлен", "Сравнение завершено. Выбор не изменён.", Muted);
                }
                else if (result == null)
                {
                    ResetGameResults();
                    SetStatus(logon ? "Автозапуск пропущен" : backup != null ? "Резерв не применён" : "Нужен выбор ALT",
                        backup != null ? "Резерв не прошёл все проверки. Нажмите «Старт», чтобы подобрать ALT." :
                        "Нет сохранённого рабочего варианта. Нажмите «Старт», чтобы подобрать ALT.", Muted);
                }
                else if (result.Run == null)
                {
                    usage.Failure();
                    NetworkReport report = result.Report ?? result.Diagnostic;
                    ShowCheckDetails(null, games, result.Checks, report);
                    if (report != null) ShowEndpointResults(games, result.Checks, report);
                    else ResetGameResults();
                    if (result.PausedForNetwork)
                        SetStatus(logon ? "Автозапуск пропущен" : named == null ? "Подбор приостановлен" :
                            "Профиль не запущен", result.Diagnostic.Summary, Muted);
                    else
                        ReportFailure(named == null ? "Подходящий пресет не найден" : "Профиль не прошёл проверку",
                            result.Diagnostic == null ? "Подробности в результатах проверок." :
                                "Показана последняя проверка без пресета.");
                }
                else
                {
                    run = result.Run;
                    if (games != readyGames || backup != null || missingManual)
                        CommitConfiguration((object)named ?? presets.Items[0], games);
                    if (backup != null) AutoPreset.Remember(result, games, presetAudit);
                    StartMonitoring(result, games);
                }
                if (result != null && result.Diagnostic != null)
                    ShowNetworkReport(result.Diagnostic, "Проверка без нашего пресета");
            }
            catch (OperationCanceledException)
            {
                ResetGameResults();
                SetStatus("Остановлен", rankOnly ? "Сравнение отменено." : named == null ? "Автоподбор отменён." : "Запуск профиля отменён.", Muted);
            }
            catch (Exception error)
            {
                ResetGameResults();
                if (run == null) RefreshExternal();
                if (!rankOnly) usage.Failure();
                SetStatus(logon ? "Автозапуск остановлен" : named == null ? "Автоподбор остановлен" :
                    "Профиль не запущен", StartupMessage(error), Error);
                presetAudit.Complete(detail.Text);
                hints.SetToolTip(detail, error.Message);
            }
            presetAudit.Complete(status.Text);
            selection = null;
            // A persistence error after launch can leave a process without a monitor.
            if (run == null ? driverCleanupNeeded : subscribed != run && !monitor.Enabled)
                await FinishRunAsync(status.Text, detail.Text, status.ForeColor == Error, !logon);
            else
            {
                UpdateAction();
                if (exitRequested)
                    Close();
            }
        }
    }

    private EngineRun subscribed;
    private void WatchEngine()
    {
        EngineRun owner = run;
        if (owner == null || subscribed == owner) return;
        if (owner.WatchExit(delegate {
            try {
                BeginInvoke(new Action(async delegate {
                    if (run == owner && !stopping && !IsDisposed)
                        await FinishRunAsync("Движок завершился", "Процесс остановлен. Подробности в журнале.", true);
                }));
            } catch (InvalidOperationException) { }
        }))
        {
            subscribed = owner;
            monitor.Stop();
        }
        else monitor.Start(); // startup race or Windows denied process notifications
    }

    private CancellationTokenSource manualProbe;

    private async void Poll()
    {
        if (stopping || run == null)
            return;
        if (run.HasExited)
        {
            int code = run.ExitCode;
            await FinishRunAsync("Движок завершился", "Код выхода: " + code + ". Подробности в журнале.", true);
        }
        else if (run.HasRunningEngine())
        {
            WatchEngine();
            if (manualStarting)
            {
                manualStarting = false;
                string preset = (string)configuredSelection;
                usage.Begin(new PresetChoice(preset));
                SetStatus("Движок запущен", "Проверяем доступность адресов · " + preset, Muted);
                Reachable games = SelectedGames();
                EngineRun checkedRun = run;
                var probe = manualProbe = new CancellationTokenSource();
                try
                {
                    string startNetwork = AutoPreset.NetworkKey();
                    string startDns = CurrentDnsMode;
                    NetworkReport report = await NetworkDiagnostics.InspectAsync(games, 2, probe.Token);
                    probe.Token.ThrowIfCancellationRequested();
                    if (run == checkedRun && !stopping)
                    {
                        CommitConfiguration(configuredSelection, games);
                        if (startNetwork != AutoPreset.NetworkKey() || startDns == null || startDns != CurrentDnsMode)
                        {
                            activeChoice = new PresetChoice(preset);
                            activeGames = games;
                            InvalidateMeasurements();
                            SetStatus("Движок запущен", "Сеть или DNS изменились. Нажмите «Проверить».", theme.Warning);
                            presetAudit.Complete(detail.Text);
                            UpdateAction();
                            return;
                        }
                        presetAudit.Record(preset, "Запущен вручную", report);
                        ShowRunningChecks(new PresetChoice(preset), games, report.Stable, report);
                        presetAudit.Complete(status.Text);
                    }
                }
                catch (Exception)
                {
                    if (!probe.IsCancellationRequested && run == checkedRun && !stopping)
                    {
                        ResetGameResults();
                        SetStatus("Движок запущен", "Не удалось выполнить сетевые проверки.", Muted);
                        presetAudit.Complete(detail.Text);
                        activeChoice = new PresetChoice(preset);
                        activeGames = games;
                        activeChecks = Reachable.None;

                        UpdateAction();
                    }
                }
                finally
                {
                    if (manualProbe == probe) manualProbe = null;
                    probe.Dispose();
                }
            }
        }
        else if (DateTime.UtcNow - startedAt > TimeSpan.FromSeconds(15))
            await FinishRunAsync("Движок не запустился", "Процесс не появился за 15 секунд. Проверьте журнал.", true);
    }

    private async Task FinishRunAsync(string title, string message, bool failed, bool notify = true)
    {
        if (stopping)
            return;
        if (diagnosing != null)
            diagnosing.Cancel();
        if (manualStarting && presetAudit != null) presetAudit.Complete(title);
        stopping = true;
        if (manualProbe != null) manualProbe.Cancel();
        UpdateAction();
        SetStatus("Остановка…", "Завершаем движок и проверяем WinDivert.", Muted);
        if (run != null)
            ResetGameResults();
        monitor.Stop();
        subscribed = null;
        manualStarting = false;
        usage.End();
        if (failed) usage.Failure();
        EngineRun stoppingRun = run;
        run = null;
        activeChoice = null;
        activeChecks = Reachable.None;

        lastWorkingRun = null;
        try
        {
            await Task.Run(() =>
            {
                if (stoppingRun != null)
                {
                    using (stoppingRun)
                        stoppingRun.StopAndWait();
                }
                if (driverCleanupNeeded)
                    PortableWinDivert.Release(directory);
            });
            driverCleanupNeeded = false;
            if (failed && notify)
                ReportFailure(title, message);
            else
                SetStatus(title, message, failed ? Error : Muted);
        }
        catch (Exception error)
        {
            if (portableFolderLost)
            {
                // Do not trap a removed copy in the tray or retry Close forever.
                driverCleanupNeeded = false;
            }
            else
            {
                exitRequested = false;
                ReportFailure("Остановка не завершена", error.Message);
            }
        }
        finally
        {
            stopping = false;
            RefreshExternal();
            UpdateAction();
            if (exitRequested && !switchingConfiguration)
                Close();
        }
    }

    private void ReportFailure(string title, string message)
    {
        SetStatus(title, message, Error);

    }

    private void ReleaseRun()
    {
        usage.End();
        if (manualProbe != null) manualProbe.Cancel();
        monitor.Stop();
        subscribed = null;
        if (run != null)
        {
            run.Dispose();
            run = null;
        }
    }

    private void ShowStep(int index, int count)
    {
        hero.Progress = (double)index / count;
        hero.Invalidate();
    }

    private string stoppedExternal;
    private void SetStatus(string value, string description, Color color)
    {
        if (stoppedExternal != null && run == null && (color == Error || value == "Остановлен" ||
            value == "Подбор приостановлен" || value == "Нужен выбор ALT"))
            description += " Чтобы вернуть Flowseal, запустите службу вручную: " + stoppedExternal + ".";
        hero.Progress = 0;
        hero.Invalidate();
        if (!portableFolderLost && status.Text != value)
            Preferences.Record(value + (activeChoice == null ? "" : " · " + activeChoice.Base));
        status.Text = value;
        status.ForeColor = color;
        selfCheckShortcut.Visible = color == Error || presetNames.Length == 0;
        detail.Text = description;
        hints.SetToolTip(detail, description);
        railState.Text = value;
        railState.ForeColor = color;
        string tip = "Zapret Portable · " + value;
        tray.Text = tip.Substring(0, Math.Min(63, tip.Length));
    }

    private void OpenLog()
    {
        string path = Path.Combine(directory, EngineRun.LogFile);
        try
        {
            if (!File.Exists(path))
            {
                MessageBox.Show(this, "Журнал появится после запуска пресета.", Text);
                return;
            }
            System.Diagnostics.Process.Start("notepad.exe", "\"" + path + "\"");
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "Журнал");
        }
    }

    private void TrayMouseClick(object sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && !exitRequested && Enabled) OpenWindow();
    }

    private bool askingExit;
    private void ConfirmExit()
    {
        if (askingExit || exitRequested || !Enabled) return;
        if (confirmExit.Checked && (run != null || selection != null || changingDns || dnsOverride != null || stopping || switchingConfiguration))
        {
            askingExit = true;
            try
            {
                if (!Visible || WindowState == FormWindowState.Minimized) OpenWindow();
                int answer = Ask("Выйти из Zapret Portable?",
                    "Программа остановит Zapret и выключит активный DoH. При выключении DoH она вернёт прежний DNS. Чтобы оставить подключение, скройте окно крестиком.",
                    "Остаться", "Выйти", "Выйти и больше не спрашивать");
                if (answer != 1 && answer != 2) return;
                if (answer == 2) confirmExit.Checked = false;
            }
            finally { askingExit = false; }
        }
        RequestExit();
    }

    private void RequestExit()
    {
        if (exitRequested) return;
        exitRequested = true;
        Close();
    }

    private void OpenWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !exitRequested)
        {
            e.Cancel = true;
            Hide();
        }
        else if (e.CloseReason == CloseReason.UserClosing)
        {
            if (diagnosing != null) diagnosing.Cancel();
            if (selection != null || changingDns || switchingService || stopping || switchingConfiguration)
            {
                e.Cancel = true;
                if (selection != null)
                    selection.Cancel();

                UpdateAction();
            }
            else if (run != null || driverCleanupNeeded)
            {
                e.Cancel = true;
                // Let this Closing event finish before starting a cleanup that may close again.
                BeginInvoke(new Action(async () => await FinishRunAsync("Остановлен", "Нажмите «Старт», чтобы снова подключиться и проверить доступность сервисов.", false)));
            }
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (selection != null)
                selection.Cancel();
            if (diagnosing != null)
                diagnosing.Cancel();
            ReleaseRun();
            if (portableFiles != null) portableFiles.Dispose();
            if (watchingNetwork) NetworkChange.NetworkAddressChanged -= AddressChanged;
            networkDelay.Dispose();
            dnsSafety.Dispose();
            monitor.Dispose();
            tray.Dispose();
            if (dotIcon != null) dotIcon.Dispose();
            trayMenu.Dispose();
            hints.Dispose();
            brand.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            foreach (Font font in fonts.Values) font.Dispose();
            fonts.Clear();
        }
    }
}
