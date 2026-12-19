using Avalonia.Controls;

namespace EOToolsWeb.Views.Equipments;

public partial class EquipmentDuplicateTranslationsView : Window
{
    public EquipmentDuplicateTranslationsView()
    {
        InitializeComponent();

        CloseButton.Click += (_, _) => Close();
    }
}
