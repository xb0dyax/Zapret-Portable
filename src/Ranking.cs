using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// The existing history file contains the candidate order, then a human-readable report.
// Keep reading its marked rows so results from the DoH build remain usable offline.
internal sealed class RankingRow
{
    internal string Name, Summary, Details;
    internal int Grade;
    internal static readonly string[] Labels = { "Все", "Прошло", "Частично", "Не прошло", "Ошибка DNS", "Неясно" };

    internal static List<RankingRow> Parse(string report)
    {
        var rows = new List<RankingRow>();
        var lines = report.Replace("\r", "").Split('\n');
        RankingRow current = null;
        bool readings = false;
        foreach (var line in lines)
        {
            if (line == "Подробности по адресам") { readings = true; current = null; continue; }
            if (readings)
            {
                var found = rows.FirstOrDefault(row => row.Name == line);
                if (found != null) current = found;
                else if (current != null) current.Details += line + "\n";
                continue;
            }
            Match m = Regex.Match(line, @"^\[(OK|PARTIAL|FAIL|DNS|UNCERTAIN)\] [^·]+ · (?:\d+\. )?(.+?\.bat)(?: · (.+))?$");
            if (m.Success)
            {
                current = new RankingRow { Name = m.Groups[2].Value, Summary = m.Groups[3].Value,
                    Grade = m.Groups[1].Value == "OK" ? 1 : m.Groups[1].Value == "PARTIAL" ? 2 :
                        m.Groups[1].Value == "DNS" ? 4 : m.Groups[1].Value == "UNCERTAIN" ? 5 : 3 };
                rows.Add(current);
            }
            else if (current != null && line.StartsWith("    ", StringComparison.Ordinal))
                current.Summary = line.Trim().Replace(" — адрес доступен", " ✓").Replace(" — адрес не подтвердился", " — нет")
                    .Replace("игровые адреса:", "игры").Replace("доп. адресов:", "доп.");
        }
        return rows;
    }
}

internal sealed partial class MainWindow
{
    private Label rankingInfo, rankingEmpty, rankingModeNote;
    private ListBox ranking;
    private FlowButton rankingRaw, rankingDetails;
    private readonly FlowButton[] filters = new FlowButton[RankingRow.Labels.Length];
    private List<RankingRow> rankRows;
    private string rankText;
    private bool canRecommend;

    private void BuildRanking()
    {
        var page = pages[2];
        var top = Card(page, 0, 115);
        rankingInfo = Caption(top, "", 20, 10, 455, 62, 10, "", true);
        fullTestLink = ButtonAt(top, "", 478, 19, 255, 42, async delegate
        {
            bool compare = configuredSelection != presets.Items[0];
            bool running = run != null;
            if ((running || compare) && Ask(compare ? "Сравнить ALT" : "Найти лучший ALT",
                compare ? "Связь может прерываться. Лучший ALT не применится. " +
                    (running ? "После теста или отмены вернём текущий ALT." : "После теста программа останется остановленной.") :
                "Включён автоподбор. После теста автоматически запустим лучший ALT. " +
                "Связь может прерываться. При отмене вернём текущий ALT.",
                "Начать полный тест", "Отмена") != 0) return;
            if (running != (run != null) || !fullTestLink.Enabled) return;
            ShowPage(0);
            var previousAudit = presetAudit;
            await ToggleRunAsync(true);
            if (compare && !IsDisposed && !exitRequested && currentPage == 0 &&
                presetAudit != null && presetAudit != previousAudit && presetAudit.RankingSaved &&
                (running ? activeChoice != null : !driverCleanupNeeded)) ShowPage(2);
        }, "primary");
        rankingModeNote = Caption(top, "", 20, 66, 711, 40);
        for (int i = 0; i < filters.Length; i++)
        {
            int grade = i;
            filters[i] = ButtonAt(page, "", i*126, 131, 121, 42, delegate { FilterRanking(grade); }, "", null, 10);
        }
        rankingRaw = ButtonAt(page, "Весь отчёт", 0, 523, 132, 36, delegate { ShowText("Полный тест ALT", rankText); }, "link");
        ranking = Put(page, new ListBox { BorderStyle = BorderStyle.None, IntegralHeight = false, Tag = "canvas",
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = (int)(86*scale), AccessibleName = "Рейтинг пресетов" }, 0, 181, 754, 340);
        ranking.DrawItem += DrawRanking;
        ranking.MouseClick += delegate(object sender, MouseEventArgs e)
        {
            if (ranking.IndexFromPoint(e.Location) != ListBox.NoMatches) OpenRankRow();
        };
        ranking.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OpenRankRow(); }
        };
        rankingEmpty = Caption(page, "", 45, 217, 658, 155, 12);
        rankingEmpty.TextAlign = ContentAlignment.MiddleCenter;
        rankingDetails = ButtonAt(page, "Проверки выбранного ALT", 492, 523, 262, 36, delegate { OpenRankRow(); }, "link", "\uE946");
        Caption(page, "Снимок полного теста · не текущая проверка", 145, 523, 342, 36, 9.5f);
    }

    private void OpenRankRow()
    {
        var row = ranking.SelectedItem as RankingRow;
        if (row != null) ShowText(row.Name, RankingRow.Labels[row.Grade] + " · " + row.Summary + "\n\n" + row.Details);
    }

    private void LoadRanking()
    {
        Reachable games = run == null || activeChoice == null ? SelectedGames() : activeGames;
        try
        {
            string source;
            PresentRanking(AutoPreset.DescribeRanking(games, out source), games);
            if (source != null) canRecommend = false;
            if (source != null)
                rankingInfo.Text = source + " · предыдущий отчёт\n" +
                    string.Join("\n", rankingInfo.Text.Split('\n').Skip(1));
            if (AutoPreset.RankingSaveFailed(games))
                rankingInfo.Text = rankText.Length == 0 ? "Не удалось сохранить рейтинг." :
                    "Новый рейтинг не сохранён. Показан предыдущий отчёт.\n" +
                    string.Join("\n", rankingInfo.Text.Split('\n').Take(2));
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            PresentRanking("", games);
            rankingEmpty.Text = "Не удалось определить текущее подключение.";
        }
    }

    private void PresentRanking(string content, Reachable games)
    {
        rankingModeNote.Text = AutoPreset.RankingMode + "   ·   Подробности в строке ALT. Пинг сайтов не измеряет задержку голоса.";
        rankText = content;
        rankRows = RankingRow.Parse(content);
        string[] lines = content.Split('\n');
        string gamesLabel = lines.FirstOrDefault(line => line.StartsWith("Игры: ")) ??
            ("Игры · " + GameProfiles.Summary(games));
        if (!GamesAvailable && !content.Contains("Другой набор игр")) gamesLabel = "Все основные адреса";
        string dns = lines.FirstOrDefault(line => line.StartsWith("DNS приложения · "));
        string mode = dns == null ? "Старый отчёт · DNS не записан" :
            dns == AutoPreset.DnsLabel() ? dns : "DNS изменён после теста · повторите тест";
        if (content.Length == 0)
            rankingInfo.Text = "Для этой сети ещё нет полного теста\n" + gamesLabel;
        else
            rankingInfo.Text = (content.Contains("Основные адреса:") ? (content.Contains(AutoPreset.RankingRule) ? lines[0] : "Старые критерии · повторите тест") :
                "Рейтинг по старому списку адресов · повторите тест.") + "\n" + gamesLabel + "\n" + mode;
        bool fresh = AutoPreset.Fresh(lines[0]);
        canRecommend = fresh && content.Contains(AutoPreset.RankingRule) && dns == AutoPreset.DnsLabel();
        if (!fresh && content.Length > 0) rankingModeNote.Text = "Архивный отчёт · для автоподбора нужен тест за последние 7 дней.";
        rankingRaw.Enabled = content.Length != 0;
        FilterRanking(0);
    }

    private void FilterRanking(int grade)
    {
        for (int i = 0; i < filters.Length; i++)
        {
            int index = i;
            int count = i == 0 ? rankRows.Count : rankRows.Count(row => row.Grade == index);
            filters[i].Text = RankingRow.Labels[i] + "   " + count;
            filters[i].Tag = i == grade ? "current" : "";
            filters[i].Enabled = count > 0;
            filters[i].Visible = rankRows.Count > 0;
            filters[i].Invalidate();
        }
        ranking.BeginUpdate();
        ranking.Items.Clear();
        ranking.Items.AddRange(rankRows.Where(row => grade == 0 || grade == row.Grade).ToArray());
        if (ranking.Items.Count != 0) ranking.SelectedIndex = 0;
        ranking.EndUpdate();
        ranking.Visible = rankingDetails.Enabled = ranking.Items.Count != 0;
        rankingEmpty.Visible = ranking.Items.Count == 0;
        rankingEmpty.Text = rankText.Length == 0 ? "Запустите полный тест кнопкой вверху.\nВо время проверки связь может прерываться." :
            "Сохранён отчёт предыдущей версии. Нажмите «Весь отчёт», чтобы прочитать его в исходном виде.";
    }

    private void DrawRanking(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var row = (RankingRow)ranking.Items[e.Index];
        var color = row.Grade == 1 ? theme.Good : row.Grade == 3 ? theme.Error : theme.Warning;
        var g = e.Graphics;
        Rectangle r = e.Bounds;
        using (var fill = new SolidBrush(theme.Canvas)) g.FillRectangle(fill, r);
        int u = (int)(scale * 10);
        r.Height -= u;
        Art.Round(g, r, u, theme.Surface, (e.State & DrawItemState.Selected) != 0 ? theme.Accent : theme.Border);
        var name = Face(11, true);
        var small = Face(10);
        {
            Art.Text(g, (rankRows.IndexOf(row)+1).ToString("00"), name, new Rectangle(u, r.Y, u*4, r.Height), theme.Muted, true);
            bool active = run != null && activeChoice != null && activeChoice.Donor == null && activeChoice.Base == row.Name;
            bool leader = canRecommend && row.Grade == 1 && row == rankRows[0];
            string marker = (active ? "   · Активен" : "") + (leader ? "   · Рекомендуется" : "");
            Art.Text(g, row.Name + marker, name, new Rectangle(6*u, r.Y+u, r.Width-25*u, 25*u/10), theme.Ink);
            Art.Text(g, row.Summary, small, new Rectangle(6*u, r.Y+36*u/10, r.Width-7*u, 3*u), theme.Muted);
            var pill = new Rectangle(r.Right-16*u, r.Y+u, 14*u, 27*u/10);
            Color tint = row.Grade == 2 ? Color.Gold : color;
            Color bg = WindowTheme.Blend(theme.Surface, tint, theme.Dark ? 15 : 18);
            Art.Round(g, pill, u, bg, bg);
            Art.Text(g, "●   " + RankingRow.Labels[row.Grade], small, pill, color, true);
        }
    }
}
