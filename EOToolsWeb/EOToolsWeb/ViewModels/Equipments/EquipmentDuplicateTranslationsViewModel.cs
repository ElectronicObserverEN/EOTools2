using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EOToolsWeb.Shared.Equipments;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;

namespace EOToolsWeb.ViewModels.Equipments;

/// <summary>One translation entry among the duplicates of an equipment.</summary>
public class EquipmentDuplicateEntry(EquipmentTranslationModel model, EquipmentDuplicateGroup group)
{
    public EquipmentTranslationModel Model { get; } = model;
    public EquipmentDuplicateGroup Group { get; } = group;

    public int Id => Model.Id;

    public string Summary => string.Join("  |  ", Model.Translations
        .OrderBy(t => t.Language)
        .Select(t => $"{t.Language}: {t.Translation}{(t.IsPendingChange ? " *" : "")}"));
}

/// <summary>All translation entries that share the same equipment.</summary>
public class EquipmentDuplicateGroup
{
    public int EquipmentId { get; }
    public string Header { get; }
    public ObservableCollection<EquipmentDuplicateEntry> Entries { get; } = [];

    public EquipmentDuplicateGroup(List<EquipmentTranslationModel> models, EquipmentModel? equipment)
    {
        EquipmentId = models[0].EquipmentId;
        Header = equipment is null
            ? $"Equipment #{EquipmentId} (no matching equipment)"
            : $"#{EquipmentId} - {equipment.NameEN} / {equipment.NameJP}";

        foreach (EquipmentTranslationModel model in models)
        {
            Entries.Add(new(model, this));
        }
    }
}

public partial class EquipmentDuplicateTranslationsViewModel(HttpClient client) : ViewModelBase
{
    private HttpClient HttpClient { get; } = client;

    public ObservableCollection<EquipmentDuplicateGroup> Groups { get; } = [];

    [ObservableProperty]
    private string _status = "";

    public async Task Load(IEnumerable<EquipmentModel> equipments)
    {
        try
        {
            Dictionary<int, EquipmentModel> byApiId = equipments
                .GroupBy(e => e.ApiId)
                .ToDictionary(g => g.Key, g => g.First());

            List<List<EquipmentTranslationModel>> groups = await HttpClient
                .GetFromJsonAsync<List<List<EquipmentTranslationModel>>>("EquipmentTranslations/duplicates") ?? [];

            Groups.Clear();

            foreach (List<EquipmentTranslationModel> group in groups.Where(g => g.Count > 0))
            {
                byApiId.TryGetValue(group[0].EquipmentId, out EquipmentModel? eq);
                Groups.Add(new(group, eq));
            }

            UpdateStatus();
        }
        catch (Exception ex)
        {
            await HandleException(ex);
        }
    }

    [RelayCommand]
    private async Task Keep(EquipmentDuplicateEntry entry)
    {
        try
        {
            HttpResponseMessage response = await HttpClient.DeleteAsync($"EquipmentTranslations/duplicates/keep/{entry.Id}");
            response.EnsureSuccessStatusCode();

            Groups.Remove(entry.Group);
            UpdateStatus();
        }
        catch (Exception ex)
        {
            await HandleException(ex);
        }
    }

    private void UpdateStatus()
    {
        Status = Groups.Count == 0
            ? "No duplicates found."
            : $"{Groups.Count} equipment(s) with duplicate translations. Entries marked * have pending changes.";
    }
}
