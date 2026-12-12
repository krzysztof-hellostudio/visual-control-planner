using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using VisualControlsBinder.Games;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private readonly HashSet<(string Game, string Category)> _expandedActionGroups = [];
    private bool _restoringActionGroup;

    private void ActionGroupLoaded(object sender, RoutedEventArgs e) => RestoreActionGroup((Expander)sender);

    private void ActionGroupContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Expander { IsLoaded: true } expander)
            RestoreActionGroup(expander);
    }

    private void RestoreActionGroup(Expander expander)
    {
        if (SelectedGame is not { } game || expander.DataContext is not CollectionViewGroup { Name: string category })
            return;

        _restoringActionGroup = true;
        try
        {
            expander.IsExpanded = !string.IsNullOrWhiteSpace(ActionSearch.Text)
                || _expandedActionGroups.Contains((game.Id, category));
        }
        finally
        {
            _restoringActionGroup = false;
        }
        ClearSelectionIfHidden(expander, category);
    }

    private void ActionGroupToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not Expander { IsLoaded: true } expander || e.OriginalSource != expander
            || _restoringActionGroup || SelectedGame is not { } game
            || expander.DataContext is not CollectionViewGroup { Name: string category })
            return;

        if (string.IsNullOrWhiteSpace(ActionSearch.Text))
        {
            if (expander.IsExpanded)
                _expandedActionGroups.Add((game.Id, category));
            else
                _expandedActionGroups.Remove((game.Id, category));
        }

        ClearSelectionIfHidden(expander, category);
    }

    private void ClearSelectionIfHidden(Expander expander, string category)
    {
        if (!expander.IsExpanded && ActionPicker.SelectedItem is ActionRow row && row.Group == category)
            ActionPicker.SelectedItem = null;
    }

    private void ActionGroupHeaderDoubleClicked(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private static bool SameAction(GameAction left, GameAction right) => left.Map == right.Map && left.Id == right.Id;

    private static bool MatchesActionSearch(GameAction action, string search) =>
        action.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        action.Category.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        action.Section.Contains(search, StringComparison.OrdinalIgnoreCase);
}
