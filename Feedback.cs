using System;
using System.Net;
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
        int height = multiline ? 178 : 48;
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
        var counter = Caption(card, "0 / 2000", 610, 164, 120, 32);
        counter.TextAlign = System.Drawing.ContentAlignment.MiddleRight;
        feedbackText = FeedbackField(card, "Сообщение", 205, true);
        Caption(card, "Почта или @имя в Telegram для ответа", 22, 402, 490, 30, 11, "", true);
        var optional = Caption(card, "Необязательно", 535, 402, 195, 30);
        optional.TextAlign = System.Drawing.ContentAlignment.MiddleRight;
        feedbackContact = FeedbackField(card, "Контакт для ответа", 440, false);
        Caption(card, "Через Cloudflare отправятся сообщение, тема, версия программы и указанный контакт. Журналы не прикладываются. Не указывайте пароли.", 22, 500, 708, 58, 10.5f);
        var divider = Put(card, new Panel(), 24, 570, 706, 1);
        divider.Tag = "divider";
        feedbackResult = Caption(card, FeedbackUrl == null ? "В тестовой копии отправка пока недоступна." : "",
            22, 580, 485, 60, 10.5f);
        sendFeedback = ButtonAt(card, "Отправить", 514, 592, 216, 50, async delegate { await SendFeedbackAsync(); }, "send", null, 12);
        sendFeedback.Enabled = false;
        feedbackText.TextChanged += delegate {
            counter.Text = feedbackText.Text.Length + " / 2000";
            sendFeedback.Enabled = !feedbackBusy && FeedbackUrl != null && feedbackText.Text.Trim().Length != 0;
            if (!feedbackBusy && FeedbackUrl != null)
            {
                feedbackResult.Text = "";
                sendFeedback.Text = "Отправить";
            }
        };
    }

    private async Task SendFeedbackAsync()
    {
        if (feedbackBusy || !sendFeedback.Enabled || FeedbackUrl == null) return;
        feedbackBusy = true;
        foreach (var b in feedbackKinds) b.Enabled = false;
        sendFeedback.Enabled = feedbackText.Enabled = feedbackContact.Enabled = false;
        feedbackResult.Text = "";
        sendFeedback.Text = "Отправляем…";
        try
        {
            string json = new JavaScriptSerializer().Serialize(new {
                kind = feedbackKind, text = feedbackText.Text.Trim(),
                contact = feedbackContact.Text.Trim(), version = ProductRelease.Version
            });
            int code = await Task.Run(() => FeedbackPost(json));
            if (IsDisposed) return;
            if (code == 200)
            {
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
                sendFeedback.Enabled = feedbackText.Text.Trim().Length != 0;
                if (sendFeedback.Enabled) sendFeedback.Text = "Отправить";
            }
        }
    }
}
