using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;


// Win10 2004+. No external listener, no plaintext fallback or system resolver bootstrap.
internal sealed class LocalDoh : IDisposable
{
    private readonly RobloxDnsAlternative.Resolver provider;
    private readonly TcpListener tcp = new TcpListener(IPAddress.Loopback, 53);
    private readonly UdpClient udp = new UdpClient(AddressFamily.InterNetwork);
    private readonly SemaphoreSlim slots = new SemaphoreSlim(48);
    private volatile bool closed;
    private int completed;
    internal bool Used { get { return Interlocked.CompareExchange(ref completed, 0, 0) > 0; } }

    internal LocalDoh(RobloxDnsAlternative.Resolver resolver)
    {
        provider = resolver;
        try
        {
            byte[] q = RobloxDnsAlternative.Question("example.com");
            byte[] answer = Exchange(q);
            if (!ValidReply(q, answer) || RobloxDnsAlternative.ReadAnswer(q, answer).Address == null)
                throw new WebException("DoH не подтвердил контрольный адрес.");
            tcp.ExclusiveAddressUse = udp.ExclusiveAddressUse = true;
            tcp.Start(32);
            udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, 53));
            ReceiveUdp();
            ReceiveTcp();
        }
        catch { Dispose(); throw; }
    }

    internal static PingDiagnostics.Sample Benchmark(RobloxDnsAlternative.Resolver resolver, int count, CancellationToken token)
    {
        string[] names = { "discord.com", "i.ytimg.com", "example.com" };
        var times = new System.Collections.Generic.List<long>();
        int sent = 0;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var q = RobloxDnsAlternative.Question(names[i % names.Length]);
            sent++;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var response = Exchange(q, resolver, 1500, token);
                if (RobloxDnsAlternative.ReadAnswer(q, response).Address != null)
                    times.Add(timer.ElapsedMilliseconds);
            }
            catch (WebException e) { if (e.Response != null) e.Response.Close(); }
            catch (IOException) { }
            catch (System.Security.Authentication.AuthenticationException) { }
            token.ThrowIfCancellationRequested();
            if (sent == 2 && times.Count == 0) break;
        }
        return new PingDiagnostics.Sample(sent, times);
    }

    private byte[] Exchange(byte[] query)
    {
        return Exchange(query, provider, 4000, CancellationToken.None);
    }

    private static byte[] Exchange(byte[] query, RobloxDnsAlternative.Resolver provider, int timeout, CancellationToken token)
    {
        var request = (HttpWebRequest)WebRequest.Create("https://" + provider.Address + "/dns-query");
        request.Host = provider.Host;
        request.Proxy = null;
        request.AllowAutoRedirect = false;
        request.Method = "POST";
        request.Timeout = request.ReadWriteTimeout = timeout;
        request.Accept = request.ContentType = "application/dns-message";
        request.ContentLength = query.Length;
        request.ServicePoint.Expect100Continue = false;
        request.ServicePoint.ConnectionLimit = 24;
        using (token.Register(request.Abort))
        {
        using (var stream = request.GetRequestStream()) stream.Write(query, 0, query.Length);
        using (var response = (HttpWebResponse)request.GetResponse())
        using (var data = new MemoryStream())
        using (var input = response.GetResponseStream())
        {
            if (response.StatusCode != HttpStatusCode.OK ||
                !string.Equals(response.ContentType.Split(';')[0].Trim(), request.Accept, StringComparison.OrdinalIgnoreCase))
                throw new WebException("Неверный формат ответа DoH.");
            byte[] buffer = new byte[4096];
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (data.Length + n > 65535) throw new WebException("Слишком большой ответ DoH.");
                data.Write(buffer, 0, n);
            }
            return data.ToArray();
        }
        }
    }

    private static int QuestionEnd(byte[] q)
    {
        if (q.Length < 17 || (q[2] & 0xf8) != 0 || q[4] != 0 || q[5] != 1) return 0;
        int pos = 12;
        while (pos < q.Length && pos < 267)
        {
            int length = q[pos++];
            if (length == 0) return pos + 4 <= q.Length ? pos + 4 : 0;
            if (length > 63) break;
            pos += length;
        }
        return 0;
    }

    internal static bool ValidReply(byte[] q, byte[] a)
    {
        int end = QuestionEnd(q);
        return end != 0 && a.Length >= end && a[0] == q[0] && a[1] == q[1] &&
            (a[2] & 0xf8) == 128 && a[4] == 0 && a[5] == 1 &&
            q.Skip(12).Take(end-12).SequenceEqual(a.Skip(12).Take(end-12));
    }

    private byte[] Resolve(byte[] q, bool datagram)
    {
        int end = QuestionEnd(q);
        if (end == 0) return null;
        bool truncate = false;
        try
        {
            var a = Exchange(q);
            if (ValidReply(q, a))
            {
                if ((a[3] & 15) == 0 && (a[6] != 0 || a[7] != 0)) Interlocked.Increment(ref completed);
                if (!datagram || a.Length <= 512) return a;
                truncate = true; // client retries over TCP
            }
        }
        catch (WebException e) { if (e.Response != null) e.Response.Close(); }
        catch (IOException) {}
        var error = q.Take(end).ToArray();
        error[2] = (byte)(128 | (q[2] & 1) | (truncate ? 2 : 0));
        error[3] = (byte)(truncate ? 128 : 130);
        Array.Clear(error, 6, 6);
        return error;
    }

    private async void ReceiveUdp()
    {
        while (!closed)
        {
            try
            {
                var packet = await udp.ReceiveAsync().ConfigureAwait(false);
                if (!IPAddress.IsLoopback(packet.RemoteEndPoint.Address) || packet.Buffer.Length > 4096 || !slots.Wait(0)) continue;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        byte[] answer = Resolve(packet.Buffer, true);
                        if (!closed && answer != null) lock (udp) udp.Send(answer, answer.Length, packet.RemoteEndPoint);
                    }
                    catch (Exception) { /* isolate errors to this request */ }
                    finally { slots.Release(); }
                });
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { if (!closed) Thread.Sleep(100); }
        }
    }


    private async void ReceiveTcp()
    {
        while (!closed)
        {
            try
            {
                var client = await tcp.AcceptTcpClientAsync().ConfigureAwait(false);
                var endpoint = client.Client.RemoteEndPoint as IPEndPoint;
                if (endpoint == null || !IPAddress.IsLoopback(endpoint.Address) || !slots.Wait(0))
                { client.Close(); continue; }
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        client.ReceiveTimeout = client.SendTimeout = 4500;
                        using (var stream = client.GetStream())
                        using (var reader = new BinaryReader(stream))
                        {
                            int length = reader.ReadByte() * 256 + reader.ReadByte();
                            if (length > 4096) return;
                            byte[] q = reader.ReadBytes(length);
                            byte[] answer = q.Length == length ? Resolve(q, false) : null;
                            if (answer == null || closed) return;
                            stream.WriteByte((byte)(answer.Length >> 8));
                            stream.WriteByte((byte)answer.Length);
                            stream.Write(answer, 0, answer.Length);
                        }
                    }
                    catch (Exception) { /* peer disconnected or upstream unavailable */ }
                    finally { client.Close(); slots.Release(); }
                });
            }
            catch (ObjectDisposedException) { return; }
            catch (InvalidOperationException) { return; }
            catch (SocketException) { if (!closed) Thread.Sleep(100); }
        }
    }

    public void Dispose()
    {
        closed = true;
        udp.Close();
        tcp.Stop();
    }
}
