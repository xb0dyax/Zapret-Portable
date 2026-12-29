using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

internal sealed class ExternalFlowseal
{
    internal readonly string[] ActiveServices;
    internal readonly string[] StoppedServices;
    internal readonly bool EngineRunning;

    private ExternalFlowseal(List<string> active, List<string> stopped, bool engineRunning)
    {
        ActiveServices = active.ToArray();
        StoppedServices = stopped.ToArray();
        EngineRunning = engineRunning;
    }

    internal bool BlocksStart { get { return ActiveServices.Length > 0 || EngineRunning; } }

    internal static void StopConfirmedServices(string[] names)
    {
        using (RegistryKey keys = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
        {
            if (keys == null)
                throw new InvalidOperationException("Не удалось прочитать список служб Windows.");
            // Validate every named service before changing any service state.
            foreach (string name in names)
            {
                if (!RunsEngine(keys, name))
                    throw new InvalidOperationException("Не удалось подтвердить, что служба " + name + " запускает Flowseal.");
            }
        }

        foreach (string name in names)
        {
            using (var service = new ServiceController(name))
            {
                try
                {
                    if (service.Status == ServiceControllerStatus.Stopped)
                        continue;
                    if (service.Status != ServiceControllerStatus.StopPending)
                    {
                        using (SafeHandle handle = service.ServiceHandle)
                        {
                            // Send Stop to this service alone. SCM can refuse if dependent services are running.
                            ServiceStatus status;
                            if (!ControlService(handle, ServiceControlStop, out status))
                            {
                                int error = Marshal.GetLastWin32Error();
                                service.Refresh();
                                if (service.Status != ServiceControllerStatus.Stopped &&
                                    service.Status != ServiceControllerStatus.StopPending)
                                    throw new Win32Exception(error);
                            }
                        }
                    }
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(12));
                }
                catch (Exception error)
                {
                    throw new InvalidOperationException(name + " · " + error.Message, error);
                }
            }
        }

        var elapsed = Stopwatch.StartNew();
        while (EngineRun.HasExistingEngine() && elapsed.Elapsed < TimeSpan.FromSeconds(2))
            Thread.Sleep(100);
    }

    internal static ExternalFlowseal Detect(EngineRun exclude = null)
    {
        var active = new List<string>();
        var stopped = new List<string>();
        ServiceController[] services = ServiceController.GetServices();
        try
        {
            using (RegistryKey keys = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
            {
                if (keys == null)
                    throw new InvalidOperationException("Не удалось прочитать список служб Windows.");
                foreach (ServiceController service in services)
                {
                    if (!string.Equals(service.ServiceName, "zapret", StringComparison.OrdinalIgnoreCase) &&
                        !RunsEngine(keys, service.ServiceName))
                        continue;
                    string name = service.ServiceName;
                    if (service.Status == ServiceControllerStatus.Stopped)
                        stopped.Add(name);
                    else
                        active.Add(name);
                }
            }
        }
        finally
        {
            foreach (ServiceController service in services)
                service.Dispose();
        }
        return new ExternalFlowseal(active, stopped, EngineRun.HasExistingEngine(exclude));
    }

    private static bool RunsEngine(RegistryKey services, string name)
    {
        using (RegistryKey key = services.OpenSubKey(name))
        {
            string path = key == null ? null : key.GetValue("ImagePath") as string;
            if (string.IsNullOrWhiteSpace(path))
                return false;
            Match command = Regex.Match(path.TrimStart(), @"^(?:""([^""]+)""|([^""]+?\.exe)(?:\s|$))",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!command.Success)
                return false;
            string executable = command.Groups[1].Success ? command.Groups[1].Value : command.Groups[2].Value;
            return Regex.IsMatch(executable, @"(?:^|[\\/])winws2?\.exe$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }

    private const uint ServiceControlStop = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        internal uint Type, State, ControlsAccepted, Win32ExitCode, ServiceExitCode, CheckPoint, WaitHint;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(SafeHandle service, uint control, out ServiceStatus status);
}
