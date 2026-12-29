using System;
using System.Collections.Generic;
using System.Linq;

// Keep only numeric events and stock preset IDs. No network, adapter or profile identifiers.
internal sealed class Usage
{
    const string Key = "usage-30";
    const int Limit = 3000;
    internal static readonly string[] Names = new[] { "Базовый", "ALT" }
        .Concat(Enumerable.Range(2,13).Select(i => "ALT" + i))
        .Concat(new[] { "EXP", "FAKE TLS AUTO", "FAKE TLS AUTO ALT", "FAKE TLS AUTO ALT2",
            "FAKE TLS AUTO ALT3", "FAKE TLS AUTO ALT4", "SIMPLE FAKE", "SIMPLE FAKE ALT", "SIMPLE FAKE ALT2", "Профиль" }).ToArray();

    internal static string Short(int id)
    {
        return Names[id].Replace("FAKE TLS AUTO","F").Replace("SIMPLE FAKE","S");
    }

    internal static int Id(string name)
    {
        if (name == "general.bat") return 0;
        int id = Array.FindIndex(Names, n => name == "general (" + n + ").bat");
        return id > 0 ? id : Names.Length - 1;
    }
    private readonly List<long[]> rows = new List<long[]>();
    private static long Now { get { return DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond; } }
    private const long Span = 30L * 86400;
    private long since, checkpoint;
    private int active = -1;
    private bool unsaved;

    internal Usage()
    {
        long now = Now;
        string original = Preferences.Read(Key);
        foreach (var row in original.Split(new[] {'\n'}, StringSplitOptions.RemoveEmptyEntries).Reverse().Take(Limit).Reverse())
        {
            var fields = row.Split(',');
            var values = new long[6];
            if (fields.Length != values.Length || !fields.Select((v,i) => long.TryParse(v, out values[i]) && values[i] >= 0).All(x => x)) continue;
            if (values[0] <= now - Span || values[0] > now || values[1] >= Names.Length ||
                values.Skip(2).Any(x => x > Span)) continue;
            rows.Add(values);
        }
        if (original.Length != 0 && original.Split('\n').Length != rows.Count) Save();
    }
    private void Save()
    {
        long cutoff = Now - Span;
        rows.RemoveAll(r => r[0] <= cutoff);
        if (rows.Count > Limit) rows.RemoveRange(0, rows.Count - Limit);
        unsaved = !Preferences.Save(Key, string.Join("\n", rows.Select(r => string.Join(",",r))));
    }
    private void Add(int kind, int id, long value = 0, long other = 0, long extra = 0)
    {
        rows.Add(new long[] { Now, id, kind, value, other, extra });
        Save();
    }
    internal void Begin(PresetChoice choice)
    {
        End();
        active = choice.Donor == null ? Id(choice.Base) : Names.Length - 1;
        checkpoint = since = Now;
        Add(1, active);
    }
    internal void Tick()
    {
        if (active >= 0) Flush();
        else if (rows.Any(r => r[0] <= Now - Span)) Save();
    }
    private void Flush()
    {
        long now = Now;
        if (now > checkpoint) Add(2, active, Math.Min(Span, now - checkpoint));
        checkpoint = now;
    }
    internal void End()
    {
        if (active >= 0) Flush();
        active = -1;
    }
    private static readonly string[] Dns = { "?", "системный", "Cloudflare", "Google", "Quad9" };
    private static string RepairLine(long[] row)
    {
        int before = (int)row[3], after = (int)row[4], code = (int)row[5];
        int from = code / 10 % 10, to = code % 10;
        if (before > Names.Length || after > Names.Length || from >= Dns.Length || to >= Dns.Length || code >= 200)
            return "";
        return "Исправление · " + (code >= 100 ? "проверки прошли · " : "") +
            (before == Names.Length ? "выкл." : Short(before)) + " → " +
            (after == Names.Length ? "выкл." : Short(after)) + " · DNS " + Dns[from] + " → " + Dns[to];
    }

    internal void Repair(int before, int after, int from, int to, bool passed)
    {
        Add(7, 0, before, after, (passed ? 100 : 0) + from * 10 + to);
        Preferences.Record(RepairLine(rows.Last()));
    }

    internal void Failure() { Add(3, 0); }
    internal void DnsError() { Add(4, 0); }
    internal void Ping(int sent, int received, long average, long jitter)
    {
        if (sent > 0) Add(5, active < 0 ? Names.Length - 1 : active, sent, received, average);
        if (jitter >= 0) Add(6, 0, jitter);
    }
    internal string Describe()
    {
        long now = Now, cutoff = now - Span;
        var recent = rows.Where(r => r[0] > cutoff && r[0] <= now).ToArray();
        var seconds = new long[Names.Length];
        foreach (var r in recent.Where(r => r[2] == 2)) seconds[r[1]] += Math.Min(r[3], r[0] - cutoff);
        if (active >= 0) seconds[active] += Math.Max(0, now - Math.Max(checkpoint, cutoff));
        var starts = recent.Where(r => r[2] == 1).Select(r => (int)r[1]).ToArray();
        var order = Enumerable.Range(0, Names.Length).Where(i => seconds[i] > 0 || starts.Contains(i))
            .OrderByDescending(i => seconds[i]).ToArray();
        var list = order.Select(i => Short(i) + " " + (seconds[i] < 60 ? seconds[i] + "с" : seconds[i]/3600 + "ч" + seconds[i]%3600/60 + "м")).ToArray();
        long elapsed = Math.Max(0,now-since);
        string result = (active < 0 ? "" : "Сеанс " + (elapsed < 60 ? elapsed + " с" : elapsed/60 + " мин") + " · ") +
            "За 30 дней" + (recent.Length == 0 ? "" : " с " + new DateTime(recent.Min(r => r[0]) * TimeSpan.TicksPerSecond, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM")) + (rows.Count == Limit ? " (лимит записей)" : "") +
            " · запусков движка " + starts.Length + ", сбоев запуска/работы " + recent.Count(r => r[2] == 3) +
            ", смен ALT " + starts.Skip(1).Where((v,i) => v != starts[i]).Count() +
            ", ошибок возврата DNS " + recent.Count(r => r[2] == 4) +
            (list.Length == 0 ? "" : "\n" + string.Join(", ",list));
        var repair = recent.LastOrDefault(r => r[2] == 7);
        if (repair != null && RepairLine(repair).Length != 0)
            result += "\n" + new DateTime(repair[0] * TimeSpan.TicksPerSecond, DateTimeKind.Utc)
                .ToLocalTime().ToString("dd.MM HH:mm") + " · " + RepairLine(repair);
        var pings = recent.Where(r => r[2] == 5 && r[3] >= r[4]).ToArray();
        var jitters = recent.Where(r => r[2] == 6).ToArray();
        long received = pings.Sum(r => r[4]);
        if (pings.Length > 0) result += "\nICMP диагностики " + received + "/" + pings.Sum(r => r[3]) +
            (received == 0 ? "" : " · среднее ~" + pings.Sum(r => r[4]*r[5])/received + " мс") +
            (jitters.Length == 0 ? "" : " · джиттер ~" + Math.Round(jitters.Average(r => r[3])) + " мс");
        return result + (unsaved ? "\nИстория не сохранена на диск" : "");
    }
}
