using System.Diagnostics;
using System.IO;

namespace GameTtsOverlay.App;

public sealed record RuntimeEnvironmentInfo(
    bool IsDevMode,
    string? SolutionPath,
    string? SetupScriptPath,
    string BaseDirectory);

/// <summary>
/// Detects Dev vs Standalone Release layout and launches the interactive setup.ps1 console
/// automatically on first run (or when requested from Settings).
/// </summary>
public static class FirstRunBootstrapper
{
    public static RuntimeEnvironmentInfo DetectEnvironment()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? solutionPath = null;
        string? setupScriptPath = null;

        var dir = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 8 && dir is not null; depth++)
        {
            if (solutionPath is null)
            {
                var candidateSlnx = Path.Combine(dir.FullName, "Anti-Silence.slnx");
                if (File.Exists(candidateSlnx))
                {
                    solutionPath = candidateSlnx;
                }
            }

            if (setupScriptPath is null)
            {
                var candidateSetup = Path.Combine(dir.FullName, "setup.ps1");
                if (File.Exists(candidateSetup))
                {
                    setupScriptPath = candidateSetup;
                }
            }

            dir = dir.Parent;
        }

        return new RuntimeEnvironmentInfo(
            IsDevMode: solutionPath is not null,
            SolutionPath: solutionPath,
            SetupScriptPath: setupScriptPath,
            BaseDirectory: baseDir);
    }

    public static async Task<bool> RunInteractiveSetupConsoleAsync(
        RuntimeEnvironmentInfo env,
        bool resetPresets = false)
    {
        if (string.IsNullOrWhiteSpace(env.SetupScriptPath) || !File.Exists(env.SetupScriptPath))
        {
            return false;
        }

        var extraFlags = resetPresets ? " -ResetPresets" : string.Empty;
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{env.SetupScriptPath}\" -FromAppFirstRun -TargetOutputDir \"{env.BaseDirectory}\"{extraFlags}",
            WorkingDirectory = Path.GetDirectoryName(env.SetupScriptPath)!,
            UseShellExecute = true
        };

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            await proc.WaitForExitAsync().ConfigureAwait(true);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
