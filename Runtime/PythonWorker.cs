using System.Diagnostics;
using System.IO;
using System.Text.Json;
using VisualControlsBinder.Inputs;

namespace VisualControlsBinder.Runtime;

internal sealed record RuntimeScript(string Name, string Code)
{
    public Dictionary<string, string> Settings { get; init; } = [];
    public Dictionary<string, RuntimeSource> Inputs { get; init; } = [];
    public Dictionary<string, RuntimeOutput> Outputs { get; init; } = [];
}

internal sealed class PythonWorker : IDisposable
{
    private readonly Process process;
    public PythonWorker(string? directory = null)
    {
        directory ??= Path.Combine(AppContext.BaseDirectory, "Support", "Python");
        string exe = Path.Combine(directory, "python.exe");
        if (!File.Exists(exe) || !File.Exists(Path.Combine(directory, "vcp_worker.py")))
            throw new InvalidOperationException("Python support is missing. Extract the complete VCP portable release.");
        process = Process.Start(new ProcessStartInfo(exe)
        {
            ArgumentList = { "-I", "-B", "-u", "-X", "utf8", Path.Combine(directory, "vcp_worker.py") },
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false)
        }) ?? throw new InvalidOperationException("Could not start Python.");
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
    }

    public static object[] InputPort(RuntimeSource source)
    {
        if (InputSignal.Parse(source.Input) is { Kind: "axis" or "button" } signal)
            return [source.DeviceSlot, signal.Kind, signal.Index];
        if (source.Input is "hat1" or "hat2" or "hat3" or "hat4")
            return [source.DeviceSlot, "hat", source.Input[3] - '0'];
        throw new InvalidDataException("Choose a physical axis, button or whole hat for the script.");
    }

    public void Load(int id, RuntimeScript script, bool stack) =>
        Send(new { id, stack, name = script.Name, code = script.Code, settings = script.Settings,
            inputs = script.Inputs.ToDictionary(p => p.Key, p => InputPort(p.Value)),
            outputs = script.Outputs.ToDictionary(p => p.Key, p => new object[] {
                p.Value.DeviceId, p.Value.Kind.ToString().ToLowerInvariant(), p.Value.Index })
        }, script.Name, 4000);

    public string? LastMessage { get; private set; }

    public JsonElement Send(object request, string name, int milliseconds = 350)
    {
        try
        {
            var response = Exchange(JsonSerializer.Serialize(request)).WaitAsync(TimeSpan.FromMilliseconds(milliseconds))
                .GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(response ?? throw new IOException("Python exited unexpectedly."));
            if (doc.RootElement.TryGetProperty("error", out var error))
                throw new InvalidDataException(error.GetString());
            if (doc.RootElement.GetProperty("log").GetString() is { Length: > 0 } log)
                LastMessage = $"{name} · {log}";
            return doc.RootElement.GetProperty("result").Clone();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Python · {name} · {(ex is TimeoutException ? "Script stopped responding." : ex.Message)}", ex);
        }
    }

    private async Task<string?> Exchange(string line)
    {
        await process.StandardInput.WriteLineAsync(line).ConfigureAwait(false);
        return await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process.Dispose();
    }
}
