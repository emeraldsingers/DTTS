using DiffTTS.Core.Components;

namespace DiffTTS.Core.Updates;

/// <summary>
/// Installs an update found by <see cref="UpdateChecker"/>: downloads the archive with its checksum, unpacks it next to nothing that matters (a temp folder, nothing from it is run),
/// and writes a script that waits for the app to exit, copies the new files over the app folder and starts the app again. Files that are not in the archive
/// (voices, settings, components, scripts) stay where they are.
/// </summary>
public static class UpdateInstaller
{
    /// <summary>Downloads and unpacks the update; returns the folder holding the new files (a single top-level folder in the archive is stripped).</summary>
    public static async Task<string> PrepareAsync(UpdateInfo update, Action<double>? progress, CancellationToken ct, string? workDir = null)
    {
        if (!update.CanInstall)
        {
            throw new InvalidOperationException("This update has no archive or checksum, so it cannot be installed from the app.");
        }
        var work = workDir ?? Path.Combine(Path.GetTempPath(), "difftts-update-" + update.Version);
        if (Directory.Exists(work))
        {
            Directory.Delete(work, recursive: true);
        }
        Directory.CreateDirectory(work);
        var name = new Uri(update.AssetUrl!).AbsolutePath;
        var format = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ArchiveFormat.Zip
            : name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase) ? ArchiveFormat.TarGz
            : throw new NotSupportedException($"Cannot unpack {name}: only .zip and .tar.gz updates are supported.");
        var archive = Path.Combine(work, "update" + (format == ArchiveFormat.Zip ? ".zip" : ".tar.gz"));
        using var http = FileDownloader.CreateClient();
        // A wrong checksum deletes the download and throws.
        await new FileDownloader(http).DownloadAsync(update.AssetUrl!, archive, update.Size, update.Sha256, (bytes, _) => progress?.Invoke(update.Size > 0 ? Math.Min(0.8, 0.8 * bytes / update.Size) : 0), ct);
        var files = Path.Combine(work, "files");
        ArchiveExtractor.Extract(format, [archive], files, (done, total) => progress?.Invoke(0.8 + 0.2 * done / Math.Max(1, total)), ct);
        File.Delete(archive);
        var root = files;
        var directories = Directory.GetDirectories(files);
        if (directories.Length == 1 && Directory.GetFiles(files).Length == 0)
        {
            root = directories[0];
        }
        var exe = OperatingSystem.IsWindows() ? "DiffTTS.exe" : "DiffTTS";
        if (!File.Exists(Path.Combine(root, exe)) || !File.Exists(Path.Combine(root, "DiffTTS.dll")))
        {
            throw new InvalidDataException($"The update archive does not hold the app ({exe} and DiffTTS.dll are missing).");
        }
        return root;
    }

    /// <summary>The script that finishes the update after the app has quit.</summary>
    public static string BuildScript(bool windows, int processId, string stagingDir, string appDir, string exePath, string workDir)
    {
        if (windows)
        {
            string Q(string p) => "\"" + p.Replace("%", "%%", StringComparison.Ordinal) + "\"";
            return string.Join("\r\n",
                "@echo off",
                ":wait",
                $"tasklist /FI \"PID eq {processId}\" 2>NUL | find \"{processId}\" >NUL",
                "if not errorlevel 1 (",
                "  timeout /t 1 /nobreak >NUL",
                "  goto wait",
                ")",
                $"xcopy {Q(stagingDir + "\\*")} {Q(appDir.TrimEnd('\\') + "\\")} /E /Y /I /Q >NUL",
                $"start \"\" {Q(exePath)}",
                $"rmdir /S /Q {Q(workDir)}",
                "");
        }
        string S(string p) => "'" + p.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        return string.Join("\n",
            "#!/bin/sh",
            $"while kill -0 {processId} 2>/dev/null; do sleep 1; done",
            $"cp -a {S(stagingDir + "/.")} {S(appDir)}",
            $"chmod +x {S(exePath)}",
            $"{S(exePath)} >/dev/null 2>&1 &",
            $"rm -rf {S(workDir)}",
            "");
    }

    /// <summary>Writes the script next to the staged files and starts it detached; the caller then quits the app.</summary>
    public static void Launch(string stagingDir, string appDir, string exePath)
    {
        var workDir = Path.GetDirectoryName(stagingDir.TrimEnd(Path.DirectorySeparatorChar))!;
        if (Path.GetFileName(workDir) == "files")
        {
            workDir = Path.GetDirectoryName(workDir)!;
        }
        var windows = OperatingSystem.IsWindows();
        var script = Path.Combine(Path.GetTempPath(), "difftts-update-" + Guid.NewGuid().ToString("N") + (windows ? ".cmd" : ".sh"));
        File.WriteAllText(script, BuildScript(windows, Environment.ProcessId, stagingDir, appDir, exePath, workDir));
        var start = windows
            ? new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { CreateNoWindow = true, UseShellExecute = false }
            : new System.Diagnostics.ProcessStartInfo("/bin/sh", $"-c \"nohup /bin/sh '{script}' >/dev/null 2>&1 &\"") { UseShellExecute = false };
        System.Diagnostics.Process.Start(start);
    }

    /// <summary>True when the app folder can be written, so the new files can be copied over it.</summary>
    public static bool CanWrite(string appDir)
    {
        try
        {
            var probe = Path.Combine(appDir, ".difftts-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
