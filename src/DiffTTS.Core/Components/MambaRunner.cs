using System.Diagnostics;
using System.Text;

namespace DiffTTS.Core.Components;

/// <summary>Runs the micromamba binary the manager downloaded, to create a conda environment. micromamba is an intended engine executable; nothing from other archives runs.</summary>
public static class MambaRunner
{
    /// <param name="onLine">Each output line (micromamba prints progress here).</param>
    public static async Task CreateEnvironmentAsync(string micromamba, string rootPrefix, string environment, string channel, IReadOnlyList<string> packages, Action<string>? onLine, CancellationToken ct)
    {
        var start = new ProcessStartInfo(micromamba)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "create", "-y", "--no-rc", "-r", rootPrefix, "-p", environment, "-c", channel, "--override-channels" }.Concat(packages))
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment["MAMBA_ROOT_PREFIX"] = rootPrefix;
        start.Environment["MAMBA_NO_BANNER"] = "1";

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {micromamba}.");
        var tail = new Queue<string>();
        void Line(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }
            lock (tail)
            {
                tail.Enqueue(text.Trim());
                if (tail.Count > 15)
                {
                    tail.Dequeue();
                }
            }
            onLine?.Invoke(text.Trim());
        }
        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        if (process.ExitCode != 0)
        {
            string last;
            lock (tail)
            {
                last = string.Join(Environment.NewLine, tail);
            }
            throw new InvalidOperationException(new StringBuilder($"micromamba exited with code {process.ExitCode}.").AppendLine().Append(last).ToString());
        }
    }
}
