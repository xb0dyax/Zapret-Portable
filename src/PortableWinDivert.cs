using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;
using TimeoutException = System.TimeoutException;

internal static class PortableWinDivert
{
    private const string Name = "WinDivert";
    private const int ServiceDoesNotExist = 1060;
    private const int ServiceCannotAcceptControl = 1061;
    private const int ServiceNotActive = 1062;
    private const int ServiceMarkedForDelete = 1072;

    internal static void Release(string directory)
    {
        string expected = Path.GetFullPath(Path.Combine(directory, "bin", "WinDivert64.sys"));
        if (!OwnsRegistration(expected))
            return;

        var elapsed = Stopwatch.StartNew();
        while (EngineRun.HasExistingEngine() && elapsed.Elapsed < TimeSpan.FromSeconds(3))
            Thread.Sleep(100);
        if (EngineRun.HasExistingEngine())
            throw new InvalidOperationException("Другой экземпляр Flowseal ещё использует WinDivert.");
        if (!OwnsRegistration(expected))
            return;

        // WinDivert may have already marked its registration for deletion. Stopping it
        // can remove the registration before the next status query.
        int result = RunServiceCommand("stop");
        if (result != 0 && result != ServiceNotActive && result != ServiceCannotAcceptControl &&
            OwnsRegistration(expected))
            throw new Win32Exception(result);

        using (var service = new ServiceController(Name))
        {
            elapsed.Restart();
            while (OwnsRegistration(expected))
            {
                service.Refresh();
                if (IsStopped(service))
                    break;
                if (elapsed.Elapsed >= TimeSpan.FromSeconds(8))
                    throw new TimeoutException("Windows не подтвердила остановку WinDivert.");
                Thread.Sleep(150);
            }
        }

        if (!OwnsRegistration(expected))
            return;
        if (EngineRun.HasExistingEngine())
            throw new InvalidOperationException("Другой экземпляр Flowseal уже запустился.");

        result = RunServiceCommand("delete");
        if (result != 0 && result != ServiceDoesNotExist && result != ServiceMarkedForDelete)
            throw new Win32Exception(result);
    }

    private static bool IsStopped(ServiceController service)
    {
        try { return service.Status == ServiceControllerStatus.Stopped; }
        catch (InvalidOperationException error)
        {
            var cause = error.InnerException as Win32Exception;
            if (cause != null && cause.NativeErrorCode == ServiceDoesNotExist)
                return true;
            throw;
        }
    }

    private static bool OwnsRegistration(string expected)
    {
        using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Name))
        {
            if (key == null || !object.Equals(key.GetValue("Type"), 1))
                return false;
            return IsPortableImage(key.GetValue("ImagePath") as string, expected);
        }
    }

    private static bool IsPortableImage(string path, string expected)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        path = path.Trim().Trim('"');
        if (path.StartsWith(@"\??\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal))
            path = path.Substring(4);
        return string.Equals(path, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static int RunServiceCommand(string command)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), command + " " + Name)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using (Process process = Process.Start(info))
        {
            if (!process.WaitForExit(35000))
                throw new TimeoutException("Диспетчер служб Windows не ответил.");
            return process.ExitCode;
        }
    }
}
