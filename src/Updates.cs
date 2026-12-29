using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;

internal static class Releases
{
    internal sealed class LatestUnavailableException : IOException { }
    internal sealed class Latest
    {
        public string tag_name { get; set; }
        public bool prerelease { get; set; }
        public bool draft { get; set; }
    }

    internal static string ParseLatest(string json, string local)
    {
        var release = new JavaScriptSerializer { MaxJsonLength = 524288 }.Deserialize<Latest>(json);
        if (release == null || release.draft || release.prerelease || string.IsNullOrEmpty(release.tag_name) ||
            !release.tag_name.StartsWith("v", StringComparison.Ordinal)) throw new InvalidDataException();
        string version = release.tag_name.Substring(1);
        if (!ReleasePackage.IsVersion(version)) throw new InvalidDataException();
        return new Version(version) > new Version(local) ? version : null;
    }

#if SMOKE
    internal static Func<string, int, byte[]> Transport;
    private static byte[] Get(string address, int limit) { return Transport(address, limit); }
#else
    private static byte[] Get(string address, int limit)
    {
        var uri = new Uri(address);
        for (int i = 0; i < 4; i++)
        {
            if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                !(uri.Host == "github.com" || uri.Host == "api.github.com" || uri.Host == "release-assets.githubusercontent.com" ||
                  uri.Host == "objects.githubusercontent.com")) throw new InvalidDataException();
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.UserAgent = "ZapretPortable/" + ProductRelease.Version;
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 15000;
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                {
                    uri = new Uri(uri, response.Headers["Location"]);
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > limit)
                    throw new InvalidDataException();
                using (var stream = response.GetResponseStream()) return ReleasePackage.ReadBounded(stream, limit);
            }
        }
        throw new InvalidDataException();
    }
#endif

    internal static string LatestVersion()
    {
        try
        {
            byte[] response = Get("https://api.github.com/repos/" + ReleasePackage.Project + "/releases/latest", 524288);
            return ParseLatest(Encoding.UTF8.GetString(response), ProductRelease.Version);
        }
        catch (WebException ex)
        {
            using (var response = ex.Response as HttpWebResponse)
            {
                if (response != null && response.StatusCode == HttpStatusCode.NotFound)
                    throw new LatestUnavailableException();
                throw;
            }
        }
    }

    internal static ReleasePackage Fetch(string version)
    {
        if (!ReleasePackage.IsVersion(version) || new Version(version) <= new Version(ProductRelease.Version))
            throw new InvalidDataException();
        string url = "https://github.com/" + ReleasePackage.Project + "/releases/download/v" + version +
            "/Zapret-Portable-v" + version + ".zip";
        byte[] sig = Get(url + ".sig", 1024);
        return new ReleasePackage(version, Get(url, ReleasePackage.Limit), sig,
            ReleasePackage.Resource("release-key.xml"), ReleasePackage.Resource("package-files.txt"));
    }
}

internal sealed partial class MainWindow
{
    private FlowButton updateNow, checkUpdates, updateBanner;
    private Label updateStatus;
    private ToolStripMenuItem trayUpdate;
    private string availableVersion;
    private bool checkingUpdates, updating, retryOnConnection;
    private static string Today { get { return DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture); } }

    private void BuildUpdates()
    {
        var card = Card(pages[4], 308, 148);
        Subtitle(card, "Обновления", 20, 12);
        updateStatus = Caption(card, "Проверяем GitHub при запуске раз в день. Установка только с вашего согласия.", 20, 45, 708, 42);
        checkUpdates = ButtonAt(card, "Проверить обновления", 20, 91, 254, 40,
            async delegate { await CheckUpdatesAsync(true); });
        updateNow = ButtonAt(card, "Обновить", 292, 91, 206, 40, async delegate { await InstallUpdateAsync(); }, "primary");
        updateBanner = ButtonAt(frame, "", 653, 17, 214, 42, async delegate { await InstallUpdateAsync(); }, "primary");
        updateNow.Visible = updateBanner.Visible = false;
    }

    private void AddUpdateTrayItem()
    {
        trayUpdate = new ToolStripMenuItem { Visible = false };
        trayUpdate.Click += async delegate { OpenWindow(); await InstallUpdateAsync(); };
        trayMenu.Items.Add(trayUpdate);
    }

    private void StartUpdateCheck()
    {
        string cached = Preferences.Read("available-version");
#if !SMOKE
        if (ReleasePackage.Resource("release-key.xml") == null)
        {
            updateStatus.Text = "Тестовая копия. Установка обновлений отключена до выпуска ключа.";
            checkUpdates.Enabled = false;
            return;
        }
#endif
        if (Preferences.Read("update-day") == Today && ReleasePackage.IsVersion(cached) &&
            new Version(cached) > new Version(ProductRelease.Version))
            ShowAvailable(cached);
#if !SMOKE
        BeginInvoke(new Action(async () => await CheckUpdatesAsync(false)));
#endif
    }

    private void ShowAvailable(string version)
    {
        availableVersion = version;
        updateNow.Visible = updateBanner.Visible = trayUpdate.Visible = version != null;
        updateStatus.Text = version == null ? "Установлена последняя версия." : "Доступна версия " + version + ". Обновите программу, когда будет удобно.";
        updateBanner.Text = "Обновить до " + version;
        trayUpdate.Text = "Доступна версия " + version + " — обновить";
    }

    private async Task<bool> RefreshReleaseAsync(bool notify)
    {
        string version;
        try
        {
            version = await Task.Run(() => Releases.LatestVersion());
        }
        catch (Exception ex)
        {
            if (IsDisposed || exitRequested) return false;
            Preferences.Save("available-version", "");
            ShowAvailable(null);
            if (!(ex is Releases.LatestUnavailableException)) throw;
            updateStatus.Text = "Стабильный выпуск на GitHub сейчас недоступен. Проверьте позже.";
            return false;
        }
        if (IsDisposed || exitRequested) return false;
        Preferences.Save("available-version", version ?? "");
        ShowAvailable(version);
        if (version != null && notify && (!Visible || WindowState == FormWindowState.Minimized) &&
            Preferences.Read("notice-day") != Today && Preferences.Save("notice-day", Today))
        {
#if !SMOKE
            tray.ShowBalloonTip(7000, "Zapret Portable", "Доступна версия " + version + ". Обновить можно через значок в трее.", ToolTipIcon.Info);
#endif
        }
        return true;
    }

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (checkingUpdates || updating || exitRequested || !checkUpdates.Enabled) return;
        if (!manual && !retryOnConnection && Preferences.Read("update-day") == Today) return;
        bool retry = retryOnConnection;
        retryOnConnection = false;
        checkingUpdates = true;
        checkUpdates.Enabled = false;
        if (manual) updateStatus.Text = "Проверяем GitHub…";
        string checkDay = Today;
        try
        {
            await RefreshReleaseAsync(!manual);
        }
        catch (Exception)
        {
            if (IsDisposed || exitRequested) return;
            retryOnConnection = !manual && !retry;
            updateStatus.Text = "Не удалось проверить GitHub. Можно повторить позже.";
        }
        finally
        {
            // Closing during the request must not mark yesterday's cached offer as current.
            if (!IsDisposed && !exitRequested) Preferences.Save("update-day", checkDay);
            checkingUpdates = false;
            if (!IsDisposed) checkUpdates.Enabled = true;
        }
    }

    private Panel updateScreen;
    private Label updateStage, updateHeading;
    private void ShowUpdateStage(string version, string message)
    {
        if (updateScreen == null)
        {
            updateScreen = new Panel { Dock = DockStyle.Fill, Tag = "canvas" };
            var box = new Sheet { Size = new System.Drawing.Size(560, 204) };
            updateScreen.Controls.Add(box);
            Caption(box, "ZAPRET PORTABLE", 30, 20, 500, 30, 11, "accent", true);
            updateHeading = Caption(box, "", 30, 54, 500, 46, 19, "", true);
            updateStage = Caption(box, "", 30, 106, 500, 38, 12);
            Caption(box, "После перезапуска нажмите «Старт».", 30, 150, 500, 30);
            if (scale != 1f) box.Scale(new System.Drawing.SizeF(scale, scale));
            updateScreen.Resize += delegate {
                box.Left = Math.Max(0, (updateScreen.ClientSize.Width - box.Width) / 2);
                box.Top = Math.Max(0, (updateScreen.ClientSize.Height - box.Height) / 2);
            };
            Controls.Add(updateScreen);
        }
        updateHeading.Text = "Обновление до " + version;
        updateStage.Text = updateStatus.Text = message;
        theme.Apply(updateScreen);
        updateScreen.BringToFront();
        updateScreen.Show();
        frame.Visible = false;
        frame.Enabled = trayMenu.Enabled = false;
        updateScreen.Update();
    }

    private void EndUpdateStage()
    {
        frame.Enabled = trayMenu.Enabled = true;
        frame.Visible = true;
        if (updateScreen != null) updateScreen.Hide();
    }

    private async Task InstallUpdateAsync()
    {
        if (availableVersion == null || checkingUpdates || updating || exitRequested) return;
        ShowPage(4);
        if (selection != null || diagnosing != null || changingDns || switchingService || switchingConfiguration ||
            stopping || manualStarting || checkingSystem || driverCleanupNeeded && run == null)
        {
            updateStatus.Text = "Дождитесь завершения текущего действия и нажмите «Обновить».";
            return;
        }
        string confirmedVersion = availableVersion;
        if (Ask("Обновить до " + confirmedVersion + "?", "Программа скачает обновление с GitHub, проверит подпись и перезапустится. Подключение прервётся. После перезапуска нажмите «Старт».",
            "Обновить", "Позже") != 0) return;
        updating = true;
        try
        {
            ShowUpdateStage(confirmedVersion, "Проверяем, доступен ли выпуск…");
            if (!await RefreshReleaseAsync(false) || availableVersion != confirmedVersion) return;
            ShowUpdateStage(confirmedVersion, "Скачиваем и проверяем обновление…");
            var package = await Task.Run(() => Releases.Fetch(confirmedVersion));
            if (exitRequested || IsDisposed) return;
            if (dnsReadError || dnsMismatch || networkPending || diagnosing != null || stopping)
                throw new InvalidOperationException();
            ShowUpdateStage(confirmedVersion, "Готовим перезапуск…");
            if (run != null) await FinishRunAsync("Остановлен", "Подготовка обновления.", false);
            if (exitRequested || IsDisposed) return;
            if (driverCleanupNeeded || run != null) throw new InvalidOperationException();
            if (dnsOverride != null)
            {
                if (!dnsOverride.OwnedBySession) throw new InvalidOperationException();
                await ToggleDnsAsync();
                if (exitRequested || IsDisposed) return;
            }
            if (dnsReadError || dnsOverride != null || DnsNetworkSwitch.Load() != null)
            {
                updateStatus.Text = "Не удалось подтвердить возврат DNS. Обновление отложено.";
                return;
            }
            Program.PendingUpdate = package;
            RequestExit();
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            updateStatus.Text = "Подпись не подтверждена. Обновление отменено.";
        }
        catch (Exception)
        {
            if (!IsDisposed) updateStatus.Text = "Не удалось завершить подготовку. Текущая версия сохранена.";
        }
        finally
        {
            updating = false;
            if (!IsDisposed) EndUpdateStage();
        }
    }
}
