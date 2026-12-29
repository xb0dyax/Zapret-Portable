using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

internal sealed class NamedProfile
{
    internal readonly string Name;
    internal readonly PresetChoice Choice;
    internal readonly Reachable StoredGames;
    internal Reachable Games { get { return StoredGames & Reachable.Games; } }

    internal NamedProfile(string name, PresetChoice choice, Reachable games)
    {
        Name = name;
        Choice = choice;
        StoredGames = games;
    }

    public override string ToString()
    {
        return "Профиль · " + Name;
    }
}

internal static class NamedProfiles
{
    internal const int NameLimit = 64;
    private static readonly string Catalog = Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory, "FlowsealPortable", "profiles.xml");

    internal static NamedProfile[] Load(string[] presets, out string selected)
    {
        string manual;
        return Load(presets, out selected, out manual);
    }

    internal static NamedProfile[] Load(string[] presets, out string selected, out string manual)
    {
        selected = null;
        manual = null;
        if (!File.Exists(Catalog))
            return new NamedProfile[0];
        XElement root = ReadXml(Catalog, 1024 * 1024);
        if (root.Name != "flowseal-profiles" || (string)root.Attribute("version") != "1")
            throw new InvalidDataException("Версия каталога профилей не поддерживается.");
        NamedProfile[] profiles = root.Elements().Select(item => ReadProfile(item, presets)).ToArray();
        if (profiles.Select(profile => profile.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != profiles.Length)
            throw new InvalidDataException("В каталоге профилей повторяются имена.");
        selected = (string)root.Attribute("selected");
        if (selected == null) manual = (string)root.Attribute("manual");
        return profiles;
    }

    internal static void Save(IEnumerable<NamedProfile> profiles, NamedProfile selected, string manual = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Catalog));
        WriteXml(Catalog, new XElement("flowseal-profiles", new XAttribute("version", 1),
            selected != null ? new XAttribute("selected", selected.Name) :
                manual == null ? null : new XAttribute("manual", manual), profiles.Select(WriteProfile)));
    }

    internal static NamedProfile Import(string path, string[] presets)
    {
        return ReadProfile(ReadXml(path, 8192), presets);
    }

    internal static void Export(string path, NamedProfile profile)
    {
        WriteXml(path, WriteProfile(profile));
    }

    internal static bool ValidName(string name)
    {
        return !string.IsNullOrWhiteSpace(name) && name.Length <= NameLimit && !name.Any(char.IsControl) &&
            name == name.Trim();
    }

    private static XElement ReadXml(string path, long limit)
    {
        using (var stream = File.OpenRead(path))
        {
            if (stream.Length > limit)
                throw new InvalidDataException("Файл профилей слишком большой.");
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = limit
            }))
                return XDocument.Load(reader).Root;
        }
    }

    private static NamedProfile ReadProfile(XElement data, string[] presets)
    {
        if (data.Name != "flowseal-profile" || (string)data.Attribute("version") != "1" ||
            (string)data.Attribute("engine") != "1.0.7" || data.HasElements || !string.IsNullOrWhiteSpace(data.Value) ||
            data.Attributes().Count() != 5)
            throw new InvalidDataException("Формат профиля или версия движка не поддерживается.");
        string name = (string)data.Attribute("name");
        string preset = (string)data.Attribute("preset");
        int flags;
        if (!ValidName(name) || preset == null ||
            !int.TryParse((string)data.Attribute("games"), NumberStyles.None, CultureInfo.InvariantCulture, out flags) ||
            (flags & ~(int)(Reachable.Games | Reachable.Archived)) != 0 ||
            ((flags & (int)Reachable.Roblox) != 0 && (flags & (int)Reachable.Roblox) != (int)Reachable.Roblox))
            throw new InvalidDataException("Имя профиля или набор игровых галочек повреждены.");
        PresetChoice choice = PresetChoice.FromHistory(preset, presets);
        if (choice == null || (choice.IsRobloxRule && (flags & (int)Reachable.Roblox) == 0))
            throw new InvalidDataException("Профиль ссылается на пресет, которого нет в этой сборке.");
        return new NamedProfile(name, choice, (Reachable)flags);
    }

    private static XElement WriteProfile(NamedProfile profile)
    {
        return new XElement("flowseal-profile", new XAttribute("version", 1), new XAttribute("engine", "1.0.7"),
            new XAttribute("name", profile.Name), new XAttribute("preset", profile.Choice.HistoryValue),
            new XAttribute("games", (int)profile.StoredGames));
    }

    private static void WriteXml(string path, XElement document)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            document.Save(temporary);
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
