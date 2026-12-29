using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

internal sealed class RobloxCdnDns
{
    private const ushort A = 1, CName = 5, Soa = 6, Aaaa = 28;
    private const int NoRecords = 9501, NameError = 9003, ServerFailure = 9002, Timeout = 1460;
    private const uint DnsOnly = 0x1840;  // No hosts file, no multicast, fully qualified name.
    private const uint SectionMask = 3, Answer = 1, Authority = 2;
    private const int FreeRecordList = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsRecord
    {
        internal IntPtr Next;
        internal IntPtr Name;
        internal ushort Type;
        internal ushort DataLength;
        internal uint Flags;
        internal uint Ttl;
        internal uint Reserved;
        internal IntPtr AliasTarget;  // First field of the data union for CNAME records.
    }

    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DnsQuery_W(string name, ushort type, uint options, IntPtr extra,
        out IntPtr records, IntPtr reserved);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern void DnsFree(IntPtr records, int freeType);

    internal readonly bool NoAddress;
    internal readonly string Details;

    private RobloxCdnDns(int ipv4, int ipv6)
    {
        NoAddress = IsNegative(ipv4) && IsNegative(ipv6);
        Details = (NoAddress ? "DNS CDN не вернул адрес" : "ответ DNS Windows") +
            " (A: " + Describe(ipv4) + ", AAAA: " + Describe(ipv6) + ")";
    }

    internal static async Task<RobloxCdnDns> InspectAsync(string host, CancellationToken token)
    {
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            deadline.CancelAfter(2500);
            Task<int> ipv4 = ResolveAsync(host, A, deadline.Token);
            Task<int> ipv6 = ResolveAsync(host, Aaaa, deadline.Token);
            await Task.WhenAll(ipv4, ipv6);
            token.ThrowIfCancellationRequested();
            return new RobloxCdnDns(ipv4.Result, ipv6.Result);
        }
    }

    private static async Task<int> ResolveAsync(string host, ushort type, CancellationToken token)
    {
        Task<int> query = Task.Run(() => Query(host, type, token));
        Task deadline = Task.Delay(System.Threading.Timeout.Infinite, token);
        return await Task.WhenAny(query, deadline) == query ? await query : Timeout;
    }

    private static int Query(string host, ushort type, CancellationToken token)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!token.IsCancellationRequested && visited.Count < 8 && visited.Add(host))
        {
            IntPtr records;
            int status = DnsQuery_W(host, type, DnsOnly, IntPtr.Zero, out records, IntPtr.Zero);
            try
            {
                if (status != 0)
                    return status;

                string alias = null;
                bool negativeAuthority = false;
                for (IntPtr item = records; item != IntPtr.Zero;)
                {
                    var record = (DnsRecord)Marshal.PtrToStructure(item, typeof(DnsRecord));
                    item = record.Next;
                    uint section = record.Flags & SectionMask;
                    if (section == Answer && record.Type == type)
                        return 0;
                    if (section == Answer && record.Type == CName &&
                        string.Equals(Normalize(record.Name), host, StringComparison.OrdinalIgnoreCase))
                        alias = Normalize(record.AliasTarget);
                    if (section == Authority && record.Type == Soa)
                        negativeAuthority = true;
                }
                if (alias == null)
                    return negativeAuthority ? NoRecords : -1;
                host = alias;
            }
            finally
            {
                if (records != IntPtr.Zero)
                    DnsFree(records, FreeRecordList);
            }
        }
        return token.IsCancellationRequested ? Timeout : -1;
    }

    private static string Normalize(IntPtr name)
    {
        string value = Marshal.PtrToStringUni(name);
        return string.IsNullOrEmpty(value) ? null : value.TrimEnd('.');
    }

    private static bool IsNegative(int status)
    {
        return status == NoRecords || status == NameError;
    }

    private static string Describe(int status)
    {
        switch (status)
        {
            case 0: return "адрес есть";
            case NoRecords: return "нет записи";
            case NameError: return "NXDOMAIN";
            case ServerFailure: return "SERVFAIL";
            case Timeout: return "тайм-аут";
            case -1: return "ответ не подтверждён";
            default: return "ошибка " + status;
        }
    }
}
