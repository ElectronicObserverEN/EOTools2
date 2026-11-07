using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace EOToolsWeb.Services.EquipmentUpgrades;

/// <summary>
/// What a line of the report asks for
/// </summary>
public enum UpgradeReportKind
{
    /// <summary>"X is missing an upgrade : Y (Day)": X must be added as a helper of Y on that day</summary>
    MissingHelper,

    /// <summary>"X can't upgrade : Y (Day)": X must not be a helper of Y on that day</summary>
    CannotUpgrade,
}

/// <summary>
/// A successfully parsed line of the report
/// </summary>
public record UpgradeReportLine(
    int LineNumber,
    string RawText,
    string ShipName,
    int ShipId,
    UpgradeReportKind Kind,
    string EquipmentName,
    IReadOnlyList<DayOfWeek> Days);

/// <summary>
/// A line of the report that could not be understood
/// </summary>
public record UpgradeReportParseError(int LineNumber, string RawText, string Message);

public record UpgradeReportParseResult(IReadOnlyList<UpgradeReportLine> Lines, IReadOnlyList<UpgradeReportParseError> Errors);

/// <summary>
/// Parses lines like (the ship name can be empty, only the id is used):
/// <code>Suzuya Kai Ni (503) is missing an upgrade : Prototype 20.3cm (no.4) Twin Gun Mount (Thursday)</code>
/// <code>Suzuya Kai Ni (503) can't upgrade : 8cm High-angle Gun (Thursday)</code>
/// </summary>
public static partial class UpgradeReportParser
{
    // [ship name] (ship id) <verb> : equipment name (day[, day...])
    // The ship name is optional (unknown ships have none): only the id matters.
    // The equipment name may itself contain parentheses, only the last group of the line is the day list.
    [GeneratedRegex(
        @"^\s*(?:(?<ship>.+?)\s*)?\((?<shipId>\d+)\)\s+(?:(?<missing>is\s+missing\s+an?\s+upgrade)|(?<cant>can\s*(?:['’‘`]\s*)?t\s+upgrade|cannot\s+upgrade))\s*:\s*(?<equip>.+?)\s*\((?<days>[^()]+)\)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LineRegex();

    public static UpgradeReportParseResult Parse(string? text)
    {
        List<UpgradeReportLine> lines = [];
        List<UpgradeReportParseError> errors = [];

        string[] rawLines = (text ?? "").Split(["\r\n", "\n", "\r"], StringSplitOptions.None);

        for (int i = 0; i < rawLines.Length; i++)
        {
            string raw = rawLines[i].Trim();

            if (raw.Length == 0) continue;

            Match match = LineRegex().Match(raw);

            if (!match.Success)
            {
                errors.Add(new(i + 1, raw, "Line not recognized. Expected: \"<ship> (<id>) is missing an upgrade : <equipment> (<day>)\" or \"<ship> (<id>) can't upgrade : <equipment> (<day>)\""));
                continue;
            }

            if (!int.TryParse(match.Groups["shipId"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int shipId))
            {
                errors.Add(new(i + 1, raw, $"Invalid ship id '{match.Groups["shipId"].Value}'"));
                continue;
            }

            if (!TryParseDays(match.Groups["days"].Value, out List<DayOfWeek> days, out string? badDay))
            {
                errors.Add(new(i + 1, raw, $"Unknown day '{badDay}'"));
                continue;
            }

            lines.Add(new UpgradeReportLine(
                i + 1,
                raw,
                match.Groups["ship"].Value.Trim(), // may be empty
                shipId,
                match.Groups["missing"].Success ? UpgradeReportKind.MissingHelper : UpgradeReportKind.CannotUpgrade,
                match.Groups["equip"].Value.Trim(),
                days));
        }

        return new(lines, errors);
    }

    /// <summary>
    /// Parses "Thursday", "Thu", "Mon, Tue" or "Monday/Tuesday and Friday"
    /// </summary>
    public static bool TryParseDays(string text, out List<DayOfWeek> days, out string? badToken)
    {
        days = [];
        badToken = null;

        string[] tokens = Regex.Split(text, @"\s*(?:,|/|&|\+|;|\band\b)\s*", RegexOptions.IgnoreCase)
            .Select(token => token.Trim())
            .Where(token => token.Length > 0)
            .ToArray();

        if (tokens.Length == 0)
        {
            badToken = text;
            return false;
        }

        foreach (string token in tokens)
        {
            DayOfWeek? day = ParseDay(token);

            if (day is null)
            {
                badToken = token;
                days = [];
                return false;
            }

            if (!days.Contains(day.Value))
            {
                days.Add(day.Value);
            }
        }

        return true;
    }

    private static DayOfWeek? ParseDay(string token)
    {
        string lower = token.ToLowerInvariant();

        if (lower.Length < 3) return null;

        foreach (DayOfWeek day in Enum.GetValues<DayOfWeek>())
        {
            string name = day.ToString().ToLowerInvariant();

            // Full name, or abbreviation of at least 3 letters (Thu, Thur, Thurs, Tues...)
            if (name.StartsWith(lower, StringComparison.Ordinal)) return day;
        }

        return null;
    }
}
