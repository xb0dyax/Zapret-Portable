using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using System.Security.Cryptography;
using System.Text;
[assembly: System.Reflection.AssemblyVersion(ProductRelease.Version + ".0")]
[assembly: System.Reflection.AssemblyFileVersion(ProductRelease.Version + ".0")]
[assembly: System.Reflection.AssemblyProduct("Zapret Portable")]
[assembly: System.Reflection.AssemblyTitle(ProductRelease.Title)]
[assembly: System.Reflection.AssemblyCompany("x_b0dya_x")]

internal static class ProductRelease
{
    internal const string Version = "1.0.0";
    internal const string Title = "Zapret Portable — by x_b0dya_x";
}

internal static class Preferences
{
    static readonly string Folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FlowsealPortable");
    internal static string Read(string key, string fallback = "")
    {
        try { return File.ReadAllText(Path.Combine(Folder, key + ".txt")); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return fallback;
    }
    internal static bool Save(string key, string value)
    {
        try {
            if (!Directory.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "flowseal"))) return false;
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, key + ".txt"), value);
            return true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }
    // Only fixed application messages go here. Never include a path, IP, error body or profile name.
    internal static void Record(string message)
    {
        string row = DateTime.Now.ToString("dd.MM HH:mm:ss") + "   " + message;
        Save("events", string.Join("\r\n", new[] { row }.Concat(Read("events")
            .Split(new[] {'\r','\n'}, StringSplitOptions.RemoveEmptyEntries).Take(99))));
    }
}

internal sealed class Session : IDisposable
{
    const string Replace = @"Local\FlowsealPortable-Replace-1";
    static string ShowName {
        get {
            using (var hash = SHA256.Create())
                return @"Local\FlowsealPortable-Show-" + BitConverter.ToString(hash.ComputeHash(
                    Encoding.UTF8.GetBytes(Application.ExecutablePath.ToUpperInvariant())));
        }
    }
    readonly EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
    readonly EventWaitHandle replace = new EventWaitHandle(false, EventResetMode.AutoReset, Replace);
    readonly RegisteredWaitHandle showWait, replaceWait;
    internal Session(MainWindow window)
    {
        var handle = window.Handle;
        showWait = Listen(show, window, false);
        replaceWait = Listen(replace, window, true);
    }
    static RegisteredWaitHandle Listen(EventWaitHandle signal, MainWindow window, bool shutdown)
    {
        return ThreadPool.RegisterWaitForSingleObject(signal, delegate {
            try { window.BeginInvoke(new Action(() => window.OnInstanceRequest(shutdown))); }
            catch (InvalidOperationException) { }
        }, null, Timeout.Infinite, false);
    }
    internal static bool Acquire(Mutex owner)
    {
        try {
            for (int retry = 0; retry < 30; retry++) {
                EventWaitHandle signal;
                if (EventWaitHandle.TryOpenExisting(ShowName, out signal)) {
                    using (signal) signal.Set();
                    return false;
                }
                if (EventWaitHandle.TryOpenExisting(Replace, out signal)) {
                    using (signal) signal.Set();
                    if (owner.WaitOne(30000)) return true;
                    break;
                }
                if (owner.WaitOne(100)) return true;
            }
        }
        catch (AbandonedMutexException) { return true; }
        MessageBox.Show("Предыдущая копия ещё работает. Закройте её через «Выход» в трее и попробуйте снова.", ProductRelease.Title);
        return false;
    }
    public void Dispose()
    {
        showWait.Unregister(null);
        replaceWait.Unregister(null);
        show.Dispose();
        replace.Dispose();
    }
}
