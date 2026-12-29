using System;
using System.Collections.Generic;

internal sealed class PresetAudit
{
    private readonly List<string> attempts = new List<string>();
    private readonly Reachable games;
    private readonly DateTime started = DateTime.Now;
    private readonly System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
    private readonly HashSet<string> presets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly string mode;
    private int launches;
    private string outcome;
    internal string DnsEvent;
    internal bool RankingSaved;
    internal readonly Dictionary<string, string> RankingQuality = new Dictionary<string, string>();
    internal readonly Dictionary<string, long> RankingPings = new Dictionary<string, long>();

    internal PresetAudit(Reachable games, string mode = "Автоподбор")
    {
        this.games = games;
        this.mode = mode;
    }

    internal void StartAttempt(string preset)
    {
        presets.Add(preset);
        launches++;
    }

    internal void Complete(string result)
    {
        if (!elapsed.IsRunning) return;
        elapsed.Stop();
        outcome = result;
    }

    internal string Summary()
    {
        return "Последняя серия · " + mode + " · " + started.ToString("dd.MM.yyyy HH:mm:ss") +
            "\nРазных базовых ALT · " + presets.Count + "    Попыток запуска · " + launches +
            "\nВремя с учётом диалогов · " + elapsed.Elapsed.TotalSeconds.ToString("0.0") + " с" +
            "\nИтог · " + (outcome ?? "Проверка продолжается") +
            (DnsEvent == null ? "" : "\n" + DnsEvent);
    }

    private readonly List<string> failedWrites = new List<string>();
    internal string SaveWarning
    {
        get { return failedWrites.Count == 0 ? "" : "Не удалось сохранить " + string.Join(", ", failedWrites) + "."; }
    }

    internal void SaveFailed(string item)
    {
        if (!failedWrites.Contains(item)) failedWrites.Add(item);
    }

    internal bool HasEntries { get { return attempts.Count != 0; } }

    internal void Record(string title, string outcome, NetworkReport report)
    {
        attempts.Add(title + "\n" + outcome +
            (report == null ? "" : "\n" + report.DescribeReadings()));
    }

    internal string Describe(PresetChoice active)
    {
        return "Начало проверки · " + started.ToString("HH:mm:ss") +
            "\nИгровые профили: " + GameProfiles.Names(games) +
            "\nАктивный пресет: " + (active == null ? "движок остановлен" : active.DisplayName) +
            "\n\nHTTPS: время до ответа. Несколько значений через / — отдельные раунды.\n\n" +
            (SaveWarning.Length == 0 ? "" : SaveWarning + "\n\n") +
            string.Join("\n\n", attempts);
    }
}
