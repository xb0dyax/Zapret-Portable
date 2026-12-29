using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal sealed class EngineRun : IDisposable
{
    private const uint CreateSuspended = 0x00000004;
    private const uint CreateNoWindow = 0x08000000;
    private const uint KillOnJobClose = 0x00002000;
    private const int BasicAccountingInformation = 1;
    private const int ExtendedLimitInformation = 9;
    internal const string LogFile = "last-run.log";

    private readonly SafeFileHandle job;
    private readonly Process command;
    private string generatedPreset;

    private EngineRun(SafeFileHandle job, Process command)
    {
        this.job = job;
        this.command = command;
    }

    internal bool HasExited { get { return command.HasExited; } }
    internal int ExitCode { get { return command.ExitCode; } }

    internal static EngineRun StartPersonal(string directory, string script, Reachable games)
    {
        string file = ".personal-" + Guid.NewGuid().ToString("N") + ".bat";
        string path = Path.Combine(directory, file);
        try { File.WriteAllText(path, script, new UTF8Encoding(false)); }
        catch (IOException)
        {
            DeleteGeneratedPreset(path);
            return null;
        }
        catch (UnauthorizedAccessException) { return null; }

        try
        {
            EngineRun run = Start(directory, file, games);
            run.generatedPreset = path;
            return run;
        }
        catch
        {
            DeleteGeneratedPreset(path);
            throw;
        }
    }

    internal static EngineRun Start(string directory, string preset, Reachable games)
    {
        if (!File.Exists(Path.Combine(directory, "bin", "winws2.exe")))
            throw new FileNotFoundException("В папке flowseal отсутствует bin\\winws2.exe.", "winws2.exe");
        if (!File.Exists(Path.Combine(directory, preset)))
            throw new FileNotFoundException("Выбранный пресет отсутствует.", preset);

        string shell = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var arguments = new StringBuilder("\"" + shell + "\" /d /v:off /s /c \"\"" +
            preset + "\"" + GameProfiles.PresetArguments(games) + " > \"" + LogFile + "\" 2>&1\"");
        var startup = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)) };
        var limits = new JobLimits();
        limits.Basic.Flags = KillOnJobClose;
        SafeFileHandle newJob = CreateJobObject(IntPtr.Zero, null);
        Process wrapper = null;
        try
        {
            if (newJob.IsInvalid)
                throw new Win32Exception();
            if (!SetInformationJobObject(newJob, ExtendedLimitInformation, ref limits, Marshal.SizeOf(typeof(JobLimits))))
                throw new Win32Exception();
            ProcessInfo process;
            if (!CreateProcess(shell, arguments, IntPtr.Zero, IntPtr.Zero, false,
                CreateSuspended | CreateNoWindow, IntPtr.Zero, directory, ref startup, out process))
                throw new Win32Exception();
            try
            {
                if (!AssignProcessToJobObject(newJob, process.Handle))
                    throw new Win32Exception();
                wrapper = Process.GetProcessById(process.Id);
                // Open the process handle before resuming so an immediate exit retains its exit code.
                if (wrapper.Handle == IntPtr.Zero)
                    throw new InvalidOperationException("Не удалось открыть процесс запуска.");
                if (ResumeThread(process.Thread) == uint.MaxValue)
                    throw new Win32Exception();
                return new EngineRun(newJob, wrapper);
            }
            catch
            {
                TerminateProcess(process.Handle, 1);
                throw;
            }
            finally
            {
                CloseHandle(process.Thread);
                CloseHandle(process.Handle);
            }
        }
        catch
        {
            if (wrapper != null)
                wrapper.Dispose();
            newJob.Dispose();
            throw;
        }
    }

    internal static bool HasExistingEngine(EngineRun exclude = null)
    {
        return HasMatchingProcess("winws2", exclude == null ? null : exclude.job, exclude != null) ||
            HasMatchingProcess("winws", null);
    }

    // Subscribe only after launch. A job membership check excludes other copies.
    private Process watched;
    internal bool WatchExit(Action exited)
    {
        if (watched != null) return true;
        foreach (Process process in Process.GetProcessesByName("winws2"))
        {
            try
            {
                bool member;
                if (watched != null || !IsProcessInJob(process.Handle, job, out member) || !member) continue;
                process.Exited += delegate { exited(); };
                process.EnableRaisingEvents = true;
                command.Exited += delegate { exited(); };
                command.EnableRaisingEvents = true;
                watched = process;
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            finally { if (watched != process) process.Dispose(); }
        }
        return watched != null;
    }

    internal bool HasRunningEngine()
    {
        return HasMatchingProcess("winws2", job);
    }

    private static bool HasMatchingProcess(string name, SafeFileHandle expectedJob, bool excludeJob = false)
    {
        bool found = false;
        foreach (Process process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                if (expectedJob == null)
                {
                    if (!process.HasExited)
                        found = true;
                    continue;
                }
                try
                {
                    bool inJob;
                    if (IsProcessInJob(process.Handle, expectedJob, out inJob) && inJob != excludeJob && !process.HasExited)
                        found = true;
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
        }
        return found;
    }

    internal void Stop()
    {
        if (!TerminateJobObject(job, 0))
            throw new Win32Exception();
    }

    internal void StopAndWait()
    {
        Stop();
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            JobAccounting accounting;
            if (!QueryInformationJobObject(job, BasicAccountingInformation, out accounting,
                Marshal.SizeOf(typeof(JobAccounting)), IntPtr.Zero))
                throw new Win32Exception();
            if (accounting.ActiveProcesses == 0)
                return;
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(5))
                throw new TimeoutException("Процессы Flowseal не завершились за пять секунд.");
            Thread.Sleep(50);
        }
    }

    public void Dispose()
    {
        if (watched != null) watched.Dispose();
        job.Dispose();
        string path = generatedPreset;
        generatedPreset = null;
        if (path != null)
            command.WaitForExit(500);
        command.Dispose();
        if (path != null)
            DeleteGeneratedPreset(path);
    }

    private static void DeleteGeneratedPreset(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobAccounting
    {
        internal long TotalUserTime, TotalKernelTime, PeriodUserTime, PeriodKernelTime;
        internal uint TotalPageFaults, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicJobLimits
    {
        internal long PerProcessTime, PerJobTime;
        internal uint Flags;
        internal UIntPtr MinWorkingSet, MaxWorkingSet;
        internal uint ActiveProcesses;
        internal UIntPtr Affinity;
        internal uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        internal BasicJobLimits Basic;
        internal ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        internal UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        internal int Size;
        internal IntPtr Reserved, Desktop, Title;
        internal int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        internal short ShowWindow, ReservedSize;
        internal IntPtr ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        internal IntPtr Handle, Thread;
        internal int Id, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref JobLimits limits, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int type,
        out JobAccounting information, int length, IntPtr returnLength);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes,
        IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment, string directory,
        ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(IntPtr process, SafeFileHandle job, out bool result);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
