using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EOToolsWeb.Services.EquipmentUpgrades;
using EOToolsWeb.Shared.Equipments;
using EOToolsWeb.Shared.EquipmentUpgrades;
using EOToolsWeb.Shared.Ships;
using EOToolsWeb.ViewModels.Equipments;
using EOToolsWeb.ViewModels.Ships;

namespace EOToolsWeb.ViewModels.EquipmentUpgrades;

/// <summary>
/// Reads a report of wrong upgrade helpers ("X is missing an upgrade : Y (Day)" / "X can't upgrade : Y (Day)"),
/// shows the changes that have to be made to the equipment upgrades, and applies the ones the user selects.
/// </summary>
public partial class EquipmentUpgradeReportCheckerViewModel(HttpClient client, EquipmentManagerViewModel equipmentManager, ShipManagerViewModel shipManager) : ViewModelBase
{
    private HttpClient HttpClient { get; } = client;
    private EquipmentManagerViewModel EquipmentManager { get; } = equipmentManager;
    private ShipManagerViewModel ShipManager { get; } = shipManager;

    /// <summary>
    /// Improvements already fetched from the API, by equipment api id
    /// </summary>
    private Dictionary<int, List<ReportImprovementOption>> ImprovementCache { get; } = [];

    [ObservableProperty]
    private string _reportText = "";

    [ObservableProperty]
    private string _statusMessage = "";

    [ObservableProperty]
    private bool _isBusy;

    public ObservableCollection<EquipmentUpgradeReportChangeViewModel> Changes { get; } = [];

    [RelayCommand]
    private async Task Analyze()
    {
        if (IsBusy) return;

        IsBusy = true;

        try
        {
            await AnalyzeReport();
        }
        catch (Exception ex)
        {
            await HandleException(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void SelectAll()
    {
        bool select = Changes.Any(change => change.CanApply && !change.IsSelected);

        foreach (var change in Changes.Where(change => change.CanApply))
        {
            change.IsSelected = select;
        }
    }

    [RelayCommand]
    private async Task ApplySelected()
    {
        if (IsBusy) return;

        List<EquipmentUpgradeReportChangeViewModel> selected = Changes
            .Where(change => change.CanApply && change.IsSelected && change.SelectedImprovement is not null)
            .ToList();

        if (selected.Count == 0)
        {
            StatusMessage = "No change selected.";
            return;
        }

        IsBusy = true;

        int applied = 0;
        int failed = 0;

        try
        {
            // One request per improvement, even if several lines target it
            foreach (var group in selected.GroupBy(change => change.SelectedImprovement!.Id))
            {
                try
                {
                    // Work on the data as it is now on the server, not on what was loaded when the report was analyzed
                    EquipmentUpgradeImprovmentModel? model = await HttpClient.GetFromJsonAsync<EquipmentUpgradeImprovmentModel>($"EquipmentUpgradeImprovmentModel/{group.Key}");

                    if (model is null) throw new InvalidOperationException($"Improvement {group.Key} not found");

                    bool changed = false;

                    // Ships added on the same day are handled together, so an existing entry with exactly these ships gets the day
                    foreach (var day in group.Where(change => change.Kind == UpgradeReportKind.MissingHelper).GroupBy(change => change.Day))
                    {
                        changed |= UpgradeHelperEditor.TryAddMany(model.Helpers, day.Select(change => change.ShipId), day.Key, ShipName).Changed;
                    }

                    foreach (var change in group.Where(change => change.Kind == UpgradeReportKind.CannotUpgrade))
                    {
                        changed |= UpgradeHelperEditor.TryRemove(model.Helpers, change.ShipId, change.Day, ShipName).Changed;
                    }

                    if (changed)
                    {
                        HttpResponseMessage response = await HttpClient.PutAsJsonAsync("EquipmentUpgradeImprovmentModel", model);

                        response.EnsureSuccessStatusCode();
                    }

                    foreach (var change in group)
                    {
                        change.State = ReportChangeState.Applied;
                        change.IsSelected = false;
                        change.Info = "Saved.";
                        applied++;
                    }
                }
                catch (Exception ex)
                {
                    foreach (var change in group)
                    {
                        change.State = ReportChangeState.Failed;
                        change.IsSelected = false;
                        change.Info = ex.Message;
                        failed++;
                    }
                }
            }
        }
        finally
        {
            // Data on the server changed
            ImprovementCache.Clear();
            IsBusy = false;
        }

        StatusMessage = failed == 0
            ? $"Applied {applied} change(s)."
            : $"Applied {applied} change(s), {failed} failed.";
    }

    private async Task AnalyzeReport()
    {
        Changes.Clear();
        ImprovementCache.Clear();

        UpgradeReportParseResult parsed = UpgradeReportParser.Parse(ReportText);

        if (parsed.Lines.Count == 0 && parsed.Errors.Count == 0)
        {
            StatusMessage = "Paste a report first.";
            return;
        }

        await EquipmentManager.LoadAllEquipments();
        await ShipManager.LoadAllShips();

        List<EquipmentUpgradeReportChangeViewModel> rows = [];
        HashSet<(UpgradeReportKind, int, int, DayOfWeek)> alreadyHandled = [];

        foreach (var error in parsed.Errors)
        {
            rows.Add(ErrorRow(error.LineNumber, error.RawText, error.Message));
        }

        foreach (UpgradeReportLine line in parsed.Lines)
        {
            // Only the id matters: the ship may not be in the database yet (new ship), or have no name in the report
            ShipModel? ship = ShipManager.Ships.FirstOrDefault(sh => sh.ApiId == line.ShipId);

            (EquipmentModel? equipment, List<ReportImprovementOption> options, string? equipmentError) = await FindEquipment(line.EquipmentName);

            if (equipment is null)
            {
                rows.Add(ErrorRow(line.LineNumber, line.RawText, equipmentError ?? "Equipment not found"));
                continue;
            }

            string shipText = ship is not null
                ? $"{ship.NameEN} ({line.ShipId})"
                : string.IsNullOrWhiteSpace(line.ShipName) ? $"Unknown ship ({line.ShipId})" : $"{line.ShipName} ({line.ShipId})";
            string equipmentText = $"{equipment.NameEN} ({equipment.ApiId})";

            // The ship name written in the report doesn't match the id
            string? nameWarning = ship is null || string.IsNullOrWhiteSpace(line.ShipName) || Normalize(ship.NameEN) == Normalize(line.ShipName)
                ? null
                : $"Warning: the report says \"{line.ShipName}\" but ship {line.ShipId} is \"{ship.NameEN}\". ";

            foreach (DayOfWeek day in line.Days)
            {
                if (!alreadyHandled.Add((line.Kind, line.ShipId, equipment.ApiId, day))) continue;

                List<ReportImprovementOption> containing = options
                    .Where(option => UpgradeHelperEditor.Contains(option.Model.Helpers, line.ShipId, day))
                    .ToList();

                if (line.Kind == UpgradeReportKind.MissingHelper)
                {
                    // Already helping on one of the improvements: nothing to do. Else the user picks which improvement gets it.
                    List<ReportImprovementOption> candidates = containing.Count > 0 ? new List<ReportImprovementOption> { containing[0] } : options;

                    rows.Add(CreateRow(line, shipText, equipmentText, equipment, day, candidates, DefaultImprovement(candidates, day), nameWarning));
                }
                else if (containing.Count == 0)
                {
                    rows.Add(CreateRow(line, shipText, equipmentText, equipment, day, [], null, nameWarning));
                }
                else
                {
                    // One change per improvement where the ship helps that day
                    foreach (var option in containing)
                    {
                        rows.Add(CreateRow(line, shipText, equipmentText, equipment, day, [option], option, nameWarning));
                    }
                }
            }
        }

        foreach (var row in rows.OrderBy(row => row.LineNumber))
        {
            Changes.Add(row);
        }

        // Now that all the rows exist, compute the changes again: ships added on the same day are planned together
        ReevaluateAll();

        int pending = Changes.Count(change => change.CanApply);
        int errors = Changes.Count(change => change.State == ReportChangeState.Error);

        StatusMessage = $"{pending} change(s) to make, {Changes.Count(change => change.State == ReportChangeState.NoChange)} already up to date"
                        + (errors > 0 ? $", {errors} error(s)." : ".");
    }

    private EquipmentUpgradeReportChangeViewModel CreateRow(
        UpgradeReportLine line,
        string shipText,
        string equipmentText,
        EquipmentModel equipment,
        DayOfWeek day,
        List<ReportImprovementOption> options,
        ReportImprovementOption? selected,
        string? warning)
    {
        EquipmentUpgradeReportChangeViewModel row = new()
        {
            LineNumber = line.LineNumber,
            SourceText = line.RawText,
            Kind = line.Kind,
            ShipId = line.ShipId,
            ShipText = shipText,
            EquipmentText = equipmentText,
            Equipment = equipment,
            Day = day,
            Warning = warning,
            ImprovementOptions = options,
            IsSelected = true,
        };

        if (selected is null)
        {
            row.State = ReportChangeState.NoChange;
            row.Info = $"{warning}Not a helper on {day}, nothing to remove.";
            return row;
        }

        // Set before the callback is registered, so evaluating isn't done twice
        row.SelectedImprovement = selected;
        Evaluate(row);

        // Picking another improvement changes what the other rows share with this one
        row.Reevaluate = _ => ReevaluateAll();

        return row;
    }

    private void ReevaluateAll()
    {
        foreach (var row in Changes.Where(row => row.State is ReportChangeState.Change or ReportChangeState.NoChange && row.SelectedImprovement is not null).ToList())
        {
            Evaluate(row);
        }
    }

    /// <summary>
    /// Computes what the row would change in the improvement it targets
    /// </summary>
    private void Evaluate(EquipmentUpgradeReportChangeViewModel row)
    {
        ReportImprovementOption? option = row.SelectedImprovement;

        if (option is null) return;

        List<EquipmentUpgradeHelpersModel> copy = CloneHelpers(option.Model.Helpers);

        string before = ShipNames(UpgradeHelperEditor.ShipsOnDay(option.Model.Helpers, row.Day));

        HelperEditResult edit;

        if (row.Kind == UpgradeReportKind.MissingHelper)
        {
            // Plan together all the ships that must be added on that day to that improvement, as Apply does
            List<int> shipIds = Changes
                .Append(row)
                .Where(other => other == row || (other.State == ReportChangeState.Change && other.Kind == row.Kind && other.Day == row.Day && other.SelectedImprovement?.Id == option.Id))
                .Select(other => other.ShipId)
                .Distinct()
                .ToList();

            edit = UpgradeHelperEditor.TryAddMany(copy, shipIds, row.Day, ShipName);

            // The row itself may be the only one already in place
            if (UpgradeHelperEditor.Contains(option.Model.Helpers, row.ShipId, row.Day))
            {
                edit = new(false, edit.Description);
            }
        }
        else
        {
            edit = UpgradeHelperEditor.TryRemove(copy, row.ShipId, row.Day, ShipName);
        }

        if (!edit.Changed)
        {
            row.State = ReportChangeState.NoChange;
            row.IsSelected = false;
            row.Info = row.Kind == UpgradeReportKind.MissingHelper
                ? $"{row.Warning}Already a helper on {row.Day} (improvement #{option.Id})."
                : $"{row.Warning}Not a helper on {row.Day}, nothing to remove.";
            return;
        }

        string after = ShipNames(UpgradeHelperEditor.ShipsOnDay(copy, row.Day));

        // Selected again only if the row was not already a change the user may have unselected
        if (row.State == ReportChangeState.NoChange)
        {
            row.IsSelected = true;
        }

        row.State = ReportChangeState.Change;
        row.Info = $"{row.Warning}{edit.Description}  ({row.Day} helpers: {before}  →  {after})";
    }

    private async Task<(EquipmentModel? Equipment, List<ReportImprovementOption> Options, string? Error)> FindEquipment(string name)
    {
        string normalized = Normalize(name);

        List<EquipmentModel> matches = EquipmentManager.AllEquipments.Where(eq => Normalize(eq.NameEN) == normalized).ToList();

        if (matches.Count == 0)
        {
            matches = EquipmentManager.AllEquipments.Where(eq => Normalize(eq.NameJP) == normalized).ToList();
        }

        if (matches.Count == 0)
        {
            return (null, [], $"Equipment \"{name}\" not found");
        }

        // If several equipments share the name, keep the ones that actually have upgrades
        List<(EquipmentModel Equipment, List<ReportImprovementOption> Options)> withUpgrades = [];

        foreach (EquipmentModel match in matches)
        {
            List<ReportImprovementOption> options = await GetImprovements(match);

            if (options.Count > 0)
            {
                withUpgrades.Add((match, options));
            }
        }

        return withUpgrades.Count switch
        {
            1 => (withUpgrades[0].Equipment, withUpgrades[0].Options, null),
            0 => (null, [], $"\"{name}\" has no upgrade data"),
            _ => (null, [], $"Several equipments with upgrades are named \"{name}\" (ids {string.Join(", ", withUpgrades.Select(w => w.Equipment.ApiId))})"),
        };
    }

    private async Task<List<ReportImprovementOption>> GetImprovements(EquipmentModel equipment)
    {
        if (ImprovementCache.TryGetValue(equipment.ApiId, out List<ReportImprovementOption>? cached)) return cached;

        List<int> ids = await HttpClient.GetFromJsonAsync<List<int>>($"EquipmentUpgrades/{equipment.ApiId}") ?? [];
        List<ReportImprovementOption> options = [];

        foreach (int id in ids)
        {
            EquipmentUpgradeImprovmentModel? model = await HttpClient.GetFromJsonAsync<EquipmentUpgradeImprovmentModel>($"EquipmentUpgradeImprovmentModel/{id}");

            if (model is null) continue;

            options.Add(new(id, ImprovementLabel(id, model), model));
        }

        ImprovementCache[equipment.ApiId] = options;

        return options;
    }

    private string ImprovementLabel(int id, EquipmentUpgradeImprovmentModel model)
    {
        string label = $"#{id}";

        if (model.ConversionData is { IdEquipmentAfter: > 0 } conversion)
        {
            string target = EquipmentManager.AllEquipments.FirstOrDefault(eq => eq.ApiId == conversion.IdEquipmentAfter)?.NameEN ?? conversion.IdEquipmentAfter.ToString();

            label += $" → {target}";
        }

        List<DayOfWeek> days = UpgradeHelperEditor.DaysWithHelpers(model.Helpers);

        label += days.Count == 0 ? " (no helpers)" : $" (helpers: {string.Join(", ", days.Select(day => day.ToString()[..3]))})";

        return label;
    }

    /// <summary>
    /// When the choice is open, suggest the improvement that already has helpers on that day
    /// </summary>
    private static ReportImprovementOption? DefaultImprovement(List<ReportImprovementOption> options, DayOfWeek day)
    {
        return options.FirstOrDefault(option => UpgradeHelperEditor.ShipsOnDay(option.Model.Helpers, day).Count > 0)
               ?? options.FirstOrDefault(option => option.Model.Helpers.Count > 0)
               ?? options.FirstOrDefault();
    }

    private string ShipName(int shipId)
    {
        return ShipManager.Ships.FirstOrDefault(ship => ship.ApiId == shipId)?.NameEN ?? shipId.ToString();
    }

    private string ShipNames(List<int> shipIds)
    {
        if (shipIds.Count == 0) return "(none)";

        return string.Join(", ", shipIds.Select(ShipName));
    }

    private static List<EquipmentUpgradeHelpersModel> CloneHelpers(IEnumerable<EquipmentUpgradeHelpersModel> helpers)
    {
        return helpers
            .Select(group => new EquipmentUpgradeHelpersModel
            {
                ShipIds = group.ShipIds.Select(ship => new EquipmentUpgradeHelpersShipModel { ShipId = ship.ShipId }).ToList(),
                CanHelpOnDays = group.CanHelpOnDays.Select(day => new EquipmentUpgradeHelpersDayModel { Day = day.Day }).ToList(),
            })
            .ToList();
    }

    private static EquipmentUpgradeReportChangeViewModel ErrorRow(int lineNumber, string text, string message)
    {
        return new()
        {
            LineNumber = lineNumber,
            SourceText = text,
            ShipText = text,
            State = ReportChangeState.Error,
            Info = message,
        };
    }

    private static string Normalize(string text)
    {
        string lower = text.ToLowerInvariant().Replace('’', '\'').Replace('‘', '\'');

        return string.Join(' ', lower.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
