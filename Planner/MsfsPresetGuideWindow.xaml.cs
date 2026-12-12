using System.Windows;
using VisualControlsBinder.Games;

namespace VisualControlsBinder.Planner;

internal partial class MsfsPresetGuideWindow : Window
{
    internal sealed record Row(string Device, string General, string Airplane);

    internal MsfsPresetGuideWindow(Window owner, IReadOnlyList<MsfsPresetActivation.Target> targets)
    {
        InitializeComponent();
        Owner = owner;
        MaxHeight = Math.Max(300, SystemParameters.WorkArea.Height - 60);
        var rows = targets.GroupBy(t => t.Device)
            .Select(g => new Row(g.First().DeviceName,
                g.SingleOrDefault(t => t.Category == "General")?.Title ?? "Leave unchanged",
                g.SingleOrDefault(t => t.Category == "AIRPLANE")?.Title ?? "Leave unchanged")).ToArray();
        Presets.ItemsSource = rows;
        if (rows.Length == 0)
            PresetTable.Visibility = Visibility.Collapsed;
        else
        {
            if (!targets.Any(t => t.Category == "General")) GeneralStep.Visibility = Visibility.Collapsed;
            if (!targets.Any(t => t.Category == "AIRPLANE")) AirplaneStep.Visibility = Visibility.Collapsed;
        }
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();
}
