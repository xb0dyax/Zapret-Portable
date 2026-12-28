using System;
using System.Linq;
using System.Text;

// No network. Reproduce curl exit 6, then respond to direct DoH and CDN requests.
internal static class OfflineCurl
{
    public static int Main(string[] args)
    {
        if (args.Contains("--doh-url")) return 6;
        var uri = new Uri(args.Last());
        if (uri.Scheme != "https" || args.Contains("--insecure")) return 1;
        byte[] body;
        string type;
        if (uri.Host == "cloudflare-dns.com" && args.Contains("cloudflare-dns.com:443:1.1.1.1"))
        {
            var value = uri.Query.Substring(5).Replace('-', '+').Replace('_', '/');
            var request = Convert.FromBase64String(value.PadRight((value.Length+3)/4*4, '='));
            if (!Encoding.ASCII.GetString(request).Contains("rbxcdn")) return 1;
            request[2] = 129;
            request[3] = 128;
            request[7] = 1;
            body = request.Concat(new byte[] { 192,12,0,1,0,1,0,0,0,60,0,4,1,2,3,4 }).ToArray();
            type = "application/dns-message";
        }
        else if (uri.Host == "tr.rbxcdn.com" && args.Contains("tr.rbxcdn.com:443:1.2.3.4"))
        {
            body = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            type = "image/png";
        }
        else return 1;
        byte[] output = body.Concat(Encoding.ASCII.GetBytes("\n200|" + type)).ToArray();
        Console.OpenStandardOutput().Write(output, 0, output.Length);
        return 0;
    }
}
