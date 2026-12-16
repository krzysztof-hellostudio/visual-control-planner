using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using VisualControlsBinder.Planner;
using VisualControlsBinder.Runtime;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private RuntimeProfile XboxProfile(GameTarget game)
    {
        List<RuntimeRoute> routes = [];
        foreach (var item in NativeSettings(game).Xbox)
        {
            var input = KnownSignal(item.Address);
            if (input is null || input.IsButtonOffPosition)
                throw new InvalidOperationException($"Learn {XboxSourceLabel(item.Address)} before activating Xbox output.");
            bool axis = input.Kind == "axis";
            if (!XboxCompatible(item.Target, axis))
                throw new InvalidOperationException($"Check the input type for {XboxSourceLabel(item.Address)}.");
            int index = !axis ? item.Target : item.Target >= 18 ? item.Target - 17 : item.Target - 11;
            routes.Add(new RuntimeRoute(new RuntimeSource(item.Address.Device, input.Token), RuntimeRouteKind.PassThrough,
                new RuntimeOutput(1, axis ? RuntimeOutputKind.Axis : RuntimeOutputKind.Button, index))
            {
                Mode = item.Address.Layer == GremlinShiftLayer ? NativeShiftMode : "Default",
                Curve = axis && item.Invert ? new RuntimeAxisCurve { Invert = true } : null,
                Label = XboxRuntimeOutput.Labels[item.Target - 1]
            });
        }
        return WithSoftwareShift(game, new RuntimeProfile { Routes = routes });
    }

    private static bool XboxCompatible(int target, bool axis) => axis ? target >= 16 : target <= 17;
    private string XboxSourceLabel(ControlAddress source) =>
        FindPlannedLayout(source.Device)?.Controls.FirstOrDefault(c => c.Id == source.Control)?.Name ?? source.Control;

    private void RefreshXboxLayout()
    {
        if (XboxPanel is null || SelectedGame is not { } game) return;
        bool xbox = OutputFor(game) == OutputMode.Xbox;
        XboxPanel.Visibility = xbox ? Visibility.Visible : Visibility.Collapsed;
        GameActionsPanel.Visibility = xbox ? Visibility.Collapsed : Visibility.Visible;
        if (!xbox) return;
        var address = CurrentAddress;
        var settings = NativeSettings(game);
        var current = settings.Xbox.FirstOrDefault(m => m.Address == address);
        var signal = address is null ? null : KnownSignal(address);
        bool axis = signal is null ? _control?.Kind.Equals("axis", StringComparison.OrdinalIgnoreCase) == true : signal.Kind == "axis";
        bool enabled = address != null && !_plan.IsHardwareShift(address) && !IsGremlinModifier(address) && signal?.IsButtonOffPosition != true;
        XboxClear.IsEnabled = current != null;
        XboxInvert.Visibility = current != null && axis ? Visibility.Visible : Visibility.Collapsed;
        XboxInvert.IsChecked = current?.Invert == true;
        XboxHint.Text = !enabled ? "Select an input on the controller photo to start." :
            $"Choose an Xbox output for {XboxSourceLabel(address!)}." + (signal is null ? " Learn this input before activation." : "");
        XboxLayout.Children.Clear();
        void Row(params int[] ids)
        {
            var row = new UniformGrid { Columns = ids.Length };
            foreach (int id in ids)
            {
                var mapped = settings.Xbox.FirstOrDefault(m => m.Target == id);
                var label = XboxRuntimeOutput.Labels[id - 1];
                string name = mapped == null ? "—" : XboxSourceLabel(mapped.Address);
                var content = new StackPanel();
                content.Children.Add(new TextBlock { Text = id switch { 5 => "D-pad ↑", 6 => "D-pad ↓", 7 => "D-pad ←", 8 => "D-pad →", _ => label }, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
                content.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11, MaxWidth = ids.Length > 2 ? 69 : 123 });
                var button = new Button { Content = content, Padding = new Thickness(3), Margin = new Thickness(2),
                    ToolTip = mapped == null ? label : $"{label} · {FindPlannedLayout(mapped.Address.Device)?.Name} · {name} · {(mapped.Address.Layer == "Shift" ? "Hardware Shift" : mapped.Address.Layer)}",
                    IsEnabled = enabled && XboxCompatible(id, axis) };
                ToolTipService.SetShowOnDisabled(button, true);
                if (mapped != null && mapped == current) button.SetResourceReference(BackgroundProperty, "PrimaryBackground");
                button.Click += (_, _) =>
                {
                    if (address == null || mapped == current && current != null) return;
                    if (mapped != null && !ReviewWindow.Confirm(this, "Replace Xbox assignment",
                        $"Replace {name} on {label} with {XboxSourceLabel(address)}?", "Replace")) return;
                    SaveNativeSettings(game, settings with { Xbox = [.. settings.Xbox.Where(m => m != mapped && m != current),
                        new XboxMapping(address, id, id is 19 or 21)] });
                    UpdateControl();
                };
                row.Children.Add(button);
            }
            XboxLayout.Children.Add(row);
        }
        Row(16,17); Row(9,10); Row(18,20); Row(19,21); Row(11,12);
        Row(13,15,14); Row(5,6,7,8); Row(1,2,3,4);
    }

    private void ReverseXbox(object sender, RoutedEventArgs e) => ChangeXbox(false);
    private void ClearXbox(object sender, RoutedEventArgs e) => ChangeXbox(true);
    private void ChangeXbox(bool clear)
    {
        if (SelectedGame is not { } game || CurrentAddress is not { } address) return;
        var settings = NativeSettings(game);
        SaveNativeSettings(game, settings with { Xbox = settings.Xbox.Where(m => !clear || m.Address != address)
            .Select(m => m.Address == address ? m with { Invert = !m.Invert } : m).ToArray() });
        UpdateControl();
    }

    private void XboxDrivers(object sender, RoutedEventArgs e) => OfferDriverSetup(OutputMode.Xbox, notifyIfInstalled: true);
}
