using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using EOToolsWeb.Services.EquipmentUpgrades;
using EOToolsWeb.Shared.Equipments;
using EOToolsWeb.Shared.EquipmentUpgrades;

namespace EOToolsWeb.ViewModels.EquipmentUpgrades;

public enum ReportChangeState
{
    /// <summary>A change has to be made to the upgrade data</summary>
    Change,

    /// <summary>The data already matches the report</summary>
    NoChange,

    /// <summary>The line could not be processed</summary>
    Error,

    /// <summary>The change was applied</summary>
    Applied,

    /// <summary>Applying the change failed</summary>
    Failed,
}

/// <summary>
/// One of the improvements (upgrade paths) of an equipment
/// </summary>
public record ReportImprovementOption(int Id, string Label, EquipmentUpgradeImprovmentModel Model)
{
    public override string ToString() => Label;
}

/// <summary>
/// A change deduced from one line (and one day) of the upgrade report
/// </summary>
public partial class EquipmentUpgradeReportChangeViewModel : ObservableObject
{
    public int LineNumber { get; init; }

    public string SourceText { get; init; } = "";

    public UpgradeReportKind Kind { get; init; }

    public int ShipId { get; init; }

    public string ShipText { get; init; } = "";

    public string EquipmentText { get; init; } = "";

    public DayOfWeek Day { get; init; }

    /// <summary>
    /// Shown in front of the details, e.g. when the ship name of the report doesn't match the id
    /// </summary>
    public string? Warning { get; init; }

    public string DayText => Day.ToString();

    public EquipmentModel? Equipment { get; init; }

    /// <summary>
    /// Improvements that can receive the change. When there are several, the user picks one.
    /// </summary>
    public List<ReportImprovementOption> ImprovementOptions { get; init; } = [];

    public bool HasImprovementChoice => ImprovementOptions.Count > 1;

    /// <summary>
    /// Called when the user picks another improvement, to compute the change again
    /// </summary>
    public Action<EquipmentUpgradeReportChangeViewModel>? Reevaluate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private ReportChangeState _state;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private ReportImprovementOption? _selectedImprovement;

    /// <summary>
    /// What is going to change (or why nothing will)
    /// </summary>
    [ObservableProperty]
    private string _info = "";

    public bool CanApply => State == ReportChangeState.Change;

    public string StateText => State switch
    {
        ReportChangeState.Change when Kind == UpgradeReportKind.MissingHelper => "Add helper",
        ReportChangeState.Change => "Remove helper",
        ReportChangeState.NoChange => "No change",
        ReportChangeState.Applied => "Applied",
        ReportChangeState.Failed => "Failed",
        _ => "Error",
    };

    partial void OnSelectedImprovementChanged(ReportImprovementOption? value)
    {
        Reevaluate?.Invoke(this);
    }
}
