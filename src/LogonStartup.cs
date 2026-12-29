using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Security.Principal;
using System.Windows.Forms;

internal static class LogonStartup
{
    internal const string Argument = "--start-in-tray";
    private const int FileNotFound = unchecked((int)0x80070002);
    private const int LogonTrigger = 9;
    private const int ExecAction = 0;
    private const int InteractiveToken = 3;
    private const int HighestRunLevel = 1;
    private const int CreateOrUpdate = 6;

    private static readonly string Shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    internal static string Volume(string executable)
    {
        string root = Path.GetPathRoot(executable);
        if (root.Length != 3 || root[1] != ':')
            throw new InvalidOperationException("Для автозапуска нужна папка на локальном диске.");
        dynamic fs = Activator.CreateInstance(Type.GetTypeFromProgID("Scripting.FileSystemObject", true));
        dynamic drive = fs.GetDrive(root.Substring(0, 2));
        if ((int)drive.DriveType != 2 && (int)drive.DriveType != 1)
            throw new InvalidOperationException("Для автозапуска нужен локальный диск.");
        return ((int)drive.SerialNumber).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static string Digest(string executable)
    {
        using (var file = File.OpenRead(executable))
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "");
    }

    // Only data is encoded. Never interpolate a Windows path as PowerShell syntax.
    // Task.Data identifies this registration even if the user reconfigures startup.
    internal static string Arguments(string executable, string serial, string digest, string key)
    {
        string path = Convert.ToBase64String(Encoding.Unicode.GetBytes(executable));
        return "-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -Command \"" +
            "$ErrorActionPreference='Stop';" +
            "$p=[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('" + path + "'));" +
            "$fs=New-Object -ComObject Scripting.FileSystemObject;" +
            "$d=$fs.GetDrive($p.Substring(0,2));" +
            "if(!$d.IsReady -or $d.SerialNumber -ne " + serial + "){exit};" +
            "$dir=[IO.Path]::GetDirectoryName($p);" +
            "try{[void][IO.File]::GetAttributes($p);[void][IO.File]::GetAttributes([IO.Path]::Combine($dir,'flowseal'))}" +
            "catch [IO.FileNotFoundException],[IO.DirectoryNotFoundException]{" +
                "$n='Flowseal Portable - '+[Security.Principal.WindowsIdentity]::GetCurrent().User.Value;" +
                "$s=New-Object -ComObject Schedule.Service;$s.Connect();$f=$s.GetFolder('\\');" +
                "if($f.GetTask($n).Definition.Data -ceq '" + key + "' -and $d.IsReady -and $d.SerialNumber -eq " + serial + "){" +
                    "$f.DeleteTask($n,0)};exit};" +
            "$h=[Security.Cryptography.SHA256]::Create();$file=[IO.File]::OpenRead($p);" +
            "try{if([BitConverter]::ToString($h.ComputeHash($file)).Replace('-','') -ceq '" + digest + "'){" +
                "$i=New-Object Diagnostics.ProcessStartInfo;$i.FileName=$p;$i.Arguments='" + Argument + "';" +
                "$i.UseShellExecute=$false;$i.WorkingDirectory=$dir;" +
                "[void][Diagnostics.Process]::Start($i)}}finally{$file.Dispose();$h.Dispose()}\"";
    }

    internal static bool KnownLaunch(string file, string args, string data)
    {
        if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(args)) return false;
        if (args == Argument && Path.IsPathRooted(file) &&
            (string.Equals(Path.GetFileName(file), "FlowsealPortable.exe", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(Path.GetFileName(file), "ZapretPortable.exe", StringComparison.OrdinalIgnoreCase))) return true;
        Guid key;
        if (!string.Equals(file, Shell, StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(data,"N",out key)) return false;
        var match = System.Text.RegularExpressions.Regex.Match(args,
            @"FromBase64String\('([A-Za-z0-9+/=]+)'\).*?SerialNumber -ne (-?\d+).*?-ceq '([A-F0-9]{64})'");
        if (!match.Success) return false;
        try {
            string path = Encoding.Unicode.GetString(Convert.FromBase64String(match.Groups[1].Value));
            return Path.IsPathRooted(path) && args == Arguments(path, match.Groups[2].Value, match.Groups[3].Value, data);
        }
        catch (ArgumentException) { return false; }
        catch (FormatException) { return false; }
    }

    private static dynamic ReadTask(dynamic folder, string taskName)
    {
        try { return folder.GetTask(taskName); }
        catch (Exception error)
        {
            if (error.HResult != FileNotFound) throw;
            return null;
        }
    }

    private static string CurrentUser()
    {
        using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            return identity.User.Value;
    }

    private static dynamic Scheduler()
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
        scheduler.Connect();
        return scheduler;
    }

    private sealed class Registration
    {
        internal bool Ours, Current, Known;
        internal string Serial, Digest;

        internal Registration(dynamic task)
        {
            if (task == null) return;
            dynamic definition = task.Definition;
            dynamic actions = definition.Actions;
            if ((int)actions.Count != 1 || (int)actions[1].Type != ExecAction) return;
            dynamic action = actions[1];
            string file = action.Path, args = action.Arguments, data = definition.Data;
            string executable = Application.ExecutablePath;
            Known = KnownLaunch(file, args, data);
            Ours = string.Equals(file, executable, StringComparison.OrdinalIgnoreCase) && args == Argument;
            Guid key;
            if (!string.Equals(file, Shell, StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(data, "N", out key)) return;
            Serial = Volume(executable);
            Digest = LogonStartup.Digest(executable);
            string expected = Arguments(executable, Serial, Digest, key.ToString("N"));
            Current = args == expected;
            // A launcher upgrade changes only the embedded SHA-256.
            int offset = expected.LastIndexOf(Digest, StringComparison.Ordinal);
            Ours = Current || (args != null && args.Length == expected.Length &&
                args.Remove(offset, Digest.Length) == expected.Remove(offset, Digest.Length));
        }
    }

    internal static string Inspect(bool expectedEnabled)
    {
        string user = CurrentUser();
        dynamic task = ReadTask(Scheduler().GetFolder(@"\"), "Flowseal Portable - " + user);
        if (task == null) return expectedEnabled ? "Задача отсутствует. Включите автозапуск в настройках." :
            "Выключен. Задачи нет.";
        var registration = new Registration(task);
        if (!registration.Ours) return registration.Known ? "Задача относится к другой копии Flowseal." :
            "Команда задачи не распознана. Проверьте её в Планировщике заданий.";
        if (!registration.Current) return "Задача устарела. Обновите автозапуск в настройках.";
        if (!(bool)task.Enabled) return "Задача отключена в Windows.";
        if (!File.Exists(Shell)) return "Не найден Windows PowerShell.";
        dynamic triggers = task.Definition.Triggers;
        bool logon = false;
        for (int i = 1; i <= (int)triggers.Count; i++)
        {
            dynamic trigger = triggers[i];
            if ((int)trigger.Type == LogonTrigger && (bool)trigger.Enabled &&
                string.Equals((string)trigger.UserId, user, StringComparison.OrdinalIgnoreCase))
                logon = true;
        }
        if (!logon) return "Нет активного запуска при входе для текущего пользователя.";
        DateTime last = task.LastRunTime;
        string time = last.Year < 2000 ? "Запусков пока нет." : "Последний запуск задачи · " + last.ToString("dd.MM.yyyy HH:mm:ss");
        return (expectedEnabled ? "Включён. Команда и хеш совпадают." : "Задача включена, хотя автозапуск выключен в настройках.") +
            "\n" + time;
    }

    internal static bool Configure(bool? enabled, bool background)
    {
        string user = CurrentUser();
        string taskName = "Flowseal Portable - " + user;
        dynamic scheduler = Scheduler();
        dynamic folder = scheduler.GetFolder(@"\");
        dynamic existing = ReadTask(folder, taskName);
        var state = new Registration(existing);
        bool ours = state.Ours, current = state.Current, known = state.Known;
        if (!enabled.HasValue || background)
        {
            if (!ours) return false;
            if (current) return (bool)existing.Enabled;
            enabled = (bool)existing.Enabled; // migrate legacy direct launches for this copy
        }
        if (!enabled.Value)
        {
            if (ours) folder.DeleteTask(taskName, 0);
            return false;
        }
        if (current && (bool)existing.Enabled) return true;
        if (existing != null && !ours && !known)
            throw new InvalidOperationException("Задача Windows не распознана. Открыть журнал можно в настройках.");
        if (!File.Exists(Shell)) throw new InvalidOperationException("Для автозапуска нужен Windows PowerShell.");
        string registration = Guid.NewGuid().ToString("N");
        dynamic task = scheduler.NewTask(0);
        task.RegistrationInfo.Description = "Запускает Zapret Portable в трее. Если приложение удалено, задача снимается при входе на исходном диске.";
        task.Principal.UserId = user;
        task.Principal.LogonType = InteractiveToken;
        task.Principal.RunLevel = HighestRunLevel;
        task.Data = registration;
        task.Settings.Enabled = true;
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.ExecutionTimeLimit = "PT0S";
        task.Triggers.Create(LogonTrigger).UserId = user;
        dynamic launch = task.Actions.Create(ExecAction);
        launch.Path = Shell;
        string executable = Application.ExecutablePath;
        launch.Arguments = Arguments(executable, state.Serial ?? Volume(executable), state.Digest ?? Digest(executable), registration);
        launch.WorkingDirectory = Environment.SystemDirectory;
        folder.RegisterTaskDefinition(taskName, task, CreateOrUpdate, user, null, InteractiveToken, null);
        return true;
    }
}
