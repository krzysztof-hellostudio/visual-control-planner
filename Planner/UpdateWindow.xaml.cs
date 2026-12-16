using System.Windows;

namespace VisualControlsBinder.Planner;

public partial class UpdateWindow : Window
{
    internal UpdateWindow(Window owner, string installed, ReleaseResult result)
    {
        InitializeComponent();
        Owner = owner;
        if (result.Tag is { } tag)
        {
            Heading.Text = $"VCP {tag.TrimStart('v', 'V')} is available";
            Details.Text = $"You’re using VCP {installed}. Open GitHub to see what’s new and download the Windows ZIP.";
            ActionButton.Content = "Open GitHub ↗";
            ActionButton.ToolTip = "Open the release page in your browser. Nothing downloads automatically.";
            Dismiss.Content = "Not now";
            Dismiss.ToolTip = "Keep working and use the update button in the footer later.";
        }
        else if (result.Error != null)
        {
            Heading.Text = "Couldn’t check for updates";
            Details.Text = $"Installed version · VCP {installed}\n{result.Error}";
            ActionButton.Content = "Try again";
        }
        else
        {
            Heading.Text = "VCP is up to date";
            Details.Text = $"You’re using VCP {installed}. No newer release is available on GitHub.";
            ActionButton.Visibility = Visibility.Collapsed;
        }
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
