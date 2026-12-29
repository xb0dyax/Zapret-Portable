using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class PresetChoice
{
    internal const string RobloxTls = "Roblox TLS";
    private static readonly string[] PersonalBlocks = { "Domain TLS", "Youtube", RobloxTls };
    private static readonly Regex ProfileStart = new Regex(@"(?m)^--name=""(?<name>[^""]+)""[ \t]+\^[ \t]*\r?$");
    private static readonly Regex ProfileEnd = new Regex(@"(?m)^--new[ \t]+\^[ \t]*\r?$");
    private static readonly Regex StrategyStart = new Regex(@"(?m)^--(?:payload|lua-desync)=");

    internal readonly string Base;
    internal readonly string Donor;
    internal readonly string Block;

    internal PresetChoice(string preset, string donor = null, string block = null)
    {
        Base = preset;
        Donor = donor;
        Block = block;
    }

    internal bool IsRobloxRule { get { return Block == RobloxTls; } }
    internal string DisplayName { get { return Donor == null ? Base :
        IsRobloxRule ? Base + " · правило Roblox" : "Персональный · " + Base; } }
    internal string HistoryValue { get { return Donor == null ? Base : Base + "|" + Donor + "|" + Block; } }

    internal static PresetChoice FromHistory(string value, string[] presets)
    {
        string[] fields = value.Split('|');
        if (!presets.Contains(fields[0]))
            return null;
        if (fields.Length == 1)
            return new PresetChoice(fields[0]);
        if (fields.Length == 3 && fields[0] != fields[1] && presets.Contains(fields[1]) &&
            PersonalBlocks.Contains(fields[2]))
            return new PresetChoice(fields[0], fields[1], fields[2]);
        return null;
    }

    internal static IEnumerable<PresetChoice> Improve(string preset, string donor, Reachable missing)
    {
        if (preset == donor)
            yield break;
        if ((missing & Reachable.YouTube) != 0)
            yield return new PresetChoice(preset, donor, "Youtube");
        yield return new PresetChoice(preset, donor, "Domain TLS");
    }

    internal string Compose(string directory)
    {
        string original;
        string alternative;
        try
        {
            original = File.ReadAllText(Path.Combine(directory, Base), Encoding.UTF8);
            alternative = File.ReadAllText(Path.Combine(directory, Donor), Encoding.UTF8);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        Match first = ProfileStart.Match(original);
        Match otherFirst = ProfileStart.Match(alternative);
        if (!first.Success || !otherFirst.Success)
            return null;
        string header = Header(original, first.Index);
        if (header == null || header != Header(alternative, otherFirst.Index))
            return null;

        Match originalBlock = FindBlock(original);
        Match donorBlock = FindBlock(alternative);
        if (originalBlock == null || donorBlock == null)
            return null;
        int originalEnd;
        int donorEnd;
        string current = Strategy(original, originalBlock, out originalEnd);
        string replacement = Strategy(alternative, donorBlock, out donorEnd);
        if (current == null || replacement == null || Normalize(current) == Normalize(replacement) ||
            Normalize(original.Substring(originalBlock.Index, originalEnd - originalBlock.Index)) !=
            Normalize(alternative.Substring(donorBlock.Index, donorEnd - donorBlock.Index)))
            return null;

        if (IsRobloxRule)
        {
            string line = original.Contains("\r\n") ? "\r\n" : "\n";
            string rule = string.Join(line, new[]
            {
                "--name=\"Roblox TLS\" ^",
                "--filter-tcp=443 ^",
                "--hostlist-domains=" + GameProfiles.RobloxDomains + " ^",
                "--import=h ^",
                replacement.TrimEnd('\r', '\n'),
                "--new ^", "", ""
            });
            return original.Insert(originalBlock.Index, rule);
        }

        return original.Substring(0, originalEnd) + replacement + original.Substring(originalEnd + current.Length);
    }

    private Match FindBlock(string script)
    {
        Match[] matches = ProfileStart.Matches(script).Cast<Match>()
            .Where(match => match.Groups["name"].Value == (IsRobloxRule ? "Domain TLS" : Block)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static string Strategy(string script, Match block, out int start)
    {
        start = 0;
        Match end = ProfileEnd.Match(script, block.Index + block.Length);
        Match next = ProfileStart.Match(script, block.Index + block.Length);
        if (!end.Success || (next.Success && next.Index < end.Index))
            return null;
        Match strategy = StrategyStart.Match(script, block.Index + block.Length);
        if (!strategy.Success || strategy.Index >= end.Index)
            return null;
        string lines = script.Substring(strategy.Index, end.Index - strategy.Index);
        if (!Regex.IsMatch(lines, @"\A(?:--(?:payload|lua-desync)=[^\r\n]+[ \t]+\^[ \t]*\r?\n)+[ \t\r\n]*\z"))
            return null;
        start = strategy.Index;
        return lines;
    }

    private static string Header(string script, int end)
    {
        int command = script.IndexOf("\"%BIN%winws2.exe\"", StringComparison.Ordinal);
        return command < 0 || command >= end ? null : Normalize(script.Substring(command, end - command));
    }

    private static string Normalize(string value)
    {
        return Regex.Replace(value, @"\s+", " ").Trim();
    }
}
