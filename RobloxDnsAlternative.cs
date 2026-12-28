using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal sealed partial class RobloxDnsAlternative
{
    internal const int ImageLimit = 2097152;
    private static readonly string Curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
    internal readonly bool CanSuggest;
    internal readonly string Details;

    private RobloxDnsAlternative(bool canSuggest, string details)
    {
        CanSuggest = canSuggest;
        Details = details;
    }

    internal static async Task<RobloxDnsAlternative> InspectAsync(NetworkReport report, CancellationToken token,
        Func<Resolver, Task<DnsVerification>> activate = null, Resolver provider = null)
    {
        if (activate != null)
        {
            var attempts = new List<string>();
            if (DnsNetworkSwitch.LegacyWindows) attempts.Add("Windows 10 · локальный DoH до выхода из приложения.");
            string preferred = Preferences.Read("resolver");
            foreach (var candidate in Resolvers.Where(r => provider == null || r == provider).OrderByDescending(r => r.Name == preferred))
            {
                token.ThrowIfCancellationRequested();
                var outcome = await activate(candidate);
                attempts.Add(candidate.Name + " · " + outcome.Details);
                if (outcome.Accepted)
                    return new RobloxDnsAlternative(true, "Включён DoH · " + candidate.Name + "\n" + string.Join("\n", attempts));
            }
            return new RobloxDnsAlternative(false, "Подходящий DNS не найден.\n" + string.Join("\n", attempts));
        }
        if (report.CdnWithoutAddress == Reachable.None) return null;
        if (!File.Exists(Curl))
            return new RobloxDnsAlternative(false, "Альтернативный DNS · системный curl.exe не найден.");

        var details = new List<string>();
        foreach (Resolver resolver in Resolvers)
        {
            string[] results = await MeasureImagesAsync(report, resolver, token);
            if (results.Any(result => result != null))
            {
                details.Add(resolver.Name + " · curl --doh-url · " + string.Join(" / ", results.Select(x => x ?? "успех")));
                var answers = new Dictionary<string, string>();
                Uri[] images = { report.RobloxAvatarUrl, report.RobloxCoverUrl };
                for (int i = 0; i < images.Length; i++)
                {
                    Uri image = images[i];
                    if (image == null || results[i] == null || !image.Host.EndsWith(".rbxcdn.com", StringComparison.OrdinalIgnoreCase)) continue;
                    string address;
                    if (!answers.TryGetValue(image.Host, out address))
                    {
                        var reply = await DirectQueryAsync(resolver, image.Host, token);
                        address = reply.Address;
                        answers[image.Host] = address;
                        details.Add("Прямой DoH · " + image.Host + " · " + reply.Message);
                    }
                    if (address != null) results[i] = await DownloadAsync(image, resolver, token, address);
                }
            }
            string summary = resolver.Name + " · " + resolver.Address +
                "\nАватарка — " + (results[0] ?? "загрузилась по HTTPS") +
                "\nОбложка — " + (results[1] ?? "загрузилась по HTTPS");
            details.Add(summary);
            if (results.Any(result => result != null))
                continue;
            return new RobloxDnsAlternative(true, "Обе картинки загрузились через " + resolver.Name +
                ".\n\n" + string.Join("\n\n", details));
        }
        return new RobloxDnsAlternative(false, "Подходящий DNS не найден.\n\n" + string.Join("\n\n", details));
    }

    private static Task<string[]> MeasureImagesAsync(NetworkReport report, Resolver resolver, CancellationToken token)
    {
        return Task.WhenAll(DownloadAsync(report.RobloxAvatarUrl, resolver, token),
            DownloadAsync(report.RobloxCoverUrl, resolver, token));
    }

    // A null result means the complete response was received and had an image signature.
    private static async Task<string> DownloadAsync(Uri image, Resolver resolver, CancellationToken token, string resolved = null)
    {
        token.ThrowIfCancellationRequested();
        if (image == null)
            return "API Roblox не подтвердил URL изображения";
        string url = image.AbsoluteUri;
        if (image.Scheme != Uri.UriSchemeHttps || !image.IsDefaultPort || image.UserInfo.Length != 0 ||
            !image.Host.EndsWith(".rbxcdn.com", StringComparison.OrdinalIgnoreCase) ||
            url.IndexOfAny(new[] { '"', '\\', '\r', '\n' }) >= 0)
            return "некорректный адрес изображения";

        if (resolved != null)
        {
            var response = await DirectGetAsync(image.Host, resolved, url, "image/*", ImageLimit, token);
            if (response.Error != null) return response.Error;
            return response.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                response.Bytes.Length > 12 && IsImage(response.Bytes.Take(12).ToArray(), response.Bytes.Length) ?
                null : "ответ CDN не является изображением";
        }

        using (var process = new Process())
        {
            process.StartInfo = new ProcessStartInfo
            {
                FileName = Curl,
                // Ignore curlrc and proxy settings. The resolver bootstrap IP applies only to its own hostname.
                Arguments = "--disable --silent --globoff --noproxy \"*\" --proto =https --max-time 7 " +
                    "--max-filesize " + ImageLimit + " " +
                    "--doh-url " + resolver.DohUrl + " " +
                    "--resolve " + resolver.Host + ":443:" + resolver.Address + " " +
                    "--write-out \"%{stderr}%{http_code}|%{content_type}|%{remote_ip}\" -- \"" + url + "\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            try { process.Start(); }
            catch (Win32Exception) { return "не удалось запустить системный curl.exe"; }

            using (token.Register(() => Stop(process)))
            {
                Task<string> metadata = process.StandardError.ReadToEndAsync();
                try
                {
                    Stream body = process.StandardOutput.BaseStream;
                    byte[] signature = new byte[12];
                    byte[] buffer = new byte[8192];
                    int total = 0;
                    int count;
                    while ((count = await body.ReadAsync(buffer, 0, buffer.Length, token)) != 0)
                    {
                        if (total < signature.Length)
                            Buffer.BlockCopy(buffer, 0, signature, total, Math.Min(count, signature.Length - total));
                        total += count;
                        if (total > ImageLimit)
                        {
                            Stop(process);
                            await metadata;
                            return "изображение превысило лимит проверки";
                        }
                    }
                    string[] response = (await metadata).Split('|');
                    process.WaitForExit();
                    token.ThrowIfCancellationRequested();
                    return DescribeTransfer(process.ExitCode, response, signature, total);
                }
                catch (IOException)
                {
                    token.ThrowIfCancellationRequested();
                    return "не удалось прочитать ответ HTTPS";
                }
                finally { Stop(process); }
            }
        }
    }

    // RFC 8484 GET uses ordinary HTTPS, including on curl builds without --doh-url.
    private sealed class Transfer
    {
        internal string Error, ContentType;
        internal byte[] Bytes;
    }

    private static async Task<Transfer> DirectGetAsync(string host, string ip, string url, string accept,
        int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using (var process = new Process())
        {
            process.StartInfo = new ProcessStartInfo
            {
                FileName = Curl,
                Arguments = "--disable --silent --globoff --noproxy \"*\" --proto =https --max-time 7 " +
                    "--resolve " + host + ":443:" + ip + " --header \"Accept: " + accept +
                    "\" --write-out \"\\n%{http_code}|%{content_type}\" -- \"" + url + "\"",
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
            };
            try { process.Start(); }
            catch (Win32Exception) { return new Transfer { Error = "не удалось запустить curl.exe" }; }
            using (token.Register(() => Stop(process)))
            using (var data = new MemoryStream())
            {
                try
                {
                    var errors = process.StandardError.ReadToEndAsync();
                    byte[] buffer = new byte[8192];
                    int count;
                    while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, 0, buffer.Length, token)) > 0)
                    {
                        if (data.Length + count > limit + 1024) return new Transfer { Error = "ответ превысил лимит" };
                        data.Write(buffer, 0, count);
                    }
                    await errors;
                    process.WaitForExit();
                    token.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0)
                        return new Transfer { Error = "curl " + process.ExitCode };
                    byte[] output = data.ToArray();
                    int end = Array.LastIndexOf(output, (byte)10);
                    if (end <= 0 || end > limit) return new Transfer { Error = "неполный ответ HTTPS" };
                    string meta = Encoding.ASCII.GetString(output, end+1, output.Length-end-1);
                    if (!meta.StartsWith("200|")) return new Transfer { Error = "ошибка HTTP" };
                    Array.Resize(ref output, end);
                    return new Transfer { Bytes = output, ContentType = meta.Substring(4) };
                }
                catch (IOException) {
                    token.ThrowIfCancellationRequested();
                    return new Transfer { Error = "ответ HTTPS прерван" };
                }
                finally { Stop(process); }
            }
        }
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    internal static bool IsImage(byte[] b, int total)
    {
        if (total < 12 || b.Length < 12) return false;
        string header = Encoding.ASCII.GetString(b, 0, 12);
        return (b[0] == 255 && b[1] == 216 && b[2] == 255) ||
            (b[0] == 137 && header.Substring(1,7) == "PNG\r\n\u001a\n") ||
            (header.StartsWith("RIFF") && header.EndsWith("WEBP")) ||
            header.StartsWith("GIF87a") || header.StartsWith("GIF89a") ||
            header.Substring(4) == "ftypavif";
    }

    private static string DescribeTransfer(int exitCode, string[] response, byte[] signature, int total)
    {
        if (exitCode != 0) return "curl " + exitCode;
        if (response.Length < 3 || response[0] != "200") return "не подтверждён HTTP 200";
        return response[1].StartsWith("image/", StringComparison.OrdinalIgnoreCase) && IsImage(signature,total)
            ? null : "ответ CDN не является изображением";
    }

    internal static byte[] Question(string host)
    {
        var wire = new List<byte> {0,0,1,0,0,1,0,0,0,0,0,0};
        foreach (string part in host.Split('.')) {
            if (part.Length < 1 || part.Length > 63) throw new ArgumentException("DNS");
            wire.Add((byte)part.Length);
            wire.AddRange(Encoding.ASCII.GetBytes(part));
        }
        wire.AddRange(new byte[] {0,0,1,0,1});
        return wire.ToArray();
    }

    internal sealed class Reply
    {
        internal readonly string Message, Address;
        internal Reply(string message, string address = null) { Message = message; Address = address; }
    }

    private static async Task<Reply> DirectQueryAsync(Resolver resolver, string host, CancellationToken token)
    {
        byte[] query = Question(host);
        string url = resolver.DohUrl + "?dns=" + Convert.ToBase64String(query).TrimEnd('=').Replace('+','-').Replace('/','_');
        var result = await DirectGetAsync(resolver.Host, resolver.Address, url, "application/dns-message", 65535, token);
        if (result.Error != null) return new Reply(result.Error);
        if (!result.ContentType.StartsWith("application/dns-message", StringComparison.OrdinalIgnoreCase))
            return new Reply("неожиданный формат DoH");
        return ReadAnswer(query, result.Bytes);
    }

    internal static Reply ReadAnswer(byte[] q, byte[] a)
    {
        var invalid = new Reply("неполный ответ DNS");
        if (!LocalDoh.ValidReply(q,a) || (a[2] & 2) != 0) return invalid;
        int code = a[3] & 15;
        if (code != 0) return new Reply(code == 3 ? "NXDOMAIN" : "DNS " + code);
        int p = q.Length;
        for (int n = a[6]*256 + a[7]; n > 0; n--) {
            while (true) {
                if (p >= a.Length) return invalid;
                int size = a[p++];
                if (size == 0) break;
                if ((size & 192) == 192) { p++; break; }
                if (size > 63) return invalid;
                p += size;
            }
            if (p+10 > a.Length) return invalid;
            int length = a[p+8]*256 + a[p+9];
            bool ipv4 = length == 4 && a[p] == 0 && a[p+1] == 1 && a[p+2] == 0 && a[p+3] == 1;
            p += 10;
            if (p+length > a.Length) return invalid;
            if (ipv4) {
                int x = a[p], y = a[p+1];
                if (x != 0 && x != 10 && x != 127 && x < 224 && !(x == 169 && y == 254) &&
                    !(x == 172 && y >= 16 && y <= 31) && !(x == 192 && y == 168) &&
                    !(x == 100 && y >= 64 && y <= 127) && !(x == 198 && (y == 18 || y == 19))) {
                    string ip = new IPAddress(a.Skip(p).Take(4).ToArray()).ToString();
                    return new Reply("A · " + ip, ip);
                }
            }
            p += length;
        }
        return new Reply("нет публичного IPv4");
    }
}

internal sealed class SafeDnsFailure : Exception
{
    internal SafeDnsFailure(Exception cause) : base(cause.Message, cause) { }
}

internal sealed class DnsVerification
{
    internal readonly bool Accepted;
    internal readonly string Details;
    internal readonly NetworkReport Report;
    internal DnsVerification(bool accepted, string details, NetworkReport report = null)
    {
        Accepted = accepted;
        Details = details;
        Report = report;
    }
}
