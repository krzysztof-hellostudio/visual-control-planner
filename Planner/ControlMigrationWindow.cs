using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisualControlsBinder.Hardware;

namespace VisualControlsBinder.Planner;

internal sealed class ControlMigrationWindow : Window
{
    private readonly Dictionary<ControlAddress, ControlAddress> moves = [];
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button apply = new() { Content = "Move bindings", IsEnabled = false };
    private readonly Button undo = new() { Content = "Undo last", IsEnabled = false, Margin = new Thickness(6,0,6,0) };
    private readonly Func<string, BitmapSource?> photo;
    private readonly Func<HardwareDefinition, string[]> layers;
    private readonly Func<ControlAddress, string> describe;
    private readonly HardwareDefinition source;
    private readonly HardwareDefinition[] targets;
    private ControlAddress? dragging;
    private Action refresh = delegate { };

    internal ControlMigrationWindow(HardwareDefinition source, HardwareDefinition[] targets, Func<string, BitmapSource?> photo,
        Func<HardwareDefinition, string[]> layers, Func<ControlAddress, string> describe,
        Action<IReadOnlyDictionary<ControlAddress, ControlAddress>> transfer)
    {
        this.source = source;
        this.targets = targets;
        this.photo = photo;
        this.layers = layers;
        this.describe = describe;
        Title = "Migrate controls";
        Width = Math.Min(1160, SystemParameters.WorkArea.Width);
        Height = Math.Min(840, SystemParameters.WorkArea.Height);
        MinWidth = 800;
        MinHeight = 550;
        SetResourceReference(BackgroundProperty, "WindowBackground");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(16) };
        Content = root;
        var footer = new DockPanel { Margin = new Thickness(0,10,0,0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        apply.SetResourceReference(StyleProperty, "PrimaryButton");
        foreach (var button in new[] { apply, undo, new Button { Content = "Cancel", IsCancel = true } })
        {
            DockPanel.SetDock(button, Dock.Right);
            footer.Children.Add(button);
        }
        footer.Children.Add(status);
        var help = new TextBlock { Text = "Drag from left to right. Pick each layer separately. For a hat or switch, click its marker and drag the individual direction below. Only moved bindings change.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6,0,6,12) };
        DockPanel.SetDock(help, Dock.Top);
        root.Children.Add(help);
        var columns = new UniformGrid { Columns = 2 };
        root.Children.Add(columns);
        columns.Children.Add(Pane([source], true));
        columns.Children.Add(Pane(targets, false));
        undo.Click += (_, _) => { moves.Remove(moves.Keys.Last()); Update(); };
        apply.Click += (_, _) =>
        {
            try { transfer(moves); DialogResult = true; }
            catch (InvalidOperationException error) { status.Text = error.Message; }
        };
        Update();
    }

    private void Update()
    {
        status.Text = $"{moves.Count} moves ready · Other controls stay on the original device.";
        apply.IsEnabled = undo.IsEnabled = moves.Count != 0;
        refresh();
    }

    private string ControlLabel(ControlAddress address)
    {
        var device = address.Device == source.Id ? source : targets.First(d => d.Id == address.Device);
        return $"{device.Name} · {device.Controls.First(c => c.Id == address.Control).Name} · {LayerLabel(address.Layer)}";
    }

    private static string LayerLabel(string layer) => layer switch
    {
        "Shift" => "Hardware shift", GremlinShiftSetting.Layer => "Software shift", _ => layer
    };

    private FrameworkElement Pane(HardwareDefinition[] devices, bool left)
    {
        var panel = new DockPanel { Margin = new Thickness(6,0,6,0) };
        void Add(FrameworkElement element, Dock dock = Dock.Top)
        {
            DockPanel.SetDock(element, dock);
            panel.Children.Add(element);
        }
        var picker = new ComboBox { ItemsSource = devices, DisplayMemberPath = "Name", SelectedIndex = 0, IsEnabled = devices.Length > 1 };
        var views = new ComboBox { DisplayMemberPath = "Name", Margin = new Thickness(0,6,0,0) };
        var buttons = new WrapPanel { Margin = new Thickness(0,6,0,4) };
        var search = new TextBox { ToolTip = "Filter controls or bindings", Margin = new Thickness(0,5,0,5) };
        var list = new StackPanel();
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 180 };
        var canvas = new Canvas { ClipToBounds = true };
        Add(new TextBlock { Text = left ? "MOVE FROM" : "MOVE TO", FontWeight = FontWeights.Bold, Margin = new Thickness(0,0,0,5) });
        Add(picker); Add(views); Add(buttons);
        Add(scroll, Dock.Bottom); Add(search, Dock.Bottom);
        Add(new TextBlock { Text = "Filter controls" }, Dock.Bottom);
        Add(new Viewbox { Child = canvas });
        var device = devices[0];
        string layer = "";
        string? group = null;

        void Render()
        {
            list.Children.Clear();
            canvas.Children.Clear();
            ControlAddress Address(HardwareControl c) => new(device.Id, c.Id, layer);
            var details = device.Controls.ToDictionary(c => c.Id, c => describe(Address(c)));
            foreach (var control in device.Controls.OrderByDescending(c => left && details[c.Id].Length > 0))
            {
                var address = Address(control);
                string text = control.Name;
                if (details[control.Id].Length > 0) text += "  ·  " + details[control.Id];
                if (group != null && (control.Location ?? control.Id) != group ||
                    !text.Contains(search.Text, StringComparison.OrdinalIgnoreCase)) continue;
                if (moves.TryGetValue(address, out var to)) text += "  →  " + ControlLabel(to);
                if (moves.FirstOrDefault(p => p.Value == address).Key is { } from) text += "  ←  " + ControlLabel(from);
                var row = new Border { Padding = new Thickness(8,5,8,5), Margin = new Thickness(0,0,0,2), ToolTip = text,
                    Child = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis } };
                row.SetResourceReference(Border.BackgroundProperty, moves.ContainsKey(address) || moves.ContainsValue(address) ? "PrimaryBackground" : "ControlBackground");
                Attach(row, address, control, left, details[control.Id]);
                list.Children.Add(row);
            }
            if (views.SelectedItem is not HardwareView view) return;
            var bitmap = photo(view.Image);
            canvas.Width = bitmap?.PixelWidth ?? 600;
            canvas.Height = bitmap?.PixelHeight ?? 400;
            bool mirror = device.IsViewMirrored(view);
            if (bitmap != null) canvas.Children.Add(new Image { Source = bitmap, Width = canvas.Width, Height = canvas.Height,
                RenderTransformOrigin = new Point(.5,.5), RenderTransform = new ScaleTransform(mirror ? -1 : 1,1) });
            foreach (var spot in view.Hotspots.OrderByDescending(h => h.Width * h.Height))
            {
                var control = device.Controls.FirstOrDefault(c => c.Id == spot.ControlId);
                if (control == null) continue;
                var key = control.Location ?? control.Id;
                var set = device.Controls.Where(c => (c.Location ?? c.Id) == key).ToArray();
                var marker = new Border { Width = Math.Max(spot.Width * canvas.Width, canvas.Width * .026),
                    Height = Math.Max(spot.Height * canvas.Height, canvas.Width * .026), CornerRadius = new CornerRadius(7),
                    BorderThickness = new Thickness(Math.Max(1, canvas.Width / 370)),
                    ToolTip = string.Join("\n", set.Select(c => c.Name + "  " + details[c.Id])),
                    Cursor = Cursors.Hand, Opacity = group == key ? .95 : .65 };
                marker.SetResourceReference(Border.BorderBrushProperty, "Accent");
                marker.Background = new SolidColorBrush(Color.FromArgb(95, 200, 150, 55));
                Canvas.SetLeft(marker, (mirror ? 1 - spot.X : spot.X) * canvas.Width - marker.Width / 2);
                Canvas.SetTop(marker, spot.Y * canvas.Height - marker.Height / 2);
                canvas.Children.Add(marker);
                void Filter()
                {
                    group = group == key ? null : key;
                    if (search.Text.Length != 0) { search.Text = ""; group = key; }
                    Render();
                    scroll.ScrollToTop();
                }
                if (set.Length == 1) Attach(marker, Address(control), control, left, details[control.Id]);
                else
                {
                    marker.MouseLeftButtonDown += (_, _) => Filter();
                    if (!left)
                    {
                        marker.AllowDrop = true;
                        marker.Drop += (_, _) =>
                        {
                            if (dragging is not { } input) return;
                            var menu = new ContextMenu();
                            foreach (var c in set)
                            {
                                var item = new MenuItem { Header = c.Name };
                                item.Click += (_, _) => DropOn(input, Address(c), c);
                                menu.Items.Add(item);
                            }
                            menu.PlacementTarget = marker;
                            menu.IsOpen = true;
                        };
                    }
                }
            }
        }
        void Pick()
        {
            if (picker.SelectedItem is not HardwareDefinition chosen) return;
            device = chosen;
            layer = layers(device)[0];
            group = null;
            search.Text = "";
            views.ItemsSource = device.Views;
            views.SelectedIndex = 0;
            buttons.Children.Clear();
            foreach (string name in layers(device))
            {
                var button = new Button { Content = LayerLabel(name), Margin = new Thickness(0,0,4,3), Padding = new Thickness(7,4,7,4) };
                if (name == layer) button.SetResourceReference(StyleProperty, "PrimaryButton");
                button.Click += (_, _) =>
                {
                    layer = name;
                    foreach (Button b in buttons.Children) b.ClearValue(StyleProperty);
                    button.SetResourceReference(StyleProperty, "PrimaryButton");
                    Render();
                };
                buttons.Children.Add(button);
            }
            Render();
        }
        search.TextChanged += (_, _) => { group = null; Render(); };
        views.SelectionChanged += (_, _) => { group = null; Render(); };
        picker.SelectionChanged += (_, _) => Pick();
        refresh += Render;
        Pick();
        return panel;
    }

    private void Attach(Border element, ControlAddress address, HardwareControl control, bool left, string detail)
    {
        if (!left)
        {
            element.AllowDrop = true;
            element.Drop += (_, _) => { if (dragging is { } input) DropOn(input, address, control); };
            return;
        }
        if (detail.Length == 0 || moves.ContainsKey(address)) { element.Opacity = .45; return; }
        element.Cursor = Cursors.Hand;
        Point? start = null;
        element.MouseLeftButtonDown += (_, e) => { start = e.GetPosition(this); element.CaptureMouse(); };
        element.MouseLeftButtonUp += (_, _) => { start = null; element.ReleaseMouseCapture(); };
        element.MouseMove += (_, e) =>
        {
            if (start is not { } point || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(this) - point).Length < 5) return;
            start = null;
            element.ReleaseMouseCapture();
            dragging = address;
            try { DragDrop.DoDragDrop(element, new DataObject("VCP.Control", control.Id), DragDropEffects.Move); }
            finally { dragging = null; }
        };
    }

    private void DropOn(ControlAddress from, ControlAddress to, HardwareControl destination)
    {
        bool Axis(HardwareControl c) => c.Kind.Equals("axis", StringComparison.OrdinalIgnoreCase);
        if (Axis(source.Controls.First(c => c.Id == from.Control)) != Axis(destination))
            status.Text = "Move axes to axes and buttons to buttons or hat directions.";
        else if (moves.ContainsValue(to) || describe(to).Length != 0)
            status.Text = "That destination is occupied. Choose a free control on the selected layer.";
        else
        {
            moves[from] = to;
            Update();
            status.Text = $"{moves.Count} ready · {ControlLabel(from)} → {ControlLabel(to)}";
        }
    }
}
