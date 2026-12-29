using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

internal sealed class DnsNetworkSwitch
{
    private string Snapshot = DnsRecovery.State;
    private static readonly string LegacySnapshot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlowsealPortable", "dns-override.txt");
    private const ulong NameServerFlag = 0x0002;
    private const ulong DohFlag = 0x1000;
    private const ulong ExplicitDoh = 0x0002;
    private const uint DohProperty = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DnsSettings
    {
        internal uint Version;
        internal ulong Flags;
        internal string Domain;
        internal string NameServer;
        internal string SearchList;
        internal uint RegistrationEnabled;
        internal uint RegisterAdapterName;
        internal uint EnableLlmnr;
        internal uint QueryAdapterName;
        internal string ProfileNameServer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsSettings3
    {
        internal uint Version;
        internal ulong Flags;
        internal IntPtr Domain;
        internal IntPtr NameServer;
        internal IntPtr SearchList;
        internal uint RegistrationEnabled;
        internal uint RegisterAdapterName;
        internal uint EnableLlmnr;
        internal uint QueryAdapterName;
        internal IntPtr ProfileNameServer;
        internal uint DisableUnconstrainedQueries;
        internal IntPtr SupplementalSearchList;
        internal uint ServerPropertyCount;
        internal IntPtr ServerProperties;
        internal uint ProfileServerPropertyCount;
        internal IntPtr ProfileServerProperties;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServerProperty
    {
        internal uint Version;
        internal uint ServerIndex;
        internal uint Type;
        internal IntPtr Settings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeDohSettings
    {
        internal IntPtr Template;
        internal ulong Flags;
    }

    private sealed class DohSettings
    {
        internal readonly uint ServerIndex;
        internal readonly ulong Flags;
        internal readonly string Template;

        internal DohSettings(uint index, ulong flags, string template)
        {
            ServerIndex = index;
            Flags = flags;
            Template = string.IsNullOrEmpty(template) ? null : template;
        }

        internal string Serialize()
        {
            return ServerIndex.ToString(CultureInfo.InvariantCulture) + "\t" +
                Flags.ToString(CultureInfo.InvariantCulture) + "\t" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes(Template ?? ""));
        }

        internal static DohSettings Parse(string line)
        {
            string[] fields = line.Split('\t');
            uint index;
            ulong flags;
            if (fields.Length != 3 || !uint.TryParse(fields[0], out index) || !ulong.TryParse(fields[1], out flags))
                throw new InvalidDataException("Сохранённые параметры DoH повреждены.");
            try
            {
                return new DohSettings(index, flags, fields[2].Length == 0 ? null :
                    Encoding.UTF8.GetString(Convert.FromBase64String(fields[2])));
            }
            catch (FormatException error)
            {
                throw new InvalidDataException("Сохранённый адрес DoH повреждён.", error);
            }
        }
    }

    private sealed class Configuration
    {
        internal readonly string Servers;
        internal readonly DohSettings[] Doh;

        internal Configuration(string servers, params DohSettings[] doh)
        {
            Servers = servers;
            Doh = doh.OrderBy(setting => setting.ServerIndex).ToArray();
            int count = servers.Length == 0 ? 0 : servers.Split(',').Length;
            if (Doh.Any(setting => setting.ServerIndex >= count) ||
                Doh.Select(setting => setting.ServerIndex).Distinct().Count() != Doh.Length)
                throw new InvalidDataException("Не удалось сопоставить параметры DoH с адресами DNS адаптера.");
        }

        internal bool Matches(Configuration other)
        {
            return Servers == other.Servers && Doh.Select(setting => setting.Serialize())
                .SequenceEqual(other.Doh.Select(setting => setting.Serialize()));
        }
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int GetBestInterface(uint destination, out uint index);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SetInterfaceDnsSettings(Guid adapter, ref DnsSettings settings);

    [DllImport("iphlpapi.dll", EntryPoint = "SetInterfaceDnsSettings", ExactSpelling = true)]
    private static extern int SetInterfaceDnsSettings3(Guid adapter, ref DnsSettings3 settings);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int GetInterfaceDnsSettings(Guid adapter, ref DnsSettings3 settings);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern void FreeInterfaceDnsSettings(ref DnsSettings3 settings);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern bool DnsFlushResolverCache();

    private readonly Guid adapter;
    private readonly Configuration previous;
    private readonly Configuration applied;
    private readonly bool usesDoh;
    private readonly bool restoring;
    private readonly string session;
    private readonly string upstream;
    internal bool Local { get { return !usesDoh && session != null; } }
    internal bool Plain { get { return !usesDoh && !Local; } }

    // Only read machine state here. The recovery process must never consume
    // user-writable legacy snapshots or data from the portable directory.
    internal static void RestoreOrphan(string key)
    {
        DnsNetworkSwitch change;
        try { change = Read(DnsRecovery.State); }
        catch (FileNotFoundException) { return; }
        if (change.session == key) change.RestoreCore(!change.Confirmed);
    }

#if !RECOVERY
    private static LocalDoh relay;
    private static FileStream lease;
    private static string activeKey;

    internal bool OwnedBySession { get { return lease != null && activeKey == session; } }

    internal static bool RequiresShutdown()
    {
        string key = activeKey;
        return key != null && (!File.Exists(System.Windows.Forms.Application.ExecutablePath) ||
            !Directory.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "flowseal")) ||
            !DnsRecovery.Responsive(key));
    }

    internal static void EndSession()
    {
        if (lease == null) return;
        try { RestoreOrphan(activeKey); }
        catch (Exception) { /* release the lock so the independent helper can retry */ }
        finally { Release(); }
    }

    private static void Release()
    {
        if (relay != null) relay.Dispose();
        relay = null;
        if (activeKey != null) DnsRecovery.NotifyRelease(activeKey);
        if (lease != null) lease.Dispose();
        lease = null;
        string finished = activeKey;
        activeKey = null;
        if (finished != null) DnsRecovery.Finish(finished);
    }
#endif
    internal readonly string Name;
    internal readonly string Provider;
    internal readonly bool Confirmed;

    private DnsNetworkSwitch(Guid adapter, Configuration previous, RobloxDnsAlternative.Resolver resolver,
        bool usesDoh, string phase, string session = null)
    {
        this.adapter = adapter;
        this.previous = previous;
        this.usesDoh = usesDoh;
        this.session = session;
        upstream = resolver.Address;
        Provider = resolver.Name;
        applied = usesDoh
            ? new Configuration(resolver.Address, new DohSettings(0, ExplicitDoh, resolver.DohUrl))
            : new Configuration(Local ? "127.0.0.1" : resolver.Address);
        Name = resolver.Name + (Local ? " · локальный DoH" : usesDoh ? " DoH" : " DNS без DoH") + " (" + resolver.Address + ")";
        Confirmed = phase == "confirmed";
        restoring = phase == "restoring";
    }

    internal static DnsNetworkSwitch Load()
    {
        if (File.Exists(DnsRecovery.State)) return Read(DnsRecovery.State);
        return File.Exists(LegacySnapshot) ? Read(LegacySnapshot) : null;
    }

    private static DnsNetworkSwitch Read(string path)
    {
        string[] lines = File.ReadAllLines(path);
        Guid adapter;
        bool current = path == DnsRecovery.State;
        bool usesDoh = lines.Length >= 5 && lines[4] == (current ? "doh-v2" : "doh-v1");
        bool local = lines.Length == 6 && lines[4] == "local-v1";
        Guid sessionId;
        if ((current && !usesDoh && !local) || (!usesDoh && !local && lines.Length != 4) ||
            ((local || current) && (lines.Length < 6 || !Guid.TryParseExact(lines[5], "N", out sessionId))) ||
            !Guid.TryParse(lines[0], out adapter) ||
            (lines[3] != "pending" && lines[3] != "confirmed" && !(usesDoh && lines[3] == "restoring")))
            throw new InvalidDataException("Сохранённые настройки DNS повреждены.");
        var resolver = RobloxDnsAlternative.Resolvers.FirstOrDefault(entry => entry.Address == lines[2]);
        if (resolver == null)
            throw new InvalidDataException("Не удалось определить сохранённый DNS.");
        var previous = new Configuration(Normalize(lines[1]), lines.Skip(current || local ? 6 : 5).Select(DohSettings.Parse).ToArray());
        return new DnsNetworkSwitch(adapter, previous, resolver, usesDoh, lines[3], current || local ? lines[5] : null) { Snapshot = path };
    }

    internal static bool CanSetDns
    {
        get { return Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 19041; }
    }

    internal static bool LegacyWindows
    {
        get
        {
            Version version = Environment.OSVersion.Version;
            return version.Major == 10 && version.Build >= 19041 && version.Build < 19645;
        }
    }

#if !RECOVERY
    private static NetworkInterface ActiveAdapter(string address)
    {
        uint index;
        Check(GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse(address).GetAddressBytes(), 0), out index));
        return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(candidate =>
        {
            if (!candidate.Supports(NetworkInterfaceComponent.IPv4)) return false;
            IPv4InterfaceProperties ipv4 = candidate.GetIPProperties().GetIPv4Properties();
            return ipv4 != null && ipv4.Index == index && candidate.OperationalStatus == OperationalStatus.Up;
        });
    }

    internal static string DescribeAdapter(DnsNetworkSwitch change)
    {
        try
        {
            NetworkInterface nic = ActiveAdapter(change == null ? "1.1.1.1" : change.upstream);
            if (nic == null) return "Активный адаптер IPv4 не найден.";
            var servers = nic.GetIPProperties().DnsAddresses.Select(ip => ip.ToString()).ToArray();
            string local = relay == null ? "выключен" : relay.Used ? "получает запросы" : "ожидает запросов";
            return "Адаптер · " + nic.Name + "\nDNS Windows · " +
                (servers.Length == 0 ? "нет данных" : string.Join(", ", servers)) +
                "\nЛокальный DoH · " + local;
        }
        catch (Exception) { return "Не удалось прочитать параметры адаптера."; }
    }

    internal static DnsNetworkSwitch Apply(RobloxDnsAlternative.Resolver resolver)
    {
        NetworkInterface nic = ActiveAdapter(resolver.Address);
        Guid id;
        if (nic == null || !Guid.TryParse(nic.Id, out id))
            throw new InvalidOperationException("Не удалось определить активный сетевой адаптер.");

        if (!CanSetDns)
            throw new InvalidOperationException("Смена DNS требует Windows 10 сборки 19041 или новее.");
        bool encrypted = !LegacyWindows;
        var change = new DnsNetworkSwitch(id, encrypted ? ReadDohConfiguration(id) :
            new Configuration(ReadConfiguredDns(id)), resolver, encrypted, "pending", Guid.NewGuid().ToString("N"));
        if (!encrypted && change.previous.Servers.Split(',').Contains("127.0.0.1"))
            throw new InvalidOperationException("Адаптер уже использует локальный DNS.");
        if (lease != null) throw new InvalidOperationException("Сначала восстановите прежний DNS.");
        DnsRecovery.Prepare();
        lease = DnsRecovery.Acquire();
        activeKey = change.session;
        bool saved = false;
        bool settingAttempted = false;
        try
        {
            if (File.Exists(LegacySnapshot)) throw new InvalidOperationException("Сначала верните DNS предыдущей версии.");
            change.WriteSnapshot("pending", create: true);
            saved = true;
            DnsRecovery.Arm(activeKey);
            if (!change.ReadCurrent().Matches(change.previous))
                throw new InvalidOperationException("Настройки DNS изменились во время проверки.");
            if (!encrypted)
            {
                try { relay = new LocalDoh(resolver); }
                catch (SocketException ex) { throw new InvalidOperationException("Локальный порт DNS 53 недоступен. Проверьте другие DNS-приложения.", ex); }
            }
            if (!change.ReadCurrent().Matches(change.previous))
                throw new InvalidOperationException("DNS изменён во время подготовки. Повторите проверку.");
            if (RequiresShutdown()) throw new InvalidOperationException("Защита DNS недоступна. Настройки не изменены.");
            settingAttempted = true;
            if (encrypted) SetDohConfiguration(id, change.applied);
            else SetStatic(id, change.applied.Servers);
            // Adapter settings and the Windows resolver need not update together.
            for (int attempt = 0; attempt < 8; attempt++)
            {
                Configuration current = change.ReadCurrent();
                if (current.Matches(change.applied) || !current.Matches(change.previous)) break;
                System.Threading.Thread.Sleep(125);
            }
            change.VerifyApplied();
            return change;
        }
        catch (Exception error)
        {
            bool unchanged;
            try
            {
                if (settingAttempted)
                    unchanged = change.RestoreCore(true);
                else
                {
                    if (saved) File.Delete(change.Snapshot);
                    unchanged = change.ReadCurrent().Matches(change.previous);
                }
            }
            finally
            {
                // Release waits for the worker only after unlocking.
                Release();
            }
            if (!unchanged)
                throw new InvalidOperationException(
                    "Прежние настройки DNS не подтверждены. Проверьте подключение.", error);
            if (error is InvalidOperationException || error is Win32Exception ||
                error is IOException || error is UnauthorizedAccessException ||
                error is TimeoutException)
                throw new SafeDnsFailure(error);
            throw;
        }
    }

    internal bool Restore(bool allowIncompleteApply = false)
    {
        if (lease != null && activeKey == session)
        {
            bool result = RestoreCore(allowIncompleteApply || !Confirmed);
            Release();
            return result;
        }
        DnsRecovery.Prepare();
        using (DnsRecovery.Acquire())
        {
            if (!File.Exists(Snapshot)) return true;
            var fresh = Read(Snapshot);
            if (fresh.session != session || fresh.adapter != adapter)
                throw new InvalidOperationException("Состояние DNS изменилось. Обновите данные.");
            return fresh.RestoreCore(allowIncompleteApply || !fresh.Confirmed);
        }
    }
#endif

    private bool RestoreCore(bool allowIncompleteApply)
    {
        Configuration current = ReadCurrent();
        if (current.Matches(previous))
        {
            DnsFlushResolverCache();
            File.Delete(Snapshot);
            return true;
        }
        var cleared = new Configuration(applied.Servers);
        bool incompleteRollback = restoring &&
            (current.Matches(cleared) || current.Matches(new Configuration(previous.Servers)));
        if (!current.Matches(applied) && !incompleteRollback && !(allowIncompleteApply && current.Matches(cleared)))
        {
            File.Delete(Snapshot);
            return false;
        }
        if (usesDoh)
            WriteSnapshot("restoring");
        if (previous.Servers.Length == 0)
        {
            if (usesDoh && !current.Matches(cleared))
                SetDohConfiguration(adapter, cleared);
            ResetAutomatic(adapter);
        }
        else if (usesDoh)
            SetDohConfiguration(adapter, previous);
        else
            SetStatic(adapter, previous.Servers);
        DnsFlushResolverCache();
        if (!ReadCurrent().Matches(previous))
            throw new InvalidOperationException("Windows не подтвердила возврат прежнего DNS.");
        File.Delete(Snapshot);
        return true;
    }

    internal void Confirm()
    {
        VerifyApplied();
#if !RECOVERY
        if (RequiresShutdown()) throw new InvalidOperationException("Защита DNS недоступна. Возвращаем настройки.");
        if (Local && (relay == null || !relay.Used))
            throw new InvalidOperationException("Не удалось подтвердить работу локального DoH.");
        WriteSnapshot("confirmed");
#endif
    }

#if !RECOVERY
    internal bool RelayReady { get { return !Local || (relay != null && relay.Used); } }

    internal void PrepareVerification()
    {
        VerifyApplied();
        if (RequiresShutdown()) throw new InvalidOperationException("Защита DNS недоступна. Возвращаем настройки.");
        if (!DnsFlushResolverCache())
            throw new InvalidOperationException("Windows не удалось очистить кеш DNS перед проверкой.");
    }
#endif

    internal bool CurrentAdapter()
    {
        if (!Confirmed || !ReadCurrent().Matches(applied)) return false;
        uint index;
        Check(GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse(upstream).GetAddressBytes(), 0), out index));
        return NetworkInterface.GetAllNetworkInterfaces().Any(nic =>
            string.Equals(nic.Id, adapter.ToString("B"), StringComparison.OrdinalIgnoreCase) &&
            nic.OperationalStatus == OperationalStatus.Up && nic.Supports(NetworkInterfaceComponent.IPv4) &&
            nic.GetIPProperties().GetIPv4Properties().Index == index);
    }

    internal void VerifyApplied()
    {
        if (!ReadCurrent().Matches(applied))
            throw new InvalidOperationException("Windows не подтвердила выбранные параметры DNS адаптера.");
    }

    private Configuration ReadCurrent()
    {
        return usesDoh ? ReadDohConfiguration(adapter) : new Configuration(ReadConfiguredDns(adapter));
    }

    private void WriteSnapshot(string phase, bool create = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Snapshot));
        string temp = Snapshot + "." + Guid.NewGuid().ToString("N");
        try
        {
            IEnumerable<string> lines = new[] { adapter.ToString("D"), previous.Servers, upstream, phase };
            if (Local) lines = lines.Concat(new[] { "local-v1", session });
            if (usesDoh)
                lines = lines.Concat(session == null ? new[] { "doh-v1" } : new[] { "doh-v2", session })
                    .Concat(previous.Doh.Select(setting => setting.Serialize()));
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file))
            {
                foreach (string line in lines) writer.WriteLine(line);
                writer.Flush();
                file.Flush(true);
            }
            if (create)
                File.Move(temp, Snapshot);
            else
                File.Replace(temp, Snapshot, null);
        }
        finally { File.Delete(temp); }
    }

    private static string ReadConfiguredDns(Guid id)
    {
        const string adapters = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\";
        using (RegistryKey key = Registry.LocalMachine.OpenSubKey(adapters + id.ToString("B")))
        {
            if (key == null)
                throw new InvalidOperationException("Сетевой адаптер с сохранёнными настройками недоступен.");
            return Normalize(key.GetValue("NameServer", "") as string);
        }
    }

    private static Configuration ReadDohConfiguration(Guid id)
    {
        string servers = ReadConfiguredDns(id);
        var settings = new DnsSettings3 { Version = 3 };
        int status = GetInterfaceDnsSettings(id, ref settings);
        if (status == 50 || status == 87)
            throw new InvalidOperationException("Windows не поддерживает настройку DoH для этого адаптера.",
                new Win32Exception(status));
        Check(status);
        try
        {
            if (settings.ServerPropertyCount == 0)
                return new Configuration(servers);
            if (settings.ServerProperties == IntPtr.Zero ||
                Normalize(Marshal.PtrToStringUni(settings.NameServer)) != servers ||
                settings.ServerPropertyCount > servers.Split(',').Length)
                throw new InvalidOperationException("Не удалось сохранить действующие параметры шифрования DNS.");
            var properties = new DohSettings[settings.ServerPropertyCount];
            int size = Marshal.SizeOf(typeof(ServerProperty));
            for (int index = 0; index < properties.Length; index++)
            {
                var property = (ServerProperty)Marshal.PtrToStructure(
                    IntPtr.Add(settings.ServerProperties, index * size), typeof(ServerProperty));
                if (property.Version != 1 || property.Type != DohProperty || property.Settings == IntPtr.Zero)
                    throw new InvalidOperationException("Адаптер использует параметры DNS, которые лаунчер не может восстановить.");
                var doh = (NativeDohSettings)Marshal.PtrToStructure(property.Settings, typeof(NativeDohSettings));
                properties[index] = new DohSettings(property.ServerIndex, doh.Flags, Marshal.PtrToStringUni(doh.Template));
            }
            return new Configuration(servers, properties);
        }
        finally { FreeInterfaceDnsSettings(ref settings); }
    }

    private static void SetDohConfiguration(Guid id, Configuration configuration)
    {
        var buffers = new List<IntPtr>();
        try
        {
            var settings = new DnsSettings3
            {
                Version = 3,
                Flags = NameServerFlag | DohFlag,
                NameServer = Marshal.StringToHGlobalUni(configuration.Servers),
                ServerPropertyCount = (uint)configuration.Doh.Length
            };
            buffers.Add(settings.NameServer);
            if (configuration.Doh.Length != 0)
            {
                int size = Marshal.SizeOf(typeof(ServerProperty));
                settings.ServerProperties = Marshal.AllocHGlobal(size * configuration.Doh.Length);
                buffers.Add(settings.ServerProperties);
                for (int index = 0; index < configuration.Doh.Length; index++)
                {
                    DohSettings entry = configuration.Doh[index];
                    var doh = new NativeDohSettings { Flags = entry.Flags };
                    if (entry.Template != null)
                    {
                        doh.Template = Marshal.StringToHGlobalUni(entry.Template);
                        buffers.Add(doh.Template);
                    }
                    IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeDohSettings)));
                    buffers.Add(pointer);
                    Marshal.StructureToPtr(doh, pointer, false);
                    var property = new ServerProperty
                    {
                        Version = 1,
                        Type = DohProperty,
                        ServerIndex = entry.ServerIndex,
                        Settings = pointer
                    };
                    Marshal.StructureToPtr(property, IntPtr.Add(settings.ServerProperties, index * size), false);
                }
            }
            Check(SetInterfaceDnsSettings3(id, ref settings));
        }
        finally
        {
            foreach (IntPtr pointer in buffers)
                Marshal.FreeHGlobal(pointer);
        }
    }

    private static string Normalize(string servers)
    {
        return string.Join(",", (servers ?? "").Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(server =>
            {
                IPAddress address;
                if (!IPAddress.TryParse(server, out address) || address.AddressFamily != AddressFamily.InterNetwork)
                    throw new InvalidDataException("Не удалось прочитать прежние адреса DNS IPv4.");
                return address.ToString();
            }));
    }

    private static void SetStatic(Guid id, string addresses)
    {
        var settings = new DnsSettings { Version = 1, Flags = NameServerFlag, NameServer = addresses };
        Check(SetInterfaceDnsSettings(id, ref settings));
    }

    private static void ResetAutomatic(Guid id)
    {
        NetworkInterface nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(candidate =>
        {
            Guid candidateId;
            return Guid.TryParse(candidate.Id, out candidateId) && candidateId == id;
        });
        IPv4InterfaceProperties ipv4 = nic == null ? null : nic.GetIPProperties().GetIPv4Properties();
        if (ipv4 == null)
            throw new InvalidOperationException("Не удалось найти адаптер для возврата автоматического DNS.");
        using (var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"),
            "interface ipv4 set dnsservers name=" + ipv4.Index + " source=dhcp")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        }))
        {
            if (!process.WaitForExit(10000))
            {
                process.Kill();
                throw new TimeoutException("Windows не успела вернуть автоматический DNS.");
            }
            Check(process.ExitCode);
        }
    }

    private static void Check(int status)
    {
        if (status != 0)
            throw new Win32Exception(status);
    }
}
