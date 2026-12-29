internal sealed partial class RobloxDnsAlternative
{
    internal sealed class Resolver
    {
        internal readonly string Name;
        internal readonly string Host;
        internal readonly string Address;
        internal string DohUrl { get { return "https://" + Host + "/dns-query"; } }

        internal Resolver(string name, string host, string address)
        {
            Name = name;
            Host = host;
            Address = address;
        }
    }

    internal static readonly Resolver[] Resolvers =
    {
        new Resolver("Cloudflare", "cloudflare-dns.com", "1.1.1.1"),
        new Resolver("Google Public DNS", "dns.google", "8.8.8.8"),
        new Resolver("Quad9", "dns.quad9.net", "9.9.9.9")
    };

}
