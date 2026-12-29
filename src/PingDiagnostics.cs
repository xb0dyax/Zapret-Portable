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

    internal sealed class Sample
    {
        internal readonly int Sent, Received;
        internal readonly long? Median, Jitter;
        private readonly long[] ordered;
        internal static Sample Merge(Sample a, Sample b)
        {
            if (a == null || b == null) return b ?? a;
            return new Sample(a.Sent + b.Sent, a.ordered.Concat(b.ordered));
        }
        internal Sample(int sent, IEnumerable<long> replies)
        {
            ordered = replies.ToArray();
            var times = ordered.ToArray();
            Sent = sent;
            Received = times.Length;
            if (Received < 2) return;
            Jitter = (long)Math.Round(times.Skip(1).Select((v,i) => Math.Abs(v-times[i])).Average());
            Array.Sort(times);
            Median = (times[(Received-1)/2] + times[Received/2])/2;
        }
        internal string Describe()
        {
            return "ответов " + Received + "/" + Sent + (Sent == 0 ? "" : " · без ответа " +
                (100 * (Sent-Received)/Sent) + "%") + (Median.HasValue ? " · медиана " + Median +
                " мс · джиттер " + Jitter + " мс" : " · мало данных");
        }
    }

    // Only during full selection, after HTTPS succeeded on both services.
    internal static async Task<long?> ServicePingAsync(CancellationToken token, NetworkReport report)
    {
        var hosts = NetworkDiagnostics.SelectedProbes(Reachable.None)
            .Where(p => (p.Check & Reachable.Services) != 0).ToArray();
        var samples = await Task.WhenAll(hosts.Select(host => ServiceAsync(new Uri(host.Url).Host, token)));
        for (int i = 0; i < samples.Length; i++)
        {
            if (hosts[i].Check == Reachable.Discord) report.DiscordPing = samples[i];
            if (hosts[i].Check == Reachable.YouTube) report.YouTubePing = samples[i];
        }
        if (samples.Length != 2 || samples.Any(s => s == null || !s.Median.HasValue)) return null;
        return (samples[0].Median.Value + samples[1].Median.Value) / 2;
    }

    private static async Task<Sample> ServiceAsync(string host, CancellationToken token)
    {
        try
        {
            IPAddress address = (await Dns.GetHostAddressesAsync(host)).FirstOrDefault(ip =>
                ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip));
            if (address == null) return null;
            var samples = new List<long>();
            int sent = 0;
            using (var ping = new Ping())
                for (int i = 0; i < Attempts; i++)
                {
                    token.ThrowIfCancellationRequested();
                    sent++;
                    var reply = await ping.SendPingAsync(address, 650);
                    if (reply.Status == IPStatus.Success) samples.Add(reply.RoundtripTime);
                    if (i == 1 && samples.Count == 0) break;
                }
            return new Sample(sent, samples);
        }
        catch (PingException) { return null; }
        catch (SocketException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    // Only numeric samples from external addresses. Never include a gateway or a host name.
    internal sealed class Summary
    {
        private readonly List<long> samples = new List<long>();
        private int attempts;
        private readonly List<long> jitter = new List<long>();

        internal void Add(IEnumerable<long> delays)
        {
            lock (samples)
            {
                attempts += Attempts;
                var sample = new Sample(Attempts, delays);
                if (sample.Jitter.HasValue) jitter.Add(sample.Jitter.Value);
                samples.AddRange(delays);
            }
        }

        internal void SaveTo(Usage usage)
        {
            usage.Ping(attempts, samples.Count, samples.Count == 0 ? 0 : (long)Math.Round(samples.Average()),
                jitter.Count == 0 ? -1 : (long)Math.Round(jitter.Average()));
        }

        internal string Describe()
        {
            if (attempts == 0) return null;
            return "ICMP внешних узлов · ответов " + samples.Count + "/" + attempts +
                " · без ответа " + (100*(attempts-samples.Count)/attempts) + "%" +
                (jitter.Count == 0 ? "" : " · джиттер " + Math.Round(jitter.Average()) + " мс") +
                (samples.Count == 0 ? "" : " · мин/сред/макс " + samples.Min() + "/" +
                    (long)Math.Round(samples.Average()) + "/" + samples.Max() + " мс");
        }
    }

    internal static async Task<string> InspectAsync(CancellationToken token, Summary summary)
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
            gateways.Contains(address) ? "Шлюз" : "Внешний адрес", token, gateways.Contains(address) ? null : summary)));
        return "ICMP · 4 запроса на адрес\n" +
            (gateways.Length == 0 ? "Не удалось определить IPv4-шлюз.\n" : "") +
            string.Join("\n", results) +
            "\n\nУказаны ответы ICMP. Маршрутизатор или внешний узел может ограничивать ICMP. " +
            "Эти замеры не показывают задержку или потери в матче.";
    }

    private static async Task<string> MeasureAsync(IPAddress address, string name, CancellationToken token, Summary summary)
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
        if (summary != null) summary.Add(delays);
        return name + " " + address + " · " + new Sample(Attempts, delays).Describe() +
            (delays.Count == 0 ? "" : " · мин./сред./макс. " + delays.Min() + "/" +
                delays.Average().ToString("0.#") + "/" + delays.Max() + " мс") +
            "\n  " + string.Join(" / ", attempts);
    }
}
