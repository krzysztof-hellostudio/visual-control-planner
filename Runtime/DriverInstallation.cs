using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using VisualControlsBinder.Planner;

namespace VisualControlsBinder.Runtime;

internal static class DriverInstallation
{
    private const string PreferenceKey = @"Software\VisualControlsBinder";
    private const string ProgressPrefix = "VCP_DRIVER_SETUP";
    private const string PendingSetupKey = "DriverSetupBeforeRestart";
    private const string PendingDriversKey = "DriverSetupPendingDrivers";
    private static long BootTime => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Environment.TickCount64;

    internal static string[] DriversFor(OutputMode output) => output switch
    {
        OutputMode.VcpNative => ["vJoy", "HidHide"],
        OutputMode.Xbox => ["ViGEmBus"],
        _ => []
    };

    public static string[] MissingDrivers(OutputMode output) =>
        DriversFor(output).Where(name => !HasService(name)).ToArray();

    private static bool KnownDriver(string name) => name is "vJoy" or "HidHide" or "ViGEmBus";

    // Older versions only stored a boot timestamp and only offered vJoy and HidHide.
    internal static string[] PendingDrivers(object? saved) => saved switch
    {
        null => DriversFor(OutputMode.VcpNative),
        string[] names => names.Where(KnownDriver).Distinct().ToArray(),
        _ => []
    };

    public static string[] ResumeAfterRestart()
    {
        using var settings = Registry.CurrentUser.CreateSubKey(PreferenceKey);
        if (settings.GetValue(PendingSetupKey) is long previousBoot && previousBoot != 0)
        {
            if (Math.Abs(BootTime - previousBoot) < TimeSpan.FromSeconds(5).TotalMilliseconds)
                return [];
            var remaining = PendingDrivers(settings.GetValue(PendingDriversKey)).Where(name => !HasService(name)).ToArray();
            settings.SetValue(PendingSetupKey, 0L, RegistryValueKind.QWord);
            return remaining;
        }
        return [];
    }

    private static bool HasService(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
        return key is not null;
    }

    public static async Task<bool> InstallAsync(IReadOnlyList<string> requested, IProgress<(string Stage, string Driver)> progress)
    {
        for (int i = 0; i < requested.Count; i++)
        {
            if (!await InstallDriverAsync(requested[i], progress).ConfigureAwait(false))
                continue;

            using var settings = Registry.CurrentUser.CreateSubKey(PreferenceKey);
            // A second output can request a restart before the first one has completed.
            var pending = settings.GetValue(PendingSetupKey) is long previous && previous != 0
                ? PendingDrivers(settings.GetValue(PendingDriversKey)) : [];
            settings.SetValue(PendingDriversKey, pending.Union(requested.Skip(i)).ToArray(), RegistryValueKind.MultiString);
            settings.SetValue(PendingSetupKey, BootTime, RegistryValueKind.QWord);
            return true;
        }
        return false;
    }

    internal static ProcessStartInfo SetupCommand(string name)
    {
        if (!KnownDriver(name))
            throw new ArgumentException("Unknown driver requested.", nameof(name));
        var script = Path.Combine(AppContext.BaseDirectory, "Install-Drivers.ps1");
        if (!File.Exists(script))
            throw new FileNotFoundException("Install-Drivers.ps1 should be in the same folder as VisualControlPlanner.exe.");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-Driver", name, "-ReportProgress" })
            start.ArgumentList.Add(argument);
        return start;
    }

    private static async Task<bool> InstallDriverAsync(string name, IProgress<(string Stage, string Driver)> progress)
    {
        using var process = Process.Start(SetupCommand(name)) ?? throw new InvalidOperationException("Windows could not start driver setup.");
        var errors = process.StandardError.ReadToEndAsync();
        bool restart = false;
        while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.Split('|') is not [ProgressPrefix, var stage, var driver] || driver != name)
                continue;
            restart |= stage == "Restart";
            progress.Report((stage, driver));
        }
        await process.WaitForExitAsync().ConfigureAwait(false);
        string details = (await errors.ConfigureAwait(false)).Trim();
        if (process.ExitCode != 0)
        {
            string message = details.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ??
                $"Driver setup exited with code {process.ExitCode}.";
            throw new InvalidOperationException(message);
        }
        if (!restart && !HasService(name))
            throw new InvalidOperationException($"Windows still reports {name} as missing.");
        return restart;
    }
}
