using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Diagnostics;

// Fake task store shared by both processes. No connection to Task Scheduler.
public sealed class PairScheduler
{
    static readonly string FileName = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fake-task.txt");
    public PairScheduler GetFolder(string name) { return this; }
    public PairTask NewTask(int flags) { return new PairTask(); }
    public PairTask GetTask(string name)
    {
        if (!File.Exists(FileName)) return null;
        var saved = File.ReadAllLines(FileName);
        return new PairTask { Data = saved[0], Path = saved[1], Arguments = saved[2] };
    }
    public void RegisterTaskDefinition(string name, PairTask task, int mode, string user, object password, int kind, object extra)
    {
        File.WriteAllLines(FileName,new[]{task.Data, task.Path, task.Arguments});
    }
}
public sealed class PairTask
{
    public string Data, Description, UserId, ExecutionTimeLimit, Path, Arguments, WorkingDirectory;
    public bool Enabled = true, DisallowStartIfOnBatteries, StopIfGoingOnBatteries;
    public int LogonType, RunLevel, Type, Count = 1;
    public PairTask Definition { get { return this; } }
    public PairTask Actions { get { return this; } }
    public PairTask Triggers { get { return this; } }
    public PairTask RegistrationInfo { get { return this; } }
    public PairTask Principal { get { return this; } }
    public PairTask Settings { get { return this; } }
    public PairTask Create(int type) { Type = type; return this; }
    public PairTask this[int index] { get { return this; } }
}

// Compiled only together with the offline smoke substitutes, never into a release.
internal sealed partial class MainWindow
{
    static readonly string PairRoot = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Feed = Directory.GetParent(PairRoot.TrimEnd('\\')).FullName;
    static int answer = 1, checks, downloads;
    static string fault = "";
    internal static void TracePair(string message)
    {
        File.AppendAllText(Path.Combine(Feed, "result.log"), Process.GetCurrentProcess().Id + " " +
            ProductRelease.Version + " " + message + Environment.NewLine);
    }
    static void CheckPair(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        TracePair("OK " + message);
    }
    static byte[] Receive(string url, int limit)
    {
        if (url == "https://api.github.com/repos/xb0dyax/Zapret-Portable/releases/latest") {
            checks++;
            if (fault == "withdrawn") throw new Releases.LatestUnavailableException();
            if (fault == "lookup") throw new IOException("offline");
            if (fault == "changed") return Encoding.UTF8.GetBytes("{\"tag_name\":\"v1.0.5\"}");
            return Encoding.UTF8.GetBytes("{\"tag_name\":\"v1.0.4\",\"draft\":false,\"prerelease\":false}");
        }
        const string zip = "Zapret-Portable-v1.0.4.zip";
        const string expected = "https://github.com/xb0dyax/Zapret-Portable/releases/download/v1.0.4/" + zip;
        if (url != expected && url != expected + ".sig") throw new Exception("URL");
        downloads++;
        bool sig = url != expected;
        if (fault == "offline" && !sig) throw new IOException("lost connection");
        byte[] bytes = File.ReadAllBytes(Path.Combine(Feed, zip + (sig ? ".sig" : "")));
        if (fault == (sig ? "signature" : "payload")) bytes[0] ^= 1;
        using (var stream = new MemoryStream(bytes)) return ReleasePackage.ReadBounded(stream, limit);
    }
    static void CheckRollback()
    {
        string root = Path.Combine(Feed, "rollback");
        Directory.CreateDirectory(Path.Combine(root, "licenses"));
        string exe = Path.Combine(root, "ZapretPortable.exe");
        string notice = Path.Combine(root, "licenses", "NOTICE.txt");
        File.Copy(Application.ExecutablePath, exe);
        File.WriteAllText(notice, "old notice");
        string profile = Path.Combine(root, "FlowsealPortable", "profiles.txt");
        string list = Path.Combine(root, "flowseal", "lists", "list-general-user.txt");
        foreach (string path in new[]{ profile, list }) {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "данные до обновления");
        }
        string hash = PairStartup.Digest(exe);
        var package = Releases.Fetch("1.0.4");
        foreach (bool locked in new[]{ true, false }) {
            bool failed = false, reachedCommit = false;
            using (var held = locked ? File.OpenRead(exe) : null) {
                try {
                    package.Install(root, false, delegate {}, delegate {
                        reachedCommit = true;
                        if (PairStartup.Digest(exe) == hash || File.ReadAllText(notice) == "old notice")
                            throw new Exception("incomplete replacement");
                        throw new IOException("simulated relaunch failure");
                    });
                } catch (IOException) { failed = true; }
                  catch (UnauthorizedAccessException) { failed = true; }
            }
            CheckPair(failed && reachedCommit == !locked && package.PreviousLauncher == null &&
                PairStartup.Digest(exe) == hash && File.ReadAllText(notice) == "old notice" &&
                File.ReadAllText(profile) == "данные до обновления" && File.ReadAllText(list) == "данные до обновления" &&
                Directory.GetFiles(root,"*",SearchOption.AllDirectories).Length == 4 &&
                Directory.GetDirectories(root,".zapret-*").Length == 0,
                locked ? "locked launcher rollback" : "failed relaunch rollback");
        }
        string id = Guid.NewGuid().ToString("N");
        string folder = Directory.CreateDirectory(Path.Combine(root, ".zapret-" + id)).FullName;
        string old = Path.Combine(folder, hash + ".old");
        string other = Path.Combine(folder, "keep.txt");
        File.WriteAllText(other, "keep");
        File.WriteAllText(old, "different file");
        ReleasePackage.CleanPrevious(root, id + ":" + hash);
        CheckPair(File.ReadAllText(old) == "different file", "wrong digest prevents deletion");
        File.Copy(exe, old, true);
        ReleasePackage.CleanPrevious(root, id + ":" + hash + "\n");
        CheckPair(File.Exists(old), "invalid receipt ignored");
        ReleasePackage.CleanPrevious(root, id + ":" + hash);
        CheckPair(!File.Exists(old) && File.ReadAllText(other) == "keep", "unrelated file preserved");
    }
    internal void StartPair()
    {
        Opacity = 0;
        ShowInTaskbar = false;
        Releases.Transport = Receive;
        BeginInvoke(new Action(async delegate {
            try {
                for (int i=0; checkingUpdates && i<300; i++) await Task.Delay(20);
                string actual = typeof(Program).Assembly.GetName().Version.ToString(3);
                if (Environment.GetCommandLineArgs().Length == 2 &&
                    Environment.GetCommandLineArgs()[1] == "--after-update") {
                    CheckPair(actual == "1.0.4" && run == null && !checkingUpdates, "new process after update");
                    CheckPair(checks == 0 && availableVersion == null && !trayUpdate.Available, "no stale prompt or duplicate daily query");
                    CheckPair(Preferences.Read("dns-choice") == "Quad9" && Preferences.Read("startup") == "1"
                        && startupEnabled && profiles.Count == 1, "preferences and profile reload");
                    CheckPair(!AutoPreset.PrioritizePing && rankingMode.SelectedIndex == 0, "upgrade defaults to balanced ranking");
                    await CheckUpdatesAsync(true);
                    CheckPair(checks == 1 && availableVersion == null && !updateBanner.Visible, "no same-version loop");
                    CheckPair(Visible && !exitRequested, "window ready");
                    RequestExit();
                    return;
                }
                CheckPair(actual == "1.0.3" && checks == 1 && !checkingUpdates &&
                    availableVersion == "1.0.4" && trayUpdate.Available && !Visible &&
                    Preferences.Read("notice-day") == Today, "daily hidden startup and tray action");
                CheckPair(UpdateLogonSetting(true,false) && startupEnabled &&
                    File.ReadAllText(Path.Combine(PairRoot,"fake-task.txt")).Contains(PairStartup.Digest(Application.ExecutablePath)),
                    "original simulated startup hash");
                await CheckUpdatesAsync(false);
                CheckPair(checks == 1, "daily limit");
                trayUpdate.PerformClick();
                CheckPair(Visible && updateBanner.Visible && downloads == 0 && Program.PendingUpdate == null, "Later leaves files alone");
                answer = 0;
                var profile = new NamedProfile("Test ALT", new PresetChoice("general.bat"), Reachable.None);
                NamedProfiles.Save(new[]{profile}, profile);
                Preferences.Save("dns-choice","Quad9");
                Preferences.Save("startup","1");
                run = EngineRun.Start(directory, "general.bat", Reachable.None);
                var engine = run;
                driverCleanupNeeded = true;
                dnsOverride = DnsNetworkSwitch.saved = new DnsNetworkSwitch { Provider="Quad9" };
                foreach (string problem in new[]{"withdrawn","lookup","changed"}) {
                    fault = problem;
                    int before = checks;
                    await InstallUpdateAsync();
                    string expectedVersion = problem == "changed" ? "1.0.5" : null;
                    CheckPair(checks == before + 1 && downloads == 0 && availableVersion == expectedVersion &&
                        (Preferences.Read("available-version") ?? "") == (expectedVersion ?? "") &&
                        trayUpdate.Available == (expectedVersion != null) && updateBanner.Visible == trayUpdate.Available &&
                        updateNow.Visible == trayUpdate.Available && !exitRequested && !updating && frame.Enabled &&
                        Program.PendingUpdate == null && run == engine && !engine.HasExited && dnsOverride != null &&
                        (problem != "withdrawn" || updateStatus.Text.Contains("Стабильный выпуск")),
                        problem + " stops before download, engine and DNS intact");
                    fault = "";
                    await CheckUpdatesAsync(true);
                    CheckPair(availableVersion == "1.0.4", "stable release visible again");
                }
                foreach (string problem in new[]{"offline","signature","payload"}) {
                    fault = problem;
                    int count = downloads;
                    await InstallUpdateAsync();
                    CheckPair(downloads == count+2 && !exitRequested && !updating && frame.Enabled &&
                        Program.PendingUpdate == null && run == engine && !engine.HasExited && dnsOverride != null &&
                        (fault == "offline" || updateStatus.Text.Contains("Подпись")), problem+" rejected before stopping");
                }
                fault = "";
                await Task.Run((Action)CheckRollback);
                DnsNetworkSwitch.restoreFailure = new IOException("test");
                await InstallUpdateAsync();
                CheckPair(engine.HasExited && run == null && !driverCleanupNeeded && dnsOverride != null &&
                    !exitRequested && Program.PendingUpdate == null && updateStatus.Text.Contains("DNS"), "failed DNS restore blocks replacement");
                DnsNetworkSwitch.restoreFailure = null;
                run = EngineRun.Start(directory, "general.bat", Reachable.None);
                driverCleanupNeeded = true;
                TracePair("starting signed replacement");
                updateNow.PerformClick();
                if (!updating && !exitRequested) throw new Exception("button not active");
            } catch (Exception ex) { TracePair("FAIL " + ex); Environment.Exit(2); }
        }));
    }
}
