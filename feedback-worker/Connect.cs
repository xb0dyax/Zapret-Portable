// Local operator tool. No settings, log files or credentials in the client build.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

sealed class Connect : Form
{
    const string NameOfWorker = "zapret-portable-feedback";
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static readonly HttpClient Client = new HttpClient(new HttpClientHandler {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(25) };
    readonly Label heading = new Label(), info = new Label(), status = new Label();
    readonly TextBox value = new TextBox();
    readonly Button next = new Button();
    int step;
    string token, pin, chat, bot, api, script, endpoint, access;
    bool uploaded;

    [STAThread]
    static void Main()
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        Application.EnableVisualStyles();
        Application.Run(new Connect());
    }

    Connect()
    {
        Text = "Zapret Portable  ·  Подключение Telegram";
        Font = new Font("Segoe UI", 11);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(620, 370);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        ForeColor = Color.FromArgb(22, 36, 58);
        Controls.AddRange(new Control[] { heading, info, value, status, next });
        heading.Font = new Font(Font.FontFamily, 15, FontStyle.Bold);
        heading.SetBounds(26, 19, 568, 40);
        info.SetBounds(27, 70, 565, 98);
        value.SetBounds(30, 176, 560, 32);
        status.SetBounds(27, 218, 565, 70);
        status.ForeColor = Color.Maroon;
        next.SetBounds(310, 298, 280, 46);
        next.BackColor = Color.FromArgb(45, 86, 199);
        next.ForeColor = Color.White;
        next.FlatStyle = FlatStyle.Flat;
        next.Click += Advance;
        AcceptButton = next;
        Page(0, "Подключите отдельного бота", "Вставьте токен от @BotFather. Он нужен для проверки через Telegram. Если бот уже используется в другом проекте, создайте нового.\nНа этом компьютере мастер не сохраняет токены в файлы.", "Проверить бота", true);
    }

    void Page(int number, string title, string hint, string action, bool secret = false, string display = null)
    {
        step = number;
        heading.Text = title;
        info.Text = hint;
        status.Text = "";
        value.Clear();
        value.UseSystemPasswordChar = secret;
        value.ReadOnly = display != null;
        value.Text = display ?? "";
        next.Text = action;
        AcceptButton = number >= 4 ? null : next;
    }

    static Map ParseResult(string body)
    {
        var data = (Map)Json.DeserializeObject(body);
        if (!object.Equals(Get(data, "ok") ?? Get(data, "success"), true)) throw new InvalidDataException();
        return data;
    }

    static object Get(object obj, string key)
    {
        var map = obj as Map;
        object found;
        return map != null && map.TryGetValue(key, out found) ? found : null;
    }

    static string PrivateChat(object result, string challenge)
    {
        var ids = new HashSet<string>();
        foreach (object update in (object[])result)
        {
            object msg = Get(update, "message"), room = Get(msg, "chat"), sender = Get(msg, "from");
            string id = Convert.ToString(Get(room, "id"));
            if (object.Equals(Get(msg, "text"), challenge) && object.Equals(Get(room, "type"), "private")
                && object.Equals(Get(sender, "is_bot"), false) && Get(msg, "forward_origin") == null
                && Regex.IsMatch(id, @"\A[1-9]\d{0,19}\z") && id == Convert.ToString(Get(sender, "id")))
                ids.Add(id);
        }
        return ids.Count == 1 ? ids.Single() : null;
    }

    static HttpContent Data(object payload)
    {
        return new StringContent(Json.Serialize(payload), Encoding.UTF8, "application/json");
    }

    static async Task<string> Request(HttpMethod method, string url, HttpContent body = null, string bearer = null)
    {
        using (var request = new HttpRequestMessage(method, url) { Content = body })
        {
            if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (method == HttpMethod.Put) request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
            using (var response = await Client.SendAsync(request))
            {
                if (!response.IsSuccessStatusCode) throw new InvalidDataException("HTTP " + (int)response.StatusCode);
                return await response.Content.ReadAsStringAsync();
            }
        }
    }

    async Task<object> Telegram(string method)
    {
        string url = "https://api.telegram.org/bot" + token + "/" + method;
        return ParseResult(await Request(HttpMethod.Post, url, Data(new {})))["result"];
    }

    async Task<object> Cloud(HttpMethod method, string url, HttpContent body = null)
    {
        return ParseResult(await Request(method, url, body, access))["result"];
    }

    static MultipartFormDataContent Package(string key, string recipient)
    {
        var metadata = new {
            main_module = "worker.mjs", compatibility_date = "2026-01-01",
            observability = new { enabled = false },
            bindings = new object[] {
                new { name = "BOT_TOKEN", type = "secret_text", text = key },
                new { name = "CHAT_ID", type = "secret_text", text = recipient },
                new { name = "SENDER", type = "ratelimit", namespace_id = "37001", simple = new { limit = 3, period = 60 } },
                new { name = "TOTAL", type = "ratelimit", namespace_id = "37002", simple = new { limit = 20, period = 60 } }
            }
        };
        var parts = new MultipartFormDataContent();
        parts.Add(Data(metadata), "metadata");
        using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("worker.mjs")))
        {
            var module = new StringContent(reader.ReadToEnd(), Encoding.UTF8);
            module.Headers.ContentType = new MediaTypeHeaderValue("application/javascript+module");
            parts.Add(module, "worker.mjs", "worker.mjs");
        }
        return parts;
    }

    async void Advance(object sender, EventArgs args)
    {
        if (!next.Enabled) return;
        next.Enabled = value.Enabled = false;
        string input = value.Text.Trim();
        if (value.UseSystemPasswordChar) value.Clear();
        status.Text = "Подождите…";
        string failure = "Проверьте подключение и повторите попытку.";
        try
        {
            switch (step)
            {
                case 0:
                    failure = "Проверьте токен и доступ к api.telegram.org. Вставьте токен заново.";
                    if (!Regex.IsMatch(input, @"\A[0-9]{4,20}:[A-Za-z0-9_-]{20,128}\z")) throw new InvalidDataException();
                    token = input;
                    bot = (string)Get(await Telegram("getMe"), "username");
                    if (!Regex.IsMatch(bot, @"\A[A-Za-z0-9_]+\z")) throw new InvalidDataException();
                    if (!object.Equals(Get(await Telegram("getWebhookInfo"), "url"), ""))
                    {
                        token = null;
                        status.Text = "К боту уже подключён сервер. Ничего не изменено. Создайте отдельного бота через /newbot.";
                        return;
                    }
                    pin = "zapret-" + Guid.NewGuid().ToString("N").Substring(0, 16);
                    Page(1, "Откройте @" + bot, "Нажмите «Старт» в личном чате с ботом и отправьте ему код из поля ниже. Затем нажмите «Найти чат». Мастер проверит входящие сообщения бота. Продолжайте только с выделенным ботом.", "Найти чат", false, pin);
                    break;
                case 1:
                    failure = "Не удалось получить сообщения. Проверьте доступ к Telegram и убедитесь, что бот не используется другим проектом.";
                    chat = PrivateChat(await Telegram("getUpdates"), pin);
                    if (chat == null)
                    {
                        status.Text = "Не удалось однозначно определить чат. Отправьте именно этот код личным сообщением боту @" + bot + " и повторите.";
                        return;
                    }
                    Page(2, "Личный чат найден", "Откройте Cloudflare → Workers & Pages. Скопируйте Account ID (32 символа) и вставьте ниже. Убедитесь, что для аккаунта задан поддомен workers.dev.", "Продолжить");
                    break;
                case 2:
                    if (!Regex.IsMatch(input, @"\A[a-fA-F0-9]{32}\z")) { status.Text = "Нужен Account ID из Cloudflare."; return; }
                    api = "https://api.cloudflare.com/client/v4/accounts/" + input + "/workers";
                    script = api + "/scripts/" + NameOfWorker;
                    Page(3, "Доступ к Cloudflare", "Вставьте временный API Token с правом Workers Scripts → Edit только для этого аккаунта. Мастер проверит поддомен и свободное имя. Публикацию нужно будет подтвердить отдельно.", "Проверить доступ", true);
                    break;
                case 3:
                    failure = "Проверьте Account ID, доступ Workers Scripts → Edit и поддомен workers.dev. Для смены аккаунта откройте мастер заново.";
                    if (!Regex.IsMatch(input, @"\A[A-Za-z0-9_.-]{20,256}\z")) throw new InvalidDataException();
                    access = input;
                    string sub = (string)Get(await Cloud(HttpMethod.Get, api + "/subdomain"), "subdomain");
                    if (!Regex.IsMatch(sub, @"\A[a-z0-9][a-z0-9-]{0,62}\z")) throw new InvalidDataException();
                    endpoint = "https://" + NameOfWorker + "." + sub + ".workers.dev/feedback";
                    if (await Occupied())
                    {
                        status.Text = "Такой Worker уже есть в этом аккаунте. Мастер не будет его заменять. Проверьте Workers & Pages.";
                        access = null;
                        return;
                    }
                    Page(4, "Опубликовать обработчик?", "Любой, кто знает адрес, сможет прислать отзыв через @" + bot + ". Токен бота и ID вашего чата будут сохранены в Cloudflare как секреты. Для отмены закройте окно.", "Опубликовать в Cloudflare", false, endpoint);
                    break;
                case 4:
                    failure = "Не удалось подтвердить публикацию. Проверьте Workers & Pages. Если обработчик появился, сохраните его адрес.";
                    if (!uploaded)
                    {
                        if (await Occupied()) { status.Text = "Имя уже занято. Публикация остановлена."; return; }
                        await Cloud(HttpMethod.Put, script, Package(token, chat));
                        uploaded = true;
                        token = chat = null;
                    }
                    failure = "Worker загружен. Проверьте подключение workers.dev в настройках Worker или повторите включение адреса.";
                    var route = await Cloud(HttpMethod.Post, script + "/subdomain", Data(new { enabled = true, previews_enabled = false }));
                    if (!object.Equals(Get(route, "enabled"), true)) throw new InvalidDataException();
                    access = null;
                    Page(5, "Адрес подключён", "Удалите временный API Token в Cloudflare. Скопируйте адрес ниже для сборки. По кнопке в личный чат придёт один отзыв с текстом «Проверка связи». Можно закрыть окно без отправки.", "Отправить проверку", false, endpoint);
                    break;
                case 5:
                    failure = "Доставка не подтверждена. Проверьте Telegram перед повтором. Новый адрес может заработать с задержкой.";
                    var test = new { kind = 2, text = "Проверка связи", contact = "", version = "1.0.0" };
                    if (await Request(HttpMethod.Post, endpoint, Data(test)) != "delivered") throw new InvalidDataException();
                    Page(6, "Telegram подтвердил доставку", "Проверьте чат с @" + bot + ". Скопируйте для сборки только публичный адрес ниже. Удалите временный API Token в Cloudflare, если ещё не сделали этого.", "Закрыть", false, endpoint);
                    break;
                default:
                    Close();
                    break;
            }
        }
        catch (Exception ex)
        {
            // HTTP exceptions can include the Telegram token in their URL.
            status.Text = failure + (Regex.IsMatch(ex.Message, @"\AHTTP [0-9]{3}\z") ? " " + ex.Message : "");
        }
        finally
        {
            if (!IsDisposed)
            {
                next.Enabled = value.Enabled = true;
                value.Focus();
                value.SelectAll();
            }
        }
    }

    async Task<bool> Occupied()
    {
        var list = (object[])await Cloud(HttpMethod.Get, api + "/scripts");
        return list.Any(item => !(Get(item, "id") is string) || object.Equals(Get(item, "id"), NameOfWorker));
    }
}
