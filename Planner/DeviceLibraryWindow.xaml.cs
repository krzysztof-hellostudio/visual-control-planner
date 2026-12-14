using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using VisualControlsBinder.Hardware;

namespace VisualControlsBinder.Planner;

internal sealed class DeviceLibraryTile(HardwareDefinition layout) : INotifyPropertyChanged
{
    public HardwareDefinition Layout { get; } = layout;
    public FrameworkElement? Preview { get; private set; }
    public string Manufacturer => Layout.Manufacturer ?? "Custom controllers";
    public string Caption => Layout.Name.ToUpperInvariant();
    public string? BaseName { get; private set; }
    public string Description => BaseName is null ? Caption : $"{Caption}\n{BaseName}";

    public void SetBaseName(string? name)
    {
        BaseName = name;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BaseName)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Description)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void LoadPreview(Func<HardwareDefinition, FrameworkElement> createPreview)
    {
        Preview = createPreview(Layout);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Preview)));
    }
}

internal partial class DeviceLibraryWindow : Window
{
    private readonly IReadOnlyList<DeviceLibraryTile> _tiles;
    private readonly OwnedDeviceStore _ownedDevices;
    private readonly Func<HardwareDefinition, FrameworkElement> _createPreview;
    private readonly List<DeviceLibraryTile> _selectedTiles = [];
    private readonly Func<Window, HardwareDefinition, DeviceAssembly?> _chooseBase;
    private readonly Dictionary<string, HardwareDefinition> _parts;
    private Dictionary<string, DeviceAssembly?> _owned = new(StringComparer.Ordinal);
    private bool _refreshingManufacturers;
    private bool _refreshingTiles;
    private bool _previewRefreshPending;

    private bool ShowingOwned => ReferenceEquals(LibraryTabs.SelectedItem, MyDevicesTab);

    public IReadOnlyList<(HardwareDefinition Layout, DeviceAssembly? Assembly)> SelectedDevices { get; private set; } = [];

    public DeviceLibraryWindow(IReadOnlyList<HardwareDefinition> layouts, OwnedDeviceStore ownedDevices,
        Func<HardwareDefinition, FrameworkElement> createPreview, Func<Window, HardwareDefinition, DeviceAssembly?> chooseBase)
    {
        _tiles = layouts.Where(layout => !layout.IsAssemblyPart).Select(layout => new DeviceLibraryTile(layout)).ToArray();
        _parts = layouts.Where(layout => layout.IsAssemblyPart).ToDictionary(layout => layout.Id, StringComparer.Ordinal);
        _chooseBase = chooseBase;
        _ownedDevices = ownedDevices;
        _createPreview = createPreview;
        InitializeComponent();

        try { _owned = _ownedDevices.Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            LibraryStatus.Text = $"Could not read My Devices. {error.Message}";
        }
        RefreshBaseNames();
        RefreshManufacturers(keepFilter: false);
    }

    private IEnumerable<DeviceLibraryTile> TabTiles() => ShowingOwned
        ? _tiles.Where(tile => _owned.ContainsKey(tile.Layout.Id))
        : _tiles;

    private void SelectLibraryTab(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, LibraryTabs) && EmptyMyDevices is not null)
            RefreshManufacturers(keepFilter: false);
    }

    private void RefreshManufacturers(bool keepFilter)
    {
        var current = keepFilter ? Manufacturers.SelectedItem as string : null;
        var filters = new[] { "All manufacturers" }.Concat(TabTiles().Select(tile => tile.Manufacturer)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)).ToArray();
        _refreshingManufacturers = true;
        try
        {
            Manufacturers.ItemsSource = filters;
            Manufacturers.SelectedIndex = Math.Max(0, Array.IndexOf(filters, current));
        }
        finally { _refreshingManufacturers = false; }
        RefreshTiles();
    }

    private void FilterByManufacturer(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshingManufacturers && ReferenceEquals(e.Source, Manufacturers) && EmptyMyDevices is not null)
            RefreshTiles();
    }

    private void RefreshTiles()
    {
        var visible = TabTiles().Where(tile => Manufacturers.SelectedIndex <= 0 ||
            string.Equals(tile.Manufacturer, Manufacturers.SelectedItem as string, StringComparison.OrdinalIgnoreCase)).ToArray();
        var visibleSet = visible.ToHashSet();
        _selectedTiles.RemoveAll(tile => !visibleSet.Contains(tile));
        _refreshingTiles = true;
        try
        {
            DeviceGrid.ItemsSource = visible;
            foreach (var tile in visible.Where(_selectedTiles.Contains))
                DeviceGrid.SelectedItems.Add(tile);
        }
        finally { _refreshingTiles = false; }
        EmptyMyDevices.Visibility = ShowingOwned && visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if ((_selectedTiles.FirstOrDefault() ?? visible.FirstOrDefault()) is { } first)
            DeviceGrid.ScrollIntoView(first);
        RefreshActions();
        QueuePreviews();
    }

    private void PreviewVisibilityChanged(object sender, RoutedEventArgs e) => QueuePreviews();

    private void QueuePreviews()
    {
        if (_previewRefreshPending || !DeviceGrid.IsLoaded)
            return;
        _previewRefreshPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)LoadVisiblePreviews);
    }

    private void LoadVisiblePreviews()
    {
        _previewRefreshPending = false;
        if (!DeviceGrid.IsLoaded)
            return;

        var viewport = new Rect(DeviceGrid.RenderSize);
        for (int i = 0; i < DeviceGrid.Items.Count; i++)
        {
            if (DeviceGrid.Items[i] is not DeviceLibraryTile { Preview: null } tile ||
                DeviceGrid.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item ||
                !DeviceGrid.IsAncestorOf(item))
                continue;
            Rect bounds = item.TransformToAncestor(DeviceGrid).TransformBounds(new Rect(item.RenderSize));
            if (viewport.IntersectsWith(bounds))
                tile.LoadPreview(_createPreview);
        }
    }

    private void SelectDevices(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingTiles || !ReferenceEquals(e.Source, DeviceGrid))
            return;
        foreach (var tile in e.RemovedItems.OfType<DeviceLibraryTile>())
            _selectedTiles.Remove(tile);
        _selectedTiles.AddRange(e.AddedItems.OfType<DeviceLibraryTile>());
        RefreshActions();
    }

    private DeviceAssembly? SavedBase(HardwareDefinition layout)
    {
        if (_owned.GetValueOrDefault(layout.Id) is not { } choice || layout.CompatibleBaseIds.Count == 0)
            return null;
        if (choice.BaseId == "")
            return choice.LeftPanelId is null && choice.RightPanelId is null ? choice : null;
        if (!layout.CompatibleBaseIds.Contains(choice.BaseId) ||
            _parts.GetValueOrDefault(choice.BaseId) is not { IsBase: true } selected)
            return null;
        bool ValidPanel(string? id) => id is null || selected.CompatiblePanelIds.Contains(id) &&
            _parts.GetValueOrDefault(id) is { IsPanel: true };
        return ValidPanel(choice.LeftPanelId) && ValidPanel(choice.RightPanelId) ? choice : null;
    }

    private void RefreshBaseNames()
    {
        foreach (var tile in _tiles.Where(tile => tile.Layout.CompatibleBaseIds.Count > 0))
            tile.SetBaseName(SavedBase(tile.Layout) switch
            {
                { BaseId: "" } => "Grip only",
                { } choice => _parts[choice.BaseId].Name,
                _ => null
            });
    }

    private bool AllSaved => _selectedTiles.All(tile => _owned.ContainsKey(tile.Layout.Id));

    private void RefreshActions()
    {
        if (AddButton is null || OwnedDeviceButton is null)
            return;
        int count = _selectedTiles.Count;
        AddButton.IsEnabled = OwnedDeviceButton.IsEnabled = count > 0;
        bool remove = count > 0 && AllSaved;
        OwnedDeviceButton.Content = remove ? "Remove from My Devices" : "Add to My Devices";
        OwnedDeviceButton.ToolTip = remove ? "Remove the selected controllers from My Devices. They stay in your plan."
            : "Save all selected controllers and their bases. Previously saved controllers keep their settings.";
        SelectionStatus.Text = count == 0 ? "Select devices to add to the plan." : $"{count} selected.";
    }

    private bool SaveOwned(Dictionary<string, DeviceAssembly?> changes, bool remove)
    {
        try { _owned = _ownedDevices.Update(changes, remove); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            LibraryStatus.Text = $"Could not save My Devices. {error.Message}";
            return false;
        }
        RefreshBaseNames();
        if (ShowingOwned)
            RefreshManufacturers(keepFilter: true);
        else
            RefreshActions();
        return true;
    }

    private void ToggleOwnedDevice(object sender, RoutedEventArgs e)
    {
        if (_selectedTiles.Count == 0)
            return;

        bool remove = AllSaved;
        var changes = new Dictionary<string, DeviceAssembly?>(StringComparer.Ordinal);
        foreach (var tile in _selectedTiles)
        {
            var layout = tile.Layout;
            if (!remove && _owned.ContainsKey(layout.Id))
                continue;
            DeviceAssembly? assembly = null;
            if (!remove && layout.CompatibleBaseIds.Count > 0 && (assembly = _chooseBase(this, layout)) is null)
                return;
            changes.Add(layout.Id, assembly);
        }
        if (SaveOwned(changes, remove))
            LibraryStatus.Text = remove ? $"Removed {changes.Count} from My Devices." : $"Added {changes.Count} to My Devices.";
    }

    private void AddSelectedDevices(object sender, RoutedEventArgs e)
    {
        if (_selectedTiles.Count == 0)
            return;
        var selected = new List<(HardwareDefinition, DeviceAssembly?)>();
        var upgrades = new Dictionary<string, DeviceAssembly?>(StringComparer.Ordinal);
        foreach (var tile in _selectedTiles)
        {
            var layout = tile.Layout;
            var assembly = SavedBase(layout);
            if (layout.CompatibleBaseIds.Count > 0 && assembly is null)
            {
                assembly = _chooseBase(this, layout);
                if (assembly is null)
                    return;
                if (_owned.ContainsKey(layout.Id))
                    upgrades.Add(layout.Id, assembly);
            }
            selected.Add((layout, assembly));
        }
        if (upgrades.Count > 0 && !SaveOwned(upgrades, remove: false))
            return;
        SelectedDevices = selected;
        DialogResult = true;
    }
}
