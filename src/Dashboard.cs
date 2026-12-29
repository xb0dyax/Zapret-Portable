using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class MainWindow
{
    // Existing page IDs are also used by repair, ranking and profile actions.
    private readonly string[] titles = { "Обзор", "Профили", "Рейтинг ALT", "Диагностика", "Настройки", "Игры", "Проверки", "Конструктор", "Расширенные", "Обратная связь", "Руководство" };
    private readonly Panel[] pages = new Panel[11];
    private readonly Dictionary<int, FlowButton> navigation = new Dictionary<int, FlowButton>();
    private readonly Dictionary<int, FlowButton> tabs = new Dictionary<int, FlowButton>();
    private FlowButton exitButton;
    private PresetPicker dnsPicker;
    private Label providerNote;
#if SMOKE
    private static bool GamesAvailable;
#else
    private static readonly bool GamesAvailable = false;
#endif

    private static int Section(int page)
    {
        if (page == 1 || page == 2 || page == 7) return 8;
        if (page >= 10) return 10;
        return page == 6 ? 3 : page;
    }

    private void AddTabs(int[] ids, string[] labels)
    {
        int step = 764 / ids.Length;
        for (int i = 0; i < ids.Length; i++)
        {
            int page = ids[i];
            tabs[page] = ButtonAt(frame, labels[i], 234 + i*step, 76, step-10, 42, delegate { ShowPage(page); });
        }
    }
    private readonly GameTile[] gameBoxes = new GameTile[GameProfiles.Catalog.Length];
    private readonly ToolTip hints = new ToolTip { AutoPopDelay = 15000 };
    private Panel frame;
    private Sheet hero;
    private Label heading, modeSummary, status, detail, serviceNotice, activePreset,
        profileSummary, profileSource, profileName, gamesNote, resultsTitle, dnsState, dnsNote, railState, settingsNote;
    private FlowButton action, themeButton, applyGames, discardGames, checksLink, auditLink, diagnoseLink,
        dnsModeLink, networkNotice, fullTestLink, saveProfile, useProfile, importProfile, exportProfile, applyMode, dnsShortcut;
    private ComboBox presets;
    private ListBox profileList;
    private CheckBox startup;
    private int currentPage;
    private float scale;
    private Icon brand;
    private bool manualStarting;
    private bool dnsReadError;
    private Reachable readyGames;
    private readonly Dictionary<Reachable, Label> cells = new Dictionary<Reachable, Label>();

    private static T Put<T>(Control parent, T child, int x, int y, int width, int height) where T : Control
    {
        child.SetBounds(x, y, width, height);
        child.TabIndex = parent.Controls.Count;
        parent.Controls.Add(child);
        return child;
    }

    // All controls in this single-window application share a small set of fonts.
    private static readonly Dictionary<float, Font> fonts = new Dictionary<float, Font>();
    private static Font Face(float size, bool strong = false)
    {
        float key = strong ? -size : size;
        Font font;
        if (!fonts.TryGetValue(key, out font))
            fonts.Add(key, font = new Font(strong ? "Segoe UI Semibold" : "Segoe UI", size));
        return font;
    }

    private static Label Caption(Control parent, string text, int x, int y, int w, int h,
        float size = 10.5f, string role = "muted", bool strong = false)
    {
        return Put(parent, new Label { Text = text, AutoEllipsis = true, UseMnemonic = false,
            Font = Face(size, strong), Tag = role, TextAlign = ContentAlignment.MiddleLeft }, x, y, w, h);
    }

    private static FlowButton ButtonAt(Control parent, string name, int x, int y, int w, int h,
        EventHandler click, string role = "", string icon = null, float size = 11)
    {
        var b = Put(parent, new FlowButton { Text = name, Tag = role, Glyph = icon, Font = Face(size, true) }, x, y, w, h);
        b.Click += click;
        return b;
    }

    private static Sheet Card(Control parent, int y, int height)
    {
        return Put(parent, new Sheet(), 0, y, 754, height);
    }

    private static void Subtitle(Control parent, string name, int x, int y, int width = 405)
    {
        Caption(parent, name, x, y, width, 30, 13, "", true);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    private void BuildWindow()
    {
        SuspendLayout();
        Font = Face(10);
        AutoScaleMode = AutoScaleMode.None;
        using (Graphics context = CreateGraphics()) scale = context.DpiX / 96f;
        using (var logo = new Bitmap(64, 64))
        {
            using (var g = Graphics.FromImage(logo)) Art.Logo(g, 64);
            IntPtr handle = logo.GetHicon();
            try { brand = (Icon)Icon.FromHandle(handle).Clone(); }
            finally { DestroyIcon(handle); }
            Icon = brand;
        }
        frame = Put(this, new Panel { Tag = "canvas" }, 0, 0, 1016, 768);
        var rail = Put(frame, new Panel { Tag = "rail" }, 0, 0, 206, 768);
        var mark = Put(rail, new Panel { Tag = "rail" }, 22, 27, 40, 40);
        mark.Paint += delegate(object sender, PaintEventArgs e) { Art.Logo(e.Graphics, mark.Width); };
        Caption(rail, "Zapret", 73, 18, 123, 35, 18, "", true);
        Caption(rail, "P O R T A B L E", 75, 50, 124, 19, 8, "muted", true);
        int[] sections = { 0, 8, 5, 3, 4, 9, 10 };
        string[] glyphs = { "\uE80F", "\uE9E9", GamesAvailable ? "\uE7FC" : "\uE72E", "\uE9D9", "\uE713", "\uE8BD", "\uE897" };
        for (int i = 0; i < sections.Length; i++)
        {
            int page = sections[i];
            navigation[page] = ButtonAt(rail, titles[page], 12, 104+54*i, 182, 46,
                delegate { ShowPage(page); }, "nav", glyphs[i], 10.5f);
        }
        if (!GamesAvailable) hints.SetToolTip(navigation[5], "Игры в разработке");
        railState = Caption(rail, "", 26, 483, 162, 85, 10, "tone", true);
        themeButton = ButtonAt(rail, "", 12, 580, 182, 44, delegate { ToggleTheme(); }, "nav");
        exitButton = ButtonAt(rail, "Выход", 12, 630, 182, 44, delegate { ConfirmExit(); }, "nav", "\uE7E8");
        hints.SetToolTip(exitButton, "Остановить программу и вернуть прежний DNS");
        Caption(rail, "Zapret Portable  " + ProductRelease.Version, 26, 703, 170, 35, 9.5f);
        heading = Caption(frame, titles[0], 234, 13, 404, 48, 20, "", true);
        ButtonAt(frame, "В трей", 868, 18, 120, 40, delegate { Hide(); }, "link", "\uE896");
        AddTabs(new[] { 8, 2, 1, 7 }, new[] { "ALT и DNS", "Рейтинг ALT", "Профили", "Конструктор" });
        AddTabs(new[] { 3, 6 }, new[] { "Сеть и отчёты", "Проверки" });
        for (int i = 0; i < pages.Length; i++)
        {
            bool tabbed = tabs.ContainsKey(i);
            pages[i] = Put(frame, new Panel { Tag = "canvas", Visible = false }, 234, tabbed ? 134 : 76, 754, tabbed ? 610 : 668);
        }
        BuildOverview();
        BuildProfiles();
        BuildRanking();
        BuildNetwork();
        BuildSettings();
        BuildUpdates();
        BuildFeedback();
        BuildWorkshop();
        BuildGuide();
        if (scale != 1f) frame.Scale(new SizeF(scale, scale));
        AutoScroll = true;
        var area = Screen.FromControl(this).WorkingArea;
        ClientSize = new Size(Math.Min(frame.Width, area.Width-24), Math.Min(frame.Height, area.Height-56));
        MinimumSize = new Size(Math.Min(740, Width), Math.Min(500, Height));
        Resize += delegate
        {
            frame.Location = new Point(Math.Max(0, (ClientSize.Width-frame.Width)/2) + AutoScrollPosition.X,
                Math.Max(0, (ClientSize.Height-frame.Height)/2) + AutoScrollPosition.Y);

        };
        ResumeLayout(true);
    }

    private Label saveWarning;

    private void BuildOverview()
    {
        hero = Card(pages[0], 0, 202);
        hero.Tag = "hero";
        modeSummary = Caption(hero, "", 25, 16, 486, 29, 11, "accent", true);
        status = Caption(hero, "", 22, 46, 505, 48, 19, "tone", true);
        detail = Caption(hero, "", 25, 95, 490, 57, 11);
        saveWarning = Caption(hero, "", 25, 150, 680, 27, 9.5f, "tone", true);
        selfCheckShortcut = ButtonAt(hero, "Самопроверка", 538, 116, 188, 36,
            async delegate { await ShowSelfCheckAsync(); }, "link");
        selfCheckShortcut.Visible = false;
        action = ButtonAt(hero, "Старт", 538, 52, 188, 62, async delegate { await ToggleRunAsync(); }, "primary", "\uE768", 14);

        var dns = Card(pages[0], 218, 150);
        homeDnsTitle = Caption(dns, "", 23, 12, 704, 34, 13, "", true);
        homeDns = Caption(dns, "", 25, 47, 489, 55, 10.5f);
        dnsFeedback = Caption(dns, "", 25, 101, 702, 40, 10, "tone");
        dnsShortcut = ButtonAt(dns, "", 538, 49, 188, 48, async delegate { await ToggleDnsAsync(); });
        var results = Card(pages[0], 384, 284);
        resultsTitle = Caption(results, "Доступность сервисов", 23, 14, 510, 34, 13, "", true);
        repeat = ButtonAt(results, "Проверить", 538, 13, 188, 38, async delegate { await DiagnoseNetworkAsync(false, true); }, "link");
        string[] names = { "YouTube", "Discord", "Google", "Cloudflare" };
        Reachable[] keys = { Reachable.YouTube, Reachable.Discord, Reachable.GoogleSites, Reachable.CloudflareSites };
        for (int i = 0; i < keys.Length; i++)
        {
            int left = 25 + i%2*358;
            int y = 66 + i/2*47;
            Caption(results, names[i], left, y, 132, 31, 11, "", true);
            cells[keys[i]] = Caption(results, "", left+133, y, 210, 31, 10.5f, "tone", true);
        }
        resultAdvice = Caption(results, "", 25, 153, 488, 48, 10);
        fix = ButtonAt(results, "Исправить проблемы", 522, 157, 204, 42, async delegate { await HelpAsync(null); }, "link", null, 10);
        openChecks = ButtonAt(results, "", 24, 215, 702, 46, delegate { FilterChecks(0); ShowPage(6); });
        if (GamesAvailable) BuildGames();
        else
        {
            var pending = Card(pages[5], 0, 286);
            Caption(pending, "В разработке", 28, 38, 690, 31, 11, "accent", true);
            Caption(pending, "Поддержка игр", 26, 79, 690, 46, 20, "", true);
            Caption(pending, "Готовим отдельные режимы подключения для игр.\nПока можно проверить доступ к сайтам на вкладке «Обзор».", 28, 136, 690, 72, 12);
            ButtonAt(pending, "Перейти на обзор", 28, 218, 217, 43, delegate { ShowPage(0); });
        }
        BuildChecks();
    }

    private Label homeDnsTitle, dnsFeedback, homeDns, reportNote, emptyChecks;
    private FlowButton repeat, openChecks, refreshChecks;
    private ListBox checkRows;
    private ProbeResult[] readings = new ProbeResult[0];
    private readonly FlowButton[] groups = new FlowButton[4];
    private int group;

    private TextBox gameSearch;
    private FlowButton gameFilter;
    private int gameGroup;
    private Action filterGames;

    private void BuildGames()
    {
        var top = Card(pages[5], 0, 115);
        Caption(top, "Поиск", 20, 17, 66, 30, 11, "", true);
        gameSearch = Put(top, new TextBox { Tag = "input", Font = Face(12), AccessibleName = "Поиск игры" }, 91, 20, 292, 34);
        var search = gameSearch;
        discardGames = ButtonAt(top, "Сбросить", 410, 15, 126, 40, delegate
        {
            SetGameBoxes(run == null ? readyGames : activeGames);
            ChangeGames();
        }, "link");
        applyGames = ButtonAt(top, "Применить игры", 549, 15, 185, 40, async delegate
        {
            ShowPage(0);
            if (HasPendingGames)
                await SwitchConfigurationAsync(configuredSelection is NamedProfile ? presets.Items[0] : configuredSelection,
                    SelectedGames(), true);
        }, "primary");
        gamesNote = Caption(top, "", 20, 59, 710, 48);
        var list = Put(pages[5], new FlowLayoutPanel { AutoScroll = true, Tag = "canvas", WrapContents = false,
            FlowDirection = FlowDirection.TopDown }, 0, 130, 754, 477);
        for (int i = 0; i < gameBoxes.Length; i++)
        {
            var game = GameProfiles.Catalog[i];
            var row = Put(list, new Sheet { Margin = new Padding(0,0,0,9) }, 0, 0, 733, 110);
            var tile = Put(row, new GameTile { Text = game.Name, Font = Face(11, true) }, 14, 15, 231, 79);
            tile.CheckedChanged += delegate { if (!applyingProfile) ChangeGames(); };
            gameBoxes[i] = tile;
            Caption(row, game.Coverage, 255, 4, 463, 64);
            helpButtons.Add(ButtonAt(row, "Игра не работает", 253, 69, 196, 34, async delegate { await HelpAsync(game); }, "link"));
        }
        var empty = Caption(list, "Игра не найдена. Измените запрос.", 0, 0, 690, 54);
        empty.Visible = false;
        gameFilter = ButtonAt(pages[5], "", 470, 614, 262, 42, delegate
        {
            gameGroup = (gameGroup + 1) % 3;
            list.AutoScrollPosition = Point.Empty;
            filterGames();
        });
        filterGames = delegate
        {
            gameFilter.Text = (gameGroup == 0 ? "Все игры" : gameGroup == 1 ? "Выбранные" : "Изменения") + "   ·   Сменить";
            empty.Text = search.Text.Trim().Length != 0 ? "Нет совпадений. Измените запрос или фильтр." :
                gameGroup == 1 ? "Пока ничего не выбрано. Смените фильтр, чтобы добавить игры." :
                "Нет отложенных изменений. Смените фильтр, чтобы увидеть игры.";
            int count = 0;
            foreach (var tile in gameBoxes)
            {
                string query = search.Text.Trim();
                bool match = tile.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (tile.Text == "Overwatch 2" && "овервотч".Contains(query.ToLowerInvariant())) ||
                    (tile.Text == "Roblox" && "роблокс".Contains(query.ToLowerInvariant())) ||
                    (tile.Text == "Apex Legends" && "апекс".Contains(query.ToLowerInvariant())) ||
                    (tile.Text == "PUBG" && "пабг".Contains(query.ToLowerInvariant()));
                if (gameGroup == 1) match &= tile.Checked;
                if (gameGroup == 2)
                {
                    int index = Array.IndexOf(gameBoxes, tile);
                    var current = run != null && activeChoice != null ? activeGames : readyGames;
                    match &= tile.Checked != ((current & GameProfiles.Catalog[index].Checks) != 0);
                }
                tile.Parent.Visible = match;
                if (match) count++;
            }
            empty.Visible = count == 0;
        };
        ButtonAt(pages[5], "Правила и адреса", 0, 614, 222, 42, delegate { ShowText("Игры и адреса", GameProfiles.DescribeCatalog()); });
        ButtonAt(pages[5], "Игровые проверки", 239, 614, 215, 42, delegate { FilterChecks(2); ShowPage(6); });
        search.TextChanged += delegate { list.AutoScrollPosition = Point.Empty; filterGames(); };
        filterGames();
    }

    private void BuildChecks()
    {
        var top = Card(pages[6], 0, 101);
        reportNote = Caption(top, "", 18, 5, 475, 49, 11, "", true);
        refreshChecks = ButtonAt(top, "", 510, 12, 225, 39, async delegate { await DiagnoseNetworkAsync(false, true); }, "primary");
        Caption(top, "Ответ сайта подтверждает связь. Видео и голос лучше проверить в самом приложении.", 18, 55, 717, 34);
        for (int i = 0; i < groups.Length; i++)
        {
            int index = i;
            groups[i] = ButtonAt(pages[6], "", GamesAvailable ? i*190 : (i == 3 ? 382 : 0), 115,
                GamesAvailable ? 181 : 372, 38, delegate { FilterChecks(index); });
            if (!GamesAvailable) groups[i].Visible = i == 0 || i == 3;
        }
        checkRows = Put(pages[6], new ListBox { BorderStyle = BorderStyle.None, IntegralHeight = false, Tag = "canvas",
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = (int)(75*scale), AccessibleName = "Результаты HTTPS" }, 0, 166, 754, 338);
        checkRows.DrawItem += DrawReading;
        checkRows.DoubleClick += delegate { OpenReading(); };
        checkRows.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) OpenReading(); };
        emptyChecks = Caption(pages[6], "", 34, 214, 680, 99, 12);
        emptyChecks.TextAlign = ContentAlignment.MiddleCenter;
        openCheck = ButtonAt(pages[6], "Открыть выбранную проверку", 0, 515, 302, 44, delegate { OpenReading(); });
        checksLink = ButtonAt(pages[6], "Весь отчёт", 523, 515, 228, 41,
            delegate { ShowText("Последняя проверка HTTPS", checkDetails); }, "link");
    }

    private FlowButton openCheck;
    private void OpenReading()
    {
        var row = checkRows.SelectedItem as ProbeResult;
        if (row != null) ShowText(row.Probe.Name, row.Probe.Url + "\n\n" + row.State + "\n" + row.Detail.Replace(" / ", "\n") +
            (row.Dns ? "\n\nОшибка DNS повторилась. Чтобы проверить остальные адреса, откройте «Диагностика» → «Сеть и отчёты» → «Проверить сеть»." : "") +
            (row.Probe.HostOnly ? "\n\nПроверяем только связь с сервером. Даже если он ответил, нужная страница может быть недоступна." : ""));
    }

    private void FilterChecks(int index)
    {
        group = index;
        string[] names = { "Все", "Основные", "Игры", "Проблемы" };
        checkRows.Items.Clear();
        for (int i = 0; i < names.Length; i++)
        {
            var rows = readings.Where(row => row.Probe.IsPrimary &&
                (i == 0 || (i == 3 ? !row.Passed : ((row.Probe.Check & Reachable.MainSites) != 0) == (i == 1)))).ToArray();
            groups[i].Text = names[i] + "   " + rows.Length;
            groups[i].Tag = i == index ? "current" : "";
            groups[i].Invalidate();
            if (i == index) checkRows.Items.AddRange(rows);
        }
        openCheck.Enabled = checkRows.Visible = checkRows.Items.Count > 0;
        emptyChecks.Visible = checkRows.Items.Count == 0;
        emptyChecks.Text = readings.Length == 0 ? "Нажмите «Проверить», чтобы получить результаты." :
            index == 2 ? "Выберите игры и снова нажмите «Проверить»." : "Все адреса прошли проверку.";
        if (checkRows.Items.Count > 0) checkRows.SelectedIndex = 0;
    }

    private void DrawReading(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var item = (ProbeResult)checkRows.Items[e.Index];
        var r = e.Bounds;
        int u = (int)(10*scale);
        using (var fill = new SolidBrush(theme.Canvas)) e.Graphics.FillRectangle(fill, r);
        r.Height -= u;
        Art.Round(e.Graphics, r, u, theme.Surface, (e.State & DrawItemState.Selected) != 0 ? theme.Accent : theme.Border);
        var name = Face(10.5f, true);
        {
            Art.Text(e.Graphics, item.Probe.Name, name, new Rectangle(2*u,r.Y+u/2,r.Width-21*u,3*u), theme.Ink);
            Art.Text(e.Graphics, item.State, name, new Rectangle(r.Width-17*u,r.Y+u/2,16*u,3*u),
                item.Unclear ? theme.Warning : item.Passed ? theme.Good : theme.Error, true);
            Art.Text(e.Graphics, item.Detail, Font, new Rectangle(2*u,r.Y+3*u,r.Width-4*u,3*u), theme.Muted);
        }
    }

    private PresetPicker basis, block, donor;
    private FlowButton createStrategy, preview;
    private Label strategyInfo, strategyGames;

    private void BuildWorkshop()
    {
        var top = Card(pages[7], 0, 300);
        Subtitle(top, "Своя стратегия из двух ALT", 20, 13);
        Caption(top, "Оставьте основу и замените один блок. В списке источников только совместимые варианты с отличающимися правилами. Исходные файлы сохранятся без изменений.", 20, 47, 703, 56);
        string[] labels = { "Основа", "Блок", "Взять из" };
        var inputs = new PresetPicker[3];
        for (int i = 0; i < inputs.Length; i++)
        {
            Caption(top, labels[i], 20, 114+i*55, 180, 34, 11, "", true);
            inputs[i] = Put(top, new PresetPicker { Font = Face(11), AccessibleName = labels[i] }, 195, 115+i*55, 535, 36);
        }
        basis = inputs[0]; block = inputs[1]; donor = inputs[2];
        block.Items.AddRange(new[] { "Domain TLS", "Youtube" });
        if (GamesAvailable) block.Items.Add(PresetChoice.RobloxTls);
        block.SelectedIndex = 0;
        var bottom = Card(pages[7], 314, 246);
        strategyGames = Caption(bottom, "", 20, 12, 704, 51, 11, "", true);
        strategyInfo = Caption(bottom, "", 20, 66, 705, 70);
        preview = ButtonAt(bottom, "Просмотреть BAT", 20, 175, 193, 44, delegate
        {
            var choice = DraftStrategy();
            if (choice != null) ShowText("Предпросмотр стратегии", choice.Compose(directory) ?? "Блок больше недоступен.");
        });
        if (GamesAvailable) ButtonAt(bottom, "Изменить игры", 222, 175, 190, 44, delegate { ShowPage(5); }, "link");
        createStrategy = ButtonAt(bottom, "Сохранить как профиль", 461, 175, 267, 44, delegate
        {
            var choice = DraftStrategy();
            if (choice == null || choice.Compose(directory) == null) { RefreshSources(); return; }
            int before = profiles.Count;
            SaveNamedProfile(choice);
            if (profiles.Count > before) ShowPage(1);
        }, "primary");
        basis.SelectedIndexChanged += delegate { RefreshSources(); };
        block.SelectedIndexChanged += delegate { RefreshSources(); };
        donor.SelectedIndexChanged += delegate { UpdateDraft(); };
    }

    private PresetChoice DraftStrategy()
    {
        if (donor.SelectedItem == null || (block.SelectedIndex == 2 && (SelectedGames() & Reachable.Roblox) == 0)) return null;
        return new PresetChoice((string)basis.SelectedItem, (string)donor.SelectedItem, (string)block.SelectedItem);
    }

    private void RefreshSources()
    {
        var selected = donor.SelectedItem;
        donor.Items.Clear();
        foreach (var name in presetNames)
            if (name != (string)basis.SelectedItem && basis.SelectedItem != null &&
                new PresetChoice((string)basis.SelectedItem, name, (string)block.SelectedItem).Compose(directory) != null)
                donor.Items.Add(name);
        if (donor.Items.Count > 0) donor.SelectedIndex = selected == null ? 0 : Math.Max(0, donor.Items.IndexOf(selected));
        UpdateDraft();
    }

    private void UpdateDraft()
    {
        bool valid = DraftStrategy() != null;
        strategyGames.Text = GamesAvailable ? "Игры · " + GameProfiles.Summary(SelectedGames()) : "Сохраните стратегию в профиле, чтобы проверить её.";
        strategyInfo.Text = donor.Items.Count == 0 ? "Для этого блока нет отличающихся совместимых вариантов. Смените основу или блок." :
            !valid ? "Для отдельного правила Roblox выберите Roblox в разделе «Игры»." :
            "Применить стратегию можно во вкладке «Профили». Если связь ухудшится, попробуем вернуть прежний ALT.";
        preview.Enabled = valid;
        createStrategy.Enabled = valid && presets.Enabled && profileStoreError == null;
    }

    private void BuildProfiles()
    {
        var source = Card(pages[1], 0, 122);
        Subtitle(source, "Сохранить проверенную конфигурацию", 20, 13, 506);
        profileSource = Caption(source, "", 21, 46, 484, 60);
        saveProfile = ButtonAt(source, "Сохранить как…", 526, 40, 205, 43, delegate { SaveNamedProfile(); }, "primary", "\uE74E");
        var library = Card(pages[1], 136, 424);
        Subtitle(library, "Мои профили", 20, 15, 290);
        importProfile = ButtonAt(library, "Импорт из файла", 541, 13, 190, 38, delegate { ImportNamedProfile(); }, "", "\uE8B5");
        profileList = Put(library, new ListBox { BorderStyle = BorderStyle.None, IntegralHeight = false,
            Font = Face(11, true), DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = (int)(47*scale), Tag = "input" },
            22, 68, 294, 332);
        profileList.SelectedIndexChanged += delegate { UpdateProfileActions(); };
        profileList.DrawItem += delegate(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var profile = (NamedProfile)profileList.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var fill = new SolidBrush(selected ? theme.Selected : theme.Input)) e.Graphics.FillRectangle(fill, e.Bounds);
            Art.Text(e.Graphics, profile.Name, profileList.Font, Rectangle.Inflate(e.Bounds, -(int)(12*scale), 0),
                selected ? theme.Accent : theme.Ink);
            if (profileList.Focused) e.DrawFocusRectangle();
        };
        profileName = Caption(library, "", 342, 69, 388, 61, 14, "", true);
        profileSummary = Caption(library, "", 343, 137, 388, 130, 10.5f);
        useProfile = ButtonAt(library, "", 344, 303, 387, 44,
            async delegate { await ChangePresetAsync(profileList.SelectedItem); }, "primary");
        exportProfile = ButtonAt(library, "Экспорт выбранного в файл", 344, 358, 387, 42,
            delegate { ExportNamedProfile(); }, "", "\uE898");
    }

    private FlowButton compareDns;
    internal static decimal DnsScore(PingDiagnostics.Sample sample)
    {
        return 50m * sample.Received / 6m +
            (sample.Median.HasValue ? 35m * 100m / (100m + sample.Median.Value) : 0m) +
            (sample.Jitter.HasValue ? 15m * 20m / (20m + sample.Jitter.Value) : 0m);
    }

    private string dnsBenchmark;

    private async System.Threading.Tasks.Task CompareDnsAsync()
    {
        if (diagnosing != null || !compareDns.Enabled) return;
        using (var cancel = new System.Threading.CancellationTokenSource())
        {
            diagnosing = cancel;
            var original = run;
            dnsBenchmark = null;
            compareDns.Text = "Проверяем…";
            UpdateAction();
            try
            {
                var network = AutoPreset.NetworkKey();
                var results = await System.Threading.Tasks.Task.WhenAll(RobloxDnsAlternative.Resolvers.Select(
                    async provider => new { Name = provider.Name, Data = await System.Threading.Tasks.Task.Run(
                        () => LocalDoh.Benchmark(provider, 6, cancel.Token), cancel.Token) }));
                if (IsDisposed || exitRequested || cancel.IsCancellationRequested) return;
                if (network == null || network != AutoPreset.NetworkKey() || original != run)
                {
                    ShowText("Сравнение DoH", "Подключение изменилось или не определено. Повторите тест.");
                    return;
                }
                benchmarkAt = DateTime.Now;
                var ordered = results.OrderByDescending(x => x.Data.Received == 6)
                    .ThenByDescending(x => DnsScore(x.Data)).ToArray();
                var best = ordered[0];
                dnsBenchmark = string.Join("\n", ordered.Select(x => x.Name + " · " + x.Data.Describe()));
                bool tie = ordered.Skip(1).Any(x => x.Data.Received == best.Data.Received &&
                    DnsScore(x.Data) == DnsScore(best.Data));
                ShowText("Сравнение DoH", (best.Data.Received < 6 ? "Нет сервера с шестью успешными ответами." :
                    tie ? "Несколько серверов показали одинаковый результат." : "Рекомендуем " + best.Name) +
                    "\n\n" + dnsBenchmark + "\n\nРекомендуем только при 6/6. Ответы — 50%, скорость — 35%, стабильность — 15%. " +
                    "После двух первых неудач тест сервера прекращается. Это не пинг голосового канала. " +
                    "DNS не изменён. Чтобы применить результат, выберите сервер в списке и включите DoH.");
            }
            catch (OperationCanceledException) { }
            catch (Exception) { if (!IsDisposed && !exitRequested && !cancel.IsCancellationRequested)
                ShowText("Сравнение DoH", "Не удалось завершить сравнение. DNS не изменён."); }
            finally
            {
                diagnosing = null;
                if (!IsDisposed) { compareDns.Text = "Сравнить DNS"; UpdateAction(); }
            }
        }
    }

    private void BuildNetwork()
    {
        var dns = Card(pages[8], 247, 282);
        Subtitle(dns, "Защищённый DNS (DoH)", 20, 15);
        dnsState = Caption(dns, "", 21, 51, 700, 28, 11, "accent", true);
        dnsNote = Caption(dns, "", 21, 81, 710, 76);
        dnsModeLink = ButtonAt(dns, "", 21, 221, 312, 39, async delegate { await ToggleDnsAsync(); }, "primary");
        compareDns = ButtonAt(dns, "Сравнить DNS", 351, 221, 184, 39, async delegate { await CompareDnsAsync(); });
        hints.SetToolTip(compareDns, "До 6 запросов на сервер без изменения DNS Windows.");
        ButtonAt(dns, "Адаптер и DNS", 545, 221, 186, 39, delegate
        {
            ShowText("Адаптер и DNS", DnsNetworkSwitch.DescribeAdapter(dnsOverride) + "\n\n" +
                AutoPreset.DnsLabel() + "\n" + (dnsOutcome ?? "") + "\n\nДополнительные проверки\n" +
                string.Join("\n", readings.Where(row => !row.Probe.IsPrimary)
                    .Select(row => row.Probe.Name + " — " + row.State + " · " + row.Detail)), false);
        });
        dnsPicker = Put(dns, new PresetPicker { Font = Face(11), AccessibleName = "Сервер DoH" }, 21, 167, 312, 38);
        dnsPicker.Items.Add("Автоматически");
        foreach (var resolver in RobloxDnsAlternative.Resolvers) dnsPicker.Items.Add(resolver.Name);
        dnsPicker.SelectedIndex = Math.Max(0, dnsPicker.Items.IndexOf(Preferences.Read("dns-choice")));
        providerNote = Caption(dns, "", 351, 156, 380, 60);
        dnsPicker.SelectedIndexChanged += delegate
        {
            resolverWarning = Preferences.Save("dns-choice", (string)dnsPicker.SelectedItem) ?
                null : "Не удалось сохранить выбор DNS-сервера.";
            UpdateAction();
        };
        var diagnostics = Card(pages[3], 0, 193);
        Subtitle(diagnostics, "Проверка подключения", 20, 13);
        Caption(diagnostics, "Проверим, какие сайты отвечают и как быстро. Настройки сети останутся прежними.", 21, 47, 706, 50);
        diagnoseLink = ButtonAt(diagnostics, "Проверить сеть", 21, 116, 205, 48, async delegate { await DiagnoseNetworkAsync(); }, "", "\uE9D9");
        networkNotice = ButtonAt(diagnostics, "Последний отчёт", 241, 116, 490, 48, delegate { ShowText("Диагностика сети", networkDetails); }, "link");
        networkNotice.Visible = false;
        var log = Card(pages[3], 209, 132);
        Subtitle(log, "Диагностика", 20, 12, 225);
        selfCheckButton = ButtonAt(log, "Самопроверка", 262, 8, 223, 43,
            async delegate { await ShowSelfCheckAsync(); }, "link");
        ButtonAt(log, "Отчёт для помощи", 498, 8, 233, 43, delegate { ShowSupportReport(); }, "link");
        auditLink = ButtonAt(log, "Сравнить попытки", 21, 62, 228, 44, delegate
        {
            if (presetAudit != null && presetAudit.HasEntries)
                ShowText("Последняя серия попыток", presetAudit.Describe(activeChoice));
        });
        ButtonAt(log, "Журнал движка", 262, 62, 223, 44, delegate { OpenLog(); });
        ButtonAt(log, "Проверки HTTPS", 498, 62, 233, 44, delegate
        {
            ShowText("Последняя проверка HTTPS", checkDetails ?? "Результаты появятся после запуска.");
        });
    }

    private RobloxDnsAlternative.Resolver ChosenProvider
    {
        get { return dnsPicker.SelectedIndex <= 0 ? null : RobloxDnsAlternative.Resolvers[dnsPicker.SelectedIndex - 1]; }
    }

    private sealed class Topic
    {
        internal string Question, Link, Answer, Section;
        internal int Target;
        public override string ToString() { return Question; }
    }
    private readonly List<Topic> topics = new List<Topic>();
    private TextBox guideSearch;
    private ListBox questions;

    private void GuideCard(int page, int row, string title, string link, int target, string explanation)
    {
        topics.Add(new Topic { Question = title, Link = link, Target = target, Answer = explanation,
            Section = new[] { "Первые шаги", "ALT и профили", "Связь", "Программа" }[page - 10] });
    }

    private static string SearchKey(string text)
    {
        return text.ToLowerInvariant().Replace('ё','е').Replace("ютуб","youtube").Replace("дискорд","discord")
            .Replace("днс","dns").Replace("дох","doh").Replace("альт","alt").Replace("виндиверт","windivert");
    }

    private void BuildGuide()
    {
        GuideCard(10, 0, "Как подключиться в первый раз?", "Обзор", 0,
            "Закройте другие копии программы. Нажмите «Старт» и дождитесь результата. В автоподборе программа остановится на первом подходящем ALT. Его название появится над результатом.");
        GuideCard(10, 1, "Почему 7 из 7, а сайт не работает?", "Проверки", 6,
            "Семь проверок показывают, какие адреса ответили. Даже при 7 из 7 откройте нужное видео или зайдите в голосовой канал. Чтобы увидеть причину ошибки, выберите строку проверки.");
        GuideCard(10, 2, "Свернуть или остановить", "Обзор", 0,
            "Крестик и «В трей» оставляют подключение активным. Один щелчок по значку возвращает окно. «Стоп» выключает движок, но оставляет DoH. «Выход» завершает оба и возвращает прежний DNS.");
        GuideCard(10, 3, "Как закрепить ALT и отключить автоподбор?", "ALT и DNS", 8,
            "Выберите его в списке. Нажмите «Выбрать для старта» или «Применить режим». Выбор сохранится после перезапуска. Для возврата к автоматическому поиску так же примените «Автоподбор».");
        GuideCard(11, 4, "Что такое ALT и какой выбрать?", "ALT и DNS", 8,
            "ALT — вариант правил обработки трафика. Номер означает другой набор правил. ALT11 не обязательно лучше ALT6. Начните с автоподбора, затем проверьте видео или звонок. Если всё работает, менять вариант необязательно.");
        GuideCard(11, 5, "Почему «Старт» и полный тест выбирают разные ALT?", "Рейтинг ALT", 2,
            "«Старт» заканчивает поиск при первом полном успехе. Сначала пробуем лидера за последние 7 дней для этой сети, игр и режима DNS. Полный тест сравнивает все ALT и повторно проверяет до трёх лидеров. При разнице до 0,5 балла баланс может оставить активный ALT.");
        GuideCard(11, 0, "Как сравнить ALT", "Рейтинг ALT", 2,
            "В ручном режиме и профиле нажмите «Сравнить ALT». Связь временно прервётся. После теста вернётся исходный режим. В автоподборе «Найти лучший ALT» может сразу сменить вариант.");
        GuideCard(11, 1, "Как читать рейтинг", "Рейтинг ALT", 2,
            "Главное — доступность. «Баланс качества» учитывает стабильность и даёт допуск 5 мс. «Приоритет пинга» выбирает меньшую задержку. Для тестов с 1.0.4 смените режим в настройках и откройте рейтинг. Оба варианта уже рассчитаны.");
        GuideCard(11, 2, "Сохранить удачный вариант", "Профили", 1,
            "На рабочем подключении нажмите «Сохранить как…» и задайте имя. В списке можно применить или экспортировать профиль. Импорт добавляет профиль в список. Для запуска выберите его отдельно.");
        GuideCard(11, 3, "Собрать свой профиль", "Конструктор", 7,
            "Выберите основной ALT и блок из другого варианта. Посмотрите результат через «Просмотреть BAT», сохраните как профиль и примените его. Если не уверены, начните со штатных ALT. Раздел игр пока в разработке.");
        GuideCard(12, 4, "Зачем включать DNS и DoH?", "ALT и DNS", 8,
            "DNS переводит имя сайта в адрес. DoH шифрует запрос к DNS-серверу. Если браузер пишет NXDOMAIN, попробуйте DoH и снова откройте страницу. Настройка действует на весь адаптер. Более быстрый DNS не гарантирует меньший пинг в звонке.");
        GuideCard(12, 5, "Как понять пинг, потери и джиттер?", "Рейтинг ALT", 2,
            "Пинг — время ответа в миллисекундах. Джиттер показывает, насколько оно меняется. При близком пинге полезнее стабильные ответы. Сайт может пропускать запросы ICMP даже при исправной связи. Проверяйте голос в самом Discord.");
        GuideCard(12, 0, "Если не открывается сайт", "ALT и DNS", 8,
            "DoH шифрует запросы адресов сайтов. «Сравнить DNS» проверит три сервера без изменения настроек. При включении DoH для всего адаптера в режиме «Автоматически» пробуем Cloudflare, Google и Quad9 до первого успеха.");
        GuideCard(12, 1, "YouTube открывается без видео", "Проверки", 6,
            "Проверьте главную страницу и ролик отдельно. Даже при 7/7 нажмите «Исправить проблемы» на обзоре. Выберите «Попробовать другой ALT» и снова откройте видео. Подтвердите результат или верните прежний вариант.");
        GuideCard(12, 2, "Высокий пинг в Discord", "ALT и DNS", 8,
            "Сравните два ALT в одном голосовом канале без смены DNS. После переключения переподключитесь к звонку. Смотрите пинг и потери пакетов в Discord. Проверка Gateway API не измеряет задержку голоса.");
        GuideCard(12, 3, "Как найти причину сбоя", "Диагностика", 3,
            "Нажмите «Проверить сеть», изучите дополнительные адреса и отчёт о DNS. При проблемах запуска используйте самопроверку. История и резерв помогают вернуться к проверенным настройкам.");
        GuideCard(13, 0, "Вход в Windows и внешний вид", "Настройки", 4,
            "Можно отдельно включить запуск в трее, запуск ALT и включение DoH при входе. Здесь же меняется подтверждение выхода. Для смены темы нажмите кнопку над «Выходом» слева.");
        GuideCard(13, 1, "Как обновиться", "Настройки", 4,
            "Программа проверяет GitHub при запуске раз в день. Вручную нажмите «Проверить обновления». После согласия программа проверит подпись ZIP и перезапустится. Нажмите «Старт». Профили и списки сохраняются.");
        GuideCard(13, 2, "Сообщить об ошибке", "Обратная связь", 9,
            "Укажите ALT, режим DNS, действия и результат. Контакт необязателен. По желанию добавьте сводку и проверьте её перед отправкой. Пинг появится после проверки сети или рейтинга. Не указывайте пароли.");
        GuideCard(13, 3, "Как удалить программу", "Настройки", 4,
            "Выключите автозапуск и DoH, проверьте возврат DNS и нажмите «Выход». Для ZIP удалите папку копии. Для установки используйте удаление в Windows. Очистка данных доступна в установщике с 1.0.2. Сохраните нужные списки заранее.");
        GuideCard(13, 4, "Зачем права администратора и WinDivert?", "Диагностика", 3,
            "Движок использует драйвер WinDivert для обработки сетевых пакетов. Права нужны и для изменения DNS адаптера. Если защитник блокирует файл, остановите установку и проверьте источник. Не отключайте защиту.");
        GuideCard(13, 5, "Что попадает в сводку и где она хранится?", "Обратная связь", 9,
            "Статистика за 30 дней хранится рядом с программой в FlowsealPortable. Рейтинг сохраняется отдельно. Отправка возможна только по кнопке. Включите сводку, проверьте текст и дату замеров. Для обновления снимка выключите и включите переключатель.");

        var page = pages[10];
        var top = Card(page, 0, 76);
        Caption(top, "Поиск", 22, 17, 81, 40, 12, "", true);
        guideSearch = Put(top, new TextBox { Tag = "input", Font = Face(12), MaxLength = 100,
            AccessibleName = "Поиск по вопросам и ответам" }, 112, 22, 477, 33);
        ButtonAt(top, "Очистить", 601, 17, 132, 40, delegate { guideSearch.Clear(); guideSearch.Focus(); }, "link");
        var list = Card(page, 89, 296);
        var count = Caption(list, "", 22, 9, 705, 34, 11, "accent", true);
        questions = Put(list, new ListBox { BorderStyle = BorderStyle.None, IntegralHeight = false,
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = (int)(38*scale), Font = Face(11),
            AccessibleName = "Вопросы" }, 14, 50, 726, 230);
        questions.DrawItem += delegate(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= questions.Items.Count) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var fill = new SolidBrush(selected ? WindowTheme.Blend(theme.Surface, theme.Accent, 15) : theme.Surface))
                e.Graphics.FillRectangle(fill, e.Bounds);
            var rect = e.Bounds;
            rect.Inflate(-(int)(9*scale),0);
            Art.Text(e.Graphics, questions.Items[e.Index].ToString(), questions.Font, rect, selected ? theme.Accent : theme.Ink);
        };
        var detailCard = Card(page, 398, 266);
        var title = Caption(detailCard, "", 22, 14, 710, 38, 12, "", true);
        var answer = Caption(detailCard, "", 22, 58, 710, 134, 11);
        answer.TextAlign = ContentAlignment.TopLeft;
        var jump = ButtonAt(detailCard, "", 21, 202, 260, 43, delegate {
            var topic = questions.SelectedItem as Topic;
            if (topic != null) ShowPage(topic.Target);
        }, "primary");
        var section = Caption(detailCard, "", 308, 204, 420, 40);
        Action show = delegate {
            var q = questions.SelectedItem as Topic;
            title.Text = q == null ? "Совпадений нет" : q.Question;
            answer.Text = q == null ? "Попробуйте одно слово, например «пинг», «YouTube» или «удалить»." : q.Answer;
            jump.Visible = q != null;
            jump.Text = q == null ? "" : "Открыть · " + q.Link;
            section.Text = q == null ? "" : q.Section;
        };
        questions.SelectedIndexChanged += delegate { show(); };
        EventHandler filter = delegate {
            var words = SearchKey(guideSearch.Text).Split(new[] {' ', '?', ','}, StringSplitOptions.RemoveEmptyEntries);
            questions.BeginUpdate();
            questions.Items.Clear();
            foreach (var t in topics)
            {
                string key = SearchKey(t.Question + " " + t.Answer + " " + t.Section + " " + t.Link);
                if (words.All(w => key.Contains(w))) questions.Items.Add(t);
            }
            if (questions.Items.Count > 0) questions.SelectedIndex = 0;
            questions.EndUpdate();
            count.Text = words.Length == 0 ? "Выберите вопрос   ·   Список можно прокрутить" : "Найдено вопросов · " + questions.Items.Count;
            show();
        };
        guideSearch.TextChanged += filter;
        filter(null, EventArgs.Empty);
    }

    private CheckBox confirmExit;
    private PresetPicker rankingMode;
    private Label rankingHint;

    private void UpdateRankingHint()
    {
        rankingHint.Text = AutoPreset.PrioritizePing ?
            "При равной доступности выигрывает меньший пинг, даже при разнице в 1 мс." :
            "Учитываем стабильность. Разница в пинге до 5 мс не даёт преимущества.";
    }
    private void BuildSettings()
    {
        var history = Card(pages[3], 357, 151);
        Subtitle(history, "История и резерв", 20, 12);
        Caption(history, "После успешной проверки в истории можно сохранить ALT и DNS для этой сети.", 20, 47, 710, 34);
        ButtonAt(history, "История", 21, 88, 339, 43, delegate { ShowHistory(); });
        restoreBackup = ButtonAt(history, "Вернуть резерв", 377, 88, 354, 43, async delegate { await RestoreBackupAsync(); });
        var mode = Card(pages[8], 0, 232);
        Subtitle(mode, "Режим запуска", 20, 15);
        activePreset = Caption(mode, "", 21, 45, 700, 43, 10.5f);
        presets = Put(mode, new PresetPicker { Font = Face(11), AccessibleName = "Режим и пресет" }, 22, 89, 465, 40);
        presets.SelectedIndexChanged += delegate { UpdateModeButton(); };
        applyMode = ButtonAt(mode, "Выбрать режим", 505, 88, 226, 42,
            async delegate { await ChangePresetAsync(presets.SelectedItem); }, "primary");
        settingsNote = Caption(mode, "", 21, 134, 701, 42);
        ButtonAt(mode, "Просмотр конфигураций BAT", 21, 178, 297, 41, delegate { ShowConfiguration(); }, "", "\uE943");
        ButtonAt(mode, "Полный тест и рейтинг", 333, 178, 251, 41, delegate { ShowPage(2); }, "link");
        var system = Card(pages[4], 0, 292);
        Subtitle(system, "При входе в Windows", 20, 13);
        startup = Put(system, new SettingToggle { Text = "Запускать программу в трее", Font = Face(11, true) }, 14, 50, 726, 48);
        startup.CheckedChanged += delegate { if (!updatingStartup) UpdateLogonSetting(startup.Checked, false); };
        autoAlt = StartupOption(system, "Запускать выбранный ALT или профиль", "auto-alt", true, 100);
        autoDoh = StartupOption(system, DnsNetworkSwitch.CanSetDns ? "Включать защищённый DNS (DoH)" :
            "DoH недоступен в этой версии Windows", "auto-doh", false, 150);
        Caption(system, "В режиме автоподбора запускается последний рабочий ALT.", 22, 202, 704, 40);
        serviceNotice = Caption(system, "", 22, 239, 700, 44, 10, "tone");
        var about = Card(pages[4], 472, 192);
        Subtitle(about, "Рейтинг ALT", 20, 20, 355);
        AutoPreset.LoadRankingPreference();
        rankingMode = Put(about, new PresetPicker { Font = Face(11), AccessibleName = "Режим рейтинга ALT" },
            396, 13, 335, 39);
        rankingMode.Items.AddRange(new object[] { "Баланс качества", "Приоритет пинга" });
        rankingMode.SelectedIndex = AutoPreset.PrioritizePing ? 1 : 0;
        rankingHint = Caption(about, "", 21, 54, 710, 38, 10.5f);
        UpdateRankingHint();
        rankingMode.SelectedIndexChanged += delegate
        {
            bool ping = rankingMode.SelectedIndex == 1;
            if (ping == AutoPreset.PrioritizePing) return;
            if (!AutoPreset.SaveRankingPreference(ping))
            {
                rankingMode.SelectedIndex = AutoPreset.PrioritizePing ? 1 : 0;
                rankingHint.Text = "Не удалось сохранить режим. Остался прежний выбор.";
                return;
            }
            UpdateRankingHint();
            hints.SetToolTip(rankingHint, "Для тестов с 1.0.4 откройте рейтинг заново. Повторный тест не нужен.");
        };
        confirmExit = StartupOption(about, "Спрашивать перед выходом при активном подключении", "confirm-exit", true, 96);
        Caption(about, "Zapret Portable " + ProductRelease.Version + "   ·   x_b0dya_x   ·   На основе Flowseal и zapret2 от bol-van", 21, 146, 710, 36, 10.5f);
    }

    private void ShowPage(int page, bool refresh = true)
    {
        if (currentPage == 9 && page != 9 && !feedbackBusy) attachMetrics.Checked = false;
        currentPage = page;
        int section = Section(page);
        heading.Text = titles[section];
        railState.Visible = page != 0;
        for (int i = 0; i < pages.Length; i++) pages[i].Visible = i == page;
        foreach (var item in navigation) item.Value.Tag = item.Key == section ? "selected" : "nav";
        foreach (var tab in tabs)
        {
            tab.Value.Visible = Section(tab.Key) == section;
            tab.Value.Tag = tab.Key == page ? "current" : "";
        }
        themeButton.Text = theme.Dark ? "Светлая тема" : "Тёмная тема";
        themeButton.Glyph = theme.Dark ? "\uE706" : "\uE708";
        if (page == 7 && basis.Items.Count == 0 && presetNames.Length > 0)
        {
            basis.Items.AddRange(presetNames);
            basis.SelectedItem = activeChoice == null ? presetNames[0] : activeChoice.Base;
        }
        if (page == 7) UpdateDraft();
        if (page == 2 && refresh) LoadRanking();
        theme.Apply(this);
    }

    private void UpdateModeButton()
    {
        applyMode.Enabled = presets.Enabled && presets.SelectedItem != null && (missingManual || presets.SelectedItem != configuredSelection);
        applyMode.Text = run == null ? "Выбрать для старта" : "Применить режим";
        settingsNote.Text = applyMode.Enabled ?
            "Выбор ещё не применён. Нажмите «" + applyMode.Text + "» перед полным тестом." :
            presets.SelectedIndex <= 0 ?
            "Сначала проверим лидера рейтинга за 7 дней, если условия совпадают." :
            presets.SelectedItem is NamedProfile ? "Если связь ухудшится, попробуем вернуть прежний ALT." :
            "Запомним этот ALT после применения. Проверки не переключат его автоматически.";
    }

    private void PaintResults(Reachable games, bool checking, Reachable? checks, NetworkReport report)
    {
        Reachable expected = NetworkDiagnostics.Expected(games);
        var mainChecks = NetworkDiagnostics.SelectedProbes(games).Where(p => (p.Check & expected) != 0).ToArray();
        int total = mainChecks.Count(p => (p.Check & Reachable.MainSites) != 0);
        int passed = mainChecks.Count(p => (p.Check & Reachable.MainSites & checks.GetValueOrDefault()) != 0);
        foreach (var pair in cells)
        {
            Reachable key = pair.Key == Reachable.Discord ? Reachable.DiscordSites :
                pair.Key == Reachable.YouTube ? Reachable.YouTubeSites : pair.Key;
            var cell = pair.Value;
            bool enabled = (expected & key) != 0;

            string text = "Не выбрано";
            Color color = Muted;
            if (enabled && checking) { text = "Проверяем…"; color = theme.Accent; }
            else if (enabled && !checks.HasValue) text = "Не проверяли";
            else if (enabled)
            {
                if ((checks.Value & key) == key) { text = "●   Прошло"; color = theme.Good; }
                else if (report != null && (report.Unclear & key) != 0) { text = "●   Неясно"; color = theme.Warning; }
                else
                {
                    text = report != null && (report.DnsFailures & key) != 0 ? "●   Ошибка DNS" : "●   Не прошло";
                    color = Error;
                }
            }
            if (checks.HasValue && !checking && enabled)
            {
                int count = mainChecks.Count(probe => (probe.Check & key) != 0);
                int ok = mainChecks.Count(probe => (probe.Check & key & checks.Value) != 0);
                text = ok + " из " + count + "   ·   " + text.TrimStart('●', ' ');
            }
            cell.Text = text;
            cell.ForeColor = color;
            hints.SetToolTip(cell, enabled && report != null ? report.DescribeChecks(key) : null);
        }
        resultsTitle.Text = "Доступность сервисов" + (checks.HasValue ? "    " + passed + " из " + total +
            "   ·   " + DateTime.Now.ToString("HH:mm") : "");
        if (!changingDns && report != null) dnsMessage = null;
        feedbackPing = null;
        dnsBenchmark = null;
        readings = report == null ? new ProbeResult[0] : report.Results.ToArray();
        var primary = readings.Where(row => (row.Probe.Check & expected) != 0).ToArray();
        int problems = primary.Count(row => !row.Passed);
        openChecks.Text = primary.Length == 0 ? "Открыть проверки" :
            "Все проверки  ·  " + primary.Length + (problems == 0 ? "     Все прошли" : "     Проблемы  ·  " + problems) + "     →";
        reportNote.Text = resultsTitle.Text + (checking ? " · идёт замер" : checks.HasValue ?
            (run == null ? "\nБез активного пресета" : "\n" + (activeChoice == null ? "Проверка запуска" : activeChoice.DisplayName)) : "");
        FilterChecks(group);
    }

    private void RefreshGames(bool ready)
    {
        if (!GamesAvailable) return;
        bool running = run != null && activeChoice != null;
        bool pending = HasPendingGames;
        bool changed = SelectedGames() != readyGames;
        bool named = configuredSelection is NamedProfile;
        discardGames.Visible = ready && (running ? pending : changed);
        discardGames.Enabled = ready;
        applyGames.Visible = running;
        applyGames.Enabled = ready && pending;
        for (int i = 0; i < gameBoxes.Length; i++)
        {
            var tile = gameBoxes[i];
            tile.Enabled = ready;
            bool on = running && (activeGames & GameProfiles.Catalog[i].Checks) != 0;
            tile.Pending = running && on != tile.Checked;
            tile.Caption = running ? (on ? tile.Checked ? "Включено" : "Будет выключено" :
                tile.Checked ? "Будет включено" : "Выключено") : tile.Checked ? "Выбрано" : "Не выбрано";
            tile.AccessibleDescription = tile.Caption;
            tile.Invalidate();
        }
        filterGames();
        gamesNote.Text = gamesWarning ?? (switchingConfiguration ? "Проверяем изменения. Сравним с ранее доступными адресами." :
            running ? "Активны · " + GameProfiles.Catalog.Count(g => (activeGames & g.Checks) != 0) +
                "     Выбраны · " + gameBoxes.Count(tile => tile.Checked) +
                "     Изменений · " + gameBoxes.Count(tile => tile.Pending) +
                (pending && named ? "   /   Изменения включат автоподбор. Профиль сохранится." : "") :
            selection != null || run != null ? "Набор для запуска · " + GameProfiles.Summary(SelectedGames()) :
            changed && named ? "«Старт» запустит автоподбор с выбранными играми. Сохранённый профиль не изменится." :
            "Выбрано игр · " + gameBoxes.Count(tile => tile.Checked) + " из " + gameBoxes.Length +
                "     Настройки применятся вместе при нажатии «Старт».");
    }

    private void UpdateProfileActions()
    {
        var profile = profileList.SelectedItem as NamedProfile;
        bool ready = presets.Enabled;
        bool current = profile != null && profile == configuredSelection && (run != null || SelectedGames() == readyGames);
        profileList.Enabled = ready;
        useProfile.Enabled = ready && profile != null && CanUseProfile(profile) && !current;
        useProfile.Text = current ? run == null ? "Выбран для старта" : "Профиль активен" :
            run == null ? "Выбрать для старта" : "Применить профиль";
        saveProfile.Enabled = ready && lastWorkingChoice != null && profileStoreError == null;
        importProfile.Enabled = ready && presetNames.Length != 0 && profileStoreError == null;
        exportProfile.Enabled = ready && profile != null;
        profileSource.Text = lastWorkingChoice == null ? "После запуска здесь появится рабочий ALT. Его можно сохранить под своим именем." :
            (run == lastWorkingRun && run != null ? "Сейчас · " : "Последний результат · ") + lastWorkingChoice.DisplayName +
            (GamesAvailable ? "\nИгры · " + GameProfiles.Summary(lastWorkingGames) : "");
        profileName.Text = profile == null ? "Нет сохранённых профилей" : profile.Name;
        profileSummary.Text = profileStoreError != null ? "Ошибка чтения каталога. " + profileStoreError :
            profile == null ? "Сохраните рабочий ALT или откройте профиль из файла." :
            !CanUseProfile(profile) ? "В этом профиле есть игровые настройки. Его можно экспортировать. Запуск будет доступен вместе с играми." :
            "ALT · " + Friendly(profile.Choice.DisplayName) + (GamesAvailable ? "\nИгры · " + GameProfiles.Summary(profile.Games) : "") + "\n\n" +
            (run == null ? "Выберите профиль, затем нажмите «Старт» на экране обзора." :
            "Проверим подключение. Если связь ухудшится, попробуем вернуть прежние настройки.");
    }

    private string dnsMessage;
    private void UpdateDnsState()
    {
        bool recover = dnsReadError || dnsOverride != null && !dnsOverride.Confirmed;
        bool legacy = DnsNetworkSwitch.LegacyWindows;
        string scope = legacy ? "Windows 10 · локальный DoH для IPv4 всего адаптера до выхода." :
            "Windows будет использовать DoH для текущего подключения.";
        string state = changingDns ? dnsProgress : recover ? "Нужно вернуть прежний DNS" :
            dnsMismatch ? "Сеть изменилась" :
            dnsOverride == null ? "Выключен" : dnsOverride.Plain ? dnsOverride.Name : "Включён · " + dnsOverride.Name;
        dnsState.Text = state;
        homeDnsTitle.Text = "Защищённый DNS (DoH)   ·   " + state;
        dnsShortcut.Text = dnsModeLink.Text = changingDns ? "Подождите…" : recover ? "Восстановить DNS" :
            dnsOverride == null ? "Включить DoH" : dnsOverride.Plain ? "Вернуть DNS" : "Выключить DoH";
        bool dnsErrors = readings.Any(row => row.Dns && row.Probe.IsPrimary);
        homeDns.Text = recover ? "Не удалось подтвердить настройки сети. Нажмите «Восстановить DNS», чтобы вернуть прежние настройки." :
            dnsMismatch ? "Подключение изменилось. Проверьте настройки в разделе «Диагностика»." :
            dnsOverride != null && dnsOverride.Plain ? "Сначала нажмите «Вернуть DNS». Затем можно включить защищённый DNS." :
            dnsOverride == null ? "Может помочь, если не открываются сайты или не загружаются картинки." :
            "Запросы адресов сайтов защищены. DoH работает и после нажатия «Стоп».";
        dnsFeedback.Text = changingDns ? "Проверяем, сохранилась ли связь." :
            recover ? dnsRecoveryError ?? "Если восстановление не удаётся, откройте раздел «Диагностика»." :
            dnsMismatch ? "Настройки сохранены для другого подключения." :
            dnsOverride != null && dnsOverride.Plain ? "Вернём прежние настройки." :
            dnsOverride != null && dnsErrors ? "Некоторые адреса не найдены. Откройте «Диагностика» → «Сеть и отчёты» → «Проверить сеть»." :
            dnsErrors && dnsOverride == null && (dnsRestored || dnsMessage == null) ?
            "После включения DoH проверим проблемные адреса. При выходе вернём прежний DNS." :
            dnsMessage ?? (dnsOverride != null ? "Чтобы вернуть прежний DNS, выключите DoH или нажмите «Выход»." :
            "Если всё работает, оставьте DoH выключенным.");
        hints.SetToolTip(homeDns, "Изменение действует для текущего подключения до выхода из приложения. Выбор сервера в разделе «Расширенные».");
        hints.SetToolTip(dnsFeedback, dnsFeedback.Text);
        dnsFeedback.ForeColor = recover || dnsMismatch || dnsMessage != null && dnsOverride == null && !dnsRestored ? theme.Warning : theme.Accent;
        dnsNote.Text = recover ? dnsFeedback.Text : scope + "\nПри выходе вернём прежний DNS. На случай сбоя создаём временную задачу Windows.\n" + dnsFeedback.Text;
        hints.SetToolTip(dnsNote, dnsNote.Text);
        dnsNote.ForeColor = recover ? Error : Muted;
    }

    private string dnsProgress;
    private bool dnsRestored;

    private void UpdateSaveWarning()
    {
        saveWarning.Text = string.Join(" ", new[] { gamesWarning, startupWarning, resolverWarning,
            presetAudit == null ? null : presetAudit.SaveWarning }.Where(message => !string.IsNullOrEmpty(message)));
        saveWarning.ForeColor = theme.Warning;
        hints.SetToolTip(saveWarning, saveWarning.Text);
    }

    private void UpdateAction()
    {
        bool busy = stopping || changingDns || switchingService || switchingConfiguration || selection != null;
        UpdateSaveWarning();
        if (networkPending && !busy && diagnosing == null && !networkDelay.Enabled && !exitRequested)
            networkDelay.Start();
        bool canEdit = !busy && diagnosing == null && configuredSelection != null &&
            (run == null ? !driverCleanupNeeded : activeChoice != null);
        rankingMode.Enabled = !busy && diagnosing == null && !exitRequested;
        bool auto = configuredSelection != null && configuredSelection == presets.Items[0];
        action.Text = switchingService ? "Служба…" : stopping ? "Остановка…" : restoringConfiguration ? "Возврат…" :
            selection != null ? "Отмена" : switchingConfiguration ? "Смена…" :
            run != null ? "Стоп" : driverCleanupNeeded ? "Повторить стоп" : "Старт";
        action.Tag = run != null && !busy ? "stop" : "primary";
        action.Glyph = busy || driverCleanupNeeded && run == null ? null : run == null ? "\uE768" : "\uE71A";
        action.Enabled = !stopping && !changingDns && !switchingService && !restoringConfiguration && configuredSelection != null &&
            (!switchingConfiguration || selection != null) && (selection == null || !selection.IsCancellationRequested);
        action.Invalidate();
        trayAction.Text = action.Text;
        trayAction.Enabled = action.Enabled;
        presets.Enabled = canEdit;
        restoreBackup.Enabled = canEdit && !HasPendingGames && !dnsReadError && !dnsMismatch && !exitRequested;
        RefreshGames(canEdit);
        UpdateModeButton();
        UpdateProfileActions();
        UpdateDnsState();
        selfCheckShortcut.Enabled = selfCheckButton.Enabled = !busy && diagnosing == null && !checkingSystem && !exitRequested;
        diagnoseLink.Enabled = !busy && (run == null || activeChoice != null);
        compareDns.Enabled = dnsModeLink.Enabled = diagnoseLink.Enabled && diagnosing == null;
        dnsShortcut.Enabled = dnsModeLink.Enabled;
        if (!DnsNetworkSwitch.CanSetDns && dnsOverride == null)
        {
            dnsFeedback.Text = "В этой версии Windows доступна только диагностика.";
            dnsShortcut.Enabled = dnsModeLink.Enabled = false;
            dnsShortcut.Text = dnsModeLink.Text = "Только диагностика";
            homeDns.Text = dnsNote.Text = "Для включения DoH нужна Windows 10 сборки 19041 или новее.";
            hints.SetToolTip(homeDns, homeDns.Text);
            hints.SetToolTip(dnsNote, dnsNote.Text);
            hints.SetToolTip(dnsFeedback, dnsFeedback.Text);
        }
        dnsPicker.Enabled = dnsModeLink.Enabled && dnsOverride == null && !dnsReadError;
        providerNote.Text = !DnsNetworkSwitch.CanSetDns && dnsOverride == null ? "" :
            dnsOverride != null ? "Чтобы сменить сервер, сначала выключите DoH." :
            ChosenProvider == null ? "Сначала проверим Cloudflare, затем Google и Quad9." : "При включении проверим только " + ChosenProvider.Name + ".";
        repeat.Visible = readings.Length > 0 || diagnosing != null;
        openChecks.Visible = readings.Length > 0;
        repeat.Enabled = refreshChecks.Enabled = diagnoseLink.Enabled;
        repeat.Text = refreshChecks.Text = diagnosing != null && !changingDns ? "Отменить" : "Проверить";
        UpdateHelpers(canEdit);
        UpdateDraft();
        diagnoseLink.Text = diagnosing == null || changingDns ? "Проверить сеть" : "Отменить проверку";
        auditLink.Enabled = presetAudit != null && presetAudit.HasEntries && !busy;
        checksLink.Enabled = !busy && !string.IsNullOrEmpty(checkDetails);
        checksLink.Text = readings.Length == 0 ? "Последний отчёт" : "Весь отчёт";
        fullTestLink.Enabled = canEdit && !missingManual && !HasPendingGames;
        fullTestLink.Text = auto ? "Найти лучший ALT" : "Сравнить ALT";
        var named = configuredSelection as NamedProfile;
        string mode = named != null ? "Профиль · " + named.Name :
            configuredSelection == null ? "Нет пресетов" : auto ? "Автоподбор" : "Ручной режим";
        string preset = activeChoice != null ? activeChoice.DisplayName : named != null ? named.Choice.DisplayName :
            auto ? "" : configuredSelection as string;
        modeSummary.Text = named != null && run == null && SelectedGames() != readyGames && !switchingConfiguration ?
            "Автоподбор   /   Изменён набор игр" : string.IsNullOrEmpty(preset) ? mode : Friendly(preset) + "    /    " + mode;
        activePreset.Text = (run == null ? "Для старта выбран режим «" + mode + "»" : "Сейчас работает · " + mode) +
            (string.IsNullOrEmpty(preset) ? "" : "   /   " + Friendly(preset));
        railState.Visible = currentPage != 0;
        railState.Text = changingDns ? "Настройка DNS…" : diagnosing != null ? "Диагностика сети…" :
            status.Text + (dnsOverride != null && dnsOverride.Confirmed && !dnsMismatch && !dnsReadError ? "\nDNS · " + dnsOverride.Name : "");
        railState.ForeColor = status.ForeColor;
    }
}
