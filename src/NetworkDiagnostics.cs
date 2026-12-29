using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal enum RobloxImage
{
    None,
    Avatar,
    Cover
}

internal sealed class NetworkProbe
{
    internal readonly Reachable Check;
    internal readonly string Name;
    internal readonly string Url;
    internal bool IsPrimary { get { return Check != Reachable.None && Check != Reachable.Control; } }
    internal bool HostOnly { get { return contentType == null; } }
    private readonly string contentType;
    private readonly bool gatewayApi;
    private readonly RobloxImage robloxImage;

    internal NetworkProbe(Reachable check, string name, string url, string contentType,
        RobloxImage robloxImage = RobloxImage.None, bool gatewayApi = false)
    {
        Check = check;
        Name = name;
        Url = url;
        this.contentType = contentType;
        this.gatewayApi = gatewayApi;
        this.robloxImage = robloxImage;
    }

    internal async Task<ProbeReading> MeasureAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var request = (HttpWebRequest)WebRequest.Create(Url);
        request.Proxy = null;
        request.KeepAlive = false;
        request.AllowAutoRedirect = false;
        request.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
        request.UserAgent = "ZapretPortable/" + ProductRelease.Version;
        var time = Stopwatch.StartNew();
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (deadline.Token.Register(request.Abort))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(robloxImage == RobloxImage.None ? 4 : 9));
            try
            {
                using (var response = (HttpWebResponse)await request.GetResponseAsync())
                {
                    ProbeReading reading = ReadResponse(response, time.ElapsedMilliseconds);
                    if (reading.Passed && gatewayApi)
                    {
                        var buffer = new char[4097];
                        using (var reader = new StreamReader(response.GetResponseStream()))
                        {
                            int count = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
                            bool valid = count < buffer.Length && ValidGateway(new string(buffer, 0, count));
                            return new ProbeReading(valid, time.ElapsedMilliseconds, 200,
                                note: valid ? "HTTP 200 · адрес Gateway получен · " + time.ElapsedMilliseconds + " мс" :
                                    "HTTP 200 · адрес Gateway не подтверждён", inconclusive: !valid);
                        }
                    }
                    if (reading.Passed && contentType == "image/")
                        return await ReadImageAsync(response, time, deadline.Token);
                    return robloxImage != RobloxImage.None && reading.Passed
                        ? await MeasureRobloxImageAsync(response, deadline.Token, time, robloxImage)
                        : reading;
                }
            }
            catch (WebException exception)
            {
                using (var response = exception.Response as HttpWebResponse)
                {
                    if (response != null)
                        return ReadResponse(response, time.ElapsedMilliseconds);
                }
                token.ThrowIfCancellationRequested();
                return new ProbeReading(false, time.ElapsedMilliseconds, 0,
                    deadline.IsCancellationRequested ? WebExceptionStatus.Timeout : exception.Status);
            }
            catch (OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                return new ProbeReading(false, time.ElapsedMilliseconds, 0, WebExceptionStatus.Timeout);
            }
            catch (IOException)
            {
                token.ThrowIfCancellationRequested();
                return new ProbeReading(false, time.ElapsedMilliseconds, 0,
                    deadline.IsCancellationRequested ? WebExceptionStatus.Timeout : WebExceptionStatus.ReceiveFailure);
            }
        }
    }

    private static async Task<ProbeReading> ReadImageAsync(HttpWebResponse response, Stopwatch time, CancellationToken token)
    {
        byte[] signature = new byte[12];
        byte[] buffer = new byte[8192];
        int total = 0;
        Stream body = response.GetResponseStream();
        while (total <= RobloxDnsAlternative.ImageLimit)
        {
            int count = await body.ReadAsync(buffer, 0, buffer.Length, token);
            if (count == 0)
                break;
            if (total < signature.Length)
                Buffer.BlockCopy(buffer, 0, signature, total, Math.Min(count, signature.Length - total));
            total += count;
        }
        string problem = null;
        if (total > RobloxDnsAlternative.ImageLimit)
            problem = "HTTP 200 · изображение превысило лимит проверки";
        else if ((response.ContentLength >= 0 && response.ContentLength != total) ||
            !RobloxDnsAlternative.IsImage(signature, total))
            problem = "HTTP 200 · не получено полное изображение";
        return new ProbeReading(problem == null, time.ElapsedMilliseconds, (int)response.StatusCode, note: problem ?? ("изображение получено · " + total + " байт · " + time.ElapsedMilliseconds + " мс"));
    }

    private static async Task<ProbeReading> MeasureRobloxImageAsync(HttpWebResponse response,
        CancellationToken token, Stopwatch time, RobloxImage kind)
    {
        var buffer = new char[8193];
        using (var reader = new StreamReader(response.GetResponseStream()))
        {
            int count = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
            Uri url = count < buffer.Length ? ReadRobloxImageUrl(new string(buffer, 0, count), kind) : null;
            if (url == null)
                return new ProbeReading(false, time.ElapsedMilliseconds, 200,
                    note: "API ответил, URL картинки не подтверждён", inconclusive: true);

            var image = new NetworkProbe(Reachable.None, url.Host, url.AbsoluteUri, "image/");
            ProbeReading reading = await image.MeasureAsync(token);
            return new ProbeReading(reading.Passed, time.ElapsedMilliseconds, reading.HttpStatus,
                error: reading.DnsFailed ? WebExceptionStatus.NameResolutionFailure : WebExceptionStatus.Success,
                note: "API HTTP 200 · " + url.Host + " · " + reading.Describe(),
                imageUrl: url);
        }
    }

    internal static bool ValidGateway(string json)
    {
        try
        {
            var data = new JavaScriptSerializer { MaxJsonLength = 4096, RecursionLimit = 4 }
                .DeserializeObject(json) as Dictionary<string, object>;
            object value;
            Uri endpoint;
            return data != null && data.TryGetValue("url", out value) &&
                Uri.TryCreate(value as string, UriKind.Absolute, out endpoint) && endpoint.Scheme == "wss" &&
                endpoint.UserInfo.Length == 0 && endpoint.Host == "gateway.discord.gg";
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static Uri ReadRobloxImageUrl(string json, RobloxImage kind)
    {
        Dictionary<string, object> response;
        try
        {
            response = new JavaScriptSerializer { MaxJsonLength = 8192, RecursionLimit = 8 }
                .DeserializeObject(json) as Dictionary<string, object>;
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }

        var row = SingleRobloxRow(response, "data");
        if (kind == RobloxImage.Cover)
            row = SingleRobloxRow(row, "thumbnails");
        object state;
        object imageUrl;
        Uri url;
        return row != null && row.TryGetValue("state", out state) && (state as string) == "Completed" &&
            row.TryGetValue("imageUrl", out imageUrl) && Uri.TryCreate(imageUrl as string, UriKind.Absolute, out url) &&
            url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort && url.UserInfo.Length == 0 &&
            url.Host.EndsWith(".rbxcdn.com", StringComparison.OrdinalIgnoreCase) ? url : null;
    }

    private static Dictionary<string, object> SingleRobloxRow(Dictionary<string, object> container, string key)
    {
        object field;
        var rows = container != null && container.TryGetValue(key, out field) ? field as object[] : null;
        return rows != null && rows.Length == 1 ? rows[0] as Dictionary<string, object> : null;
    }

    private ProbeReading ReadResponse(HttpWebResponse response, long milliseconds)
    {
        int status = (int)response.StatusCode;
        // A host-only probe confirms an HTTPS response, even when its root has no page.
        bool passed = contentType == null
            ? status < 500 && status != 429
            : status == 200 && (response.ContentType ?? "").StartsWith(contentType, StringComparison.OrdinalIgnoreCase);
        if (!passed && (Check & Reachable.WebGames) != 0 && status >= 300 && status < 400)
            return new ProbeReading(false, milliseconds, status, note: "HTTP " + status +
                " · перенаправление, содержимое не проверено", inconclusive: true);
        return new ProbeReading(passed, milliseconds, status);
    }
}

internal sealed class ProbeReading
{
    internal readonly bool Passed;
    internal readonly long Milliseconds;
    internal readonly int HttpStatus;
    internal readonly bool Inconclusive;
    internal readonly Uri ImageUrl;
    internal readonly RobloxCdnDns CdnDns;
    private readonly WebExceptionStatus error;
    private readonly string note;

    internal ProbeReading(bool passed, long milliseconds, int httpStatus,
        WebExceptionStatus error = WebExceptionStatus.Success, string note = null, bool inconclusive = false,
        Uri imageUrl = null, RobloxCdnDns cdnDns = null)
    {
        Passed = passed;
        Milliseconds = milliseconds;
        HttpStatus = httpStatus;
        Inconclusive = inconclusive;
        ImageUrl = imageUrl;
        CdnDns = cdnDns;
        this.error = error;
        this.note = note;
    }

    internal bool ServerError { get { return HttpStatus == 500 || HttpStatus == 502 || HttpStatus == 503 || HttpStatus == 504; } }
    internal bool DnsFailed { get { return error == WebExceptionStatus.NameResolutionFailure; } }
    internal string CdnDnsHost { get { return DnsFailed && ImageUrl != null ? ImageUrl.Host : null; } }

    internal ProbeReading WithCdnDns(RobloxCdnDns dns)
    {
        return new ProbeReading(Passed, Milliseconds, HttpStatus, error,
            "API HTTP 200 · " + CdnDnsHost + " · " + dns.Details, Inconclusive, ImageUrl, dns);
    }

    internal string Describe()
    {
        if (note != null)
            return note;
        if (Passed)
            return "HTTP " + HttpStatus + " · " + Milliseconds + " мс";
        if (HttpStatus >= 200 && HttpStatus < 300)
            return "неожиданный ответ HTTP " + HttpStatus;
        if (HttpStatus != 0)
            return "HTTP " + HttpStatus;
        if (error == WebExceptionStatus.NameResolutionFailure)
            return "ошибка DNS";
        if (error == WebExceptionStatus.Timeout)
            return "тайм-аут";
        if (error == WebExceptionStatus.TrustFailure || error == WebExceptionStatus.SecureChannelFailure)
            return "ошибка TLS";
        return "ошибка соединения";
    }

}

internal sealed class ProbeResult
{
    internal NetworkProbe Probe;
    internal string Detail;
    internal bool Passed, Unclear, Dns;
    internal long[] Times;
    public override string ToString() { return Probe.Name + " · " + State + " · " + Detail; }
    internal string State { get { return Dns ? "Ошибка DNS" : Unclear ? "Неясно" :
        !Passed ? "Не прошло" : Probe.HostOnly ? "Сервер ответил" : "Прошло"; } }
}

internal sealed class NetworkReport
{
    internal long? ServicePing;
    internal PingDiagnostics.Sample DiscordPing, YouTubePing, DohTime;
    internal string Quality()
    {
        return (DiscordPing == null ? "" : "Discord (сайт) · " + DiscordPing.Describe() + "\n") +
            (YouTubePing == null ? "" : "YouTube (миниатюры) · " + YouTubePing.Describe() + "\n") +
            (DohTime == null ? "" : "DoH · " + DohTime.Describe() + "\n");
    }
    internal bool ComparePing;
    internal long MedianHttps(Reachable expected)
    {
        var times = Results.Where(p => p.Passed && (p.Probe.Check & expected) != 0)
            .SelectMany(p => p.Times).OrderBy(value => value).ToArray();
        return times.Length == 0 ? long.MaxValue : (times[(times.Length-1)/2] + times[times.Length/2]) / 2;
    }

    internal readonly List<ProbeResult> Results = new List<ProbeResult>();
    internal readonly Reachable DnsFailures;
    internal readonly Reachable Seen;
    internal readonly Reachable Stable;
    internal readonly Reachable ServerErrors;
    internal readonly Reachable Unclear;
    internal readonly Reachable CdnWithoutAddress;
    internal readonly Uri RobloxAvatarUrl;
    internal readonly Uri RobloxCoverUrl;
    internal readonly bool NoInternet;
    internal readonly bool Unstable;
    internal readonly bool Slow;
    private readonly string[] servicesWithErrors;
    private readonly string[] details;
    private readonly Dictionary<Reachable, string> checks = new Dictionary<Reachable, string>();

    internal NetworkReport(NetworkProbe[] probes, IList<ProbeReading[]> rounds)
    {
        var names = new List<string>();
        var lines = new List<string>();
        var controls = new List<ProbeReading[]>();
        bool anyResponse = false;
        for (int i = 0; i < probes.Length; i++)
        {
            NetworkProbe probe = probes[i];
            ProbeReading[] samples = rounds.Select(round => round[i]).ToArray();
            if (probe.Check == Reachable.RobloxAvatar)
                RobloxAvatarUrl = samples.Select(sample => sample.ImageUrl).LastOrDefault(url => url != null);
            if (probe.Check == Reachable.RobloxCover)
                RobloxCoverUrl = samples.Select(sample => sample.ImageUrl).LastOrDefault(url => url != null);
            if (samples.Any(sample => sample.Passed))
                Seen |= probe.Check;
            if (samples.All(sample => sample.Passed))
            {
                Stable |= probe.Check;
            }
            if (samples.Any(sample => sample.HttpStatus != 0 || sample.CdnDnsHost != null))
                anyResponse = true;
            if (samples.Length >= 2 && samples.All(sample => sample.CdnDns != null && sample.CdnDns.NoAddress))
                CdnWithoutAddress |= probe.Check;
            bool dns = samples.Length >= 2 && samples.All(sample => sample.DnsFailed);
            bool unclear = samples.Any(sample => sample.Inconclusive || sample.HttpStatus == 429 || sample.ServerError) ||
                (samples.Any(sample => sample.Passed) && samples.Any(sample => !sample.Passed));
            if (dns && probe.IsPrimary) DnsFailures |= probe.Check;
            if (unclear) Unclear |= probe.Check;
            var result = new ProbeResult { Probe = probe, Times = samples.Select(s => s.Milliseconds).ToArray(), Dns = dns, Unclear = unclear,
                Passed = samples.All(sample => sample.Passed),
                Detail = string.Join(" / ", samples.Select(sample => sample.Describe())) };
            Results.Add(result);
            if ((probe.Check & Reachable.Controls) != 0)
                controls.Add(samples);
            else if (probe.Check != Reachable.None && samples.All(sample => sample.ServerError))
            {
                ServerErrors |= probe.Check;
                names.Add(probe.Name);
            }
            string detail = probe.Name + " — " + result.State + " · " + result.Detail;
            lines.Add(detail);
            if (probe.Check != Reachable.None)
                checks[probe.Check] = detail;
        }
        NoInternet = !anyResponse;
        Unstable = controls.All(samples => samples.Any(sample => sample.Passed) &&
            samples.Any(sample => sample.HttpStatus == 0));
        Slow = controls.All(samples => samples.Count(sample => sample.Passed && sample.Milliseconds >= 1000) >= 2);
        if ((Stable & Reachable.Controls) != Reachable.Controls)
        {
            ServerErrors = Reachable.None;
            names.Clear();
        }
        servicesWithErrors = names.ToArray();
        details = lines.ToArray();
    }

    internal string Summary
    {
        get
        {
            if (NoInternet)
                return "Похоже, есть проблема с интернетом или DNS.";
            if (Unstable)
                return "Похоже, соединение нестабильно.";
            if (ServerErrors != Reachable.None)
                return "Возможный сбой сервиса · " + string.Join(", ", servicesWithErrors);
            if (CdnWithoutAddress != Reachable.None)
                return "Roblox · DNS не вернул адрес сервера картинок.";
            if (DnsFailures != Reachable.None)
                return "Ошибка DNS · " + string.Join(", ", Results.Where(row => row.Dns && row.Probe.IsPrimary)
                    .Select(row => row.Probe.Name.Split('·')[0].Trim()).Distinct());
            if (Slow)
                return "Контрольные HTTPS-адреса отвечают медленно.";
            if ((Stable & Reachable.Controls) == 0 && (Seen & Reachable.MainSites) == 0)
                return "Ни один контрольный сайт не ответил стабильно.";
            if ((Stable & Reachable.Controls) != Reachable.Controls && (Seen & Reachable.MainSites) == 0)
                return "Один контрольный сайт отвечает нестабильно или недоступен. Второй отвечает.";
            int problems = Results.Count(row => !row.Passed && row.Probe.IsPrimary);
            return problems == 0 ? "Все основные проверки HTTPS прошли." : "Проверок без подтверждения · " + problems;
        }
    }

    internal string Describe()
    {
        string delay = Slow && ServerErrors != Reachable.None ? "\nКонтрольные HTTPS-адреса также отвечают медленно." : "";
        string advice = "";
        if (CdnWithoutAddress != Reachable.None)
            advice = "\nAPI Roblox вернул ссылку, но Windows не получила IP для загрузки. Сравните с результатом альтернативного DNS. Смена ALT сама по себе не исправляет отсутствие DNS-записи.";
        else if (DnsFailures != Reachable.None && (Stable & Reachable.Controls) == Reachable.Controls)
            advice = "\nКонтрольные адреса отвечают. Посмотреть настройки DNS можно в разделе «Расширенные» → «ALT и DNS» → «Адаптер и DNS».";
        return Summary + delay + advice + "\n\n" + DescribeReadings() +
            "\n\nДля картинок время включает загрузку, для остальных адресов — получение ответа HTTPS. Пинг матча и потери игровых пакетов не измерялись.";
    }

    internal string DescribeReadings(bool primaryOnly = false)
    {
        string primary = string.Join("\n", details.Where((line, index) => Results[index].Probe.IsPrimary));
        if (primaryOnly) return primary;
        string extra = string.Join("\n", details.Where((line, index) => !Results[index].Probe.IsPrimary));
        return extra.Length == 0 ? primary : primary + "\n\nДополнительные проверки\n" + extra;
    }

    internal string DescribeChecks(Reachable selected)
    {
        return string.Join("\n", checks.Where(check => (selected & check.Key) != 0).Select(check => check.Value));
    }

    internal Reachable RegressionsFrom(NetworkReport baseline)
    {
        return (baseline.Stable & ~Stable & ~Reachable.Control) | (baseline.Seen & Reachable.MainSites & ~Seen);
    }

}

internal static class NetworkDiagnostics
{
    private static readonly NetworkProbe[] BaseProbes =
    {
        new NetworkProbe(Reachable.Discord, "Discord · Gateway API", "https://discord.com/api/v10/gateway", "application/json", gatewayApi: true),
        new NetworkProbe(Reachable.YouTubeShort, "YouTube · короткие ссылки", "https://youtu.be/", null),
        new NetworkProbe(Reachable.YouTube, "YouTube · миниатюра", "https://i.ytimg.com/vi/jNQXAC9IVRw/default.jpg", "image/"),
        new NetworkProbe(Reachable.YouTubeVideo, "YouTube · видеосервер", "https://redirector.googlevideo.com/", null),
        new NetworkProbe(Reachable.ControlBackup, "Google · сайт", "https://www.google.com/", "text/html"),
        new NetworkProbe(Reachable.GoogleStatic, "Google · статические файлы", "https://www.gstatic.com/", null),
        new NetworkProbe(Reachable.CloudflareCdn, "Cloudflare · CDN", "https://cdnjs.cloudflare.com/", null),
        new NetworkProbe(Reachable.Control, "Контроль · example.com", "https://example.com/", "text/html")
    };
    // Only the explicit network report should wait for these sites.
    private static readonly NetworkProbe[] DiagnosticSites =
    {
        new NetworkProbe(Reachable.None, "Discord · сайт", "https://discord.com/", null),
        new NetworkProbe(Reachable.None, "Discord · Gateway", "https://gateway.discord.gg/", null),
        new NetworkProbe(Reachable.None, "Discord · CDN", "https://cdn.discordapp.com/", null),
        new NetworkProbe(Reachable.None, "Discord · обновления", "https://updates.discord.com/", null),
        new NetworkProbe(Reachable.None, "YouTube · сайт", "https://www.youtube.com/", "text/html"),
        new NetworkProbe(Reachable.None, "Cloudflare · сайт", "https://www.cloudflare.com/", "text/html")
    };
    private static readonly NetworkProbe[] Catalog =
        BaseProbes.Concat(GameProfiles.Catalog.SelectMany(game => game.Probes)).ToArray();

    static NetworkDiagnostics()
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        ServicePointManager.DnsRefreshTimeout = 0;
        ServicePointManager.DefaultConnectionLimit = 12;
    }

    internal static async Task<NetworkReport> InspectAsync(Reachable games, int rounds, CancellationToken token,
        bool includeDiagnosticSites = false)
    {
        NetworkProbe[] probes = SelectedProbes(games);
        if (includeDiagnosticSites) probes = probes.Concat(DiagnosticSites).ToArray();
        var samples = new List<ProbeReading[]>();
        for (int index = 0; index < rounds; index++)
        {
            if (index != 0)
                await Task.Delay(350, token);
            samples.Add(await MeasureAsync(probes, token));
        }
        return new NetworkReport(probes, samples);
    }

    internal static Task<NetworkReport> InspectAfterDnsChangeAsync(Reachable games, CancellationToken token)
    {
        return InspectAsync(games, 2, token);
    }

    internal static NetworkProbe[] SelectedProbes(Reachable games)
    {
        Reachable selected = Expected(games) | Reachable.Controls;
        return Catalog.Where(probe => probe.Check == Reachable.None || (selected & probe.Check) != 0).ToArray();
    }

    internal static Reachable Expected(Reachable games)
    {
        return Reachable.MainSites | games |
            ((games & Reachable.Roblox) != 0 ? Reachable.RobloxChecks : Reachable.None);
    }

    internal static Reachable IncludeProtectedGames(Reachable games, Reachable required)
    {
        return games | (required & Reachable.Games) |
            ((required & Reachable.RobloxChecks) != 0 ? Reachable.Roblox : Reachable.None);
    }

    internal static async Task<ProbeReading[]> MeasureAsync(NetworkProbe[] probes, CancellationToken token)
    {
        ProbeReading[] readings = await Task.WhenAll(probes.Select(probe => probe.MeasureAsync(token)));
        var cdnQueries = readings.Where(reading => reading.CdnDnsHost != null)
            .Select(reading => reading.CdnDnsHost).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(host => host, host => RobloxCdnDns.InspectAsync(host, token), StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < readings.Length; i++)
        {
            if (readings[i].CdnDnsHost != null)
                readings[i] = readings[i].WithCdnDns(await cdnQueries[readings[i].CdnDnsHost]);
        }
        token.ThrowIfCancellationRequested();
        return readings;
    }
}
