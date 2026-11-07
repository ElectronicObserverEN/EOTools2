using System;
using System.Collections.Generic;
using System.Linq;
using EOToolsWeb.Shared.EquipmentUpgrades;

namespace EOToolsWeb.Services.EquipmentUpgrades;

/// <summary>
/// Result of an edit of the helpers
/// </summary>
/// <param name="Changed">Whether the helpers were modified</param>
/// <param name="Description">What was done to which helper entry, in plain words</param>
public record HelperEditResult(bool Changed, string Description);

/// <summary>
/// Edits the helpers of an upgrade improvement.
/// A helper entry is a "ships x days" group: every ship of the group helps on every day of the group,
/// so adding or removing a single (ship, day) pair may need to create or split groups.
/// </summary>
public static class UpgradeHelperEditor
{
    /// <summary>
    /// Whether the ship can help on that day
    /// </summary>
    public static bool Contains(IEnumerable<EquipmentUpgradeHelpersModel> helpers, int shipId, DayOfWeek day)
    {
        return helpers.Any(group => group.ShipIds.Any(ship => ship.ShipId == shipId) && group.CanHelpOnDays.Any(d => d.Day == day));
    }

    /// <summary>
    /// Ids of all the ships that can help on that day
    /// </summary>
    public static List<int> ShipsOnDay(IEnumerable<EquipmentUpgradeHelpersModel> helpers, DayOfWeek day)
    {
        return helpers
            .Where(group => group.CanHelpOnDays.Any(d => d.Day == day))
            .SelectMany(group => group.ShipIds.Select(ship => ship.ShipId))
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// Days on which at least one helper is registered
    /// </summary>
    public static List<DayOfWeek> DaysWithHelpers(IEnumerable<EquipmentUpgradeHelpersModel> helpers)
    {
        return helpers
            .SelectMany(group => group.CanHelpOnDays.Select(d => d.Day))
            .Distinct()
            .OrderBy(day => ((int)day + 6) % 7) // Monday first
            .ToList();
    }

    /// <summary>
    /// Makes the ship help on that day
    /// </summary>
    /// <returns>true if something changed</returns>
    public static bool Add(List<EquipmentUpgradeHelpersModel> helpers, int shipId, DayOfWeek day)
    {
        return TryAdd(helpers, shipId, day, id => id.ToString()).Changed;
    }

    /// <summary>
    /// Stops the ship from helping on that day, without touching the other ships/days
    /// </summary>
    /// <returns>true if something changed</returns>
    public static bool Remove(List<EquipmentUpgradeHelpersModel> helpers, int shipId, DayOfWeek day)
    {
        return TryRemove(helpers, shipId, day, id => id.ToString()).Changed;
    }

    /// <summary>
    /// Makes the ship help on that day, and describes which helper entry was edited
    /// </summary>
    /// <param name="shipName">Gives the display name of a ship id</param>
    public static HelperEditResult TryAdd(List<EquipmentUpgradeHelpersModel> helpers, int shipId, DayOfWeek day, Func<int, string> shipName)
    {
        return TryAddMany(helpers, [shipId], day, shipName);
    }

    /// <summary>
    /// Makes several ships help on the same day. They are handled together so that an existing entry
    /// holding exactly these ships just gets the new day, instead of creating a second entry.
    /// </summary>
    /// <param name="shipName">Gives the display name of a ship id</param>
    public static HelperEditResult TryAddMany(List<EquipmentUpgradeHelpersModel> helpers, IEnumerable<int> shipIds, DayOfWeek day, Func<int, string> shipName)
    {
        List<int> all = shipIds.Distinct().ToList();
        List<int> missing = all.Where(id => !Contains(helpers, id, day)).ToList();

        if (missing.Count == 0)
        {
            return new(false, $"{NamesText(all, shipName)} already help on {day}.");
        }

        string names = NamesText(missing, shipName);

        // An entry holding exactly these ships: it just needs the day
        EquipmentUpgradeHelpersModel? shipGroup = helpers.FirstOrDefault(group => group.ShipIds.Select(ship => ship.ShipId).ToHashSet().SetEquals(missing));

        if (shipGroup is not null)
        {
            string current = DaysText(shipGroup);

            shipGroup.CanHelpOnDays.Add(new() { Day = day });

            return new(true, $"Add {day} to the existing entry of {names} (days: {current} → {DaysText(shipGroup)}).");
        }

        // An entry that only covers this day: it just needs the ships
        EquipmentUpgradeHelpersModel? dayGroup = helpers.FirstOrDefault(group => group.CanHelpOnDays.Count > 0 && group.CanHelpOnDays.All(d => d.Day == day));

        if (dayGroup is not null)
        {
            string current = ShipsText(dayGroup, shipName);

            dayGroup.ShipIds.AddRange(missing.Select(id => new EquipmentUpgradeHelpersShipModel { ShipId = id }));

            return new(true, $"Add {names} to the existing entry that only covers {day} (ships: {current} → {ShipsText(dayGroup, shipName)}).");
        }

        helpers.Add(new()
        {
            ShipIds = missing.Select(id => new EquipmentUpgradeHelpersShipModel { ShipId = id }).ToList(),
            CanHelpOnDays = [new() { Day = day }],
        });

        return new(true, $"Create a new entry: {names} on {day}.");
    }

    /// <summary>
    /// Stops the ship from helping on that day, and describes which helper entries were edited
    /// </summary>
    /// <param name="shipName">Gives the display name of a ship id</param>
    public static HelperEditResult TryRemove(List<EquipmentUpgradeHelpersModel> helpers, int shipId, DayOfWeek day, Func<int, string> shipName)
    {
        List<string> descriptions = [];

        foreach (EquipmentUpgradeHelpersModel group in helpers.ToList())
        {
            if (!group.ShipIds.Any(ship => ship.ShipId == shipId) || !group.CanHelpOnDays.Any(d => d.Day == day)) continue;

            string before = $"[{ShipsText(group, shipName)}] on [{DaysText(group)}]";

            List<EquipmentUpgradeHelpersDayModel> otherDays = group.CanHelpOnDays.Where(d => d.Day != day).ToList();
            List<EquipmentUpgradeHelpersShipModel> otherShips = group.ShipIds.Where(ship => ship.ShipId != shipId).ToList();

            if (otherShips.Count == 0)
            {
                // Only this ship in the group: it just loses the day
                group.CanHelpOnDays = otherDays;

                if (otherDays.Count == 0)
                {
                    helpers.Remove(group);
                    descriptions.Add($"Delete the entry {before}.");
                }
                else
                {
                    descriptions.Add($"Remove {day} from the existing entry of {shipName(shipId)} (days: {DaysText(group, includeDay: day)} → {DaysText(group)}).");
                }
            }
            else
            {
                // Other ships still use this day: take the ship out of the group,
                // and keep it in an entry of its own for the remaining days
                group.ShipIds = otherShips;

                if (otherDays.Count > 0)
                {
                    helpers.Add(new()
                    {
                        ShipIds = [new() { ShipId = shipId }],
                        CanHelpOnDays = otherDays.Select(d => new EquipmentUpgradeHelpersDayModel { Day = d.Day }).ToList(),
                    });

                    descriptions.Add($"Take {shipName(shipId)} out of the entry {before}, and give it its own entry for [{string.Join(", ", otherDays.Select(d => d.Day))}].");
                }
                else
                {
                    descriptions.Add($"Take {shipName(shipId)} out of the entry {before}.");
                }
            }
        }

        return descriptions.Count == 0
            ? new(false, $"{shipName(shipId)} doesn't help on {day}.")
            : new(true, string.Join(" ", descriptions));
    }

    private static string NamesText(IEnumerable<int> shipIds, Func<int, string> shipName)
    {
        return string.Join(", ", shipIds.Select(shipName));
    }

    private static string ShipsText(EquipmentUpgradeHelpersModel group, Func<int, string> shipName)
    {
        return string.Join(", ", group.ShipIds.Select(ship => shipName(ship.ShipId)));
    }

    private static string DaysText(EquipmentUpgradeHelpersModel group, DayOfWeek? includeDay = null)
    {
        IEnumerable<DayOfWeek> days = group.CanHelpOnDays.Select(d => d.Day);

        if (includeDay is { } extra && !days.Contains(extra))
        {
            days = days.Append(extra);
        }

        string text = string.Join(", ", days.OrderBy(day => ((int)day + 6) % 7));

        return text.Length == 0 ? "none" : text;
    }
}
