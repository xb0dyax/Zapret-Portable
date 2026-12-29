using System;
using System.Net;
using System.Net.Sockets;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// Stand-ins for all system integration. This file is only linked by smoke.ps1.
internal class LogonStartup
{
    internal const string Argument = "--start-in-tray";
    internal static bool Enabled;
    internal static bool Configure(bool? enabled, bool background) { return Enabled = enabled ?? Enabled; }
    internal static string Inspect(bool expected) { return expected == Enabled ? "Тестовая задача" : "Несовпадение"; }
}
internal class ExternalFlowseal
{
    public string[] ActiveServices = new string[0], StoppedServices = new string[0];
    internal bool EngineRunning;
    internal bool BlocksStart { get { return EngineRunning || ActiveServices.Length != 0; } }
    internal static ExternalFlowseal TestState = new ExternalFlowseal();
    public static ExternalFlowseal Detect(EngineRun exclude = null) { return TestState; }
    public static void StopConfirmedServices(string[] names) { throw new Exception(); }
}
internal class PortableWinDivert { public static void Release(string dir) {} }
internal static class DnsRecovery { internal static bool Watch(Action notify) { return false; } }
internal class DnsNetworkSwitch
{
    internal bool Plain { get { return false; } }
    internal bool Local { get { return LegacyWindows; } }
    internal static string DescribeAdapter(DnsNetworkSwitch change) { return "Тестовый адаптер"; }
    internal static bool shutdown;
    internal static bool RequiresShutdown() { return shutdown; }
    internal static void EndSession() { saved = null; shutdown = false; }
    internal static bool CanSetDns = true;
    internal static bool LegacyWindows { get; set; }
    internal bool CurrentAdapter() { return true; }
    internal bool OwnedBySession = true;
    internal bool Confirmed { get { return true; } }
    internal string Name { get { return Provider; } }
    internal string Provider;
    internal static DnsNetworkSwitch saved;
    internal static Exception applyFailure;
    internal static Action beforeApply;
    internal static DnsNetworkSwitch Load() { return saved; }
    internal static DnsNetworkSwitch Apply(RobloxDnsAlternative.Resolver resolver)
    {
        Applied++;
        if (beforeApply != null) beforeApply();
        if (applyFailure != null) throw applyFailure;
        return saved = new DnsNetworkSwitch { Provider = resolver.Name };
    }
    internal static Exception restoreFailure;
    internal bool Restore()
    {
        if (restoreFailure != null) throw restoreFailure;
        saved = null;
        return true;
    }
    internal static int Checks, Applied;
    internal bool RelayReady { get { return true; } }
    internal void PrepareVerification() { Checks++; }
    internal void Confirm() {}
}
internal sealed class EngineRun : IDisposable
{
    internal const string LogFile = "test.log";
    internal static int Starts;
    internal static string Current;
    internal static Action<string> OnStart;
    internal static EngineRun Start(string dir, string preset, Reachable games)
    {
        if (OnStart != null) OnStart(preset);
        Starts++;
        Current = preset;
        return new EngineRun();
    }
    internal static EngineRun StartPersonal(string dir, string script, Reachable games) { throw new Exception(); }
    internal bool HasExited { get; private set; }
    internal int ExitCode { get { return 0; } }
        internal Action SignalExit;
    internal bool WatchExit(Action exited) { SignalExit = exited; return true; }
    internal static bool Benchmarking;
    internal static int Scans;
    internal bool HasRunningEngine() {
        if (Benchmarking) {
            Scans++;
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("winws2")) p.Dispose();
        }
        return !HasExited;
    }
    internal void Stop() { HasExited = true; }
    internal void StopAndWait() { Stop(); }
    public void Dispose() { Stop(); }
}

internal sealed partial class MainWindow
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.SetCompatibleTextRenderingDefault(false);
            string engine = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "flowseal");
            GamesAvailable = !args.Contains("release-ui");
            if (GamesAvailable && args[0] != "bench") CheckPackageFiles(engine);
            Directory.CreateDirectory(engine);
            foreach (string file in new[] { "general.bat", "general (ALT2).bat", "general (ALT3).bat", "general (ALT4).bat" })
                File.WriteAllText(Path.Combine(engine, file), "");
            if (!GamesAvailable)
            {
                var legacy = new NamedProfile("С играми", new PresetChoice("general.bat"), Reachable.Roblox);
                NamedProfiles.Save(new[] { legacy }, legacy);
                GameProfiles.Save(Reachable.Roblox);
            }
            using (var form = new MainWindow(false, new LogonTrace()))
            {
                form.Opacity = 0;
                form.ShowInTaskbar = false;
                Exception failure = null;
                form.Shown += async delegate
                {
                    try {
                        if (!GamesAvailable) await form.CheckReleaseUi(args[0]);
                        else if (args[0] == "bench") await form.Benchmark();
                        else await form.Exercise(args[0],args.Length > 1);
                    }
                    catch (Exception ex) { Console.WriteLine(ex); failure = ex; }
                    finally { Application.ExitThread(); }
                };
                Application.Run(form);
                if (failure != null) throw failure;
            }
            Console.WriteLine("Passed offline UI smoke test.");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }

    private static void CheckPackages()
    {
        string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox-update");
        Directory.CreateDirectory(root);
        var launcher = Path.Combine(root, ReleasePackage.Launcher);
        string data = Path.Combine(root, "prefs.txt");
        File.WriteAllText(launcher, "old");
        File.WriteAllText(data, "prefs");
        string inventory = ReleasePackage.Launcher + "\nflowseal/bin/fixture.txt";
        const string version = "1.0.4";
        byte[] zip;
        using (var buffer = new MemoryStream())
        {
            using (var archive = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, true))
                foreach (string file in inventory.Split('\n'))
                    using (var output = new StreamWriter(archive.CreateEntry(file).Open())) output.Write("new");
            zip = buffer.ToArray();
        }
        using (var key = new System.Security.Cryptography.RSACryptoServiceProvider(3072,
            new System.Security.Cryptography.CspParameters(24) { Flags = System.Security.Cryptography.CspProviderFlags.CreateEphemeralKey }))
        {
            key.PersistKeyInCsp = false;
            string pub = key.ToXmlString(false);
            byte[] signature = key.SignData(ReleasePackage.SignedMessage(version, zip), "SHA256");
            var package = new ReleasePackage(version, zip, signature, pub, inventory);
            bool failed = false;
            try { new ReleasePackage("1.0.5", zip, signature, pub, inventory); }
            catch (System.Security.Cryptography.CryptographicException) { failed = true; }
            Verify(failed, "signature binds release version");
            failed = false;
            try { new ReleasePackage(version, zip, signature, pub, ReleasePackage.Launcher); }
            catch (InvalidDataException) { failed = true; }
            Verify(failed, "reject unexpected archive files");
            zip[0] ^= 1;
            failed = false;
            try { new ReleasePackage(version, zip, signature, pub, inventory); }
            catch (System.Security.Cryptography.CryptographicException) { failed = true; }
            Verify(failed, "reject modified ZIP before extraction");
            string extra = Path.Combine(root, "flowseal", "bin", "fixture.txt");
            try { package.Install(root, false, delegate {}, delegate { throw new IOException("test"); }); }
            catch (IOException error) { if (error.Message != "test") throw; }
            Verify(File.ReadAllText(launcher) == "old" && !File.Exists(extra) && File.ReadAllText(data) == "prefs",
                "failed replacement rolls back changed and new files");
            package.Install(root, false, delegate {}, delegate {});
            Verify(File.ReadAllText(launcher) == "new" && File.ReadAllText(extra) == "new" && File.ReadAllText(data) == "prefs",
                "signed replacement preserves unrelated data");
        }
    }

    private int exitAnswer;
    private async Task CheckReleaseUi(string folder)
    {
        CheckPackages();
        Program.ConfigureInstallation("--setup-startup-off");
        Verify(!LogonStartup.Enabled && Preferences.Read("startup") == "0", "installer remembers disabled startup");
        Program.ConfigureInstallation("--setup-startup-on");
        Verify(LogonStartup.Enabled && Preferences.Read("startup") == "1", "installer remembers enabled startup");
        Program.ConfigureInstallation("--remove-startup");
        Verify(!LogonStartup.Enabled && Preferences.Read("startup") == "1", "uninstall keeps preferences");
        Program.ConfigureInstallation("--setup-startup-on");
        Verify(Text == ProductRelease.Title && navigation.Count == 7 && tabs.Values.All(t => !t.Visible),
            "release title and seven sections");
        Verify(SelectedGames() == Reachable.None && configuredSelection == presets.Items[0] &&
            profiles.Count == 1 && !CanUseProfile(profiles[0]) && !fix.Visible && !repeat.Visible,
            "legacy game selection and game profile inactive");
        ExternalFlowseal.TestState.ActiveServices = new[] { "zapret" };
        await ToggleRunAsync();
        Verify(run == null && EngineRun.Starts == 0 && detail.Text.Contains("продолжает работать"),
            "incomplete package leaves other service alone before confirmation");
        ExternalFlowseal.TestState.ActiveServices = new string[0];
        RefreshExternal();
        SetStatus("Остановлен", InitialStatus(), Muted);
        foreach (int id in new[] { 0, 8, 2, 1, 7, 3, 6, 4, 5, 9, 10 })
        {
            if (navigation.ContainsKey(id)) navigation[id].PerformClick();
            else tabs[id].PerformClick();
            Verify(currentPage == id && pages[id].Visible, "navigation " + titles[id]);
            Snapshot(folder, "release-" + id);
            ToggleTheme();
            Snapshot(folder, "release-" + id);
            ToggleTheme();
        }
        guideSearch.Text = "ютуб видео";
        Verify(questions.Items.Count > 0 && questions.Items.Count < topics.Count, "guide searches Russian aliases and answers");
        guideSearch.Text = "zzzzzzzz";
        Verify(questions.Items.Count == 0, "guide empty state");
        guideSearch.Clear();
        Verify(questions.Items.Count == topics.Count, "reset guide");
        long seconds = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond;
        Preferences.Save("usage-30", (seconds - 31*86400) + ",6,1,0,0,0\n" +
            (seconds-8*86400) + ",11,1,0,0,0\n" + (seconds-86400) + ",11,2,604800,0,0\nPRIVATE");
        var priorUsage = new Usage().Describe();
        Verify(priorUsage.Contains("ALT11 168ч") && !priorUsage.Contains("ALT6") && !priorUsage.Contains("PRIVATE"),
            "usage restored, invalid records and entries older than 30 days excluded");
        Verify(!AutoPreset.Fresh("Полный тест · " + DateTime.Now.AddDays(1).ToString("dd.MM.yyyy HH:mm")) &&
            !AutoPreset.Fresh("Полный тест · " + DateTime.Now.AddDays(-7).ToString("dd.MM.yyyy HH:mm")) &&
            AutoPreset.Fresh("Полный тест · " + DateTime.Now.AddDays(-6).ToString("dd.MM.yyyy HH:mm")),
            "ranking validity window and future date");
        var folder104 = Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FlowsealPortable", "history-1.0.7"));
        string fixture = Path.Combine(folder104.FullName, "fixture.v4.ranking.txt");
        string stamp = DateTime.Now.AddDays(-8).ToString("dd.MM.yyyy HH:mm");
        File.WriteAllText(fixture, "general.bat\n\nПолный тест · " + stamp + " · 24 ALT\nDNS приложения · Cloudflare (192.0.2.1)\nИгры: Нет\nРежим · Баланс качества\n" +
            string.Join("\n", Usage.Names.Take(24).Select((n,i) => "[OK] Прошёл · " + (i+1) + ". " +
                (i == 0 ? "general.bat" : "general (" + n + ").bat") + "\n    ICMP 128 мс · HTTPS 125 мс · Основные адреса: 7/7")) +
            "\nПодробности по адресам\nPRIVATE");
        string archived = FeedbackMetrics();
        Verify(archived.Contains(stamp) && archived.Contains("ALT11 7/128/125") && archived.Contains("S ALT2 7/128/125") &&
            archived.Contains("Нет актуальных") && archived.Length < 1700 && !archived.Contains("192.0.2.1") && !archived.Contains("PRIVATE"),
            "24 archived ALTs included without live checks or raw addresses");
        Verify(DnsScore(new PingDiagnostics.Sample(6, new long[]{80,80,80,80,80,80})) >
            DnsScore(new PingDiagnostics.Sample(6, new long[]{90,90,90,90,90,90})), "DoH score rewards lower median at equal jitter");
        Verify(gameSearch == null && block.Items.Count == 2 && !useProfile.Enabled, "games disabled throughout release UI");
        ShowPage(9);
        Verify(!sendFeedback.Enabled, "empty feedback blocked");
        feedbackKinds[1].PerformClick();
        Verify(feedbackKind == 1 && feedbackPrompt.Text.Contains("улучшить"), "feedback category");
        feedbackKinds[0].PerformClick();
        feedbackText.Text = "Проверка закончилась, но видео не открывается. Что можно сделать?";
        Snapshot(folder, "release-feedback");
        ToggleTheme();
        Snapshot(folder, "release-9");
        ToggleTheme();
        string submitted = null;
        FeedbackPost = json => { submitted = json; return 502; };
        await SendFeedbackAsync();
        Verify(feedbackText.Text.StartsWith("Проверка") && sendFeedback.Enabled && submitted.Contains("Проверка") &&
            !submitted.Contains("DNS") && !submitted.Contains("Windows"), "feedback failure preserves draft and sends no diagnostics");
        FeedbackPost = json => 200;
        await SendFeedbackAsync();
        Verify(feedbackText.Text == "" && !sendFeedback.Enabled && sendFeedback.Text == "Отправлено", "confirmed feedback clears draft");
        ShowPage(4);
        Verify(rankingMode.SelectedIndex == 0 && !AutoPreset.PrioritizePing, "balanced ranking by default");
        Verify(!rankingMode.Parent.Controls.OfType<Label>().Any(label => label.Bounds.IntersectsWith(rankingMode.Bounds)),
            "ranking selector clear of captions");
        rankingMode.SelectedIndex = 1;
        AutoPreset.LoadRankingPreference();
        Verify(AutoPreset.PrioritizePing && Preferences.Read("ranking-mode") == "ping" &&
            rankingHint.Text.Contains("1 мс"), "ping ranking saved and reloaded");
        Snapshot(folder, "ranking-settings");
        rankingMode.SelectedIndex = 0;
        Verify(!AutoPreset.PrioritizePing && Preferences.Read("ranking-mode") == "balanced", "balanced ranking restored");
        ShowPage(8);
        DnsNetworkSwitch.CanSetDns = false;
        autoDoh.Checked = true;
        UpdateLogonSetting(true, false);
        UpdateAction();
        Verify(!autoDoh.Enabled && !AutoDohRequested && !dnsShortcut.Enabled && !dnsModeLink.Enabled &&
            !dnsPicker.Enabled && providerNote.Text == "" && dnsNote.Text.Contains("19041") &&
            hints.GetToolTip(dnsNote) == dnsNote.Text, "unsupported Windows offers no DoH switch or automatic selection");
        autoDoh.Checked = false;
        DnsNetworkSwitch.CanSetDns = true;
        UpdateLogonSetting(true, false);
        UpdateAction();
        Verify(autoDoh.Enabled && dnsShortcut.Enabled && dnsModeLink.Enabled && dnsPicker.Enabled,
            "supported Windows retains DoH choices");
        dnsPicker.SelectedIndex = 3;
        Verify(ChosenProvider.Name == "Quad9" && Preferences.Read("dns-choice") == "Quad9" &&
            DnsNetworkSwitch.Applied == 0, "picker saves provider without changing DNS");
        await CompareDnsAsync();
        Verify(dnsBenchmark != null && dnsBenchmark.Contains("6/6") && dnsBenchmark.Contains("Quad9") &&
            dnsBenchmark.Contains("Cloudflare") && dnsBenchmark.Contains("Google") && diagnosing == null &&
            ChosenProvider.Name == "Quad9" && DnsNetworkSwitch.Applied == 0, "compare DoH preserves manual choice and adapter");
        await ToggleDnsAsync();
        Verify(dnsOverride != null && dnsOverride.Provider == "Quad9" && !dnsPicker.Enabled, "explicit DoH selection");
        await ToggleDnsAsync();
        dnsPicker.SelectedIndex = 0;
        ShowPage(0);
        await ToggleRunAsync();
        Verify(activeChoice != null && modeSummary.Text.Contains(Friendly(activeChoice.Base)) &&
            activeGames == Reachable.None && readings.Count(r => r.Probe.IsPrimary) == 7 && fix.Visible && fix.Enabled,
            "working ALT and repair visible with 7 main checks");
        var beforeRepairRun = run;
        int previousDns = DnsNetworkSwitch.Applied;
        repairAnswers.Enqueue("Оставить текущий");
        await HelpAsync(null);
        Verify(run == beforeRepairRun && DnsNetworkSwitch.Applied == previousDns &&
            resultAdvice.Text.Contains("другой ALT") && new Usage().Describe().Contains("Исправление · проверки прошли") &&
            Preferences.Read("events").Contains("системный → системный"), "repair at 7/7 only repeats checks and records outcome");
        Verify(WindowsLabel(new Version(10,0,26300)) == "Windows 11" && WindowsLabel(new Version(10,0,19045)) == "Windows 10",
            "desktop Windows version label");
        Verify(FeedbackMetrics().Contains("ICMP сайтов в этом тесте 128 мс") && usage.Describe().Contains(" с · За 30 дней"),
            "archived ping tied to current ALT and short duration in seconds");
        Snapshot(folder, "repair-complete");
        ShowPage(9);
        Verify(!attachMetrics.Checked && attachment == "" && !previewMetrics.Enabled, "feedback metrics default off");
        feedbackPing = new PingDiagnostics.Summary();
        feedbackPing.Add(new long[]{11,12,13});
        dnsBenchmark = "Cloudflare · " + new PingDiagnostics.Sample(6, new long[]{12,15,12,15,12,15}).Describe();
        presetAudit.RankingPings[activeChoice.Base] = 45;
        var originalDetail = readings[0].Detail;
        readings[0].Detail = @"PRIVATE C:\\Users\\Test 192.0.2.1";
        feedbackText.Text = "Проверка";
        attachMetrics.Checked = true;
        var frozen = attachment;
        Verify(frozen.Contains("ALT11 7/128/125") && frozen.Length < 1750, "room for feedback alongside a full ranking");
        Verify(frozen.Contains("джиттер 3 мс") && frozen.Contains("без ответа 25%") && frozen.Contains("11/12/13") && frozen.Contains("45 мс") && frozen.Contains("7/7") &&
            !frozen.Contains("PRIVATE") && !frozen.Contains("192.0.2.1") && PublicAlt("general (PRIVATE).bat") == "другой",
            "feedback uses numeric pings and fixed fields only");
        readings[0].Detail = originalDetail;
        Snapshot(folder, "feedback-opt-in");
        feedbackText.Text = new string('x', 2000);
        Verify(!sendFeedback.Enabled && feedbackText.Text.Length == 2000, "combined limit protects draft");
        attachMetrics.Checked = false;
        Verify(sendFeedback.Enabled && attachment == "", "opt out removes summary");
        feedbackText.Text = "Проверка";
        attachMetrics.Checked = true;
        feedbackPing = null;
        FeedbackPost = json => { submitted = json; return 502; };
        await SendFeedbackAsync();
        var decoded = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string,object>>(submitted);
        Verify((string)decoded["text"] == feedbackText.Text + frozen && decoded.Count == 4 &&
            previewMetrics.Enabled && attachment == frozen, "preview matches mock delivery and survives retry");
        FeedbackPost = json => 200;
        await SendFeedbackAsync();
        Verify(!attachMetrics.Checked && attachment == "" && !previewMetrics.Enabled, "consent resets after success");
        attachMetrics.Checked = true;
        ShowPage(0);
        Verify(!attachMetrics.Checked, "consent resets on leaving feedback");
        Snapshot(folder, "release-on");
        ToggleTheme();
        Snapshot(folder, "release-on");
        ShowPage(8);
        Snapshot(folder, "release-8");
        ShowPage(6);
        Snapshot(folder, "release-results");
        ShowPage(0);
        Close();
        Verify(!Visible && !exitRequested && run != null, "window close keeps tray session");
        int requests = 0;
        Preferences.Save("available-version", "1.0.5");
        Preferences.Save("update-day", "2000-01-01");
        StartUpdateCheck();
        Verify(availableVersion == null && !trayUpdate.Available, "yesterday's offer hidden before refresh");
        bool prematureMarker = false;
        Releases.Transport = delegate {
            requests++;
            prematureMarker = Preferences.Read("update-day") == Today;
            throw new System.IO.IOException("offline");
        };
        await CheckUpdatesAsync(false);
        Verify(requests == 1 && !prematureMarker && retryOnConnection && Preferences.Read("available-version") == "" &&
            Preferences.Read("update-day") == Today && !trayUpdate.Available, "offline clears old offer, allows retry");
        Releases.Transport = delegate { requests++; return System.Text.Encoding.UTF8.GetBytes("{\"tag_name\":\"v1.0.5\"}"); };
        await CheckUpdatesAsync(false);
        await CheckUpdatesAsync(false);
        Verify(!Visible && requests == 2 && !retryOnConnection && trayUpdate.Available && Preferences.Read("notice-day") == Today,
            "one daily update check and one retry with tray action, no window");
        ShowAvailable(null);
        StartUpdateCheck();
        Verify(availableVersion == "1.0.5" && trayUpdate.Available && requests == 2, "same day offer restored without extra request");
        Verify(Releases.ParseLatest("{\"tag_name\":\"v1.0.2\"}", "1.0.4") == null, "ignore older version");
        OpenWindow();
        Verify(updateBanner.Visible && updateBanner.Text.Contains("1.0.5"), "update in opened window");
        Snapshot(folder, "release-update");
        for (int i = 0; i < 2; ++i)
        {
            ShowUpdateStage(availableVersion, "Готовим перезапуск…");
            Verify(updateScreen.Visible && Controls.GetChildIndex(updateScreen) == 0 && updateStage.Enabled && !frame.Enabled && !trayMenu.Enabled &&
                updateStage.ForeColor == theme.Muted, "readable update in both themes");
            Snapshot(folder, "update-progress");
            EndUpdateStage();
            ToggleTheme();
        }
        Verify(frame.Enabled && trayMenu.Enabled && !updateScreen.Visible, "update controls restored");
        FormClosing += delegate(object sender, FormClosingEventArgs e) { e.Cancel = true; };
        var keyMessage = Message.Create(exitButton.Handle, 0x100, (IntPtr)Keys.Enter, IntPtr.Zero);
        Verify(exitButton.PreProcessMessage(ref keyMessage) && !exitRequested, "ignore Enter");
        keyMessage.WParam = (IntPtr)Keys.Space;
        Verify(exitButton.PreProcessMessage(ref keyMessage) && !exitRequested, "ignore Space");
        Hide();
        TrayMouseClick(null, new MouseEventArgs(MouseButtons.Right, 1, 0, 0, 0));
        Verify(!Visible, "right click keeps window hidden");
        TrayMouseClick(null, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
        Verify(Visible && confirmExit.Checked, "single click opens window");
        exitButton.PerformClick();
        Verify(!exitRequested && run != null && confirmExit.Checked, "cancel exit");
        exitAnswer = 2;
        exitButton.PerformClick();
        Verify(Preferences.Read("confirm-exit") == "0", "save exit choice");
        for (int i = 0; i < 50 && (run != null || stopping); i++) await Task.Delay(20);
        Verify(exitRequested && run == null && !stopping, "window exit stops engine");
        // This fixture disposes the shared single-window fonts. Run it after all snapshots.
        NamedProfiles.Save(profiles, null, "general (ALT13).bat");
        using (var missing = new MainWindow(false))
        {
            Verify(missing.missingManual && missing.detail.Text.Contains("недоступен"), "missing saved ALT warning");
            int previousStarts = EngineRun.Starts;
            await missing.StartAtLogonAsync();
            Verify(missing.run == null && EngineRun.Starts == previousStarts && missing.status.Text.Contains("пропущен"),
                "missing manual ALT never starts a substitute at logon");
            await missing.ChangePresetAsync(missing.presets.Items[0]);
            string selectedName, manualName;
            Verify(NamedProfiles.Load(missing.presetNames, out selectedName, out manualName).Length == 1 &&
                manualName == null && selectedName == null && !missing.missingManual, "explicit auto clears missing ALT without losing profiles");
        }
    }

    private async Task Benchmark()
    {
        EngineRun.Benchmarking = true;
        run = new EngineRun();
        startedAt = DateTime.UtcNow;
        WatchEngine();
        await Task.Delay(1300);
        using (var p = System.Diagnostics.Process.GetCurrentProcess()) {
            Console.WriteLine("open private MiB {0:F2}", p.PrivateMemorySize64/1048576d);
            Hide();
            await Task.Delay(1800);
            p.Refresh();
            EngineRun.Scans = 0;
            var cpu = p.TotalProcessorTime;
            await Task.Delay(12000);
            p.Refresh();
            Console.WriteLine("tray 12s: private MiB {0:F2} WS {1:F2} CPU ms {2} scans {3}",
                p.PrivateMemorySize64/1048576d, p.WorkingSet64/1048576d, (p.TotalProcessorTime-cpu).TotalMilliseconds,EngineRun.Scans);
            Show();
            Verify(Visible && run != null,"tray return");
        }
    }

    private static void CheckPackageFiles(string engine)
    {
        string folder = AppDomain.CurrentDomain.BaseDirectory;
        var files = File.ReadAllLines(Path.Combine(folder, "required-files.txt"));
        Verify(files.Length == 67 && files.Count(f => f.EndsWith(".bin")) == 27 &&
            files.Count(f => f.EndsWith(".bat")) == 25 && files.Count(f => f.EndsWith(".lua")) == 6 &&
            files.Count(f => f.EndsWith(".txt")) == 5, "required package inventory");
        foreach (var file in files)
        {
            string path = Path.Combine(engine, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "fixture");
        }
        const string missing = "general (ALT7).bat";
        File.Delete(Path.Combine(engine, missing));
        File.WriteAllText(Path.Combine(engine, "general (EXTRA).bat"), "fixture");
        using (var form = new MainWindow(false))
        {
            int starts = EngineRun.Starts, dns = DnsNetworkSwitch.Applied;
            string history = Preferences.Read("events");
            var choice = new PresetChoice("general.bat", "general (ALT2).bat", "Youtube");
            string report = form.SelfCheckReport(null, null, true);
            Verify(form.presetNames.Length == 24 && !form.presetNames.Contains(missing) &&
                report.Contains("23 из 24") && report.Contains(missing + " — отсутствует"),
                "missing BAT before startup despite extra preset");
            File.WriteAllText(Path.Combine(engine, missing), "fixture");
            string complete = form.SelfCheckReport(choice, null, true);
            Verify(complete.Contains("24 из 24") && complete.Contains("Все обязательные файлы на месте.") &&
                complete.Contains("Выбранный ALT · general.bat — на месте") &&
                complete.Contains("Донор · general (ALT2).bat — на месте"), "complete package without optional files");
            foreach (string file in new[] { choice.Base, choice.Donor, @"bin\winws2.exe", @"lists\list-general.txt",
                @"lua\quic-upgrade.lua", @"lua\wssize-retry.lua", @"bin\ACTIVE_GAME_UDP.bin" })
            {
                string path = Path.Combine(engine, file);
                bool empty = file.EndsWith(".bin");
                if (empty) File.WriteAllText(path, "");
                else File.Delete(path);
                report = form.SelfCheckReport(choice, null, true);
                string label = file == choice.Base ? "Выбранный ALT · " : file == choice.Donor ? "Донор · " : "";
                Verify(report.Contains(label + file + (empty ? " — пуст" : " — отсутствует")) &&
                    !report.Contains("Все обязательные файлы на месте."), "package failure " + file);
                File.WriteAllText(path, "fixture");
                Verify(form.SelfCheckReport(choice, null, true) == complete, "package restored " + file);
            }
            Verify(EngineRun.Starts == starts && DnsNetworkSwitch.Applied == dns && DnsNetworkSwitch.saved == null &&
                Preferences.Read("events") == history, "package self-check is read-only");
            form.CommitConfiguration(form.presetNames.Single(n => n == "general (ALT13).bat"), Reachable.None);
        }
        using (var reopened = new MainWindow(false))
        {
            Verify(reopened.ManualPreset == "general (ALT13).bat" && reopened.presets.SelectedItem == reopened.configuredSelection &&
                reopened.detail.Text.Contains("ALT13"), "ALT13 restored after reopening");
            reopened.CommitConfiguration(reopened.presets.Items[0], Reachable.None);
        }
        using (var automatic = new MainWindow(false))
        {
            Verify(automatic.configuredSelection == automatic.presets.Items[0] && !automatic.missingManual, "automatic mode clears manual selection");
        }
        Directory.Move(engine, Path.Combine(folder, "package-fixture"));
    }

    private static void Verify(bool value, string name)
    {
        if (!value) throw new Exception(name);
        Console.WriteLine("OK " + name);
    }

    private void Snapshot(string folder, string name)
    {
        var surface = updateScreen != null && updateScreen.Visible ? updateScreen : frame;
        surface.Refresh();
        using (var image = new Bitmap(surface.Width, surface.Height))
        {
            surface.DrawToBitmap(image, surface.ClientRectangle);
            image.Save(Path.Combine(folder, name + (theme.Dark ? "-dark" : "-light") + ".png"), ImageFormat.Png);
        }
    }

    private static bool forceLoss, simulateDns, imagesOnly, firstGameFailure, resolvesWithDoh;
    private static int staleRounds, probeRounds, diagnosticSiteRequests;
    private static int DnsPrompts, DnsAnswer = 1, BackupPrompts, BackupAnswer = 1;
    private string BackupNotice;
    private static Reachable timedOut;
    private static int? controlTimeoutStart;
    private static int? dnsFailureStart;
    private static bool changeNetworkOnConsent, compareDnsModes;

    private readonly System.Collections.Generic.Queue<string> repairAnswers =
        new System.Collections.Generic.Queue<string>();
    private const string RepairSearch = "Попробовать другие ALT по рейтингу";
    private const string RepairAccept = "Да, всё работает";
    private const string RepairNext = "Нет, попробовать другой ALT";
    private const string RepairRestore = "Вернуть исходные настройки";

    private int AnswerRepairDialog(string note, string[] answers)
    {
        if (answers[0] == "Включить DoH и проверить")
        {
            if (repairAnswers.Count != 0) throw new Exception("Unexpected DoH prompt during ALT repair");
            if (changeNetworkOnConsent) AutoPreset.TestNetwork = "repair-new-network";
            return 0;
        }

        if (DnsNetworkSwitch.applyFailure is SafeDnsFailure && answers[0] == RepairSearch)
        {
            safeRepairOffered = true;
            return answers.Length - 1;
        }
        if (answers[0] == "Попробовать другой ALT")
        {
            Verify(answers.SequenceEqual(new[] { "Попробовать другой ALT", "Оставить текущий" }) &&
                note.Contains("7/7"), "success dialog asks before switching");
            return repairAnswers.Count == 0 ? -1 : Array.IndexOf(answers, repairAnswers.Dequeue());
        }
        if (repairAnswers.Count == 0) throw new Exception("Unexpected repair dialog: " + note);
        string answer = repairAnswers.Dequeue();
        if (answer == RepairSearch)
        {
            var expected = new System.Collections.Generic.List<string> { RepairSearch, "Показать проверки" };
            if (undoChoice != null) expected.Add("Вернуть " + Friendly(undoChoice.Base) + " и прежние игры");
            expected.Add("Закрыть");
            Verify(answers.SequenceEqual(expected) && note.Contains("Не подтверждено"), "repair search dialog");
        }
        else
        {
            Verify(answers.SequenceEqual(new[] { RepairAccept, RepairNext, RepairRestore }) &&
                note.Contains("Сейчас работает " + Friendly(activeChoice.Base)) && note.Contains("Проблема решена?") &&
                run != null && !run.HasExited && EngineRun.Current == activeChoice.Base,
                "repair confirmation dialog " + activeChoice.Base);
        }
        return Array.IndexOf(answers, answer);
    }

    private bool safeRepairOffered;
    private static string presetForTest;
    internal static ProbeReading[] Samples(NetworkProbe[] probes)
    {
        probeRounds++;
        bool stale = DnsNetworkSwitch.saved != null && staleRounds-- > 0;
        return probes.Select(p => {
            string host = new Uri(p.Url).Host;
            if (p.Check == Reachable.None)
            {
                diagnosticSiteRequests++;
                if (host == "www.youtube.com")
                    return new ProbeReading(false, 50, 0, System.Net.WebExceptionStatus.NameResolutionFailure);
                if (diagnosticSiteRequests <= 6)
                    return new ProbeReading(false, 4000, 0, System.Net.WebExceptionStatus.Timeout);
                if (host == "gateway.discord.gg") return new ProbeReading(true, 426, 404);
                if (host == "cdn.discordapp.com") return new ProbeReading(true, 337, 403);
                return new ProbeReading(true, 3159, 200);
            }
            if ((p.Check & timedOut) != 0 ||
                (p.Check == Reachable.Control && EngineRun.Starts == controlTimeoutStart))
                return new ProbeReading(false, 4000, 0, System.Net.WebExceptionStatus.Timeout);
            bool failed = firstGameFailure && p.Check == Reachable.Overwatch && EngineRun.Current == presetForTest ||
                EngineRun.Current == "general (ALT4).bat" ||
                EngineRun.Current == "general (ALT3).bat" && p.Check == Reachable.Discord ||
                forceLoss && p.Check == Reachable.RobloxCover;
            if (compareDnsModes)
                failed |= (p.Check == Reachable.GoogleStatic &&
                    (EngineRun.Current == "general (ALT2).bat" || DnsNetworkSwitch.saved != null)) ||
                    (DnsNetworkSwitch.saved != null && EngineRun.Current == "general.bat" && p.Check == Reachable.Discord);
            bool dnsFailed = (EngineRun.Starts == dnsFailureStart && DnsNetworkSwitch.saved == null) || stale ||
                (simulateDns && (!resolvesWithDoh || DnsNetworkSwitch.saved == null));
            if (dnsFailed && (!imagesOnly || p.Check != Reachable.YouTube) &&
                (p.Check & (Reachable.YouTube | Reachable.RobloxCover | Reachable.RobloxAvatar)) != 0)
                return new ProbeReading(false, 50, 0, System.Net.WebExceptionStatus.NameResolutionFailure,
                    note: p.Check == Reachable.YouTube ? "ошибка DNS" : "API HTTP 200 · tr.rbxcdn.com · ошибка DNS");
            return new ProbeReading(!failed, EngineRun.Current == "general (ALT2).bat" ? 65 : EngineRun.Current == "general (ALT3).bat" ? 20 : 90, failed ? 404 : 200);
        }).ToArray();
    }

    private async Task CheckRepairDialogs(string scenario, string[] replies, string[] expectedStarts)
    {
        AutoPreset.TestNetwork = "repair-" + scenario;
        const string original = "general (ALT3).bat";
        const Reachable games = Reachable.Apex | Reachable.Pubg;
        SetGameBoxes(games);
        await ChangePresetAsync(original);
        await ToggleRunAsync();
        Poll();
        for (int i = 0; i < 30 && activeChoice == null; i++) await Task.Delay(25);
        Verify(run != null && activeChoice != null && activeChoice.Base == original && fix.Enabled &&
            activeGames == games && (activeChecks & Reachable.Discord) == 0, "repair setup " + scenario);
        var originalChoice = activeChoice;
        var originalChecks = activeChecks;
        var starts = new System.Collections.Generic.List<string>();
        repairAnswers.Enqueue(RepairSearch);
        foreach (string reply in replies) repairAnswers.Enqueue(reply);
        EngineRun.OnStart = starts.Add;
        try { await HelpAsync(null); }
        finally { EngineRun.OnStart = null; }

        Verify(repairAnswers.Count == 0 && starts.SequenceEqual(expectedStarts),
            "repair sequence " + scenario + " " + string.Join(", ", starts));
        string error;
        Verify(run != null && !run.HasExited && activeChoice != null && activeChoice.Base == expectedStarts.Last() &&
            EngineRun.Current == activeChoice.Base && activeGames == games && SelectedGames() == games &&
            readyGames == games && GameProfiles.Load(out error) == games && error == null && !HasPendingGames,
            "repair active ALT and saved games " + scenario);
        if (replies.Last() == RepairAccept)
        {
            Verify(undoChoice == originalChoice && undoGames == games &&
                (activeChecks & NetworkDiagnostics.Expected(games)) == NetworkDiagnostics.Expected(games) &&
                Preferences.Read("events").Split('\n')[0].Contains("Исправление · ALT3 → " + Usage.Short(Usage.Id(activeChoice.Base))) &&
                Preferences.Read("events").Split('\n')[1].Contains("пользователь подтвердил работу"),
                "repair accepted and undo available " + scenario);
        }
        else
        {
            Verify(activeChoice == originalChoice && activeChecks == originalChecks &&
                readings.Any(row => row.Probe.Check == Reachable.Discord && !row.Passed),
                "repair restored initial ALT and checks " + scenario);
        }
        await ToggleRunAsync();
    }

    private async Task CheckRankingOrder(string folder, string network, Reachable games, bool useRanking)
    {
        AutoPreset.TestNetwork = network;
        string path = Path.Combine(folder, network + (games == Reachable.None ? "" : "-" + (int)games));
        File.WriteAllText(path + ".txt", "general (ALT3).bat\t0\treuse-v2");
        string expected = useRanking ? "general (ALT2).bat" : "general.bat";
        string firstStep = null;
        Action<string, string> progress = (title, message) => { if (firstStep == null) firstStep = message; };
        var start = await AutoPreset.PickAsync(directory, presetNames, games, false, progress, () => {}, CancellationToken.None);
        Verify(firstStep.Contains("Попытка 1") || firstStep.Contains("попытка 1"), "attempt separate from preset name");
        if (useRanking) Verify(firstStep.StartsWith(expected) && firstStep.Contains("Лидер рейтинга"), "reason and first ranked ALT visible");
        Verify(start.Run != null && start.Choice.Base == expected, "start ranking order " + network + " " + games + " expected " + expected + " actual " + start.Choice.Base);
        start.Run.Dispose();

        var skipped = new System.Collections.Generic.HashSet<string> { "general (ALT3).bat" };
        var repair = await AutoPreset.RepairAsync(directory, presetNames, games, skipped, progress,
            () => {}, CancellationToken.None, new PresetAudit(games));
        Verify(repair.Run != null && repair.Choice.Base == expected && skipped.Count == 2,
            "repair ranking order " + network + " " + games);
        repair.Run.Dispose();
    }

    private async Task CheckRankingScopes(string folder)
    {
        string path = Path.Combine(folder, "scope.v4.ranking.txt");
        string[] report = { "general (ALT2).bat", "", "Полный тест · " + DateTime.Now.ToString("dd.MM.yyyy HH:mm") + " · 4 ALT", AutoPreset.DnsLabel(),
            "Игры: Нет", AutoPreset.RankingRule, "Основные адреса:", "[OK] Прошёл · 1. general (ALT2).bat" };
        File.WriteAllLines(Path.Combine(folder, "old-sites.v3.ranking.txt"), report);
        File.WriteAllText(Path.Combine(folder, "old-sites.v3.stats-DNS-Windows.txt"),
            "general (ALT2).bat\t10\t10\t" + DateTime.UtcNow.Ticks);
        await CheckRankingOrder(folder, "old-sites", Reachable.None, false);
        File.WriteAllLines(Path.Combine(folder, "old-score.v4.ranking.txt"), report.Where(s => s != AutoPreset.RankingRule));
        await CheckRankingOrder(folder, "old-score", Reachable.None, false);
        LoadRanking();
        Verify(rankingInfo.Text.Contains("Старые критерии"), "old score remains readable but cannot pick a winner");
        File.WriteAllLines(path, report);
        File.WriteAllLines(Path.Combine(folder, "mode-mismatch.v4.ranking.txt"), report);
        rankingMode.SelectedIndex = 1;
        await CheckRankingOrder(folder, "mode-mismatch", Reachable.None, false);
        LoadRanking();
        Verify(rankingInfo.Text.Contains("Старые критерии") && rankingModeNote.Text.Contains("Приоритет пинга"),
            "other mode ranking visible but excluded");
        rankingMode.SelectedIndex = 0;
        File.WriteAllText(Path.Combine(folder, "scope.v4.stats-DNS-Windows.txt"),
            "general.bat\t50\t50\t" + DateTime.UtcNow.Ticks);
        await CheckRankingOrder(folder, "scope", Reachable.None, true);
        File.WriteAllLines(Path.Combine(folder, "expired.v4.ranking.txt"),
            report.Select(x => x.StartsWith("Полный тест") ? "Полный тест · " + DateTime.Now.AddDays(-8).ToString("dd.MM.yyyy HH:mm") : x));
        await CheckRankingOrder(folder, "expired", Reachable.None, false);
        await CheckRankingOrder(folder, "scope-other", Reachable.None, false);
        LoadRanking();
        Verify(rankingInfo.Text.Contains("Другая сеть") && rankText.Contains("general (ALT2).bat"),
            "previous ranking from another network is labeled");
        await CheckRankingOrder(folder, "scope", Reachable.Apex, false);
        SetGameBoxes(Reachable.Apex);
        LoadRanking();
        Verify(rankingInfo.Text.Contains("Другой набор игр") && rankText.Contains("general (ALT2).bat"),
            "previous ranking for other games is labeled");
        SetGameBoxes(Reachable.None);

        DnsNetworkSwitch.saved = new DnsNetworkSwitch { Provider = "Cloudflare" };
        await CheckRankingOrder(folder, "scope", Reachable.None, false);
        LoadRanking();
        Verify(rankingInfo.Text.Contains("DNS изменён"), "previous ranking for another DNS is labeled");
        DnsNetworkSwitch.saved = null;
        File.WriteAllLines(Path.Combine(folder, "legacy.v4.ranking.txt"), report.Where(line => !line.StartsWith("DNS приложения")));
        await CheckRankingOrder(folder, "legacy", Reachable.None, false);
        LoadRanking();
        Verify(rankingInfo.Text.Contains("DNS не записан"), "legacy ranking is visible without influencing selection");
    }

    private async Task CheckStorageFailures(string historyFolder)
    {
        AutoPreset.TestNetwork = "storage";
        string path = Path.Combine(historyFolder, "storage");
        string backup = path + ".backup.txt";
        await RestoreBackupAsync();
        Verify(BackupNotice.Contains("нет доступного резерва"), "missing backup has its own message");
        File.WriteAllText(backup, "broken");
        await RestoreBackupAsync();
        Verify(detail.Text.Contains("повреждён") && run == null, "invalid backup warning");
        using (File.Open(backup, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await RestoreBackupAsync();
            Verify(detail.Text.Contains("прочитать резерв") && run == null, "unreadable backup warning");
        }

        string settings = Path.GetDirectoryName(historyFolder);
        string startupPath = Path.Combine(settings, "startup.txt");
        using (File.Open(startupPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            UpdateLogonSetting(true, false);
            Verify(startup.Text.Contains("не сохранён") && saveWarning.Text.Contains("автозапуска"),
                "startup preference warning");
        }
        UpdateLogonSetting(true, false);
        Verify(!startup.Text.Contains("не сохранён"), "startup preference retry");

        string games = Path.Combine(settings, "games.txt");
        File.WriteAllText(games, "broken");
        string error;
        Verify(GameProfiles.Load(out error) == Reachable.None && error.Contains("повреждены"), "invalid game settings");
        using (File.Open(games, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Verify(GameProfiles.Load(out error) == Reachable.None && error.Contains("прочитать"), "unreadable games");
            CommitConfiguration(presets.Items[0], Reachable.None);
            UpdateAction();
            Verify(saveWarning.Text.Contains("Настройки игр не сохранены"), "game save warning");
        }
        CommitConfiguration(presets.Items[0], Reachable.None);
        UpdateAction();
        Verify(saveWarning.Text.Length == 0 && File.ReadAllText(games) == "0", "game save retry");

        using (File.Open(path + ".txt", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (File.Open(path + ".v4.stats-DNS-Windows.txt", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            await ToggleRunAsync();
            Verify(run != null && !run.HasExited && activeChoice != null && action.Text == "Стоп" &&
                saveWarning.Text.Contains("историю ALT") && saveWarning.Text.Contains("статистику"),
                "history and statistics warning with running ALT");
            await ToggleRunAsync();
        }
        await ToggleRunAsync(true);
        LoadRanking();
        string previous = rankText;
        Verify(previous.Length > 0 && saveWarning.Text.Length == 0, "storage retry succeeds");
        await ToggleRunAsync();
        using (File.Open(path + ".v4.ranking.txt", FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await ToggleRunAsync(true);
            LoadRanking();
            Verify(run != null && !run.HasExited && saveWarning.Text.Contains("рейтинг") &&
                rankText == previous && rankingInfo.Text.Contains("предыдущий отчёт"), "stale ranking warning");
            await ToggleRunAsync();
        }
        await ToggleRunAsync(true);
        LoadRanking();
        Verify(!rankingInfo.Text.Contains("предыдущий отчёт") && saveWarning.Text.Length == 0,
            "ranking warning cleared on successful retry");
        await ToggleRunAsync();

        string resolverPath = Path.Combine(settings, "dns-choice.txt");
        using (File.Open(resolverPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            dnsPicker.SelectedIndex = 2;
            Verify(ChosenProvider.Name == "Google Public DNS" && saveWarning.Text.Contains("DNS-сервера"), "DNS resolver preference warning");
        }
        dnsPicker.SelectedIndex = 0;
        Verify(Preferences.Read("dns-choice") == "Автоматически" && !saveWarning.Text.Contains("DNS-сервера"), "DNS resolver preference retry");
        Preferences.Save("resolver", "Google Public DNS");
        int applied = DnsNetworkSwitch.Applied;
        await ToggleDnsAsync();
        Verify(dnsOverride != null && dnsOverride.Provider == "Cloudflare" && DnsNetworkSwitch.Applied == applied + 1 &&
            networkDetails.Contains("После включения DoH") && networkDetails.Contains("До включения DoH"),
            "old fallback never overrides automatic Cloudflare first, stop at first success");
        await ToggleDnsAsync();
        applied = DnsNetworkSwitch.Applied;
        staleRounds = 4;
        await ToggleDnsAsync();
        Verify(dnsOverride != null && dnsOverride.Provider == "Google Public DNS" && DnsNetworkSwitch.Applied == applied + 2 &&
            networkDetails.Contains("Cloudflare · Первая проверка") && networkDetails.Contains("YouTube · миниатюра") &&
            networkDetails.Contains("После включения DoH · Google Public DNS"),
            "automatic DoH retries Cloudflare before Google and records both attempts");
        foreach (string reason in new[] { "После выхода из сна", "После смены сети" })
        {
            await DiagnoseNetworkAsync(quick: true, backgroundReason: reason);
            Verify(networkDetails.StartsWith(reason) && networkDetails.Contains("Подбор при включении DoH") &&
                networkDetails.IndexOf("Cloudflare · Первая проверка") >= 0 &&
                networkDetails.IndexOf("Cloudflare · Первая проверка") == networkDetails.LastIndexOf("Cloudflare · Первая проверка") &&
                DnsNetworkSwitch.Applied == applied + 2, "single original DoH selection retained " + reason);
        }
        await ToggleDnsAsync();
        Verify(activeDohDetails == null, "forget provider attempts on DNS restore");
        dnsPicker.SelectedIndex = 1;
        applied = DnsNetworkSwitch.Applied;
        staleRounds = 4;
        await ToggleDnsAsync();
        Verify(dnsOverride == null && DnsNetworkSwitch.Applied == applied + 1 && !networkDetails.Contains("Google Public DNS"),
            "explicit Cloudflare failure restores DNS without switching providers");
        dnsPicker.SelectedIndex = 0;

        DnsNetworkSwitch.saved = new DnsNetworkSwitch { Provider = "Cloudflare" };
        DnsNetworkSwitch.restoreFailure = new IOException("Снимок заблокирован.");
        RefreshDnsMode(restoreInterrupted: true);
        UpdateAction();
        RefreshDnsMode();
        UpdateAction();
        Verify(dnsReadError && dnsNote.Text.Contains("Снимок заблокирован"), "interrupted DNS restore warning");
        DnsNetworkSwitch.restoreFailure = null;
        RefreshDnsMode(restoreInterrupted: true);
        UpdateAction();
        Verify(!dnsReadError && dnsOverride == null && !dnsFeedback.Text.Contains("Снимок заблокирован"),
            "DNS restore warning cleared on retry");
    }

    private async Task Exercise(string folder, bool skipSockets)
    {
        Verify(theme.Dark, "dark default");
        Verify(startup.Checked && autoAlt.Checked && !autoDoh.Checked && SelectedGames() == Reachable.None, "startup defaults");
        Verify(GameProfiles.Catalog.All(g => ExtraChecks(g,1).All(p => p.HostOnly && new Uri(p.Url).Scheme == "https")) &&
            ExtraChecks(GameProfiles.Catalog[0],6).Length == 0, "opt-in diagnostic endpoints");
        Verify(Preferences.Read("events").Contains("Остановлен") && trayDns != null && trayRepair != null, "local history and tray actions");
        var originalHistory = Preferences.Read("events");
        string report = SelfCheckReport(SelectedChoice(), run, startupEnabled);
        Verify(selfCheckButton.Enabled && report.Contains("bin\\winws2.exe") && report.Contains("Тестовая задача") &&
            report.Contains("Нет незавершённого восстановления") && report.Contains("Запуск Zapret Portable при входе") &&
            originalHistory == Preferences.Read("events") && DnsNetworkSwitch.Applied == 0 && EngineRun.Starts == 0,
            "read-only check of files, startup and DNS");
        ExternalFlowseal.TestState.EngineRunning = true;
        RefreshExternal();
        Verify(detail.Text.Contains("Закройте другую копию") &&
            SelfCheckReport(null, null, true).Contains("Обнаружен другой движок"), "engine conflict and next action");
        ExternalFlowseal.TestState.EngineRunning = false;
        ExternalFlowseal.TestState.ActiveServices = new[] { "zapret" };
        RefreshExternal();
        Verify(detail.Text.Contains("Старт") && SelfCheckReport(null, null, true).Contains("Активная служба"),
            "service conflict and next action");
        ExternalFlowseal.TestState.ActiveServices = new string[0];
        RefreshExternal();
        DnsNetworkSwitch.saved = new DnsNetworkSwitch { OwnedBySession = false };
        Verify(CheckDnsRecovery().Contains("незавершённого восстановления") && DnsNetworkSwitch.saved != null,
            "pending DNS recovery remains untouched");
        DnsNetworkSwitch.saved.OwnedBySession = true;
        Verify(CheckDnsRecovery().Contains("текущем сеансе"), "active DNS session is not an orphan");
        DnsNetworkSwitch.saved = null;
        startup.Checked = false;
        Verify(!LogonStartup.Enabled && !autoAlt.Enabled && Preferences.Read("startup") == "0", "remember opt out");
        startup.Checked = true;
        WindowState = FormWindowState.Minimized;
        Verify(Visible, "minimize keeps taskbar window");
        WindowState = FormWindowState.Normal;
        Snapshot(folder, "first");
        ToggleTheme();
        Verify(!WindowTheme.Load().Dark, "explicit light preference");
        Snapshot(folder, "overview");
        Verify(NetworkProbe.ValidGateway("{\"url\":\"wss://gateway.discord.gg\"}") &&
            !NetworkProbe.ValidGateway("{\"url\":\"wss://gateway.discord.gg.invalid\"}") &&
            !NetworkProbe.ValidGateway("{}") && !NetworkProbe.ValidGateway("<html>"), "Discord Gateway payload");
        var common = NetworkDiagnostics.SelectedProbes(Reachable.None);
        var main = common.Where(p => (p.Check & Reachable.MainSites) != 0).ToArray();
        Verify(main.Length == 7 && main.Select(p => new Uri(p.Url).Host).Distinct().Count() == 7 &&
            main.Single(p => (p.Check & Reachable.DiscordSites) != 0).Url == "https://discord.com/api/v10/gateway" &&
            main.Single(p => p.Check == Reachable.CloudflareCdn).Url.StartsWith("https://cdnjs.cloudflare.com/") &&
            main.Single(p => p.Check == Reachable.YouTube).Url.StartsWith("https://i.ytimg.com/") &&
            common.Length == 8, "7 main sites and one routine control");
        var detailed = await NetworkDiagnostics.InspectAsync(Reachable.None, 3, CancellationToken.None,
            includeDiagnosticSites: true);
        string details = detailed.Describe();
        int extraIndex = details.IndexOf("Дополнительные проверки");
        Verify(diagnosticSiteRequests == 18 && extraIndex > 0 &&
            details.IndexOf("Discord · Gateway API — Прошло") >= 0 &&
            details.IndexOf("Discord · Gateway — Неясно · тайм-аут / HTTP 404") > extraIndex &&
            details.IndexOf("Discord · CDN — Неясно · тайм-аут / HTTP 403") > extraIndex &&
            details.IndexOf("Discord · сайт") > extraIndex && details.IndexOf("Discord · обновления") > extraIndex &&
            details.IndexOf("YouTube · сайт — Ошибка DNS") > extraIndex &&
            details.IndexOf("Cloudflare · сайт — Неясно") > extraIndex &&
            detailed.DnsFailures == Reachable.None && detailed.Unclear == Reachable.None &&
            detailed.Summary.Contains("Все основные проверки HTTPS прошли") &&
            !detailed.DescribeReadings(true).Contains("YouTube · сайт") &&
            !detailed.DescribeReadings(true).Contains("Cloudflare · сайт"),
            "site DNS failure and mixed timeout/200 are confined to manual report details");
        Verify(GameProfiles.Catalog.Length == 4 && GameProfiles.Catalog.All(game =>
            NetworkDiagnostics.SelectedProbes(game.Checks).Length == common.Length + game.Probes.Length &&
            game.Probes.All(p => NetworkDiagnostics.SelectedProbes(game.Checks).Contains(p))), "isolated game probes");
        Verify(GameProfiles.PresetArguments((Reachable)120) == " \"roblox.com,rbxcdn.com\" \"stryder.respawn.com,experimentation-apex.data.ea.com,pubg.com,playbattlegrounds.com\"", "legacy game flags");
        Verify(GameProfiles.Catalog.All(game => GameProfiles.PresetArguments(Reachable.Games).Contains(game.Include ?? game.Exclude)), "all four batch arguments");
        var query = RobloxDnsAlternative.Question("tr.rbxcdn.com");
        if (skipSockets) Console.WriteLine("SKIP UDP and TCP loopback");
        else await Task.Run(delegate
        {
            using (var relay = new LocalDoh(RobloxDnsAlternative.Resolvers[0]))
            {
                var endpoint = relay.TestEndpoint;
                using (var udp = new UdpClient(AddressFamily.InterNetwork))
                {
                    udp.Client.ReceiveTimeout = 3000;
                    udp.Send(query, query.Length, endpoint);
                    var answerUdp = udp.Receive(ref endpoint);
                    Verify(LocalDoh.ValidReply(query, answerUdp) && relay.Used, "UDP loopback with offline upstream");
                }
                using (var tcp = new TcpClient())
                {
                    tcp.ReceiveTimeout = 3000;
                    tcp.Connect(endpoint);
                    using (var stream = tcp.GetStream())
                    using (var reader = new BinaryReader(stream))
                    {
                        stream.WriteByte(0);
                        stream.WriteByte((byte)query.Length);
                        stream.Write(query, 0, query.Length);
                        var answerTcp = reader.ReadBytes(256 * reader.ReadByte() + reader.ReadByte());
                        Verify(LocalDoh.ValidReply(query, answerTcp), "TCP loopback framing with offline upstream");
                    }
                }
            }
        });
        var answer = query.Concat(new byte[] { 192,12,0,1,0,1,0,0,0,60,0,4,1,2,3,4 }).ToArray();
        answer[2] = 129;
        answer[3] = 128;
        answer[7] = 1;
        Verify(LocalDoh.ValidReply(query, answer) && !LocalDoh.ValidReply(query, query), "local DNS response validation");
        Verify(RobloxDnsAlternative.ReadAnswer(query, answer).Address == "1.2.3.4", "DoH wire response");
        Verify(Enumerable.Range(0,answer.Length).All(i => RobloxDnsAlternative.ReadAnswer(query,answer.Take(i).ToArray()).Address == null), "truncated DNS replies");
        answer[0] = 1;
        Verify(!LocalDoh.ValidReply(query, answer), "reject mismatched transaction");
        answer[0] = 0;
        answer[answer.Length-4] = 127;
        Verify(RobloxDnsAlternative.ReadAnswer(query, answer).Address == null, "reject loopback DNS");
        answer[3] = 131;
        Verify(RobloxDnsAlternative.ReadAnswer(query, answer).Message == "NXDOMAIN", "negative DNS reply");
        string samples = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "samples");
        string[] names = Directory.GetFiles(samples, "*.bat").Select(Path.GetFileName).ToArray();
        Verify(names.Length == 24, "24 portable presets");
        foreach (string rule in new[] { "Domain TLS", "Youtube", PresetChoice.RobloxTls })
        {
            var match = names.SelectMany(a => names.Where(b => b != a).Select(b => new PresetChoice(a,b,rule)))
                .FirstOrDefault(c => c.Compose(samples) != null);
            Verify(match != null, "compatible " + rule + " pair");
            Verify(PresetChoice.FromHistory(match.HistoryValue,names).Compose(samples) == match.Compose(samples), "strategy round trip");
        }
        foreach (string name in presetNames) File.Copy(Path.Combine(samples, name), Path.Combine(directory, name), true);
        ShowPage(7);
        Snapshot(folder, "workshop");
        Verify(createStrategy.Enabled && DraftStrategy().Compose(directory) != null, "strategy preview");
        block.SelectedIndex = 2;
        Verify(!createStrategy.Enabled, "Roblox requires selection");
        navigation[8].PerformClick();
        presets.SelectedIndex = 2;
        Verify(presets.SelectedIndex == 2 && applyMode.Enabled && settingsNote.Text.Contains("ещё не применён") &&
            settingsNote.Text.Contains(applyMode.Text), "select ALT warns before applying");
        presets.SelectedIndex = 0;
        ShowPage(0);
        ToggleTheme();
        Verify(theme.Dark && WindowTheme.Load().Dark, "theme persisted");
        foreach (var tile in gameBoxes) tile.Checked = true;
        Verify(EngineRun.Starts == 0 && SelectedGames() == Reachable.Games, "selection only");
        string oldFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FlowsealPortable", "history-1.0.7", "offline-" + (int)Reachable.Games + ".txt");
        Directory.CreateDirectory(Path.GetDirectoryName(oldFile));
        File.WriteAllText(oldFile, "general.bat\t" + (int)Reachable.Services + "\tfull-v1");
        await SelectPresetAsync(Reachable.Games, true);
        Verify(run == null && EngineRun.Starts == 0, "legacy quick pick never launches a background scan");
        string connectedNetwork = AutoPreset.TestNetwork;
        int promptsBeforeOffline = DnsPrompts;
        AutoPreset.TestNetwork = null;
        await ToggleRunAsync();
        Verify(run == null && EngineRun.Starts == 0 && DnsPrompts == promptsBeforeOffline &&
            detail.Text.Contains("Сетевой шлюз не найден"), "no gateway skips automatic start and DoH");
        AutoPreset.TestNetwork = connectedNetwork;

        Task full = ToggleRunAsync();
        Verify(selection != null && action.Enabled && !gameBoxes[0].Enabled, "busy and cancellable");
        Snapshot(folder, "selection");
        await full;
        Verify(EngineRun.Starts == 1 && run != null && AutoPreset.DescribeRanking(Reachable.Games) == "",
            "first complete ALT stays running without a full ranking");
        Verify(fullTestLink.Enabled && fullTestLink.Text == "Найти лучший ALT", "full test available with running ALT");
        var runningBeforeOffline = run;
        AutoPreset.TestNetwork = null;
        await ToggleRunAsync(true);
        Verify(run == runningBeforeOffline && !run.HasExited && EngineRun.Starts == 1 &&
            DnsPrompts == promptsBeforeOffline && detail.Text.Contains("Сетевой шлюз не найден"),
            "no gateway skips full comparison and keeps the same ALT running");
        var skippedOffline = new System.Collections.Generic.HashSet<string> { activeChoice.Base };
        await SwitchConfigurationAsync(presets.Items[0], activeGames, repair: skippedOffline);
        Verify(run == runningBeforeOffline && !run.HasExited && EngineRun.Starts == 1 &&
            DnsPrompts == promptsBeforeOffline && skippedOffline.Count == 1 &&
            detail.Text.Contains("Сетевой шлюз не найден"), "no gateway skips repair and keeps the same ALT running");
        AutoPreset.TestNetwork = connectedNetwork;

        controlTimeoutStart = EngineRun.Starts + presetNames.Length + 3;
        await ToggleRunAsync(true);
        controlTimeoutStart = null;
        Verify(EngineRun.Starts == presetNames.Length + 4, "two complete finalists rechecked before winner");
        Verify(run != null && (activeChecks & Reachable.MainSites) == Reachable.MainSites &&
            readings.Any(r => r.Probe.Check == Reachable.Control && !r.Passed && r.Detail.Contains("тайм-аут")),
            "example.com timeout on winner recheck stays in details and does not reject the ALT");
        int roundsBeforeReport = probeRounds, startsBeforeReport = EngineRun.Starts, dnsBeforeReport = DnsNetworkSwitch.Applied;
        string support = SupportReport();
        await Task.Delay(130);
        Verify(support.Contains("Основные проверки · 7 из 7") && support.Contains("Разных базовых ALT · 4") &&
            support.Contains("Попыток запуска · 7") && support.Contains("Google · 2 из 2") &&
            support.IndexOf("Дополнительные проверки") > 0 &&
            support.IndexOf("example.com") > support.IndexOf("Дополнительные проверки") &&
            support.Contains("тайм-аут") && support == SupportReport() && probeRounds == roundsBeforeReport &&
            EngineRun.Starts == startsBeforeReport && DnsNetworkSwitch.Applied == dnsBeforeReport,
            "support report separates controls, counts repeat attempts and never probes or keeps timing after completion");
        Verify(activeGames == Reachable.Games && activeChoice != null && action.Text == "Стоп", "started with four games");
        gameBoxes[1].Checked = false;
        Verify(HasPendingGames && applyGames.Enabled && action.Text == "Стоп" && activeGames == Reachable.Games, "staged games");
        Snapshot(folder, "pending");
        ShowPage(5);
        Snapshot(folder, "games");
        gameSearch.Text = "овервотч";
        Verify(gameBoxes.Count(tile => tile.Visible) == 1 && gameBoxes.Last().Visible && HasPendingGames, "search keeps pending games");
        gameSearch.Clear();
        gameFilter.PerformClick();
        Verify(gameBoxes.Count(tile => tile.Visible) == 3, "selected games filter");
        gameFilter.PerformClick();
        Verify(gameBoxes.Count(tile => tile.Visible) == 1 && gameBoxes[1].Visible, "pending games filter");
        Snapshot(folder, "changes");
        gameFilter.PerformClick();
        gameSearch.Text = "a";
        ((FlowLayoutPanel)gameBoxes[3].Parent.Parent).ScrollControlIntoView(gameBoxes[3].Parent);
        Snapshot(folder, "catalog");
        gameSearch.Clear();
        discardGames.PerformClick();
        Verify(!HasPendingGames && SelectedGames() == Reachable.Games, "discard staged games");
        ShowPage(0);
        Snapshot(folder, "overview");
        ShowPage(6);
        Snapshot(folder, "checks");
        ShowPage(2);
        Verify(rankRows.Count == 4 && rankRows[0].Details.Contains("YouTube") && rankRows[2].Grade == 2 &&
            rankRows[3].Grade == 3, "rank details and grades");
        Verify(rankRows[0].Name == "general (ALT2).bat" && rankRows[0].Summary.Contains("65 мс") && activeChoice.Base == rankRows[0].Name, "faster working ALT wins over slower and broken");
        var firstMode = AutoPreset.DescribeRanking(Reachable.Games);
        int beforeMode = EngineRun.Starts;
        rankingMode.SelectedIndex = 1;
        string secondMode = AutoPreset.DescribeRanking(Reachable.Games);
        Verify(secondMode.Contains("Режим · Приоритет пинга") && secondMode.Contains("ответов 8/8") &&
            RankingRow.Parse(secondMode).Count == 4 && beforeMode == EngineRun.Starts, "two offline ranking views and pooled samples");
        rankingMode.SelectedIndex = 0;
        Verify(AutoPreset.DescribeRanking(Reachable.Games) == firstMode, "restore original view");
        Snapshot(folder, "ranking");
        Verify(RankingRow.Parse("[FAIL] Не прошёл · general.bat · запуск движка не подтвердился.")[0].Grade == 3 &&
            RankingRow.Parse("Полный тест без меток").Count == 0, "engine failure and legacy format");
        filters[2].PerformClick();
        Verify(ranking.Items.Count == 1, "ranking filter");
        ToggleTheme();
        Verify(ranking.Items.Count == 1, "theme retains ranking filter");
        filters[0].PerformClick();
        Snapshot(folder, "ranking");
        var profile = new NamedProfile("Домашняя сеть", activeChoice, activeGames);
        AddNamedProfile(profile);
        string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sample.flowseal-profile");
        NamedProfiles.Export(file, new NamedProfile("Только Roblox", activeChoice, Reachable.Roblox));
        AddNamedProfile(NamedProfiles.Import(file, presetNames));
        Verify(!(configuredSelection is NamedProfile) && activeGames == Reachable.Games, "profile import without applying");
        ShowPage(1);
        Snapshot(folder, "profiles");
        ToggleTheme();
        Snapshot(folder, "profiles");
        ToggleTheme();
        await ChangePresetAsync(profile);
        Verify(configuredSelection == profile && activeGames == Reachable.Games, "apply profile");
        string selected;
        Verify(presets.SelectedItem == profile && NamedProfiles.Load(presetNames, out selected).Length == 2 &&
            selected == profile.Name, "profile persisted and visible in picker");
        await ToggleRunAsync(true);
        Verify(configuredSelection == profile && activeChoice != null && activeChoice.Base == profile.Choice.Base &&
            activeGames == profile.Games && presetAudit.RankingSaved, "comparison restores the active profile");
        gameBoxes[1].Checked = false;
        int switchingStarts = EngineRun.Starts;
        await SwitchConfigurationAsync(presets.Items[0], SelectedGames(), true);
        Verify(EngineRun.Starts == switchingStarts + 1, "removing a game live rechecks one ALT");
        Verify(profile.Games == Reachable.Games && activeGames == (Reachable.Games & ~Reachable.Apex) &&
            configuredSelection == presets.Items[0], "apply once without editing named profile");
        var before = activeChoice;
        forceLoss = true;
        await ChangePresetAsync(new NamedProfile("Проверка отката", new PresetChoice("general (ALT3).bat"), activeGames));
        Verify(activeChoice.Base == before.Base && status.Text.Contains("Вернули") && checkDetails.Contains("обложка") &&
            cells[Reachable.Discord].Text.Contains("Прошло"), "regression rollback with remaining failure");
        Snapshot(folder, "rollback");
        ShowPage(3);
        Snapshot(folder, "network");
        ToggleTheme();
        Snapshot(folder, "network");
        ToggleTheme();
        ShowPage(4);
        Snapshot(folder, "settings");
        ToggleTheme();
        Snapshot(folder, "settings");
        ToggleTheme();
        ShowPage(0);
        await ToggleRunAsync();
        Verify(run == null && action.Text == "Старт", "stop");
        forceLoss = false;
        string originalRanking = AutoPreset.DescribeRanking(Reachable.Games);
        SetGameBoxes(Reachable.None);
        ChangeGames();
        int withoutGames = EngineRun.Starts;
        await ToggleRunAsync();
        Verify(run != null && activeGames == Reachable.None && EngineRun.Starts == withoutGames + 1 &&
            AutoPreset.DescribeRanking(Reachable.None) == originalRanking, "disabling all games rechecks one ALT without copying the ranking");
        await ToggleRunAsync();
        await ToggleRunAsync();
        Verify(run != null && EngineRun.Starts == withoutGames + 2, "reused winner starts once on repeat");
        await ToggleRunAsync();
        SetGameBoxes(Reachable.Games);
        ChangeGames();
        gameBoxes[1].Checked = true;
        await ToggleRunAsync();
        Verify(originalRanking == AutoPreset.DescribeRanking(Reachable.Games), "quick start keeps full ranking");
        await ToggleRunAsync();
        int logonStarts = EngineRun.Starts;
        await SelectPresetAsync(Reachable.Games, true);
        Verify(run != null && EngineRun.Starts == logonStarts + 1, "logon checks only the saved full winner");
        await ToggleRunAsync();
        Task cancelled = ToggleRunAsync(true);
        await ToggleRunAsync();
        await cancelled;
        Verify(originalRanking == AutoPreset.DescribeRanking(Reachable.Games) && run == null, "cancel before completion");
        int started = EngineRun.Starts;
        forceLoss = true;
        Task recheck = ToggleRunAsync(true);
        while (EngineRun.Starts <= started + presetNames.Length && !recheck.IsCompleted)
            await Task.Delay(1);
        Verify(!recheck.IsCompleted, "recheck in progress");
        await ToggleRunAsync();
        await recheck;
        Verify(status.Text == "Остановлен", "completed cancellation clears busy status");
        Verify(originalRanking == AutoPreset.DescribeRanking(Reachable.Games) && run == null, "cancel during recheck");
        forceLoss = false;
        ShowPage(5);
        Snapshot(folder, "games");
        ShowPage(7);
        Snapshot(folder, "workshop");
        ShowPage(0);
        simulateDns = true;
        int failedCacheStarts = EngineRun.Starts;
        await ToggleRunAsync();
        Verify(run != null && EngineRun.Starts == failedCacheStarts + presetNames.Length + 1 && dnsOverride == null &&
            detail.Text.Contains("DoH") && DnsPrompts == 1 && originalRanking == AutoPreset.DescribeRanking(Reachable.Games),
            "confirmed DNS errors keep saved ALT and ranking without enabling DoH");
        await ToggleRunAsync();
        await ToggleRunAsync(true);
        Verify(EngineRun.Starts == failedCacheStarts + 2 * (presetNames.Length + 1), "explicit full scan still works with DNS errors");
        ShowPage(2);
        Verify(rankRows.Any(row => row.Grade == 4), "DNS-only failures get independent grade");
        Snapshot(folder, "dns-ranking");
        ShowPage(0);
        Snapshot(folder, "dns");
        ShowPage(6);
        FilterChecks(3);
        Verify(checkRows.Items.Count == 3, "three DNS problems");
        Snapshot(folder, "checks");
        var endpoints = NetworkDiagnostics.SelectedProbes(Reachable.None);
        var fast = endpoints.Select(p => new ProbeReading(true, 20, 200)).ToArray();
        var slow = endpoints.Select(p => new ProbeReading(true, 300, 200)).ToArray();
        var baseline = new NetworkReport(endpoints, new[] { fast, fast });
        var other = new NetworkReport(endpoints, new[] { slow, slow });
        baseline.ServicePing = 90;
        other.ServicePing = 25;
        var tie = new[] {baseline, other}.Select(t => new PresetResult(null, null, t.Stable, report:t)).ToArray();
        Verify(AutoPreset.Rank(tie, Reachable.Services)[0].Report == other, "lower ping wins despite slower HTTPS");
        var partial = new PresetResult(null, null, Reachable.Discord, report:other);
        Verify(AutoPreset.Rank(new[] {partial, tie[0]}, Reachable.Services)[0] == tie[0], "availability before ping");
        other.ServicePing = baseline.ServicePing;
        Verify(AutoPreset.Rank(tie.Reverse(), Reachable.Services)[0].Report == baseline, "HTTPS breaks ping tie");
        var steady = new PingDiagnostics.Sample(4, new long[] {90,90,90,90});
        var varying = new PingDiagnostics.Sample(4, new long[] {80,100,80,100});
        Verify(varying.Median == 90 && varying.Jitter == 20 && new PingDiagnostics.Sample(2, new long[]{9}).Median == null, "jitter in arrival order, insufficient data");
        baseline.DiscordPing = new PingDiagnostics.Sample(4, new long[]{90,90,90});
        baseline.YouTubePing = baseline.DiscordPing;
        other.YouTubePing = steady;
        other.DiscordPing = varying;
        Verify(AutoPreset.Rank(tie, Reachable.Services)[0].Report == other && tie[1].Reason.Contains("пропусков"), "25 percent missing replies outweigh faster HTTPS");
        baseline.YouTubePing = steady;
        baseline.DiscordPing = varying;
        other.DiscordPing = steady;
        Verify(AutoPreset.Rank(tie, Reachable.Services)[0].Report == other && tie[1].Reason.Contains("джиттер"), "jitter before HTTPS");
        var same = new NetworkReport(endpoints, new[] { fast, fast });
        same.ServicePing = baseline.ServicePing;
        var equal = new PresetResult(null, null, same.Stable, report:same);
        var pair = new[] {tie[0], equal};
        same.DiscordPing = same.YouTubePing = steady;
        baseline.ServicePing = 85;
        Verify(AutoPreset.Rank(pair, Reachable.Services)[0] == equal && equal.Reason.Contains("джиттер"), "stable ALT beats 5 ms lead");
        baseline.DiscordPing = steady;
        foreach (int gap in new[] { 0, 1, 3, 4, 5 })
        {
            baseline.ServicePing = 90 - gap;
            Verify(AutoPreset.Rank(pair.Reverse(), Reachable.Services)[0] == equal &&
                equal.QualityScore == tie[0].QualityScore, "ping tolerance " + gap);
        }
        baseline.ServicePing = 84;
        Verify(AutoPreset.Rank(pair.Reverse(), Reachable.Services)[0] == tie[0], "6 ms beyond tolerance");
        baseline.ServicePing = 90;
        baseline.DohTime = steady;
        same.DohTime = new PingDiagnostics.Sample(4, new long[]{30,30,30,30});
        Verify(AutoPreset.Rank(pair, Reachable.Services)[0] == equal && equal.Reason.Contains("DoH"), "DoH timing after HTTPS");
        same.DohTime = null;
        equal.HistoryAttempts = tie[0].HistoryAttempts = 4;
        equal.HistorySuccesses = 3;
        Verify(AutoPreset.Rank(pair, Reachable.Services)[0] == equal && equal.Reason.Contains("доля"), "history breaks remaining tie");
        Verify(LocalDoh.Benchmark(RobloxDnsAlternative.Resolvers[0], 6, CancellationToken.None).Received == 6, "offline DoH benchmark");
        var weak = new NetworkReport(endpoints, new[] { slow, slow });
        weak.ServicePing = 29;
        weak.DiscordPing = weak.YouTubePing = new PingDiagnostics.Sample(4, new long[] {20,38,20});
        var unstable = new PresetResult(null, null, weak.Stable, report:weak);
        same.ServicePing = 34;
        same.DiscordPing = same.YouTubePing = new PingDiagnostics.Sample(4, new long[] {33,35,33,35});
        Verify(AutoPreset.Rank(new[] {unstable, equal}, Reachable.Services)[0] == equal &&
            equal.QualityScore > unstable.QualityScore && equal.QualityScore <= 100, "stable 34 ms beats lossy 29 ms");
        rankingMode.SelectedIndex = 1;
        Verify(AutoPreset.Rank(new[] { equal, unstable }, Reachable.Services)[0] == unstable &&
            !unstable.QualityScore.HasValue, "ping mode selects 29 over 34 without weighted score");
        Verify(AutoPreset.Rank(new[] {partial, tie[0]}, Reachable.Services)[0] == tie[0], "ping mode availability first");
        rankingMode.SelectedIndex = 0;
        other.ServicePing = null;
        Verify(AutoPreset.Rank(tie.Reverse(), Reachable.Services)[0].Report == baseline && !baseline.ComparePing, "missing ICMP falls back to HTTPS");
        var resolver = RobloxDnsAlternative.Resolvers[0];
        DnsNetworkSwitch.LegacyWindows = true;
        imagesOnly = true;
        await DiagnoseNetworkAsync(false, true);
        Verify(checkRows.Items.Count == 2 && cells[Reachable.YouTube].Text.Contains("Прошло"), "Windows 10 image-only failure");
        var probes = NetworkDiagnostics.SelectedProbes(Reachable.Roblox);
        var round = Samples(probes);
        for (int i = 0; i < probes.Length; i++)
            if ((probes[i].Check & (Reachable.RobloxCover | Reachable.RobloxAvatar)) != 0)
                round[i] = new ProbeReading(false, 5, 0, System.Net.WebExceptionStatus.NameResolutionFailure,
                    imageUrl: new Uri("https://tr.rbxcdn.com/sample.png"), cdnDns: new RobloxCdnDns(9501,9501));
        var imageReport = new NetworkReport(probes, new[] { round, round });
        Verify(imageReport.Summary.Contains("Roblox") && imageReport.Describe().Contains("API Roblox"), "CDN failure highlighted");
        var direct = await RobloxDnsAlternative.InspectAsync(imageReport, CancellationToken.None);
        Verify(direct.CanSuggest && direct.Details.Contains("curl 6") && direct.Details.Contains("A · 1.2.3.4"), "direct DoH fallback with offline curl and two image downloads");
        imagesOnly = false;
        UpdateAction();
        ShowPage(0);
        Snapshot(folder, "win10");
        Verify(dnsShortcut.Text == "Включить DoH" && homeDns.Text.Contains("картинки") && dnsNote.Text.Contains("локальный"), "Win10 local DoH disclosed");
        var plain = await RobloxDnsAlternative.InspectAsync(baseline, CancellationToken.None,
            candidate => Task.FromResult(new DnsVerification(true, "ok")));
        Verify(plain.Details.Contains("локальный DoH"), "local mode report");
        await ToggleDnsAsync();
        Verify(dnsOverride == null && DnsNetworkSwitch.saved == null && dnsFeedback.Text.Contains("не включён") &&
            dnsShortcut.Enabled && networkNotice.Text.Contains("Почему"), "no automatic popup on rejected providers");
        Snapshot(folder, "rejected");
        DnsNetworkSwitch.LegacyWindows = false;
        await DiagnoseNetworkAsync(false, true);
        ShowPage(6);
        using (var interrupted = new CancellationTokenSource())
        {
            var trial = ActivateDnsAsync(resolver, baseline, activeGames, "offline", interrupted.Token);
            while (DnsNetworkSwitch.saved == null && !trial.IsCompleted) await Task.Delay(5);
            interrupted.Cancel();
            try { await trial; } catch (OperationCanceledException) { }
            Verify(trial.IsCanceled && DnsNetworkSwitch.saved == null, "cancel during DNS settling restores adapter");
        }
        var failedDns = await ActivateDnsAsync(resolver, baseline, activeGames, "offline", CancellationToken.None);
        Verify(!failedDns.Accepted && DnsNetworkSwitch.saved == null, "failed DNS trial restored");
        simulateDns = false;
        timedOut = Reachable.Controls;
        var offlineControls = await NetworkDiagnostics.InspectAsync(activeGames, 2, CancellationToken.None);
        var blocked = await ActivateDnsAsync(resolver, offlineControls, activeGames, "offline", CancellationToken.None);
        Verify(!blocked.Accepted && DnsNetworkSwitch.saved == null, "both controls unavailable restore DNS");
        Verify(offlineControls.Summary.Contains("1") && (offlineControls.Seen & Reachable.MainSites) != 0,
            "other responding sites prevent a false offline diagnosis");
        timedOut = Reachable.ControlBackup;
        var lostControl = await ActivateDnsAsync(resolver, baseline, activeGames, "offline", CancellationToken.None);
        Verify(!lostControl.Accepted && DnsNetworkSwitch.saved == null, "new loss of a stable control restores DNS");
        timedOut = Reachable.None;
        var fixedDns = await ActivateDnsAsync(resolver, baseline, activeGames, "offline", CancellationToken.None);
        Verify(fixedDns.Accepted && dnsOverride != null && checkRows.Items.Count == 0, "verified DNS updates readings");
        ShowPage(2);
        Verify(rankingInfo.Text.Contains("DNS изменён"), "stale ranking warning");
        await ToggleDnsAsync();
        Verify(dnsOverride == null, "offline DNS restore from overview action");
        ShowPage(6);
        int previousStarts = EngineRun.Starts;
        await DiagnoseNetworkAsync(false, true);
        Verify(checkRows.Items.Count == 0 && EngineRun.Starts == previousStarts, "quick repeat without switching");
        await ToggleRunAsync();
        simulateDns = true;
        previousStarts = EngineRun.Starts;
        await ToggleRunAsync();
        Verify(activeChoice != null && EngineRun.Starts - previousStarts == presetNames.Length + 1, "partial result requires checking all candidates");
        simulateDns = false;
        await ToggleRunAsync();
        ShowPage(0);
        DnsNetworkSwitch.LegacyWindows = true;
        staleRounds = 1;
        DnsNetworkSwitch.Checks = DnsNetworkSwitch.Applied = 0;
        await ToggleDnsAsync();
        Verify(DnsNetworkSwitch.Checks == 2 && DnsNetworkSwitch.Applied == 1 && dnsOverride != null &&
            networkDetails.Contains("Первая проверка"), "one click recovers stale DNS without rewriting adapter");
        Verify(run == null && dnsOverride != null && dnsShortcut.Text == "Выключить DoH", "DoH before ALT without popup or DNS error");
        Snapshot(folder, "enabled");
        await ToggleDnsAsync();
        Verify(dnsOverride == null && dnsShortcut.Text == "Включить DoH", "restore before ALT");
        DnsNetworkSwitch.LegacyWindows = false;
        SetGameBoxes(Reachable.Overwatch);
        ChangeGames();
        ShowPage(5);
        gameFilter.PerformClick();
        gameFilter.PerformClick();
        Verify(gameBoxes.Count(tile => tile.Visible) == 3, "pending filter before launch");
        gameFilter.PerformClick();
        ShowPage(0);
        firstGameFailure = true;
        simulateDns = true;
        presetForTest = File.ReadAllLines(oldFile)[0].Split('\t', '|')[0];
        previousStarts = EngineRun.Starts;
        await ToggleRunAsync();
        Verify(activeChoice != null && activeChoice.Base != presetForTest && EngineRun.Starts == previousStarts + presetNames.Length + 1 &&
            activeGames == Reachable.Overwatch, "mixed failures select the best partial result");
        simulateDns = false;
        await ToggleRunAsync();
        firstGameFailure = false;
        previousStarts = EngineRun.Starts;
        await ToggleRunAsync();
        Verify(run != null && !monitor.Enabled && !dnsSafety.Enabled && EngineRun.Starts == previousStarts + 1,
            "cached ALT single launch with no idle timers");
        var oldExit = run.SignalExit;
        Hide();
        oldExit();
        for (int i=0; i<50 && (run != null || stopping); i++) await Task.Delay(20);
        Verify(run == null && !stopping, "exit notification in tray");
        Show();
        await ToggleRunAsync();
        oldExit();
        await Task.Delay(50);
        Verify(run != null, "stale exit cannot stop replacement");
        await ToggleRunAsync();
        AutoPreset.TestNetwork = "second";
        SetGameBoxes(Reachable.None);
        ChangeGames();
        int cleanStarts = EngineRun.Starts;
        await ToggleRunAsync(true);
        Verify(run != null && activeGames == Reachable.None && EngineRun.Starts == cleanStarts + presetNames.Length + 3,
            "explicit full test without games compares every ALT");
        string winner = activeChoice.Base;
        string noGamesRanking = AutoPreset.DescribeRanking(Reachable.None);
        await ToggleRunAsync();
        int addStarts = EngineRun.Starts;
        SetGameBoxes(Reachable.Roblox);
        ChangeGames();
        simulateDns = imagesOnly = resolvesWithDoh = true;
        timedOut = Reachable.Control;
        await ToggleRunAsync();
        const Reachable pictures = Reachable.RobloxAvatar | Reachable.RobloxCover;
        Verify(run != null && activeChoice.Base == winner && EngineRun.Starts == addStarts + presetNames.Length + 1 &&
            (activeChecks & pictures) == 0 && status.Text.Contains("картинки Roblox") &&
            dnsOverride == null && dnsShortcut.Enabled && dnsShortcut.Text == "Включить DoH",
            "Roblox image DNS errors suggest DoH on the same ALT");
        Snapshot(folder, "roblox-dns");
        ToggleTheme();
        Snapshot(folder, "roblox-dns");
        await ToggleDnsAsync();
        Verify(dnsOverride != null && readings.Any(r => r.Probe.Check == Reachable.Control && !r.Passed),
            "pre-existing backup timeout remains visible but permits working DoH");
        timedOut = Reachable.None;
        Snapshot(folder, "roblox-verified");
        ToggleTheme();
        Verify(dnsOverride != null && dnsFeedback.Text.Contains("повторную проверку") &&
            !readings.Any(row => row.Dns), "DoH refreshes the failed image checks automatically");
        Verify(run != null && activeChoice.Base == winner && activeGames == Reachable.Roblox &&
            (activeChecks & Reachable.RobloxChecks) == Reachable.RobloxChecks && EngineRun.Starts == addStarts + presetNames.Length + 1,
            "DoH refreshes the selected ALT without another engine launch");
        Verify(noGamesRanking.Length > 0 && AutoPreset.DescribeRanking(Reachable.None) == noGamesRanking &&
            AutoPreset.DescribeRanking(Reachable.Roblox) == noGamesRanking, "Roblox quick start shows original full ranking");
        await ToggleDnsAsync();
        Verify((activeChecks & pictures) == 0 && EngineRun.Starts == addStarts + presetNames.Length + 1, "disabling DoH refreshes pictures without switching ALT");
        SetGameBoxes(Reachable.Games);
        await SwitchConfigurationAsync(presets.Items[0], SelectedGames(), true);
        Verify(run != null && activeGames == Reachable.Games && EngineRun.Starts == addStarts + presetNames.Length + 2,
            "adding games live keeps ALT despite image DNS errors");
        simulateDns = imagesOnly = resolvesWithDoh = false;
        await ToggleRunAsync();
        AutoPreset.TestNetwork = "new-network";
        int startCount = EngineRun.Starts;
        await ToggleRunAsync();
        Verify(run != null && EngineRun.Starts == startCount + 1, "new network uses last known winner");
        ShowPage(5);
        Snapshot(folder, "games-ready");
        ShowPage(0);
        var first = activeChoice;
        var cancelledFull = ToggleRunAsync(true);
        while (selection == null && !cancelledFull.IsCompleted) await Task.Delay(1);
        await ToggleRunAsync();
        await cancelledFull;
        Verify(run != null && activeChoice.Base == first.Base && selection == null, "cancel live full test restores original ALT");
        int repairStarts = EngineRun.Starts;
        var skip = new System.Collections.Generic.HashSet<string> {first.Base};
        await SwitchConfigurationAsync(presets.Items[0], activeGames, repair: skip);
        Verify(activeChoice.Base != first.Base && skip.Count == 2 && EngineRun.Starts == repairStarts + 1, "repair stops on first suitable runner-up");
        var second = activeChoice;
        await SwitchConfigurationAsync(presets.Items[0], activeGames, repair: skip);
        Verify(activeChoice.Base == second.Base && skip.Count == presetNames.Length && EngineRun.Starts == repairStarts + 4, "remaining candidates once then rollback");
        await ToggleRunAsync();
        AutoPreset.TestNetwork = "first-with-doh";
        SetGameBoxes(Reachable.None);
        ChangeGames();
        DnsAnswer = 0;
        simulateDns = resolvesWithDoh = true;
        int consentStarts = EngineRun.Starts;
        int prompts = DnsPrompts;
        await ToggleRunAsync();
        Verify(run != null && EngineRun.Starts == consentStarts + 1 && DnsPrompts == prompts + 1 &&
            dnsOverride != null && (activeChecks & Reachable.MainSites) == Reachable.MainSites,
            "DoH consent rechecks all main sites on the same ALT");
        simulateDns = resolvesWithDoh = false;
        DnsAnswer = 1;
        await ToggleRunAsync();
        await ToggleDnsAsync();
        DnsAnswer = 0;
        AutoPreset.TestNetwork = "safe-doh-failure";
        DnsNetworkSwitch.applyFailure = new SafeDnsFailure(new InvalidOperationException("Порт DNS занят"));
        consentStarts = EngineRun.Starts;
        prompts = DnsPrompts;
        dnsFailureStart = consentStarts + 1;
        await ToggleRunAsync();
        Verify(run != null && !run.HasExited && EngineRun.Starts == consentStarts + 2 &&
            DnsPrompts == prompts + 1 && dnsOverride == null && DnsNetworkSwitch.saved == null &&
            (activeChecks & Reachable.MainSites) == Reachable.MainSites && networkDetails.Contains("Порт DNS занят") &&
            !SupportReport().Contains("Порт DNS занят") && SupportReport().Contains("Подбор продолжен с прежним DNS"),
            "safe DoH failure continues to the next ALT without another prompt");
        await ToggleRunAsync();

        AutoPreset.TestNetwork = "unconfirmed-dns-restore";
        DnsNetworkSwitch.applyFailure = new InvalidOperationException("Прежние настройки DNS не подтверждены");
        consentStarts = EngineRun.Starts;
        prompts = DnsPrompts;
        dnsFailureStart = consentStarts + 1;
        await ToggleRunAsync();
        Verify(run == null && EngineRun.Starts == consentStarts + 1 && DnsPrompts == prompts + 1 &&
            status.Text == "Автоподбор остановлен" && networkDetails.Contains("не подтверждены") &&
            detail.Text.Contains("DNS") && SupportReport().Contains("подтвердить настройки DNS"),
            "unconfirmed DNS restoration stops selection before the next ALT");
        DnsNetworkSwitch.applyFailure = null;
        dnsFailureStart = null;
        AutoPreset.TestNetwork = "before-consent";
        changeNetworkOnConsent = simulateDns = resolvesWithDoh = true;
        int appliedBeforeConsent = DnsNetworkSwitch.Applied;
        await ToggleRunAsync();
        Verify(run == null && DnsNetworkSwitch.Applied == appliedBeforeConsent && dnsOverride == null &&
            detail.Text.Contains("Сеть изменилась") && SupportReport().Contains("Сеть изменилась"),
            "start does not transfer DNS consent to another network");
        changeNetworkOnConsent = false;
        DnsAnswer = 1;

        AutoPreset.TestNetwork = "repair-baseline";
        simulateDns = resolvesWithDoh = true;
        foreach (bool changed in new[] { false, true })
        {
            changeNetworkOnConsent = changed;
            int beforeRepair = probeRounds;
            int roundsAtApply = -1;
            DnsNetworkSwitch.beforeApply = () => roundsAtApply = probeRounds - beforeRepair;
            await HelpAsync(null);
            DnsNetworkSwitch.beforeApply = null;
            if (changed)
                Verify(dnsOverride == null && roundsAtApply == -1 && probeRounds == beforeRepair + 2 &&
                    detail.Text.Contains("Сеть изменилась"), "repair stops before applying DNS to another network");
            else
            {
                Verify(dnsOverride != null && roundsAtApply == 2 && probeRounds - beforeRepair == 4,
                    "repair reuses two baseline rounds and verifies DoH in two more");
                await ToggleDnsAsync();
            }
        }
        changeNetworkOnConsent = simulateDns = resolvesWithDoh = false;

        DnsAnswer = 0;
        compareDnsModes = true;
        timedOut = Reachable.CloudflareCdn;
        foreach (bool fullRanking in new[] { true, false })
        {
            AutoPreset.TestNetwork = fullRanking ? "mixed-dns-ranking" : "mixed-dns-partial";
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(oldFile), AutoPreset.TestNetwork + ".txt"),
                "general.bat\t0\treuse-v2");
            string previousRanking = Path.Combine(Path.GetDirectoryName(oldFile), AutoPreset.TestNetwork + ".v4.ranking.txt");
            File.WriteAllLines(previousRanking, new[] { "general.bat", "general (ALT2).bat", "general (ALT4).bat", "", "Полный тест · " + DateTime.Now.ToString("dd.MM.yyyy HH:mm") + " · 4 ALT", AutoPreset.DnsLabel(), AutoPreset.RankingRule });
            var attempts = new System.Collections.Generic.List<string>();
            EngineRun.OnStart = attempts.Add;
            consentStarts = EngineRun.Starts;
            prompts = DnsPrompts;
            dnsFailureStart = consentStarts + 2;
            await ToggleRunAsync(fullRanking);
            EngineRun.OnStart = null;
            Verify(attempts.Take(5).SequenceEqual(new[] { "general.bat", "general (ALT2).bat", "general.bat", "general (ALT2).bat", "general (ALT3).bat" }),
                "DNS change rebuilds ranking order " + (fullRanking ? "full" : "partial") + " " + string.Join(", ", attempts));
            Verify(run != null && dnsOverride != null && DnsPrompts == prompts + 1 &&
                EngineRun.Starts == consentStarts + 2 + presetNames.Length + 1 &&
                activeChoice.Base == "general (ALT2).bat" &&
                (activeChecks & Reachable.MainSites) == (Reachable.MainSites & ~(Reachable.CloudflareCdn | Reachable.GoogleStatic)),
                fullRanking ? "full ranking restarts after DoH on second ALT" :
                    "partial selection discards the stronger pre-DoH result");
            if (fullRanking)
            {
                string dohRanking = AutoPreset.DescribeRanking(Reachable.None);
                var rows = RankingRow.Parse(dohRanking);
                Verify(dohRanking.Contains(AutoPreset.DnsLabel()) && rows.Count == presetNames.Length &&
                    rows[0].Name == activeChoice.Base &&
                    rows.Single(row => row.Name == "general.bat").Details.Contains("HTTP 404"),
                    "saved ranking contains only measurements under the new DNS");
            }
            await ToggleRunAsync();
            await ToggleDnsAsync();
        }
        compareDnsModes = false;
        dnsFailureStart = null;
        DnsAnswer = 1;

        AutoPreset.TestNetwork = "timeout";
        timedOut = Reachable.CloudflareCdn;
        consentStarts = EngineRun.Starts;
        prompts = DnsPrompts;
        await ToggleRunAsync();
        Verify(run != null && EngineRun.Starts == consentStarts + presetNames.Length + 1 && DnsPrompts == prompts &&
            detail.Text.Contains("6/7") && detail.Text.Contains("cdnjs.cloudflare.com"),
            "HTTPS timeout falls back to the best partial ALT without a DNS offer");
        timedOut = Reachable.None;
        await ToggleRunAsync();
        AutoPreset.TestNetwork = "first-complete";
        string currentHistory = Path.Combine(Path.GetDirectoryName(oldFile), "first-complete.txt");
        File.WriteAllText(currentHistory, "general (ALT3).bat\t0\treuse-v2");
        var beforeSecond = EngineRun.Starts;
        var secondChoice = await AutoPreset.PickAsync(directory,
            new[] { "general (ALT3).bat", "general.bat", "general (ALT2).bat" }, Reachable.None,
            false, (title, message) => {}, () => {}, CancellationToken.None);
        Verify(secondChoice.Run != null && secondChoice.Choice.Base == "general.bat" &&
            EngineRun.Starts == beforeSecond + 2, "first complete ALT stops search before a faster third candidate");
        secondChoice.Run.Dispose();
        File.Delete(currentHistory);
        AutoPreset.TestNetwork = null;
        await StartAtLogonAsync();
        Verify(waitingForLogon && !networkDelay.Enabled && run == null, "offline logon waits without polling");
        AutoPreset.TestNetwork = "first-complete";
        File.WriteAllText(currentHistory, "general.bat\t0\treuse-v2");
        QueueNetworkCheck(false);
        await CheckNetworkChangeAsync();
        Verify(!waitingForLogon && run != null && activeChoice.Base == "general.bat", "late connection starts saved ALT");
        var running = run;
        string trace = Preferences.Read("logon");
        Verify(trace.Contains("Ожидание сети") && trace.Contains("Запуск движка") &&
            trace.Contains("ALT запущен, все проверки пройдены") && trace.Contains(" мс") &&
            SelfCheckReport(SelectedChoice(), run, true).Contains("Движок · Работает"),
            "logon stages and running engine in self-check");
        int previousRounds = probeRounds;
        QueueNetworkCheck(false);
        await CheckNetworkChangeAsync();
        Verify(probeRounds == previousRounds, "duplicate network address event ignored");
        Hide();
        QueueNetworkCheck(true);
        using (var busy = new CancellationTokenSource())
        {
            diagnosing = busy;
            await CheckNetworkChangeAsync();
            Verify(networkPending && !networkDelay.Enabled && probeRounds == previousRounds,
                "wake waits for active diagnostics");
            diagnosing = null;
            UpdateAction();
            Verify(networkDelay.Enabled, "deferred check resumes once idle");
        }
        QueueNetworkCheck(false);
        await CheckNetworkChangeAsync();
        Verify(probeRounds == previousRounds + 2 && run == running && !Visible &&
            networkDetails.Contains("После выхода из сна") && !networkDelay.Enabled, "wake checks existing ALT once in tray");
        AutoPreset.TestNetwork = null;
        QueueNetworkCheck(false);
        await CheckNetworkChangeAsync();
        Verify(status.Text == "Ждём сеть" && run == running && !networkDelay.Enabled, "offline keeps ALT without polling");
        AutoPreset.TestNetwork = "first-complete";
        QueueNetworkCheck(false);
        await CheckNetworkChangeAsync();
        Verify(probeRounds == previousRounds + 4 && run == running, "reconnection to same network");
        AutoPreset.TestNetwork = "changed";
        QueueNetworkCheck(false);
        await CheckNetworkChangeAsync();
        Verify(probeRounds == previousRounds + 6 && run == running && dnsOverride == null &&
            networkDetails.Contains("После смены сети"), "network change without ALT or DNS switch");
        Show();
        QueueNetworkCheck(true);
        await ToggleRunAsync();
        await CheckNetworkChangeAsync();
        Verify(run == null && probeRounds == previousRounds + 6, "manual stop cancels pending network work");
        File.Delete(currentHistory);
        AutoPreset.TestNetwork = null;
        await StartAtLogonAsync();
        startup.Checked = false;
        AutoPreset.TestNetwork = "first-complete";
        QueueNetworkCheck(false);
        await CheckNetworkChangeAsync();
        Verify(!waitingForLogon && run == null, "disabled startup cancels delayed launch");
        startup.Checked = true;
        autoAlt.Checked = false;
        autoDoh.Checked = true;
        await StartAtLogonAsync();
        Verify(run == null && dnsOverride != null, "DoH-only logon");
        await ToggleDnsAsync();
        autoAlt.Checked = true;
        autoDoh.Checked = false;
        AutoPreset.TestNetwork = "backup";
        string stats = Path.Combine(Path.GetDirectoryName(oldFile), "backup.v4.stats-DNS-Windows.txt");
        File.WriteAllLines(stats, new[] {
            "general.bat\t10\t9\t" + DateTime.UtcNow.Ticks,
            "general (ALT2).bat\t5\t2\t" + DateTime.UtcNow.Ticks,
            "general (ALT3).bat\t0\t20\t0", "broken"
        });
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(oldFile), "backup.txt"), "general (ALT2).bat\t0\treuse-v2");
        int beforeBackup = EngineRun.Starts;
        await ToggleRunAsync();
        Verify(activeChoice.Base == "general.bat" && EngineRun.Starts == beforeBackup + 1 &&
            Preferences.Read("events").Contains("полных успехов 9 из 10"), "reliability beats the last winner and ignores invalid statistics");
        string backupError;
        Verify(CanSaveBackup && SaveBackup().Contains("сохранён") &&
            AutoPreset.LoadBackup("other-network", presetNames, out backupError) == null && backupError == null,
            "backup saved only for the current network");
        await ToggleRunAsync();
        await RestoreBackupAsync();
        Verify(run != null && activeChoice.Base == "general.bat" && BackupPrompts == 0, "restore from stopped state without DNS prompt");
        await SwitchConfigurationAsync(presetNames[1], Reachable.None);
        Verify(activeChoice.Base == presetNames[1], "different ALT before backup restore");
        await ToggleDnsAsync();
        var originalRun = run;
        await RestoreBackupAsync();
        Verify(BackupPrompts == 1 && run == originalRun && dnsOverride != null, "refusing DNS change preserves the current configuration");
        BackupAnswer = 0;
        await RestoreBackupAsync();
        Verify(BackupPrompts == 2 && activeChoice.Base == "general.bat" && dnsOverride == null,
            "confirmed DNS change and live restore");
        await ToggleDnsAsync();
        Verify(SaveBackup().Contains("сохранён"), "save backup with DoH");
        string dohStats = Path.Combine(Path.GetDirectoryName(oldFile), "backup.v4.stats-Cloudflare-DoH.txt");
        File.WriteAllText(dohStats, "general (ALT2).bat\t3\t3\t" + DateTime.UtcNow.Ticks);
        await ToggleRunAsync();
        await ToggleRunAsync();
        Verify(activeChoice.Base == "general (ALT2).bat" && Preferences.Read("events").Contains("полных успехов 3 из 3"),
            "DoH uses its own statistics");
        await ToggleRunAsync();
        await ToggleRunAsync();
        Verify(activeChoice.Base == "general (ALT2).bat", "repeat selection keeps the preferred DoH ALT");
        await ToggleDnsAsync();
        await SwitchConfigurationAsync(presetNames[1], Reachable.None);
        timedOut = Reachable.CloudflareCdn;
        await RestoreBackupAsync();
        Verify(run != null && activeChoice.Base == presetNames[1] && dnsOverride == null && !CanSaveBackup,
            "failed backup restores original ALT and DNS and prevents saving partial results");
        timedOut = Reachable.None;
        await RestoreBackupAsync();
        Verify(activeChoice.Base == "general.bat" && dnsOverride != null && BackupPrompts == 4,
            "restore the saved DoH provider");
        await ToggleRunAsync();
        await ToggleDnsAsync();
        await ToggleRunAsync();
        Verify(activeChoice.Base == "general.bat", "Windows DNS keeps its own statistics");
        await SwitchConfigurationAsync(presetNames[1], Reachable.Apex);
        Verify(SaveBackup().Contains("сохранён"), "save games with backup");
        await SwitchConfigurationAsync(presetNames[0], Reachable.None);
        await RestoreBackupAsync();
        Verify(activeGames == Reachable.Apex && SelectedGames() == Reachable.Apex && activeChoice.Base == presetNames[1],
            "restore saved games with ALT");
        await SwitchConfigurationAsync(presets.Items[0], Reachable.None);
        await ToggleRunAsync();
        await CheckStorageFailures(Path.GetDirectoryName(oldFile));
        await CheckRankingScopes(Path.GetDirectoryName(oldFile));
        Verify(diagnosticSiteRequests == 18, "ALT, ranking, repair and DoH never contact the six diagnostic sites");
        await CheckLaunchAndRepairSafety();
        await CheckRepairDialogs("accept", new[] { RepairAccept }, new[] { "general.bat" });
        await CheckRepairDialogs("next", new[] { RepairNext, RepairAccept },
            new[] { "general.bat", "general (ALT2).bat" });
        await CheckRepairDialogs("restore", new[] { RepairNext, RepairRestore },
            new[] { "general.bat", "general (ALT2).bat", "general (ALT3).bat" });
        await CheckRepairDialogs("exhausted", new[] { RepairNext, RepairNext },
            new[] { "general.bat", "general (ALT2).bat", "general (ALT4).bat", "general (ALT2).bat", "general (ALT3).bat" });
        SetGameBoxes(Reachable.None);
        await ChangePresetAsync(presets.Items[0]);
        AutoPreset.TestNetwork = "offline";
        navigation[8].PerformClick();
        presets.SelectedIndex = 2;
        Verify(!InvokeRequired && !presets.InvokeRequired, "UI thread");
        Verify(configuredSelection == presets.Items[0] && applyMode.Enabled, "manual selection is a draft");
        applyMode.PerformClick();
        Verify(configuredSelection == presets.Items[2] && run == null, "manual selection for start");
        int stoppedStarts = EngineRun.Starts;
        await ToggleRunAsync(true);
        Verify(run == null && !driverCleanupNeeded && ManualPreset == presetNames[1] &&
            EngineRun.Starts == stoppedStarts + presetNames.Length + 2, "ranking while stopped keeps manual selection and stays stopped");
        await ToggleRunAsync();
        Poll();
        Verify(manualProbe != null, "manual checks pending");
        var pendingProbe = manualProbe.Token;
        await ToggleRunAsync();
        Verify(pendingProbe.IsCancellationRequested && run == null, "stop cancels manual checks");
        await ToggleRunAsync();
        Poll();
        for (int i = 0; i < 30 && activeChoice == null; i++) await Task.Delay(25);
        Verify(activeChoice != null && activeChoice.Base == presetNames[1], "manual launch");
        foreach (var response in new[] { RepairRestore, "close", RepairNext, RepairAccept })
        {
            repairAnswers.Enqueue("Попробовать другой ALT");
            repairAnswers.Enqueue(response);
            await HelpAsync(null);
            var expectedAlt = response == RepairAccept ? presetNames[0] : presetNames[1];
            Verify(repairAnswers.Count == 0 && run != null && activeChoice.Base == expectedAlt && ManualPreset == expectedAlt,
                "7/7 manual saved and active choice after " + response);
        }
        await ChangePresetAsync(presetNames[1]);
        int manualStarts = EngineRun.Starts;
        await ChangePresetAsync(presetNames[2]);
        Verify(activeChoice.Base == presetNames[2] && EngineRun.Starts == manualStarts + 1 &&
            configuredSelection == presets.SelectedItem && (string)presets.SelectedItem == presetNames[2] &&
            (activeChecks & Reachable.Discord) == 0 && !CanSaveBackup && detail.Text.Contains("6/7"),
            "manual switch keeps a weaker ALT and reports the failed API");
        await ChangePresetAsync(presetNames[3]);
        Verify(run != null && activeChoice.Base == presetNames[3] && EngineRun.Starts == manualStarts + 2 &&
            activeChecks == Reachable.None && status.Text.Contains("Проверки не прошли") && detail.Text.Contains("Попробуйте другой ALT"),
            "manual ALT stays running even when all HTTPS checks fail");
        Verify(fullTestLink.Enabled && fullTestLink.Text == "Сравнить ALT", "manual ranking available");
        int beforeCompare = EngineRun.Starts;
        await ToggleRunAsync(true);
        Verify(EngineRun.Starts == beforeCompare + presetNames.Length + 3 &&
            activeChoice != null && activeChoice.Base == presetNames[3] && ManualPreset == presetNames[3] &&
            activeChecks == Reachable.None && AutoPreset.DescribeRanking(Reachable.None).Contains("Полный тест"),
            "manual ranking restores even a 0/7 ALT without starting the winner");
        var savedRanking = AutoPreset.DescribeRanking(Reachable.None);
        var compareTask = ToggleRunAsync(true);
        for (int i = 0; i < 80 && selection == null; i++) await Task.Delay(10);
        await ToggleRunAsync();
        await compareTask;
        Verify(activeChoice != null && activeChoice.Base == presetNames[3] && ManualPreset == presetNames[3] &&
            savedRanking == AutoPreset.DescribeRanking(Reachable.None), "cancel restores manual ALT and preserves report");
        EngineRun.OnStart = preset => { if (preset == presetNames[0]) throw new IOException("test"); };
        try { await ChangePresetAsync(presetNames[0]); }
        finally { EngineRun.OnStart = null; }
        Verify(run != null && activeChoice.Base == presetNames[3] && status.Text.Contains("Вернули"),
            "real launch failure still restores the previous manual ALT");
        await ToggleRunAsync();
        startup.Checked = true;
        using (var reopened = new MainWindow(false))
        {
            Verify(reopened.ManualPreset == presetNames[3], "failed switch preserves saved ALT");
            int beforeLogon = EngineRun.Starts;
            await reopened.StartAtLogonAsync();
            reopened.Poll();
            for (int i = 0; i < 40 && reopened.activeChoice == null; i++) await Task.Delay(25);
            Verify(EngineRun.Starts == beforeLogon + 1 && reopened.activeChoice != null && reopened.activeChoice.Base == presetNames[3] &&
                reopened.activeChecks == Reachable.None, "logon keeps manual ALT at 0/7");
            await reopened.ToggleRunAsync();
        }
        EngineRun.Current = null; // Do not simulate ALT4's outage after the engine has stopped.
        startup.Checked = true;
        await ToggleDnsAsync();
        Verify(LogonStartup.Enabled && dnsOverride != null && dnsSafety.Enabled, "removal setup");
        FormClosing += delegate(object sender, FormClosingEventArgs e) { e.Cancel = true; };
        Directory.Move(directory, directory + ".removed");
        for (int i = 0; i < 40 && !exitRequested; ++i) await Task.Delay(25);
        Verify(LogonStartup.Enabled && DnsNetworkSwitch.saved == null && exitRequested, "folder loss restores DNS and exits, startup checks at logon");
    }

    private async Task CheckLaunchAndRepairSafety()
    {
        SetGameBoxes(Reachable.None);
        await ChangePresetAsync(presets.Items[0]);
        AutoPreset.TestNetwork = "repair-safety";
        EngineRun.OnStart = preset => { throw new FileNotFoundException(@"C:\Users\private\file", "winws2.exe"); };
        try { await ToggleRunAsync(); }
        finally { EngineRun.OnStart = null; }
        Verify(run == null && detail.Text.Contains("winws2.exe") && SupportReport().Contains("winws2.exe") &&
            !SupportReport().Contains("private") && StartupMessage(new FileNotFoundException("hidden", "general.bat")).Contains("ALT"),
            "file errors survive cleanup and support report excludes raw paths");
        await ToggleRunAsync();
        var owner = run;
        var savedChoice = activeChoice.Base;
        changeNetworkOnConsent = simulateDns = resolvesWithDoh = true;
        DnsAnswer = 0;
        int originalDnsCount = DnsNetworkSwitch.Applied;
        await ToggleRunAsync(true);
        Verify(run != null && !run.HasExited && activeChoice.Base == savedChoice && dnsOverride == null &&
            DnsNetworkSwitch.Applied == originalDnsCount && detail.Text.Contains("Сеть изменилась") &&
            SupportReport().Contains("Вернули прежние настройки. Сеть изменилась"),
            "live full scan rejects stale consent, restores the previous ALT and explains why");
        changeNetworkOnConsent = false;
        DnsAnswer = 1;
        owner = run;
        int starts = EngineRun.Starts;
        DnsNetworkSwitch.applyFailure = new SafeDnsFailure(new IOException("port"));
        await HelpAsync(null);
        Verify(safeRepairOffered && run == owner && EngineRun.Starts == starts, "safe DNS failure allows repair choice");
        DnsNetworkSwitch.applyFailure = new InvalidOperationException("restore unconfirmed");
        await HelpAsync(null);
        Verify(status.Text == "Исправление остановлено" && run == owner && EngineRun.Starts == starts &&
            !CanSaveBackup && readings.Length == 0, "unknown DNS stops repair and preserves original engine");
        DnsNetworkSwitch.applyFailure = null;
        simulateDns = resolvesWithDoh = false;
        await ToggleDnsAsync();
        Verify(dnsOverride != null && CanSaveBackup, "verified measurements allow backup with DoH");
        int rounds = probeRounds;
        DnsNetworkSwitch.shutdown = true;
        CheckDnsSafety();
        Verify(dnsOverride == null && run == owner && !CanSaveBackup && readings.Length == 0 &&
            activeChecks == Reachable.None && SupportReport().Contains("Актуальных результатов HTTPS пока нет") &&
            probeRounds == rounds && !SaveBackup().Contains("сохранён"), "lost DNS protection invalidates old checks without traffic");
        await DiagnoseNetworkAsync(false, true);
        Verify(CanSaveBackup && SaveBackup().Contains("сохранён"), "fresh checks restore backup eligibility");
        await ToggleRunAsync();
    }
}
