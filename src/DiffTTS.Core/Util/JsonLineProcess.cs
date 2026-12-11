using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Serilog;

namespace DiffTTS.Core.Util;

/// <summary>A child process that answers one JSON line on stdout for every JSON line written to its stdin.</summary>
public sealed class JsonLineProcess : IDisposable
{
    private readonly Process process;
    private readonly Lock gate = new();
    private readonly string name;
    private int nextId;

    public JsonLineProcess(string name, ProcessStartInfo startInfo)
    {
        this.name = name;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.UseShellExecute = false;
        startInfo.StandardInputEncoding = new UTF8Encoding(false);
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        startInfo.StandardErrorEncoding = Encoding.UTF8;
        process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {name}: {startInfo.FileName}");
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                Log.Debug("[{Name}] {Line}", name, e.Data);
            }
        };
        process.BeginErrorReadLine();
    }

    /// <summary>Sends a request (an "id" is added) and waits for the response with the same id. Throws when the response has ok=false.</summary>
    public JsonObject Call(JsonObject request)
    {
        lock (gate)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException($"{name} exited with code {process.ExitCode}.");
            }
            var id = ++nextId;
            request["id"] = id;
            process.StandardInput.WriteLine(request.ToJsonString());
            process.StandardInput.Flush();
            while (true)
            {
                var line = process.StandardOutput.ReadLine() ?? throw new InvalidOperationException($"{name} closed its output (exit code {(process.HasExited ? process.ExitCode : -1)}).");
                if (line.Length == 0 || line[0] != '{')
                {
                    Log.Debug("[{Name}] {Line}", name, line);
                    continue;
                }
                var response = JsonNode.Parse(line)?.AsObject() ?? throw new InvalidDataException($"{name} returned an empty response.");
                if (response["id"]?.GetValue<int>() != id)
                {
                    continue;
                }
                if (response["ok"]?.GetValue<bool>() != true)
                {
                    throw new InvalidOperationException($"{name}: {response["error"]?.GetValue<string>() ?? "unknown error"}");
                }
                return response;
            }
        }
    }

    public void Dispose()
    {
        try
        {
            if (!process.HasExited)
            {
                process.StandardInput.Close();
                if (!process.WaitForExit(3000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
        process.Dispose();
    }
}
