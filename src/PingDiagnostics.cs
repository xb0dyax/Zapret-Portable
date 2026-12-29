using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

internal static class PingDiagnostics
{
    private const int Attempts = 4;
    private const int Timeout = 900;

    // Only during full selection, after HTTPS succeeded on both services.
    internal static async Task<long?> ServicePingAsync(CancellationToken token)
    {
        var hosts = NetworkDiagnostics.SelectedProbes(Reachable.None)
            .Where(p => (p.Check & Reachable.Services) != 0).Select(p => new Uri(p.Url).Host);
        var samples = await Task.WhenAll(hosts.Select(host => ServiceAsync(host, token)));
        if (samples.Length != 2 || samples.Any(s => !s.HasValue)) return null;
        return (samples[0].Value + samples[1].Value) / 2;
    }

    private static async Task<long?> ServiceAsync(string host, CancellationToken token)
    {
        try
        {
            IPAddress address = (await Dns.GetHostAddressesAsync(host)).FirstOrDefault(ip =>
                ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip));
            if (address == null) return null;
            var samples = new List<long>();
            using (var ping = new Ping())
                for (int i = 0; i < 3; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var reply = await ping.SendPingAsync(address, 650);
                    if (reply.Status == IPStatus.Success) samples.Add(reply.RoundtripTime);
                    if (i == 1 && samples.Count == 0) break;
                }
            samples.Sort();
            return samples.Count < 2 ? (long?)null : (samples[1] + samples[(samples.Count-1)/2]) / 2;
        }
        catch (PingException) { return null; }
        catch (SocketException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    internal static async Task<string> InspectAsync(CancellationToken token)
    {
        IPAddress[] gateways;
        try
        {
            gateways = NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
                .SelectMany(adapter => adapter.GetIPProperties().GatewayAddresses)
                .Select(gateway => gateway.Address)
                .Where(address => address.AddressFamily == AddressFamily.InterNetwork &&
                    !address.Equals(IPAddress.Any) && !IPAddress.IsLoopback(address))
                .Distinct().ToArray();
        }
        catch (NetworkInformationException)
        {
            gateways = new IPAddress[0];
        }

        var addresses = gateways.Take(3).Concat(
            new[] { "1.1.1.1", "1.0.0.1", "8.8.8.8", "8.8.4.4" }.Select(IPAddress.Parse))
            .Distinct().ToArray();
        string[] results = await Task.WhenAll(addresses.Select(address => MeasureAsync(address,
            gateways.Contains(address) ? "Шлюз" : "Внешний адрес", token)));
        return "ICMP · 4 запроса на адрес\n" +
            (gateways.Length == 0 ? "Не удалось определить IPv4-шлюз.\n" : "") +
            string.Join("\n", results) +
            "\n\nУказаны ответы ICMP. Маршрутизатор или внешний узел может ограничивать ICMP. " +
            "Эти замеры не показывают задержку или потери в матче.";
    }

    private static async Task<string> MeasureAsync(IPAddress address, string name, CancellationToken token)
    {
        var delays = new List<long>();
        var attempts = new List<string>();
        using (var ping = new Ping())
        {
            for (int i = 0; i < Attempts; i++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    PingReply reply = await ping.SendPingAsync(address, Timeout);
                    if (reply.Status == IPStatus.Success)
                    {
                        delays.Add(reply.RoundtripTime);
                        attempts.Add(reply.RoundtripTime + " мс");
                    }
                    else
                        attempts.Add(reply.Status == IPStatus.TimedOut ? "тайм-аут" : reply.Status.ToString());
                }
                catch (PingException)
                {
                    attempts.Add("ошибка ICMP");
                }
                if (i + 1 < Attempts)
                    await Task.Delay(150, token);
            }
        }

        token.ThrowIfCancellationRequested();
        return name + " " + address + " · ответов " + delays.Count + "/" + Attempts +
            " · без ответа " + (100 * (Attempts - delays.Count) / Attempts) + "% ICMP" +
            (delays.Count == 0 ? "" : " · мин./сред./макс. " + delays.Min() + "/" +
                delays.Average().ToString("0.#") + "/" + delays.Max() + " мс") +
            "\n  " + string.Join(" / ", attempts);
    }
}
