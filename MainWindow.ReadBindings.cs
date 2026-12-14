using System.IO;
using System.Windows;
using System.Windows.Controls;
using VisualControlsBinder.Games;
using VisualControlsBinder.Planner;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private const string ReadAssignmentsLabel = "Read and apply from binding file…";
    private const string ReadAssignmentsHelp = "Read the game’s saved bindings into this plan. Choose whether to keep or replace existing assignments.";

    private async Task ChooseSavedAssignments(Window owner, GameTarget game)
    {
        var plan = _plan;
        var panel = new StackPanel();
        var fill = Option("Fill in the blanks", "Keep assigned controls and add bindings to empty controls.");
        var overwrite = Option("Overwrite all controls", "Replace bindings on matched controls, including clearing ones that are empty in the game.");
        fill.IsChecked = true;
        panel.Children.Add(new TextBlock
        {
            Text = "Only this open plan will change. VCP leaves unmatched controls and the game file alone. Save the plan to keep your changes.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
        });
        if (!ReviewWindow.Show(owner, "Read and apply from binding file", panel, "Apply to plan", 600, 355) ||
            !ReferenceEquals(plan, _plan) || SelectedGame != game || BindingRefreshBusy())
            return;
        _exportInProgress = true;
        UpdateNativePlayButton();
        try
        {
            int changed = await ReadSavedAssignments(game, overwrite.IsChecked == true);
            if (ReferenceEquals(plan, _plan) && SelectedGame == game)
                Notify(changed > 0 ? "Updated the open plan from saved game bindings. Save plan to keep the changes."
                    : "No matching assignments needed updating.");
        }
        catch (Exception error) { ShowNativeMessage(error.Message); }
        finally
        {
            _exportInProgress = false;
            UpdateNativePlayButton();
        }

        RadioButton Option(string title, string help)
        {
            var option = new RadioButton { Content = title, FontWeight = FontWeights.SemiBold };
            option.SetResourceReference(ForegroundProperty, "TextPrimary");
            panel.Children.Add(option);
            var details = new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, 3, 0, 13) };
            details.SetResourceReference(ForegroundProperty, "TextSecondary");
            panel.Children.Add(details);
            return option;
        }
    }

    private async Task<GameProfiles?> ReadSavedMsfsProfiles(GameTarget game)
    {
        string folder = GameFolder(game);
        string? path = _plan.SourceProfiles.GetValueOrDefault(MsfsBindingProfileKey(game));
        var current = _profiles;
        var saved = await Task.Run(() => GameProfiles.ReadMsfsProfiles(folder, game.Kind == GameKind.Msfs2024, path,
            requireReadable: true).Where(p => p.IsShared).ToArray());
        return saved.Length != 0 && IsContinuousMsfsSave(current.Msfs, saved) ? current with { Msfs = saved } : null;
    }

    internal async Task<int> ReadSavedAssignments(GameTarget game, bool overwrite)
    {
        var plan = _plan;
        int request = _catalogRequest;
        string scope = ScopeOf(game);
        if (SelectedGame != game)
            return 0;
        if (game.UsesFileActionCatalog)
        {
            var profiles = await ReadCustomSave(game) ??
                throw new InvalidDataException("Choose a readable game binding file first.");
            if (_closed || !IsCurrentGameRequest(plan, game, request) || ScopeOf(game) != scope)
                return 0;
            _profiles = profiles;
        }
        else
        {
            var profiles = game.IsMsfs ? await ReadSavedMsfsProfiles(game) : await ReadBindingFiles(game);
            if (_closed || !IsCurrentGameRequest(plan, game, request) || ScopeOf(game) != scope)
                return 0;
            if (profiles is null)
                throw new InvalidDataException("Choose a readable game binding file first.");
            InstallBindingFiles(game, profiles);
            if (game.IsMsfs)
                RefreshMsfsBindings(game);
        }

        if (!UsesVirtualRoutes(game))
        {
            var snapshot = DirectSnapshot(game);
            if (snapshot.Count == 0)
                throw new InvalidDataException("No saved controls could be matched. Check the controller pairing and the selected binding files.");
            int imported = ApplyDirectSnapshot(game, snapshot, overwrite);
            _lastDirectBindings = snapshot;
            UpdateControl();
            QueueDiagramRefresh();
            UpdateProfileButton(game);
            return imported;
        }
        var saved = ReadGameSnapshot(game);
        // A newly created file can start from an empty baseline during live
        // sync. An explicit overwrite must have an actual file for that device.
        if (game.IsMsfs)
            saved = saved.Where(row => _msfsVJoyPresets.ContainsKey(row.Key.DeviceId)).ToDictionary();
        if (game.Kind == GameKind.Dcs && _aircraft is { } module)
        {
            var present = ConnectedVJoyDevices(_connected)
                .Where(d => DcsGame.FindSavedJoystickProfile(module, d.Value.Controller.Id) != null)
                .Select(d => d.Key).ToHashSet();
            saved = saved.Where(row => present.Contains(row.Key.DeviceId)).ToDictionary();
        }
        if (!saved.Values.Any(row => row.Status == null))
            throw new InvalidDataException(saved.Values.FirstOrDefault()?.Status ??
                "No saved controls could be matched. Check the binding file and the vJoy devices in this plan.");
        var routes = ReadGremlinRoutesForView(game, PlannedLayouts());
        string? profile = game.UsesFileActionCatalog ? CurrentProfilePath(game) : RoutedGameProfilePath(game);
        int changed = GameBindingChanges.ApplySaved(plan, scope, profile, saved, routes, _actions,
            game.UsesFileActionCatalog, overwrite);
        _lastGameBindings = saved;
        UpdateControl();
        QueueDiagramRefresh();
        UpdateProfileButton(game);
        return changed;
    }
}
