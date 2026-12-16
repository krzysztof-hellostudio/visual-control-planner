using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VisualControlsBinder.Inputs;
using VisualControlsBinder.Planner;

namespace VisualControlsBinder;

public partial class MainWindow
{
    internal static string? ReassignPair(BindingPlan plan, PlannedDevice original, JoystickDevice replacement)
    {
        int index = plan.Devices.FindIndex(slot => slot.LayoutId == original.LayoutId &&
            (original.InstanceId != null ? slot.InstanceId == original.InstanceId : slot.InstanceId == null && slot.Id == original.Id));
        if (index < 0) return null;
        var current = plan.Devices[index];
        if (current.InstanceId == replacement.Id) return null;
        int other = plan.Devices.FindIndex(d => d.InstanceId == replacement.Id);
        if (other >= 0)
            plan.Devices[other] = plan.Devices[other] with
            {
                InstanceId = current.InstanceId, ProductId = current.ProductId, KeepOffline = current.InstanceId == null
            };
        plan.Devices[index] = current with { InstanceId = replacement.Id, ProductId = replacement.Product, KeepOffline = false };
        return other < 0 ? $"Pair {current.Id}" : $"Swap {current.Id} and {plan.Devices[other].Id}";
    }

    private void ReassignControllers(object sender, RoutedEventArgs e)
    {
        if (_hardware == null || _plan.Devices.FirstOrDefault(d => d.Id == _hardware.Id) is not { } original)
        {
            Notify("Select a controller in the plan first.");
            return;
        }
        try
        {
            var devices = RefreshConnectedDevices().Where(d => !IsVJoy(d) && d.Id != original.InstanceId).ToArray();
            var choices = devices.OrderByDescending(d => MatchesLayout(_hardware, d))
                .Select(d => new ConnectionChoice(d, ConnectionLabel(d, devices))).ToArray();
            if (choices.Length == 0) { Notify("Connect a replacement controller first."); return; }
            if (ReviewWindow.Pick(this, $"Reassign {_hardware.Name} to…", choices, width: 570)?.Device is not { } replacement) return;
            var picker = new OpenFileDialog { Multiselect = true, Title = "Choose plans to review",
                Filter = "VCP plans (*.vbind, *.vbind.json)|*.vbind;*.vbind.json" };
            if (picker.ShowDialog(this) != true) return;
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = $"Use {replacement.Name} for {_hardware.Name}. This changes pairings only. Check the learned inputs if the replacement uses different numbering. The open plan stays in memory until you save.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,12) });
            var changes = new List<(CheckBox Check, string Path, byte[] Before, BindingPlan Next, bool Open)>();
            foreach (var path in picker.FileNames)
            {
                bool open = string.Equals(path, _planPath, StringComparison.OrdinalIgnoreCase);
                byte[] before = open ? _plan.ToBytes() : File.ReadAllBytes(path);
                var next = BindingPlan.FromBytes(before);
                string? action = ReassignPair(next, original, replacement);
                var check = new CheckBox { Content = $"{Path.GetFileName(path)} · {action ?? "No matching change"}{(open ? " (open)" : "")}",
                    ToolTip = path, Margin = new Thickness(0,4,0,4), IsChecked = action != null, IsEnabled = action != null };
                panel.Children.Add(check);
                if (action != null) changes.Add((check, path, before, next, open));
            }
            if (!ReviewWindow.Show(this, "Review controller pairings", new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                "Apply to checked plans", 700, 440, () => changes.Any(c => c.Check.IsChecked == true) ? null : "Select a plan with a matching controller.")) return;
            var selected = changes.Where(c => c.Check.IsChecked == true).ToArray();
            int completed = 0;
            foreach (var change in selected.OrderBy(c => c.Open))
            {
                if (!(change.Open ? _plan.ToBytes() : File.ReadAllBytes(change.Path)).SequenceEqual(change.Before))
                {
                    Notify($"{completed} updated. {Path.GetFileName(change.Path)} changed during review. Remaining plans skipped.");
                    return;
                }
                if (change.Open)
                {
                    _plan.Devices = change.Next.Devices;
                    RenderDeviceList();
                    RefreshNativePlay();
                    UpdateControl();
                }
                else change.Next.Save(change.Path);
                completed++;
            }
            Notify($"Updated pairings in {completed} plans.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { Notify(ex.Message); }
    }
}
