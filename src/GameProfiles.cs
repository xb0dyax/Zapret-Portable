using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

internal sealed class GameProfile
{
    internal readonly string Name;
    internal readonly Reachable Checks;
    internal readonly string Include;
    internal readonly string Exclude;
    internal readonly string Coverage;
    internal readonly NetworkProbe[] Probes;

    internal GameProfile(string name, string include, string exclude, string coverage, params NetworkProbe[] probes)
    {
        Name = name;
        Include = include;
        Exclude = exclude;
        Coverage = coverage;
        Probes = probes;
        Checks = probes.Aggregate(Reachable.None, (checks, probe) => checks | probe.Check) & Reachable.Games;
    }
}

internal static class GameProfiles
{
    internal const string RobloxDomains = "roblox.com,rbxcdn.com";

    internal static readonly GameProfile[] Catalog =
    {
        new GameProfile("Roblox", RobloxDomains, null,
            "Проверяем сайт, версию клиента, адрес запуска, аватарку и обложку. Вход в мир проверьте в игре.",
            new NetworkProbe(Reachable.RobloxSite, "Roblox · сайт",
                "https://www.roblox.com/", "text/html"),
            new NetworkProbe(Reachable.RobloxUpdate, "Roblox · версия клиента",
                "https://clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer", "application/json"),
            new NetworkProbe(Reachable.RobloxLaunch, "Roblox · HTTPS до адреса запуска",
                "https://assetgame.roblox.com/", null),
            new NetworkProbe(Reachable.RobloxAvatar, "Roblox · аватарка",
                "https://thumbnails.roblox.com/v1/users/avatar-headshot?userIds=1&size=150x150&format=Png&isCircular=false",
                "application/json", robloxImage: RobloxImage.Avatar),
            new NetworkProbe(Reachable.RobloxCover, "Roblox · обложка",
                "https://thumbnails.roblox.com/v1/games/multiget/thumbnails?universeIds=321778215&countPerUniverse=1&defaults=true&size=768x432&format=Png&isCircular=false",
                "application/json", robloxImage: RobloxImage.Cover)),
        new GameProfile("Apex Legends", null, "stryder.respawn.com,experimentation-apex.data.ea.com",
            "Исключаем два сервиса Apex из обработки сайтов. Проверяем страницу игры на сайте EA.",
            new NetworkProbe(Reachable.Apex, "Apex Legends · страница EA",
                "https://www.ea.com/games/apex-legends/apex-legends", "text/html")),
        new GameProfile("PUBG", null, "pubg.com,playbattlegrounds.com",
            "Исключаем PUBG из обработки сайтов, чтобы избежать конфликтов. Проверяем статус API.",
            new NetworkProbe(Reachable.Pubg, "PUBG · статус API",
                "https://api.pubg.com/status", "application/vnd.api+json")),
        new GameProfile("Overwatch 2", "overwatch.blizzard.com,battle.net", null,
            "Добавляет сайт игры и Battle.net. Проверяем сайт Overwatch. Вход и матчи проверяются в игре.",
            new NetworkProbe(Reachable.Overwatch, "Overwatch 2 · сайт Blizzard",
                "https://overwatch.blizzard.com/en-us/", "text/html")),
    };

#if ARCHIVED_GAMES
    private static readonly GameProfile[] Archive = {
        new GameProfile("Minecraft Java", "piston-meta.mojang.com,piston-data.mojang.com", null,
            "Добавляет узлы версий и файлов Java Edition. Проверяется ответ сервера списка версий. Вход и игровые серверы не проверяются.",
            new NetworkProbe(Reachable.Minecraft, "Minecraft Java · список версий",
                "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json", "application/json")),
        Site("Fortnite", Reachable.Fortnite, "fortnite.com", "https://www.fortnite.com/"),
        Site("VALORANT", Reachable.Valorant, "playvalorant.com", "https://playvalorant.com/en-us/"),
        Site("League of Legends", Reachable.League, "leagueoflegends.com", "https://www.leagueoflegends.com/en-us/"),
        Site("Genshin Impact", Reachable.Genshin, "genshin.hoyoverse.com", "https://genshin.hoyoverse.com/en/"),
        Site("Dota 2", Reachable.Dota, "dota2.com", "https://www.dota2.com/home"),
        Site("Counter-Strike 2", Reachable.CounterStrike, "counter-strike.net", "https://www.counter-strike.net/"),
    };

    private static GameProfile Site(string name, Reachable check, string domain, string url)
    {
        return new GameProfile(name, domain, null,
            "Веб-профиль · добавляет " + domain + " в правила пресета. Проверяется HTML сайта игры. Вход и матчи не проверяются.",
            new NetworkProbe(check, name + " · сайт игры", url, "text/html"));
    }

#endif
    internal static string Summary(Reachable games)
    {
        var selected = Enabled(games).ToArray();
        return selected.Length <= 2 ? Names(games) :
            selected[0].Name + ", " + selected[1].Name + " и ещё " + (selected.Length - 2);
    }

    private static readonly string Preferences = Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory, "FlowsealPortable", "games.txt");

    private static IEnumerable<GameProfile> Enabled(Reachable games)
    {
        return Catalog.Where(game => (games & game.Checks) != 0);
    }

    internal static string Names(Reachable games)
    {
        return games == Reachable.None ? "Нет" : string.Join(", ", Enabled(games).Select(game => game.Name));
    }

    internal static string DescribeCatalog()
    {
        return string.Join("\n\n", Catalog.Select(game => game.Name + "\n" + game.Coverage +
            "\nДомены правила: " + (game.Include ?? game.Exclude).Replace(",", ", ") +
            "\nПроверки HTTPS\n" + string.Join("\n", game.Probes.Select(probe => probe.Url)))) +
            "\n\nИгровые профили можно выбрать вместе. Выбранные адреса проверяются параллельно. " +
            "Проверки показывают доступность веб-адресов. Вход, матчи, игровой UDP и пинг здесь не проверяются.";
    }

    internal static string PresetArguments(Reachable games)
    {
        var selected = Enabled(games).ToArray();
        string include = string.Join(",", selected.Select(game => game.Include).Where(value => value != null));
        string exclude = string.Join(",", selected.Select(game => game.Exclude).Where(value => value != null));
        // The two batch arguments contain only catalog domain names or a fixed placeholder.
        return " \"" + (include.Length == 0 ? "-" : include) +
            "\" \"" + (exclude.Length == 0 ? "-" : exclude) + "\"";
    }

    internal static Reachable Load(out string error)
    {
        error = null;
        try
        {
            int value;
            if (int.TryParse(File.ReadAllText(Preferences), out value) && (value & ~(int)Reachable.Games) == 0)
                return (Reachable)value;
            error = "Настройки игр повреждены.";
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (IOException) { error = "Не удалось прочитать настройки игр."; }
        catch (UnauthorizedAccessException) { error = "Нет доступа к настройкам игр."; }
        return Reachable.None;
    }

    internal static bool Save(Reachable games)
    {
        try
        {
            string error;
            if (File.Exists(Preferences) && Load(out error) == games && error == null) return true;
            Directory.CreateDirectory(Path.GetDirectoryName(Preferences));
            File.WriteAllText(Preferences, ((int)games).ToString());
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
