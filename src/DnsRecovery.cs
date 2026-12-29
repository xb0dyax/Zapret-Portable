using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

// Only the launcher prepares a recovery task. The independent entry point reads
// one protected, machine-wide snapshot and never starts the UI or the engine.
internal static class DnsRecovery
{
    internal static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Flowseal Portable DNS");
    internal static readonly string State = Path.Combine(Root, "adapter.txt");
    private static string TaskName(string key) { return "Flowseal Portable - DNS recovery " + key; }
    private static string Ready(string key) { return Path.Combine(Root, key + ".ready"); }

    private static string Module(string key) { return Path.Combine(Root, "DnsRestore-" + key + ".exe"); }
    private static string LockPath { get { return Path.Combine(Root, "adapter.lock"); } }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool LockFileEx(SafeFileHandle file, uint flags, uint reserved,
        uint low, uint high, ref NativeOverlapped offset);

    // A synchronous kernel lock is released even on TerminateProcess. Only the
    // recovery worker waits indefinitely. Never block the UI behind another owner.
    internal static FileStream Acquire(bool wait = false)
    {
        for (int attempt = 0; ; attempt++)
        {
            var gate = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            var offset = new NativeOverlapped();
            if (LockFileEx(gate.SafeFileHandle, wait ? 2u : 3u, 0, 1, 0, ref offset)) return gate;
            int error = Marshal.GetLastWin32Error();
            gate.Dispose();
            if (error != 33 || attempt >= 5) throw new IOException("DNS занят другим сеансом.",
                new System.ComponentModel.Win32Exception(error));
            Thread.Sleep(80);
        }
    }

    private static void RemoveEmptyFolder()
    {
        try { File.Delete(LockPath); Directory.Delete(Root, false); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static dynamic Scheduler()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
        service.Connect();
        return service;
    }

#if !RECOVERY
    private static Process guard;
    internal static void Prepare()
    {
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm("D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)");
        Directory.CreateDirectory(Root, security);
        var directory = new DirectoryInfo(Root);
        var acl = directory.GetAccessControl();
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 || !acl.AreAccessRulesProtected)
            throw new InvalidOperationException("Каталог восстановления DNS не защищён.");
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow &&
                !((SecurityIdentifier)rule.IdentityReference).IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) &&
                !((SecurityIdentifier)rule.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid))
                throw new InvalidOperationException("Проверьте права каталога восстановления DNS.");
    }

    internal static void Arm(string key)
    {
        string exe;
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DnsRestore.exe"))
        using (var hash = System.Security.Cryptography.SHA256.Create())
        {
            var digest = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
            exe = Module(key);
            if (!File.Exists(exe))
            {
                stream.Position = 0;
                string temp = Path.Combine(Root, key + ".tmp");
                try
                {
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { stream.CopyTo(output); output.Flush(true); }
                    File.Move(temp, exe);
                }
                finally { File.Delete(temp); }
            }
            using (var input = File.OpenRead(exe))
                if (BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "") != digest)
                    throw new InvalidDataException("Проверка модуля восстановления DNS не прошла.");
        }
        dynamic service = Scheduler();
        dynamic task = service.NewTask(0);
        task.RegistrationInfo.Description = "Возвращает прежний DNS адаптера после закрытия Flowseal или перезагрузки. Удаляется после восстановления.";
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.ExecutionTimeLimit = "PT0S";
        task.Settings.MultipleInstances = 2; // IgnoreNew
        task.Settings.StartWhenAvailable = true;
        task.Triggers.Create(8); // boot
        dynamic retry = task.Triggers.Create(1);
        retry.StartBoundary = DateTime.Now.AddMinutes(1).ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        retry.Repetition.Interval = "PT1M";
        dynamic action = task.Actions.Create(0);
        action.Path = exe;
        action.WorkingDirectory = Environment.SystemDirectory;
        action.Arguments = key;
        dynamic registered = service.GetFolder(@"\").RegisterTaskDefinition(TaskName(key), task, 2, "SYSTEM", null, 5, null);
        registered.Run(null);
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 10000)
        {
            if (File.Exists(Ready(key)) && (int)registered.State == 4)
            {
                int pid;
                try {
                    if (int.TryParse(File.ReadAllText(Ready(key)), out pid))
                    {
                        guard = Process.GetProcessById(pid);
                        if (!guard.HasExited) return;
                        guard.Dispose();
                        guard = null;
                    }
                } catch (IOException) { }
                catch (ArgumentException) { }
            }
            Thread.Sleep(100);
        }
        throw new TimeoutException("Windows не запустила защиту DNS. Настройки не изменены.");
    }

    private static FileSystemWatcher files;
    private static volatile bool watcherFailed;

    internal static bool Watch(Action notify)
    {
        if (guard == null) return false;
        if (files != null) return true;
        try
        {
            guard.Exited += delegate { notify(); };
            guard.EnableRaisingEvents = true;
            files = new FileSystemWatcher(AppDomain.CurrentDomain.BaseDirectory);
            files.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName;
            files.Deleted += delegate { notify(); };
            files.Renamed += delegate { notify(); };
            watcherFailed = false;
            files.Error += delegate(object sender, ErrorEventArgs args) { if (sender == files) { watcherFailed = true; notify(); } };
            files.EnableRaisingEvents = true;
            notify(); // cover changes between confirming DNS and subscribing
            return true;
        }
        catch (Exception)
        {
            if (files != null) files.Dispose();
            files = null;
            return false; // timer fallback on unsupported filesystems
        }
    }

    internal static bool Responsive(string key)
    {
        try { return guard != null && !watcherFailed && !guard.HasExited; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    internal static void NotifyRelease(string key)
    {
        try { File.Delete(Ready(key)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static void Finish(string key)
    {
        if (files != null) files.Dispose();
        files = null;
        watcherFailed = false;
        Process worker = guard;
        guard = null;
        try
        {
            if (worker != null && !worker.WaitForExit(2000)) return;
            if (File.Exists(State)) return;
            // Delete only our own registration. Do not remove a retry executable
            // if the scheduler is unavailable.
            try { Scheduler().GetFolder(@"\").DeleteTask(TaskName(key), 0); }
            catch (Exception ex) { if (ex.HResult != unchecked((int)0x80070002)) return; }
            File.Delete(Ready(key));
            File.Delete(Module(key));
            RemoveEmptyFolder();
        }
        catch (Exception) { /* best effort after releasing the session */ }
        finally { if (worker != null) worker.Dispose(); }
    }
#else
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string from, string to, int flags);
    private static void CleanupAfterCrash(string key)
    {
        // A running image cannot be unlinked on Windows. The random per-session
        // filename will never be reused. Windows removes only empty directories.
        if (File.Exists(Module(key)) && MoveFileEx(Module(key), null, 4))
            MoveFileEx(Root, null, 4);
    }

    private static int Main(string[] args)
    {
        Guid id;
        if (args.Length != 1 || !Guid.TryParseExact(args[0], "N", out id)) return 2;
        string key = id.ToString("N");
        try
        {
            File.WriteAllText(Ready(key), Process.GetCurrentProcess().Id.ToString());
            bool orphan;
            using (var gate = Acquire(true))
            {
                orphan = File.Exists(State) || File.Exists(Ready(key));
                DnsNetworkSwitch.RestoreOrphan(key);
                File.Delete(Ready(key));
                Scheduler().GetFolder(@"\").DeleteTask(TaskName(key), 0);
            }
            if (orphan) CleanupAfterCrash(key);
            RemoveEmptyFolder();
            return 0;
        }
        catch (Exception) { return 1; } // retry trigger retains the task and the original snapshot
        finally { try { File.Delete(Ready(key)); } catch (Exception) {} }
    }
#endif
}
