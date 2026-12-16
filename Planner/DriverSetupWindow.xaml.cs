using System.ComponentModel;
using System.Windows;
using VisualControlsBinder.Runtime;

namespace VisualControlsBinder.Planner;

public partial class DriverSetupWindow : Window
{
    private readonly IReadOnlyList<string> _drivers;
    private bool _installing;

    internal DriverSetupWindow(Window owner, IReadOnlyList<string> missing, bool resume)
    {
        InitializeComponent();
        Owner = owner;
        FontFamily = owner.FontFamily;
        FontSize = owner.FontSize;
        _drivers = missing;
        SetupProgress.Maximum = missing.Count;
        if (missing.Count == 1)
        {
            Heading.Text = $"Set up {missing[0]}?";
            InstallButton.Content = $"Install {missing[0]}";
        }
        var explanations = new List<string>();
        if (missing.Contains("ViGEmBus"))
            explanations.Add("ViGEmBus lets VCP create a virtual Xbox 360 controller for games that use XInput.");
        if (missing.Contains("vJoy"))
            explanations.Add("vJoy lets you combine several controllers into one virtual joystick.");
        if (missing.Contains("HidHide"))
            explanations.Add("HidHide can hide physical controllers from games to prevent duplicate input.");
        Description.Text = string.Join(" ", explanations) + "\n\n" +
            "VCP will download and verify each installer before opening Windows setup. You can keep planning without installing drivers.";
        if (resume)
            ContentRendered += Resume;
    }

    private void Resume(object? sender, EventArgs e)
    {
        ContentRendered -= Resume;
        Install(InstallButton, new RoutedEventArgs());
    }

    private async void Install(object sender, RoutedEventArgs e)
    {
        _installing = true;
        InstallButton.IsEnabled = false;
        ContinueButton.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        SetupProgress.Value = 0;
        SetupProgress.IsIndeterminate = true;
        SetupStatus.Text = "Starting driver setup…";
        var completed = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            bool restartRequired = await DriverInstallation.InstallAsync(_drivers, new Progress<(string Stage, string Driver)>(update =>
            {
                if (!_installing)
                    return;
                if (update.Stage == "Installed" && completed.Add(update.Driver))
                    SetupProgress.Value = completed.Count;
                SetupStatus.Text = update.Stage switch
                {
                    "Downloading" => $"Downloading {update.Driver}…",
                    "Installing" => $"Installing {update.Driver}. Complete the Windows setup window.",
                    "Installed" => $"{update.Driver} is installed.",
                    "Restart" => "Windows requires a restart.",
                    _ => SetupStatus.Text
                };
            }));
            Heading.Text = restartRequired ? "Restart required" : "Driver setup complete";
            Description.Text = restartRequired
                ? "Restart Windows to finish setup. Reopen VCP to install any remaining driver."
                : $"Installed {string.Join(" and ", _drivers)}.";
            SetupStatus.Text = restartRequired ? "Waiting for Windows restart" : "Setup complete";
            if (!restartRequired)
                SetupProgress.Value = SetupProgress.Maximum;
            InstallButton.Visibility = Visibility.Collapsed;
            ContinueButton.Content = "Done";
        }
        catch (Exception error)
        {
            Heading.Text = "Driver setup needs attention";
            SetupStatus.Text = error.Message;
            InstallButton.Content = "Retry";
            InstallButton.IsEnabled = true;
        }
        finally
        {
            _installing = false;
            SetupProgress.IsIndeterminate = false;
            ContinueButton.IsEnabled = true;
        }
    }

    private void KeepOpenWhileInstalling(object? sender, CancelEventArgs e) => e.Cancel = _installing;
}
