using Avalonia.Controls;
using EOToolsWeb.ViewModels.EquipmentUpgrades;

namespace EOToolsWeb.Views.EquipmentUpgrades;

public partial class EquipmentUpgradeReportCheckerView : UserControl
{
    public EquipmentUpgradeReportCheckerViewModel? ViewModel => DataContext as EquipmentUpgradeReportCheckerViewModel;

    public EquipmentUpgradeReportCheckerView()
    {
        InitializeComponent();
    }
}
