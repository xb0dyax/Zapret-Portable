using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

[Flags]
internal enum Reachable
{
    None = 0,
    YouTube = 1,
    Discord = 2,
    Control = 4,
    RobloxSite = 8,
    RobloxUpdate = 16,
    Apex = 32,
    Pubg = 64,
    ControlBackup = 128,
    RobloxCover = 256,
    RobloxAvatar = 512,
    RobloxLaunch = 1024,
    Controls = Control | ControlBackup,
    Services = YouTube | Discord,
    Roblox = RobloxSite | RobloxUpdate,
    RobloxChecks = Roblox | RobloxCover | RobloxAvatar | RobloxLaunch,
    Minecraft = 2048,
    Fortnite = 4096,
    Valorant = 8192,
    League = 16384,
    Genshin = 32768,
    Dota = 65536,
    CounterStrike = 131072,
    Overwatch = 262144,
    WebGames = Overwatch,
    Archived = Minecraft | Fortnite | Valorant | League | Genshin | Dota | CounterStrike,
    Games = Roblox | Apex | Pubg | WebGames,
    YouTubeShort = 1 << 23,
    YouTubeVideo = 1 << 24,
    GoogleStatic = 1 << 25,
    CloudflareCdn = 1 << 27,
    DiscordSites = Discord,
    YouTubeSites = YouTube | YouTubeShort | YouTubeVideo,
    GoogleSites = ControlBackup | GoogleStatic,
    CloudflareSites = CloudflareCdn,
    MainSites = DiscordSites | YouTubeSites | GoogleSites | CloudflareSites
}

internal sealed class PresetResult
{
    internal readonly EngineRun Run;
    internal int HistoryAttempts, HistorySuccesses;
    internal string Reason;
    internal decimal? QualityScore;
    internal readonly PresetChoice Choice;
    internal readonly Reachable Checks;
    internal readonly NetworkReport Diagnostic;
    internal readonly NetworkReport Report;
    internal readonly bool PausedForNetwork;
    internal string Preset { get { return Choice == null ? null : Choice.DisplayName; } }

    internal PresetResult(EngineRun run, PresetChoice choice, Reachable checks, NetworkReport diagnostic = null,
        bool pausedForNetwork = false, NetworkReport report = null)
    {
        Run = run;
        Choice = choice;
        Checks = checks;
        Diagnostic = diagnostic;
        Report = report;
        PausedForNetwork = pausedForNetwork;
    }

    internal static string Describe(Reachable checks)
    {
        var sites = NetworkDiagnostics.SelectedProbes(Reachable.None)
            .Where(probe => (probe.Check & Reachable.MainSites) != 0).ToArray();
        int passed = sites.Count(probe => (probe.Check & checks) != 0);
        return "Основные адреса: " + passed + "/" + sites.Length;
    }
}

// Only messages intended for the user may be displayed in the overview and support report.
internal sealed class StartupIssue : InvalidOperationException
{
    internal StartupIssue(string message, Exception cause = null) : base(message, cause) { }
}

internal static class AutoPreset
{
    internal static async Task<PresetResult> PickAsync(string directory, string[] presets, Reachable games,
        bool logon, Action<string, string> progress, Action engineStarting, CancellationToken token,
        Reachable protectedChecks = Reachable.None, Action<PresetResult> measured = null, PresetAudit audit = null,
        bool full = false, Action<int, int> step = null,
        Func<NetworkReport, string, Task<DnsVerification>> offerDns = null, Action resetMeasured = null, bool rankOnly = false, string incumbent = null)
    {
        if (rankOnly)
        {
            if (!full || logon) throw new ArgumentException("Для рейтинга нужен полный тест.");
            offerDns = null;
        }
        Reachable probeGames = NetworkDiagnostics.IncludeProtectedGames(games, protectedChecks);
        Reachable expected = NetworkDiagnostics.Expected(games);
        string network = NetworkKey();
        string history = HistoryPath(network, games);
        string statsMode = null;
        var past = full ? ReadStats(ReadHistory(StatsPath(history, out statsMode)), presets) : null;
        bool hasRoblox = (games & Reachable.Roblox) != 0;
        PresetChoice previous = full ? null : FindPreviousWinner(network, games, presets);
        if (logon && previous == null) return null;
        bool fromRanking;
        string[] ordered = StartOrder(history, games, presets, !logon && !full, ref previous, out fromRanking);

        // Apex and PUBG use the same domain exclusions in every preset. Their checks
        // protect previously confirmed accessibility without requiring every ALT.
        Reachable target = expected & (Reachable.Services | Reachable.RobloxChecks | Reachable.WebGames);
        Func<Reachable, bool> useful = checks => (checks & expected) != 0 &&
            (checks & protectedChecks) == protectedChecks;
        var observed = new List<PresetResult>();
        Action<PresetResult> record = candidate =>
        {
            observed.Add(candidate);
            if (measured != null)
                measured(candidate);
        };
        Func<NetworkReport, Task<NetworkReport>> prompt = null;
        bool dnsChanged = false;
        if (offerDns != null && !logon)
        {
            prompt = async report =>
            {
                var ask = offerDns;
                offerDns = null;
                if (ask == null) return report;
                var outcome = await ask(report, network);
                if (outcome == null || !outcome.Accepted) return report;
                if (full) past = ReadStats(ReadHistory(StatsPath(history, out statsMode)), presets);
                dnsChanged = true;
                return outcome.Report;
            };
        }
        for (int index = 0; index < ordered.Length; index++)
        {
            string preset = ordered[index];
            progress(full ? "Полный тест ALT" : "Ищем рабочий ALT",
                preset + "\n" + (full ? "Проверка " : index == 0 && fromRanking ? "Лидер рейтинга · попытка " : "Попытка ") +
                    (index + 1) + " из " + ordered.Length);
            if (step != null) step(index + 1, ordered.Length);
            var choice = index == 0 && previous != null ? previous : new PresetChoice(preset);
            string script = choice.Donor == null ? null : choice.Compose(directory);
            if (choice.Donor != null && script == null) continue;
            var candidate = await TryPresetAsync(directory, choice, games, network, useful,
                checks => !full && (logon || (checks & expected) == expected),
                engineStarting, token, script, probeGames, record, audit, measurePing: full,
                offerDns: prompt);
            if (candidate != null && candidate.Run != null)
                return SaveSelected(history, candidate, games, audit, true);
            if (logon) return candidate;
            if (dnsChanged)
            {
                dnsChanged = false;
                previous = full ? null : FindPreviousWinner(network, games, presets);
                ordered = StartOrder(history, games, presets, !full, ref previous, out fromRanking);
                if (index == 0)
                {
                    // The first candidate was already verified with the new DNS.
                    ordered = new[] { preset }.Concat(ordered).Distinct().ToArray();
                }
                else
                {
                    observed.Clear();
                    if (resetMeasured != null) resetMeasured();
                    index = -1;
                }
            }
        }

        // Recheck the three best complete candidates only in an explicit full test.
        // Combine ICMP samples across rounds. Availability must hold in both.
        if (full)
        {
            foreach (var item in observed)
            {
                var old = past.FirstOrDefault(x => x.Name == item.Choice.Base);
                if (old != null) { item.HistoryAttempts = old.Attempts; item.HistorySuccesses = old.Successes; }
            }
            var finalists = Rank(observed, expected).Where(x => (x.Checks & expected) == expected &&
                x.Choice.Donor == null).Take(3).ToArray();
            foreach (var first in finalists)
            {
                progress("Проверяем лидеров", first.Preset + " · повторный замер");
                PresetResult again = null;
                await TryPresetAsync(directory, first.Choice, games, network, checks => true, checks => false,
                    engineStarting, token, probeGames: probeGames, measured: x => again = x, audit: audit, measurePing: true);
                token.ThrowIfCancellationRequested();
                CheckNetwork(network);
                if (again == null) { observed.Remove(first); continue; }
                var r = again.Report;
                r.DiscordPing = PingDiagnostics.Sample.Merge(first.Report.DiscordPing, r.DiscordPing);
                r.YouTubePing = PingDiagnostics.Sample.Merge(first.Report.YouTubePing, r.YouTubePing);
                r.ServicePing = r.DiscordPing == null || r.YouTubePing == null ? null :
                    (r.DiscordPing.Median + r.YouTubePing.Median) / 2;
                r.DohTime = PingDiagnostics.Sample.Merge(first.Report.DohTime, r.DohTime);
                observed[observed.IndexOf(first)] = new PresetResult(null, first.Choice,
                    first.Checks & again.Checks, report: r) {
                        HistoryAttempts = first.HistoryAttempts, HistorySuccesses = first.HistorySuccesses
                    };
            }
        }

        PresetResult[] orderedResults = Rank(observed, expected);
        // A cancelled recheck of the winner must also leave the previous ranking intact.
        Action publishRanking = delegate
        {
            if (!full || token.IsCancellationRequested) return;
            bool saved = SaveRanking(history, games, ordered, orderedResults);
            if (audit == null) return;
            audit.RankingSaved = saved;
            foreach (var item in orderedResults)
                if (item.Report.ServicePing.HasValue)
                {
                    audit.RankingPings[item.Choice.Base] = item.Report.ServicePing.Value;
                    audit.RankingQuality[item.Choice.Base] = item.Report.Quality();
                }
            if (!saved) audit.SaveFailed("рейтинг");
        };
        token.ThrowIfCancellationRequested();
        // A comparison must not start or remember the winner.
        if (rankOnly)
        {
            CheckNetwork(network);
            publishRanking();
            return null;
        }
        PresetResult[] ranked = orderedResults.Where(result => useful(result.Checks)).ToArray();
        if (ranked.Length == 0)
        {
            progress("Диагностика сети", "Перебраны все ALT. Проверяем сеть без пресета.");
            NetworkReport diagnostic = await NetworkDiagnostics.InspectAsync(probeGames, 2, token);
            if (audit != null)
                audit.Record("Проверка без пресета", diagnostic.Summary, diagnostic);
            CheckNetwork(network);
            publishRanking();
            return new PresetResult(null, null, diagnostic.Seen, diagnostic,
                diagnostic.NoInternet || diagnostic.Unstable || diagnostic.ServerErrors != Reachable.None,
                diagnostic);
        }

        // Only try custom rules after comparing every stock preset.
        if (!full && hasRoblox && CanTuneRoblox(ranked[0], protectedChecks))
        {
            var alternatives = new List<PresetResult>();
            PresetResult local = await TryRobloxRulesAsync(directory, ranked[0], ordered, games, probeGames,
                protectedChecks, target, network, progress, engineStarting, token, alternatives, measured, audit);
            if (local != null)
            {
                publishRanking();
                return SaveSelected(history, local, games, audit, true);
            }
            if (alternatives.Count != 0)
                ranked = Rank(ranked.Concat(alternatives), expected);
        }
        if (!full && games != Reachable.None && ranked[0].Choice.Donor == null &&
            (target & ~(ranked[0].Checks | ranked[0].Report.CdnWithoutAddress | ranked[0].Report.DnsFailures)) != 0)
        {
            PresetResult improved = await ImproveAsync(directory, ranked[0], observed, ordered, games, target,
                network, progress, engineStarting, token, probeGames, measured, audit);
            if (improved != null)
            {
                publishRanking();
                return SaveSelected(history, improved, games, audit, true);
            }
        }

        if (full && !PrioritizePing && incumbent != null && ranked[0].QualityScore.HasValue)
        {
            var current = ranked.FirstOrDefault(x => x.Choice.Base == incumbent && x.Choice.Donor == null &&
                (x.Checks & expected) == expected && x.QualityScore >= ranked[0].QualityScore - 0.5m);
            if (current != null) ranked = new[] { current }.Concat(ranked).Distinct().ToArray();
        }
        foreach (PresetResult candidate in ranked)
        {
            progress("Автоподбор", "Перепроверяем результат · " + candidate.Preset);
            Reachable required = candidate.Checks & expected;
            Func<Reachable, bool> preserves = checks => (checks & required) == required;
            string script = candidate.Choice.Donor == null ? null : candidate.Choice.Compose(directory);
            if (candidate.Choice.Donor != null && script == null)
                continue;
            PresetResult result = await TryPresetAsync(directory, candidate.Choice, games,
                network, preserves, preserves, engineStarting, token, script, probeGames: probeGames, measured: measured,
                audit: audit);
            if (result != null && result.Run != null)
            {
                publishRanking();
                return SaveSelected(history, result, games, audit, !full);
            }
        }

        publishRanking();
        return new PresetResult(null, null, Reachable.None);
    }

    internal static async Task<PresetResult> StartChoiceAsync(string directory, PresetChoice choice, Reachable games,
        Reachable probeGames, Reachable required, bool keepDespiteChecks, Action engineStarting, CancellationToken token,
        PresetAudit audit = null)
    {
        string network = NetworkKey();
        if (choice.IsRobloxRule && (games & Reachable.Roblox) == 0)
            choice = new PresetChoice(choice.Base);
        string script = choice.Donor == null ? null : choice.Compose(directory);
        if (choice.Donor != null && script == null)
            throw new InvalidOperationException("Не удалось собрать сохранённый персональный пресет.");
        return await TryPresetAsync(directory, choice, games, network, checks => true,
            checks => keepDespiteChecks || ((checks & required) == required &&
                (checks & NetworkDiagnostics.Expected(games)) != 0),
            engineStarting, token, script, probeGames, audit: audit);
    }

    internal static async Task<PresetResult> StartNamedAsync(string directory, NamedProfile profile,
        Action<string, string> progress, Action engineStarting, CancellationToken token, PresetAudit audit = null)
    {
        string network = NetworkKey();
        PresetChoice choice = profile.Choice;
        string script = choice.Donor == null ? null : choice.Compose(directory);
        if (choice.Donor != null && script == null)
            throw new InvalidOperationException("Не удалось собрать комбинацию из штатных пресетов этого профиля.");
        progress("Проверяем профиль", profile.Name + "\n" + choice.DisplayName);
        Func<Reachable, bool> healthy = checks => (checks & NetworkDiagnostics.Expected(profile.Games)) != 0;
        PresetResult result = await TryPresetAsync(directory, choice, profile.Games, network, healthy, healthy,
            engineStarting, token, script, audit: audit);
        if (result != null)
            return result;

        NetworkReport report = await NetworkDiagnostics.InspectAsync(profile.Games, 2, token);
        if (audit != null)
            audit.Record("Проверка без пресета", report.Summary, report);
        CheckNetwork(network);
        return new PresetResult(null, null, report.Seen, report,
            report.NoInternet || report.Unstable || report.ServerErrors != Reachable.None);
    }



    private static PresetResult SaveSelected(string history, PresetResult result, Reachable games, PresetAudit audit, bool reused)
    {
        if (!SaveHistory(history, result, games, reused)) if (audit != null) audit.SaveFailed("историю ALT");
        return result;
    }

    private static bool CanTuneRoblox(PresetResult baseline, Reachable required)
    {
        return baseline != null && (baseline.Choice.Donor == null || baseline.Choice.IsRobloxRule) &&
            (baseline.Checks & required) == required &&
            (Reachable.RobloxChecks & ~(baseline.Checks | baseline.Report.Unclear |
                baseline.Report.CdnWithoutAddress | baseline.Report.DnsFailures)) != 0;
    }

    private static async Task<PresetResult> TryRobloxRulesAsync(string directory, PresetResult baseline,
        string[] ordered, Reachable games, Reachable probeGames, Reachable required, Reachable target,
        string network, Action<string, string> progress, Action engineStarting, CancellationToken token,
        List<PresetResult> improvements, Action<PresetResult> measured, PresetAudit audit)
    {
        const int maxAttempts = 3;
        Reachable preserve = required | (baseline.Checks & NetworkDiagnostics.Expected(games));
        Reachable missing = Reachable.RobloxChecks & ~(baseline.Checks | baseline.Report.Unclear |
            baseline.Report.CdnWithoutAddress);
        Func<Reachable, bool> improves = checks => (checks & preserve) == preserve && (checks & missing) != 0;
        var tried = new HashSet<string>(StringComparer.Ordinal);
        foreach (string donor in ordered)
        {
            if (tried.Count == maxAttempts)
                break;
            if (donor == baseline.Choice.Base || donor == baseline.Choice.Donor)
                continue;
            token.ThrowIfCancellationRequested();
            var choice = new PresetChoice(baseline.Choice.Base, donor, PresetChoice.RobloxTls);
            string script = choice.Compose(directory);
            if (script == null || !tried.Add(script))
                continue;
            progress("Подбираем правило Roblox", choice.Base + "\nСтратегия HTTPS из " + donor);
            PresetResult result = await TryPresetAsync(directory, choice, games, network, improves,
                checks => (checks & target) == target, engineStarting, token, script, probeGames, measured, audit);
            if (result == null)
                continue;
            if (result.Run != null)
                return result;
            improvements.Add(result);
        }
        return null;
    }

    private static async Task<PresetResult> ImproveAsync(string directory, PresetResult best,
        List<PresetResult> observed, string[] ordered, Reachable games, Reachable target, string network,
        Action<string, string> progress, Action engineStarting, CancellationToken token, Reachable probeGames,
        Action<PresetResult> measured, PresetAudit audit)
    {
        const int maxAttempts = 6;
        Reachable missing = target & ~(best.Checks | best.Report.CdnWithoutAddress);
        Reachable expected = NetworkDiagnostics.Expected(games);
        Reachable requiredBaseline = best.Checks & expected;
        Func<Reachable, bool> improves = checks =>
            (checks & requiredBaseline) == requiredBaseline && (checks & missing) != 0;
        var tried = new HashSet<string>(StringComparer.Ordinal);
        var improvements = new List<PresetResult>();
        var options = observed.OrderByDescending(result => Score(result.Checks & missing))
            .Select(donor => donor.Choice.Base).Concat(ordered).Distinct()
            .SelectMany(donor => PresetChoice.Improve(best.Choice.Base, donor, missing));
        foreach (PresetChoice choice in options)
        {
            if (tried.Count == maxAttempts)
                break;
            token.ThrowIfCancellationRequested();
            string script = choice.Compose(directory);
            if (script == null || !tried.Add(script))
                continue;
            progress("Персональный подбор", string.Format("Попытка {0} из {1} · {2}",
                tried.Count, maxAttempts, choice.Base));
            PresetResult result = await TryPresetAsync(directory, choice, games, network, improves,
                checks => (checks & target) == target && improves(checks), engineStarting, token, script,
                probeGames, measured, audit);
            if (result == null)
                continue;
            if (result.Run != null)
                return result;
            improvements.Add(result);
        }

        foreach (PresetResult candidate in improvements.OrderByDescending(result => Score(result.Checks)))
        {
            token.ThrowIfCancellationRequested();
            string script = candidate.Choice.Compose(directory);
            if (script == null)
                continue;
            progress("Персональный подбор", "Перепроверяем улучшенный результат.");
            Reachable required = candidate.Checks & expected;
            Func<Reachable, bool> preserves = checks => (checks & required) == required;
            PresetResult result = await TryPresetAsync(directory, candidate.Choice, games, network,
                preserves, preserves, engineStarting, token, script, probeGames, measured, audit);
            if (result != null && result.Run != null)
                return result;
        }
        return null;
    }

    // Group adjacent readings before sorting. A pairwise tolerance comparator
    // would be non-transitive and could make the winner depend on input order.
    private static Dictionary<long, long> PingBands(IEnumerable<long> readings)
    {
        var bands = new Dictionary<long, long>();
        long first = 0, previous = 0;
        foreach (long ms in readings.Distinct().OrderBy(v => v))
        {
            if (bands.Count == 0 || ms - previous > 5) first = ms;
            bands[ms] = first;
            previous = ms;
        }
        return bands;
    }

    private static decimal Speed(decimal milliseconds, decimal halfPointsAt)
    {
        return halfPointsAt / (halfPointsAt + milliseconds);
    }

    private static IEnumerable<PresetResult> RankByPing(PresetResult[] group, Reachable expected)
    {
        bool comparePing = group.All(item => item.Report.ServicePing.HasValue);
        foreach (var item in group) { item.Report.ComparePing = comparePing; item.QualityScore = null; }
        bool samples = comparePing && group.All(x => x.Report.DiscordPing != null && x.Report.YouTubePing != null);
        bool doh = group.All(x => x.Report.DohTime != null && x.Report.DohTime.Median.HasValue);
        bool history = group.All(x => x.HistoryAttempts >= 3);
        Func<PresetResult, decimal[]> keys = x => new decimal[] {
            comparePing ? x.Report.ServicePing.Value : 0,
            samples ? -(decimal)(x.Report.DiscordPing.Received + x.Report.YouTubePing.Received) /
                (x.Report.DiscordPing.Sent + x.Report.YouTubePing.Sent) : 0,
            samples ? (x.Report.DiscordPing.Jitter.Value + x.Report.YouTubePing.Jitter.Value) : 0,
            x.Report.MedianHttps(expected),
            doh ? -(decimal)x.Report.DohTime.Received / x.Report.DohTime.Sent : 0,
            doh ? x.Report.DohTime.Median.Value : 0,
            history ? -(decimal)x.HistorySuccesses / x.HistoryAttempts : 0
        };
        var entries = group.Select(x => new { Item = x, Values = keys(x) }).ToArray();
        var sorted = entries.OrderBy(x => x.Values, Comparer<decimal[]>.Create((a,b) => {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
            return 0;
        })).ToArray();
        string[] reasons = { "ниже пинг сайтов", "меньше пропусков ICMP", "меньше джиттер",
            "быстрее HTTPS", "больше ответов DoH", "быстрее DoH", "выше доля успешных запусков" };
        for (int i = 0; i < sorted.Length; i++)
        {
            var current = sorted[i];
            current.Item.Reason = "Других ALT с такой доступностью нет.";
            if (sorted.Length == 1) continue;
            var other = sorted[i == 0 ? 1 : 0];
            int key = -1;
            for (int j = 0; j < reasons.Length; j++)
                if (current.Values[j] != other.Values[j]) { key = j; break; }
            current.Item.Reason = key < 0 ? "Равные показатели. Сохранён порядок проверки." :
                (i == 0 ? "Преимущество перед следующим ALT — " : "У лидера группы ") + reasons[key] + ".";
        }
        return sorted.Select(x => x.Item);
    }

    private static IEnumerable<PresetResult> RankQuality(PresetResult[] group, Reachable expected)
    {
        bool ping = group.All(x => x.Report.ServicePing.HasValue);
        bool samples = ping && group.All(x => x.Report.DiscordPing != null && x.Report.YouTubePing != null &&
            x.Report.DiscordPing.Jitter.HasValue && x.Report.YouTubePing.Jitter.HasValue);
        bool https = group.All(x => x.Report.MedianHttps(expected) != long.MaxValue);
        bool doh = group.All(x => x.Report.DohTime != null && x.Report.DohTime.Median.HasValue);
        bool history = group.All(x => x.HistoryAttempts >= 3);
        var bands = PingBands(group.Where(x => x.Report.ServicePing.HasValue).Select(x => x.Report.ServicePing.Value));
        int[] weights = { ping ? 35 : 0, samples ? 25 : 0, samples ? 15 : 0,
            https ? 15 : 0, history ? 5 : 0, doh ? 5 : 0 };
        string[] labels = { "Пинг", "Ответы ICMP", "Джиттер", "HTTPS", "История", "DoH" };
        int max = weights.Sum();
        var entries = group.Select(x =>
        {
            var r = x.Report;
            r.ComparePing = ping;
            var a = r.DiscordPing;
            var b = r.YouTubePing;
            // Each service needs at least two of four replies for a usable median.
            decimal replies = samples ? (decimal)(a.Received + b.Received) / (a.Sent + b.Sent) : 0;
            decimal[] points = {
                ping ? weights[0] * Speed(bands[r.ServicePing.Value], 100) : 0,
                weights[1] * Math.Max(0m, 2 * replies - 1),
                samples ? weights[2] * Speed((a.Jitter.Value + b.Jitter.Value) / 2m, 15) : 0,
                https ? weights[3] * Speed(r.MedianHttps(expected), 500) : 0,
                history ? weights[4] * (decimal)x.HistorySuccesses / x.HistoryAttempts : 0,
                doh ? weights[5] * Speed(r.DohTime.Median.Value, 150) * r.DohTime.Received / r.DohTime.Sent : 0
            };
            x.QualityScore = max == 0 ? (decimal?)null : Math.Round(100m * points.Sum() / max, 2);
            return new { Item = x, Points = points };
        }).OrderByDescending(x => x.Item.QualityScore)
          .ThenByDescending(x => x.Points[1]).ThenByDescending(x => x.Points[2]).ToArray();

        string[] advantages = { "ниже пинг сайтов", "меньше пропусков ICMP", "меньше джиттер",
            "быстрее HTTPS", "выше доля успешных проверок", "лучше результат DoH" };
        for (int i = 0; i < entries.Length; i++)
        {
            var current = entries[i];
            var item = current.Item;
            item.Reason = "Других ALT с такой доступностью нет.";
            if (entries.Length > 1)
            {
                var other = entries[i == 0 ? 1 : 0];
                var leader = i == 0 ? current : other;
                var second = i == 0 ? other : current;
                int key = Enumerable.Range(0, weights.Length)
                    .OrderByDescending(k => leader.Points[k] - second.Points[k]).First();
                if (leader.Item.QualityScore == second.Item.QualityScore)
                    key = leader.Points[1] != second.Points[1] ? 1 : leader.Points[2] != second.Points[2] ? 2 : -1;
                item.Reason = key < 0 ? "Равные баллы и стабильность. Сохранён порядок проверки." :
                    (i == 0 ? "Главное преимущество перед следующим ALT — " : "У лидера группы ") + advantages[key] + ".";
            }
            if (max == 0) { item.Reason += " Нет общих замеров."; continue; }
            item.Reason += "\nКачество " + item.QualityScore.Value.ToString("0.00") + "/100. Баллы до пересчёта из " + max + " в 100.\n" +
                string.Join(" · ", Enumerable.Range(0, weights.Length).Where(k => weights[k] > 0)
                    .Select(k => labels[k] + " " + current.Points[k].ToString("0.##") + "/" + weights[k])) +
                (ping ? "\nСоседние замеры пинга с разницей до 5 мс получают одинаковые баллы." : "");
        }
        return entries.Select(x => x.Item);
    }

    internal static PresetResult[] Rank(IEnumerable<PresetResult> candidates, Reachable expected)
    {
        return Rank(candidates, expected, PrioritizePing);
    }

    private static PresetResult[] Rank(IEnumerable<PresetResult> candidates, Reachable expected, bool ping)
    {
        var ranked = candidates.GroupBy(item => Score(item.Checks & expected))
            .OrderByDescending(group => group.Key)
            .SelectMany(group =>
            {
                return ping ? RankByPing(group.ToArray(), expected) : RankQuality(group.ToArray(), expected);
            }).ToArray();
        if (ranked.Length > 0)
            foreach (var item in ranked)
            {
                int count = Score(item.Checks & expected);
                item.Reason = "Доступно адресов " + count + " из " + Score(expected) + ". " +
                    (count < Score(ranked[0].Checks & expected) ? "У лидера больше доступных адресов. " : "") + item.Reason;
            }
        return ranked;
    }

    private static int Score(Reachable checks)
    {
        return NetworkDiagnostics.SelectedProbes(Reachable.Games)
            .Count(probe => (probe.Check & checks) != 0);
    }

    private static async Task<PresetResult> TryPresetAsync(string directory, PresetChoice choice, Reachable games,
        string network, Func<Reachable, bool> acceptsChecks, Func<Reachable, bool> keepChecks,
        Action engineStarting, CancellationToken token, string script = null, Reachable? probeGames = null,
        Action<PresetResult> measured = null, PresetAudit audit = null, bool measurePing = false,
        Func<NetworkReport, Task<NetworkReport>> offerDns = null)
    {
        token.ThrowIfCancellationRequested();
        CheckNetwork(network);
        if (ExternalFlowseal.Detect().BlocksStart)
            throw new StartupIssue("Обнаружен другой Flowseal. Закройте другую копию и повторите подбор.");

        engineStarting();
        if (audit != null) audit.StartAttempt(choice.Base);
        EngineRun run = script == null ? EngineRun.Start(directory, choice.Base, games) :
            EngineRun.StartPersonal(directory, script, games);
        if (run == null)
        {
            if (audit != null)
                audit.Record(choice.DisplayName, "Не удалось запустить процесс.", null);
            return null;
        }
        bool keep = false;
        try
        {
            NetworkReport report = await ProbePresetAsync(run, probeGames ?? games,
                measured == null ? acceptsChecks : new Func<Reachable, bool>(_ => true), token);
            if (report != null && offerDns != null &&
                (report.DnsFailures & NetworkDiagnostics.Expected(games)) != 0)
            {
                CheckNetwork(network);
                report = await offerDns(report);
                token.ThrowIfCancellationRequested();
            }
            if (measurePing && report != null && (report.Stable & Reachable.Services) == Reachable.Services)
            {
                var ping = PingDiagnostics.ServicePingAsync(token, report);
                report.DohTime = await MeasureActiveDohAsync(token);
                report.ServicePing = await ping;
                token.ThrowIfCancellationRequested();
            }
            Reachable checks = report == null ? Reachable.None : report.Stable;
            CheckNetwork(network);
            bool running = report != null && !run.HasExited && run.HasRunningEngine();
            if (running && measured != null)
            {
                measured(new PresetResult(null, choice, checks, report: report));
                if (choice.Donor == null)
                {
                    var expected = NetworkDiagnostics.Expected(games);
                    if (!RecordAttempt(HistoryPath(network, games), choice.Base, (checks & expected) == expected))
                        if (audit != null) audit.SaveFailed("статистику");
                }
            }
            bool qualifies = running && acceptsChecks(checks);
            keep = qualifies && keepChecks(checks);
            if (audit != null)
            {
                string title = choice.DisplayName + (choice.Donor == null ? "" :
                    " · " + choice.Block + " из " + choice.Donor);
                audit.Record(title, keep ? "ALT запущен. Результаты проверок ниже." : !running ? "Движок не остался запущен" :
                    qualifies ? "Оценён, не применён на этом шаге" : "Условия проверки не выполнены", report);
            }
            if (!keep)
                await StopCandidateAsync(run);
            return qualifies ? new PresetResult(keep ? run : null, choice, checks, report: report) : null;
        }
        finally
        {
            if (!keep)
                run.Dispose();
        }
    }

    private static async Task<NetworkReport> ProbePresetAsync(EngineRun run, Reachable games,
        Func<Reachable, bool> acceptsChecks, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        while (!run.HasExited && !run.HasRunningEngine() && elapsed.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(150, token);
        if (run.HasExited || !run.HasRunningEngine())
            return null;

        await Task.Delay(350, token);
        NetworkProbe[] probes = NetworkDiagnostics.SelectedProbes(games);
        var rounds = new List<ProbeReading[]> { await NetworkDiagnostics.MeasureAsync(probes, token) };
        var report = new NetworkReport(probes, rounds);
        if (!acceptsChecks(report.Stable))
            return report;
        rounds.Add(await NetworkDiagnostics.MeasureAsync(probes, token));
        return new NetworkReport(probes, rounds);
    }

    private static async Task StopCandidateAsync(EngineRun run)
    {
        if (run.HasExited && !run.HasRunningEngine())
            return;
        run.Stop();
        var elapsed = Stopwatch.StartNew();
        while ((!run.HasExited || run.HasRunningEngine()) && elapsed.Elapsed < TimeSpan.FromSeconds(4))
            await Task.Delay(100);
        if (!run.HasExited || run.HasRunningEngine())
            throw new InvalidOperationException("Движок не успел завершиться. Подбор остановлен.");
    }

    internal static void CheckNetwork(string initial)
    {
        if (initial != NetworkKey())
            throw new StartupIssue("Сеть изменилась. Повторите проверку подключения.");
    }

    internal static string NetworkKey()
    {
        var routes = new List<string>();
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up)
                continue;
            IPInterfaceProperties properties = adapter.GetIPProperties();
            foreach (GatewayIPAddressInformation gateway in properties.GatewayAddresses)
            {
                if (!gateway.Address.Equals(IPAddress.Any) && !gateway.Address.Equals(IPAddress.IPv6Any))
                    routes.Add(adapter.Id + "|" + gateway.Address + "|" + properties.DnsSuffix);
            }
        }
        if (routes.Count == 0)
            return null;
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(
                string.Join("\n", routes.OrderBy(route => route, StringComparer.Ordinal))))).Replace("-", "");
    }

    private static string[] ReadHistory(string path)
    {
        return ReadForUpdate(path) ?? new string[0];
    }

    private static string[] ReadForUpdate(string path)
    {
        if (path == null) return new string[0];
        try { return File.ReadAllLines(path); }
        catch (FileNotFoundException) { return new string[0]; }
        catch (DirectoryNotFoundException) { return new string[0]; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static string PresetName(string entry)
    {
        return entry.Split('\t', '|')[0];
    }

    private static string HistoryPath(string network, Reachable games)
    {
        return network == null ? null : Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory,
            "FlowsealPortable", "history-1.0.7", network + (games == Reachable.None ? "" : "-" + (int)games) + ".txt");
    }

    private sealed class AltStats
    {
        internal string Name;
        internal int Attempts, Successes;
        internal DateTime LastSuccess;
    }

    private static async Task<PingDiagnostics.Sample> MeasureActiveDohAsync(CancellationToken token)
    {
        try
        {
            var dns = DnsNetworkSwitch.Load();
            if (dns == null || DnsMode(dns) == null) return null;
            var provider = RobloxDnsAlternative.Resolvers.FirstOrDefault(r => r.Name == dns.Provider);
            if (provider != null)
                return await Task.Run(() => LocalDoh.Benchmark(provider, 3, token), token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { /* Optional timing must not interrupt ALT recovery. */ }
        return null;
    }

    internal static string DnsMode(DnsNetworkSwitch dns)
    {
        if (dns != null && (!dns.Confirmed || !dns.CurrentAdapter() || dns.Plain)) return null;
        return DnsModeLabel(dns);
    }

    internal static string DnsModeLabel(DnsNetworkSwitch dns)
    {
        return dns == null ? "DNS Windows" : dns.Provider + (dns.Local ? " · локальный DoH" : " · DoH");
    }

    // Keep the last ALT, but don't mix rankings or success counts across probe sets.
    private const string ProbeSet = ".v4";
    private const string RankingSuffix = ProbeSet + ".ranking.txt";

    private static string StatsPath(string history, out string mode)
    {
        mode = null;
        if (history == null) return null;
        try { mode = DnsMode(DnsNetworkSwitch.Load()); }
        catch (Exception) { return null; }
        if (mode == null) return null;
        var key = mode.Replace(" · ", "-").Replace(" ", "-");
        return Path.ChangeExtension(history, ProbeSet + ".stats-" + key + ".txt");
    }

    private static List<AltStats> ReadStats(string[] lines, string[] presets)
    {
        var items = new List<AltStats>();
        foreach (var line in lines.Take(24))
        {
            var fields = line.Split('\t');
            int attempts, successes;
            long ticks;
            if (fields.Length != 4 || (presets != null && !presets.Contains(fields[0])) ||
                items.Any(s => s.Name == fields[0]) || !int.TryParse(fields[1], out attempts) ||
                !int.TryParse(fields[2], out successes) || !long.TryParse(fields[3], out ticks) ||
                attempts < 1 || attempts >= int.MaxValue || successes < 0 || successes > attempts ||
                ticks < 0 || ticks > DateTime.MaxValue.Ticks) continue;
            items.Add(new AltStats { Name = fields[0], Attempts = attempts, Successes = successes,
                LastSuccess = new DateTime(ticks, DateTimeKind.Utc) });
        }
        return items;
    }

    private static bool RecordAttempt(string history, string name, bool success)
    {
        string mode;
        string path = StatsPath(history, out mode);
        if (path == null) return true;
        var lines = ReadForUpdate(path);
        if (lines == null) return false;
        var items = ReadStats(lines, null);
        var item = items.FirstOrDefault(s => s.Name == name);
        if (item == null)
        {
            item = new AltStats { Name = name };
            items.Add(item);
        }
        item.Attempts++;
        if (success)
        {
            item.Successes++;
            item.LastSuccess = DateTime.UtcNow;
        }
        return WriteReport(path, items.Select(s => string.Join("\t", s.Name, s.Attempts, s.Successes, s.LastSuccess.Ticks)));
    }

    internal sealed class Backup
    {
        internal PresetChoice Choice;
        internal Reachable Games;
        internal string Mode;
        internal RobloxDnsAlternative.Resolver Resolver;
        internal string Summary { get { return Choice.DisplayName + " · Игры: " + GameProfiles.Names(Games) + " · " + Mode; } }
    }

    private static string BackupPath(string network)
    {
        var path = HistoryPath(network, Reachable.None);
        return path == null ? null : Path.ChangeExtension(path, ".backup.txt");
    }

    internal static bool SaveBackup(string network, PresetChoice choice, Reachable games, string mode)
    {
        string path = BackupPath(network);
        if (path == null || mode == null) return false;
        string row = string.Join("\t", choice.HistoryValue, (int)games, mode);
        return WriteReport(path, new[] { row }) && ReadHistory(path).FirstOrDefault() == row;
    }

    internal static Backup LoadBackup(string network, string[] presets, out string error)
    {
        error = null;
        string path = BackupPath(network);
        if (path == null) return null;
        string row;
        try { row = File.ReadLines(path).FirstOrDefault(); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (IOException) { error = "Не удалось прочитать резерв."; return null; }
        catch (UnauthorizedAccessException) { error = "Нет доступа к файлу резерва."; return null; }
        error = "Резерв повреждён или несовместим с текущими настройками.";
        if (row == null) return null;
        var fields = row.Split('\t');
        int flags;
        if (fields.Length != 3 || !int.TryParse(fields[1], out flags) || (flags & ~(int)Reachable.Games) != 0)
            return null;
        var choice = PresetChoice.FromHistory(fields[0], presets);
        var games = (Reachable)flags;
        if (choice == null || (choice.IsRobloxRule && (games & Reachable.Roblox) == 0)) return null;
        if (games != GameProfiles.Catalog.Where(g => (games & g.Checks) != 0)
            .Aggregate(Reachable.None, (all, game) => all | game.Checks)) return null;
        var resolver = RobloxDnsAlternative.Resolvers.FirstOrDefault(r =>
            fields[2] == r.Name + (DnsNetworkSwitch.LegacyWindows ? " · локальный DoH" : " · DoH"));
        if (resolver == null && fields[2] != "DNS Windows") return null;
        error = null;
        return new Backup { Choice = choice, Games = games, Mode = fields[2], Resolver = resolver };
    }

    // A winner for other games is only a candidate. PickAsync checks the entire new set.
    private static PresetChoice FindPreviousWinner(string network, Reachable games, string[] presets)
    {
        if (network == null) return null;
        try
        {
            var folder = new DirectoryInfo(Path.GetDirectoryName(HistoryPath(network, games)));
            if (!folder.Exists) return null;
            foreach (var file in folder.GetFiles("*.txt").OrderByDescending(f => f.Name.StartsWith(network + "-") || f.Name == network + ".txt").ThenByDescending(f => f.LastWriteTimeUtc))
            {
                string name = Path.GetFileNameWithoutExtension(file.Name);
                if (name.Contains(".")) continue;
                string first = ReadHistory(file.FullName).FirstOrDefault();
                if (first == null) continue;
                string[] fields = first.Split('\t');
                if (fields.Length != 3 || (fields[2] != "full-v2" && fields[2] != "reuse-v2")) continue;
                var choice = PresetChoice.FromHistory(fields[0], presets);
                if (choice != null)
                    return choice.IsRobloxRule && (games & Reachable.Roblox) == 0 ? new PresetChoice(choice.Base) : choice;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    private static string RankingPath(string history)
    {
        return history == null ? null : Path.ChangeExtension(history, RankingSuffix);
    }

    internal static bool PrioritizePing { get; private set; }
    internal static void LoadRankingPreference()
    {
        PrioritizePing = Preferences.Read("ranking-mode") == "ping";
    }
    internal static bool SaveRankingPreference(bool ping)
    {
        if (!Preferences.Save("ranking-mode", ping ? "ping" : "balanced")) return false;
        PrioritizePing = ping;
        return true;
    }
    private static string ModeName(bool ping) { return ping ? "Приоритет пинга" : "Баланс качества"; }
    internal static string RankingMode { get { return ModeName(PrioritizePing); } }
    internal static string RankingRule
    {
        get { return Rule(PrioritizePing); }
    }

    private static string Rule(bool ping)
    {
        return ping ? "Далее по порядку — пинг, пропуски ICMP, джиттер, HTTPS, DoH и история." :
            "Качество ALT · допуск 5 мс · веса 35/25/15/15/5/5.";
    }

    private const string OtherMode = "=== ALT v5 ===";

    internal static bool Fresh(string header)
    {
        DateTime time;
        var parts = header.Split('·');
        if (parts.Length < 2 || !DateTime.TryParseExact(parts[1].Trim(), "dd.MM.yyyy HH:mm",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out time))
            return false;
        var age = DateTime.UtcNow - time.ToUniversalTime();
        return age >= TimeSpan.Zero && age < TimeSpan.FromDays(7);
    }

    private static string[] RankingLines(string path)
    {
        var all = ReadHistory(path);
        int at = Array.IndexOf(all, OtherMode);
        if (at < 0) return all;
        var first = all.Take(at).ToArray();
        return first.Any(x => x.Contains(RankingRule)) ? first : all.Skip(at + 1).ToArray();
    }

    private static string[] RankingOrder(string history)
    {
        var lines = RankingLines(RankingPath(history));
        int separator = Array.IndexOf(lines, "");
        if (separator <= 0 || lines.Length <= separator + 1 || !Fresh(lines[separator + 1])) return new string[0];

        bool confirmed;
        string dns = DnsLabel(out confirmed);
        if (!confirmed || !lines.Skip(separator + 1).Contains(dns) || !lines.Any(line => line.Contains(RankingRule))) return new string[0];
        return lines.Take(separator).ToArray();
    }

    private static string[] StartOrder(string history, Reachable games, string[] presets,
        bool useStatistics, ref PresetChoice previous, out bool fromRanking)
    {
        fromRanking = false;
        string[] entries = ReadHistory(history);
        // Only a live configuration supplies protected checks. History can be stale on a new connection.
        var ranking = RankingOrder(history);
        string[] ordered = entries.Take(1).Select(PresetName).Concat(ranking)
            .Concat(entries.Select(PresetName)).Where(presets.Contains).Concat(presets).Distinct().ToArray();
        if (previous != null)
            ordered = new[] { previous.Base }.Concat(ordered).Distinct().ToArray();

        if (!useStatistics) return ordered;
        string mode;
        var leader = ranking.Length != 0 && presets.Contains(ranking[0]) ? ranking[0] : null;
        var reliable = ReadStats(ReadHistory(StatsPath(history, out mode)), presets).Where(s => s.Successes > 0)
            .OrderByDescending(s => s.Successes / (s.Attempts + 1.0))
            .ThenByDescending(s => s.LastSuccess).ToArray();
        if (leader != null)
        {
            fromRanking = true;
            previous = null;
            Preferences.Record("Первым · " + leader + " · рейтинг за последние 7 дней");
            return new[] { leader }.Concat(reliable.Select(s => s.Name)).Concat(ordered).Distinct().ToArray();
        }
        if (reliable.Length != 0)
        {
            var first = reliable[0];
            ordered = reliable.Select(s => s.Name).Concat(ordered).Distinct().ToArray();
            if (previous != null && (previous.Base != first.Name || previous.Donor != null)) previous = null;
            Preferences.Record(string.Format("Первым · {0} · полных успехов {1} из {2} · последний {3:dd.MM.yyyy HH:mm} · {4} · {5}",
                first.Name, first.Successes, first.Attempts, first.LastSuccess.ToLocalTime(),
                GameProfiles.Names(games), mode));
        }
        else if (previous != null)
            Preferences.Record("Первым · " + previous.Base + " · сохранённый вариант, пока нет статистики для этих условий");
        return ordered;
    }

    internal static async Task<PresetResult> RepairAsync(string directory, string[] presets, Reachable games,
        ISet<string> skipped, Action<string,string> progress, Action starting, CancellationToken token, PresetAudit audit)
    {
        string network = NetworkKey();
        var order = RankingOrder(HistoryPath(network, games))
            .Where(presets.Contains).Concat(presets).Distinct().Where(x => !skipped.Contains(x)).ToArray();
        Reachable expected = NetworkDiagnostics.Expected(games);
        for (int i = 0; i < order.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            progress("Ищем рабочий ALT", order[i] + "\nПопытка " + (i+1) + " из " + order.Length);
            var candidate = await TryPresetAsync(directory, new PresetChoice(order[i]), games, network,
                checks => (checks & expected) == expected, checks => true, starting, token, audit: audit);
            skipped.Add(order[i]);
            if (candidate != null && candidate.Run != null) return candidate;
        }
        return null;
    }

    internal static void Remember(PresetResult candidate, Reachable games, PresetAudit audit)
    {
        SaveSelected(HistoryPath(NetworkKey(), games), candidate, games, audit, true);
    }

    internal static string DescribeRanking(Reachable games)
    {
        string source;
        return DescribeRanking(games, out source);
    }

    internal static string DescribeRanking(Reachable games, out string source)
    {
        source = null;
        string network = NetworkKey();
        if (network == null) return "";
        string path = RankingPath(HistoryPath(network, games));
        string report = ReadRankingReport(path);
        if (report.Length != 0) return report;

        try
        {
            var folder = new DirectoryInfo(Path.GetDirectoryName(path));
            if (!folder.Exists) return "";
            foreach (var file in folder.GetFiles("*" + RankingSuffix)
                .OrderByDescending(f => f.Name.StartsWith(network + ".") || f.Name.StartsWith(network + "-"))
                .ThenByDescending(f => f.LastWriteTimeUtc))
            {
                report = ReadRankingReport(file.FullName);
                if (report.Length == 0) continue;
                source = file.Name.StartsWith(network + ".") || file.Name.StartsWith(network + "-") ?
                    "Другой набор игр" : "Другая сеть";
                return report;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "";
    }

    internal static string LastTest()
    {
        try
        {
            string folder = Path.GetDirectoryName(HistoryPath("local", Reachable.None));
            if (!Directory.Exists(folder)) return "";
            foreach (var file in new DirectoryInfo(folder).GetFiles("*" + RankingSuffix)
                .Where(f => f.Length <= 1024*1024).OrderByDescending(f => f.LastWriteTimeUtc))
            {
                string report = string.Join("\n", ReadHistory(file.FullName).TakeWhile(x => x != OtherMode)
                    .SkipWhile(x => x != "").Skip(1));
                if (report.StartsWith("Полный тест · ")) return report;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "";
    }

    private static string ReadRankingReport(string path)
    {
        return string.Join("\n", RankingLines(path).SkipWhile(line => line.Length != 0).Skip(1));
    }

    internal static string DnsLabel()
    {
        bool confirmed;
        return DnsLabel(out confirmed);
    }

    private static string DnsLabel(out bool confirmed)
    {
        confirmed = false;
        try
        {
            var change = DnsNetworkSwitch.Load();
            if (change == null)
            {
                confirmed = true;
                return "DNS приложения · без изменения";
            }
            if (!change.Confirmed) return "DNS приложения · смена не завершена";
            confirmed = change.CurrentAdapter();
            return "DNS приложения · " + (confirmed ? change.Name : "адаптер или DNS изменился");
        }
        catch (Exception) { return "DNS приложения · неизвестно"; }
    }

    private static readonly HashSet<string> failedRankings = new HashSet<string>();

    internal static bool RankingSaveFailed(Reachable games)
    {
        return failedRankings.Contains(RankingPath(HistoryPath(NetworkKey(), games)));
    }

    private static bool SaveRanking(string history, Reachable games, string[] presets, PresetResult[] results)
    {
        var path = RankingPath(history);
        var prior = ReadRankingReport(path);
        var stamp = DateTime.Now;
        string dns = DnsLabel();
        bool mode = PrioritizePing;
        var first = FormatRanking(games, presets, results, prior, mode, stamp, dns).ToArray();
        // Both views use identical measurements and pre-test statistics. No settings change.
        var copies = results.Select(x => new PresetResult(null, x.Choice, x.Checks, report: x.Report) {
            HistoryAttempts = x.HistoryAttempts, HistorySuccesses = x.HistorySuccesses
        });
        var alternate = Rank(copies, NetworkDiagnostics.Expected(games), !mode);
        var second = FormatRanking(games, presets, alternate, prior, !mode, stamp, dns).ToArray();
        if (path != null && WriteReport(path, first.Concat(new[] { OtherMode }).Concat(second)))
        {
            failedRankings.Remove(path);
            return true;
        }
        failedRankings.Add(path);
        return false;
    }

    private static string Change(string details, string site, PingDiagnostics.Sample now)
    {
        if (now == null || !now.Median.HasValue) return "";
        string line = details.Split('\n').FirstOrDefault(x => x.StartsWith(site + " · "));
        if (line == null) return "";
        var m = System.Text.RegularExpressions.Regex.Match(line, @"медиана (\d{1,6}) мс");
        int old;
        if (!int.TryParse(m.Groups[1].Value, out old)) return "";
        return site + " к прошлому тесту · " + (now.Median.Value - old).ToString("+0;-0;0") + " мс\n";
    }

    private static IEnumerable<string> FormatRanking(Reachable games, string[] presets, PresetResult[] results, string prior, bool mode, DateTime stamp, string dnsLabel)
    {
        string[] names = results.Select(result => result.Choice.Base).ToArray();
        var report = new List<string>
        {
            "Полный тест · " + stamp.ToString("dd.MM.yyyy HH:mm") + " · " + presets.Length + " ALT",
            dnsLabel,
            "Игры: " + GameProfiles.Names(games),
            "Режим · " + ModeName(mode) + "\nСначала сравниваем число доступных основных и игровых адресов. " + Rule(mode) + " Пинг — среднее медиан ICMP i.ytimg.com и discord.com. Если у кого-то в группе нет замера, пропускаем соответствующую метрику для группы. Эта оценка не измеряет задержку голосового канала Discord или матча.",
            ""
        };
        Reachable expected = NetworkDiagnostics.Expected(games);
        Reachable gameChecks = expected & ~Reachable.MainSites;
        int place = 0;
        foreach (PresetResult result in results)
        {
            int passed = NetworkDiagnostics.SelectedProbes(games).Count(probe => (probe.Check & gameChecks & result.Checks) != 0);
            int total = NetworkDiagnostics.SelectedProbes(games).Count(probe => (probe.Check & gameChecks) != 0);
            string gameSummary = total == 0 ? "" : " · игровые адреса: " + passed + "/" + total;
            Reachable missing = expected & ~result.Checks;
            int dnsCount = result.Report.Results.Count(p => p.Dns && (p.Probe.Check & expected) != 0);
            string label = missing == 0 ? "[OK] Прошёл" :
                (missing & ~result.Report.DnsFailures) == 0 ? "[DNS] Ошибка DNS" :
                (missing & ~result.Report.Unclear) == 0 ? "[UNCERTAIN] Неясно" :
                (result.Checks & expected) != 0 ? "[PARTIAL] Частично" : "[FAIL] Не прошёл";
            if (dnsCount > 0) gameSummary += " · DNS: " + dnsCount;
            long latency = result.Report.MedianHttps(expected);
            string speed = result.QualityScore.HasValue ? result.QualityScore.Value.ToString("0.00") + "/100 · " : "";
            if (result.Report.ServicePing.HasValue)
                speed += "ICMP " + result.Report.ServicePing.Value + " мс" + (result.Report.ComparePing ? "" : " (вне зачёта)") + " · ";
            else if ((result.Checks & Reachable.Services) == Reachable.Services) speed += "ICMP — · ";
            if (latency != long.MaxValue) speed += "HTTPS " + latency + " мс · ";
            report.Add(string.Format("{0} · {1}. {2}\n    " + speed + "{3}{4}",
                label, ++place, result.Preset, PresetResult.Describe(result.Checks), gameSummary));
        }
        foreach (string preset in presets.Except(names))
            report.Add("[FAIL] Не прошёл · " + preset + " · запуск движка не подтвердился.");
        report.Add("\nПодробности по адресам");
        var old = prior.Split('\n').Contains(report[1]) ? RankingRow.Parse(prior) : new List<RankingRow>();
        foreach (PresetResult result in results)
        {
            var previous = old.FirstOrDefault(x => x.Name == result.Preset);
            string delta = previous == null ? "" : Change(previous.Details, "Discord (сайт)", result.Report.DiscordPing) +
                Change(previous.Details, "YouTube (миниатюры)", result.Report.YouTubePing);
            report.Add(result.Preset + "\n" + result.Reason + "\n" + result.Report.Quality() + delta +
                (result.HistoryAttempts == 0 ? "" : "История до теста · успехов " + result.HistorySuccesses + "/" + result.HistoryAttempts + "\n") +
                result.Report.DescribeReadings(true) + "\n");
        }
        return names.Concat(new[] { "" }).Concat(report);
    }

    private static bool SaveHistory(string path, PresetResult result, Reachable games, bool reused)
    {
        if (path == null)
            return true;
        string current = result.Choice.HistoryValue + "\t" +
            (int)(result.Checks & (NetworkDiagnostics.Expected(games) | Reachable.Controls)) +
            (reused ? "\treuse-v2" : "\tfull-v2");
        var existing = ReadForUpdate(path);
        if (existing == null) return false;
        if (existing.FirstOrDefault() == current)
        {
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
        var previous = existing.Select(PresetName).Where(name => name != result.Choice.Base).Distinct();
        return WriteReport(path, new[] { current }.Concat(previous).Take(24));
    }

    private static bool WriteReport(string path, IEnumerable<string> lines)
    {
        if (path == null)
            return true;
        string temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllLines(temporary, lines);
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
