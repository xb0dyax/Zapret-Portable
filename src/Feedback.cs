using System;
using System.Net;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed partial class MainWindow
{
    private TextBox feedbackText, feedbackContact;
    private int feedbackKind;
    private readonly FlowButton[] feedbackKinds = new FlowButton[3];
    private Label feedbackPrompt;
    private FlowButton sendFeedback;
    private Label feedbackResult;
    private bool feedbackBusy;
    private CheckBox attachMetrics;
    private FlowButton previewMetrics;
    private Label feedbackCount;
    private string attachment = "";
    private PingDiagnostics.Summary feedbackPing;

    private static string PublicAlt(string name)
    {
        if (name == "general.bat") return "Базовый";
        if (name == null || !System.Text.RegularExpressions.Regex.IsMatch(name,
            @"\Ageneral \((?:ALT(?:[2-9]|1[0-4])?|EXP|FAKE TLS AUTO(?: ALT[2-4]?)?|SIMPLE FAKE(?: ALT2?)?)\)\.bat\z"))
            return "другой";
        return Friendly(name);
    }

    // Only controlled labels and numeric values. Never include report text, paths or profile names.
    private static string Numeric(string line, string expression)
    {
        var match = System.Text.RegularExpressions.Regex.Match(line ?? "", expression);
        return match.Success ? match.Groups[1].Value : "-";
    }

    private static string LastTestSummary(string report, string active)
    {
        var header = report.Split('\n');
        if (header.Length < 4) return "Полный тест не найден.";
        DateTime date;
        var fields = header[0].Split('·');
        if (fields.Length < 2 || !DateTime.TryParseExact(fields[1].Trim(), "dd.MM.yyyy HH:mm",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date))
            return "Дата полного теста неизвестна.";
        string games = header[2] == "Игры: Нет" ? "без игр" : "игры или старый отчёт";
        string provider = new[] { "Cloudflare", "Google", "Quad9", "без изменения" }.FirstOrDefault(p => header[1].Contains(p));
        string method = header[3] == "Режим · Баланс качества" ? "баланс" :
            header[3] == "Режим · Приоритет пинга" ? "пинг" : "прежний";
        var rows = RankingRow.Parse(report).Take(24).ToArray();
        if (rows.Length == 0) return "Нет строк полного теста.";
        string[] grades = { "-", "OK", "част", "сбой", "DNS", "?" };
        var selected = rows.FirstOrDefault(x => x.Name == active);
        string previous = selected == null ? "-" : Numeric(selected.Summary, @"ICMP ([0-9]{1,6}) мс");
        string known = previous == "-" ? "" : "\n" + PublicAlt(active) + " · ICMP сайтов в этом тесте " + previous + " мс";
        return "Последний тест " + date.ToString("dd.MM.yyyy HH:mm") + " · " + method + " · DNS " + (provider ?? "?") + " · " + games + known +
            "\nПо местам · пройдено из 7/ICMP/HTTPS (мс) · F = FAKE TLS AUTO, S = SIMPLE FAKE\n" +
            string.Join(" · ", rows.Select(row => {
                string name = Usage.Short(Usage.Id(row.Name));
                string ok = Numeric(row.Summary, @"Основные адреса: ([0-9]{1,2})/");
                return name + " " + (ok == "-" ? grades[row.Grade] : ok) + "/" +
                    Numeric(row.Summary, @"ICMP ([0-9]{1,6}) мс") + "/" + Numeric(row.Summary, @"HTTPS ([0-9]{1,6}) мс");
            }));
    }

    private static string WindowsLabel(Version version)
    {
        if (version.Major == 10 && version.Minor == 0) return version.Build >= 22000 ? "Windows 11" : "Windows 10";
        return "Windows " + version.Major + "." + version.Minor;
    }

    private string FeedbackMetrics()
    {
        var version = Environment.OSVersion.Version;
        string current = CurrentMetrics();
        string history = usage.Describe();
        string last = LastTestSummary(AutoPreset.LastTest(), run != null && activeChoice != null &&
            activeChoice.Donor == null ? activeChoice.Base : null);
        string prefix = WindowsLabel(version) + " сборка " + version.Build +
            " · снимок " + DateTime.Now.ToString("dd.MM.yyyy HH:mm") + "\n";
        // Keep all 24 positions, even when a long diagnostic would crowd out the message.
        string snapshot = prefix + current + "\n" + history + "\n" + last;
        if (snapshot.Length <= 1700) return snapshot;
        string core = string.Join("\n", current.Split('\n').Where(x => x.StartsWith("ALT · ") ||
            x.Contains(" · HTTPS · ") || x.StartsWith("Нет актуальных")));
        return prefix + core + "\n" + history + "\n" + last + "\nСокращены детали измерений.";
    }

    private string CurrentMetrics()
    {
        var lines = new System.Collections.Generic.List<string>();
        string mode = configuredSelection is NamedProfile ? "профиль" : ManualPreset != null ? "вручную" : "авто";
        string current = run == null ? "остановлен" : activeChoice == null ? "запуск" :
            PublicAlt(activeChoice.Base) + (activeChoice.Donor == null ? "" : " + " + PublicAlt(activeChoice.Donor));
        string dns = CurrentDnsMode == null || changingDns ? "не подтверждён" : dnsOverride == null ? "системный" :
            dnsOverride.Provider == "Cloudflare" ? "DoH Cloudflare" : dnsOverride.Provider == "Quad9" ? "DoH Quad9" :
            dnsOverride.Provider == "Google Public DNS" ? "DoH Google" : "DoH";
        lines.Add("ALT · " + current + " · " + mode + " / DNS · " + dns);
        if (dnsBenchmark != null) lines.Add("Сравнение DoH " + benchmarkAt.ToString("dd.MM HH:mm") + "\n" + dnsBenchmark);
        var main = readings.Where(r => (r.Probe.Check & Reachable.MainSites) != 0).ToArray();
        if (main.Length == 0 || networkPending || selection != null || changingDns || checkedDnsMode == null ||
            checkedDnsMode != CurrentDnsMode || stopping || switchingConfiguration)
        {
            lines.Add("Нет актуальных замеров. Выполните проверку сети.");
            return string.Join("\n", lines);
        }
        var times = main.Where(r => r.Passed).SelectMany(r => r.Times).OrderBy(ms => ms).ToArray();
        lines.Add(measuredAt.ToString("dd.MM HH:mm") + " · HTTPS · " + main.Count(r => r.Passed) + "/" + main.Length +
            (times.Length == 0 ? "" : " · медиана " + (times[(times.Length-1)/2] + times[times.Length/2])/2 + " мс") +
            " · ошибок DNS " + main.Count(r => r.Dns));
        string[] labels = { "Discord", "YouTube", "Google", "Cloudflare" };
        var groups = new[] { Reachable.DiscordSites, Reachable.YouTubeSites, Reachable.GoogleSites, Reachable.CloudflareSites };
        lines.Add(string.Join(" · ", groups.Select((mask, i) => labels[i] + " " +
            main.Count(r => r.Passed && (r.Probe.Check & mask) != 0) + "/" + main.Count(r => (r.Probe.Check & mask) != 0))));
        string ping = feedbackPing == null ? null : feedbackPing.Describe();
        if (ping != null) lines.Add(pingAt.ToString("dd.MM HH:mm") + " · " + ping);
        long value;
        if (activeChoice != null && activeChoice.Donor == null && presetAudit != null &&
            presetAudit.RankingPings.TryGetValue(activeChoice.Base, out value))
        {
            lines.Add("ICMP сайтов в рейтинге сеанса · " + value + " мс");
            string quality;
            if (presetAudit.RankingQuality.TryGetValue(activeChoice.Base, out quality)) lines.Add(quality.Trim());
        }
        else if (ping == null) lines.Add("Отдельный замер пинга в диагностике не выполнялся.");
        return string.Join("\n", lines);
    }

    private void RefreshFeedbackLimit()
    {
        int length = feedbackText.Text.Trim().Length + attachment.Length;
        feedbackCount.Text = length + " / 2000";
        sendFeedback.Enabled = !feedbackBusy && FeedbackUrl != null && length <= 2000 && feedbackText.Text.Trim().Length > 0;
        if (feedbackBusy || FeedbackUrl == null) return;
        feedbackResult.Text = length > 2000 ? "Сократите текст или отключите сводку." : "";
        sendFeedback.Text = "Отправить";
    }

#if SMOKE
    private static Func<string, int> FeedbackPost;
    private static readonly string FeedbackUrl = "https://example.invalid/feedback";
#else
    private static readonly string FeedbackUrl = ReleasePackage.Resource("feedback-url.txt");

    private static int FeedbackPost(string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        var request = (HttpWebRequest)WebRequest.Create(FeedbackUrl);
        request.Method = "POST";
        request.ContentType = "application/json; charset=utf-8";
        request.AllowAutoRedirect = false;
        request.Timeout = request.ReadWriteTimeout = 15000;
        request.ContentLength = bytes.Length;
        try
        {
            using (var stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            {
                if (response.StatusCode == HttpStatusCode.OK &&
                    Encoding.UTF8.GetString(ReleasePackage.ReadBounded(stream, 64)) == "delivered") return 200;
                return 502;
            }
        }
        catch (WebException e)
        {
            using (var response = e.Response as HttpWebResponse)
                return response == null ? 0 : (int)response.StatusCode;
        }
    }
#endif

    private TextBox FeedbackField(Control card, string name, int top, bool multiline)
    {
        int height = multiline ? 126 : 48;
        var field = Put(card, new Sheet { Tag = "input" }, 24, top, 706, height);
        var input = Put(field, new TextBox {
            Multiline = multiline, AcceptsReturn = multiline, BorderStyle = BorderStyle.None,
            MaxLength = multiline ? 2000 : 128, Tag = "input", Font = Face(11), AccessibleName = name
        }, 15, 13, 676, height - 26);
        field.Click += delegate { input.Focus(); };
        input.GotFocus += delegate { field.Invalidate(); };
        input.LostFocus += delegate { field.Invalidate(); };
        return input;
    }

    private void BuildFeedback()
    {
        var card = Card(pages[9], 0, 664);
        Subtitle(card, "Написать разработчику", 22, 18);
        Caption(card, "Сообщение придёт автору в Telegram. Входить в аккаунт не нужно.", 22, 51, 704, 30, 11);
        string[] labels = { "Ошибка", "Предложение", "Отзыв" };
        string[] icons = { "\uE783", "\uEA80", "\uE8BD" };
        string[] hints = { "Что вы сделали и что пошло не так?", "Что стоит улучшить?", "Поделитесь впечатлениями" };
        for (int i = 0; i < labels.Length; i++)
        {
            int id = i;
            feedbackKinds[i] = ButtonAt(card, labels[i], 24 + i * 239, 100, 228, 43, delegate {
                feedbackKind = id;
                feedbackPrompt.Text = hints[id];
                for (int n = 0; n < feedbackKinds.Length; n++)
                {
                    feedbackKinds[n].Tag = id == n ? "current" : "";
                    feedbackKinds[n].Invalidate();
                }
            }, i == 0 ? "current" : "", icons[i], 11);
        }
        feedbackPrompt = Caption(card, hints[0], 22, 164, 575, 32, 11, "", true);
        feedbackCount = Caption(card, "0 / 2000", 610, 164, 120, 32);
        feedbackCount.TextAlign = System.Drawing.ContentAlignment.MiddleRight;
        feedbackText = FeedbackField(card, "Сообщение", 205, true);
        Caption(card, "Почта или @имя в Telegram для ответа", 22, 340, 490, 30, 11, "", true);
        var optional = Caption(card, "Необязательно", 535, 340, 195, 30);
        optional.TextAlign = System.Drawing.ContentAlignment.MiddleRight;
        feedbackContact = FeedbackField(card, "Контакт для ответа", 377, false);
        attachMetrics = Put(card, new SettingToggle { Text = "Приложить сводку проверок и пинг", Font = Face(11, true) },
            16, 435, 478, 48);
        previewMetrics = ButtonAt(card, "Посмотреть сводку", 512, 439, 218, 40,
            delegate { ShowText("Сводка для отправки", attachment.Trim()); }, "link");
        previewMetrics.Enabled = false;
        Caption(card, "Через Cloudflare отправятся тема, версия, текст и указанный контакт. Сводка по желанию включает статистику за 30 дней и последний тест. Проверьте её перед отправкой.", 22, 489, 708, 70, 10.5f);
        var divider = Put(card, new Panel(), 24, 570, 706, 1);
        divider.Tag = "divider";
        feedbackResult = Caption(card, FeedbackUrl == null ? "В тестовой копии отправка пока недоступна." : "",
            22, 580, 485, 60, 10.5f);
        sendFeedback = ButtonAt(card, "Отправить", 514, 592, 216, 50, async delegate { await SendFeedbackAsync(); }, "send", null, 12);
        sendFeedback.Enabled = false;
        feedbackText.TextChanged += delegate { RefreshFeedbackLimit(); };
        attachMetrics.CheckedChanged += delegate {
            attachment = attachMetrics.Checked ? "\n\nСводка проверок\n" + FeedbackMetrics() : "";
            previewMetrics.Enabled = attachMetrics.Checked && !feedbackBusy;
            RefreshFeedbackLimit();
        };
    }

    private async Task SendFeedbackAsync()
    {
        if (feedbackBusy || !sendFeedback.Enabled || FeedbackUrl == null) return;
        feedbackBusy = true;
        attachMetrics.Enabled = previewMetrics.Enabled = false;
        foreach (var b in feedbackKinds) b.Enabled = false;
        sendFeedback.Enabled = feedbackText.Enabled = feedbackContact.Enabled = false;
        feedbackResult.Text = "";
        sendFeedback.Text = "Отправляем…";
        try
        {
            string json = new JavaScriptSerializer().Serialize(new {
                kind = feedbackKind, text = feedbackText.Text.Trim() + attachment,
                contact = feedbackContact.Text.Trim(), version = ProductRelease.Version
            });
            int code = await Task.Run(() => FeedbackPost(json));
            if (IsDisposed) return;
            if (code == 200)
            {
                attachMetrics.Checked = false;
                feedbackText.Clear();
                feedbackContact.Clear();
                sendFeedback.Text = "Отправлено";
                feedbackResult.Text = "Спасибо за помощь!";
            }
            else feedbackResult.Text = code == 429 ? "Слишком много сообщений. Повторите через минуту." :
                "Доставка не подтверждена. Попробуйте позже.";
        }
        catch (Exception)
        {
            if (!IsDisposed) feedbackResult.Text = "Не удалось отправить. Проверьте подключение.";
        }
        finally
        {
            feedbackBusy = false;
            if (!IsDisposed)
            {
                foreach (var b in feedbackKinds) b.Enabled = true;
                feedbackText.Enabled = feedbackContact.Enabled = true;
                attachMetrics.Enabled = true;
                previewMetrics.Enabled = attachMetrics.Checked;
                sendFeedback.Enabled = feedbackText.Text.Trim().Length != 0 && feedbackText.Text.Trim().Length + attachment.Length <= 2000;
                if (sendFeedback.Enabled) sendFeedback.Text = "Отправить";
            }
        }
    }
}
