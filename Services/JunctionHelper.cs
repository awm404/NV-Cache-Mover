using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace NvidiaCacheMover.Services;

public static class JunctionHelper
{
    private static readonly IntPtr HWND_BROADCAST = new(0xffff);
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);

    public static bool DirectoryExistsRaw(string path)
    {
        try
        {
            var di = new DirectoryInfo(path);
            return di.Exists || di.Attributes != (FileAttributes)(-1);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsReparsePoint(string path)
    {
        try
        {
            var di = new DirectoryInfo(path);
            if ((int)di.Attributes == -1)
                return false;
            return di.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }

    public static string? GetJunctionTarget(string path)
    {
        try
        {
            if (!IsReparsePoint(path))
                return null;

            var di = new DirectoryInfo(path);
            string? raw = di.LinkTarget;

            if (string.IsNullOrWhiteSpace(raw))
            {
                var resolved = di.ResolveLinkTarget(returnFinalTarget: false);
                raw = resolved?.FullName;
            }

            if (string.IsNullOrWhiteSpace(raw))
                return null;

            if (raw.StartsWith(@"\??\", StringComparison.Ordinal))
                raw = raw[4..];
            else if (raw.StartsWith(@"\\?\", StringComparison.Ordinal))
                raw = raw[4..];

            if (!Path.IsPathRooted(raw))
            {
                string? parent = Path.GetDirectoryName(Path.GetFullPath(path).TrimEnd('\\'));
                if (!string.IsNullOrEmpty(parent))
                    return Path.GetFullPath(raw, parent).TrimEnd('\\');
            }

            return Path.GetFullPath(raw).TrimEnd('\\');
        }
        catch
        {
            return null;
        }
    }

    public static void CreateJunction(string junctionPath, string targetPath)
    {
        string fullJunction = Path.GetFullPath(junctionPath).TrimEnd('\\');
        string fullTarget = Path.GetFullPath(targetPath).TrimEnd('\\');

        Directory.CreateDirectory(fullTarget);

        string? parent = Path.GetDirectoryName(fullJunction);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        if (DirectoryExistsRaw(fullJunction))
            throw new IOException($"Cannot create junction because path still exists: {fullJunction}");

        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{fullJunction}\" \"{fullTarget}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch cmd.exe for mklink.");
        Task<string> stdOutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stdErrTask = proc.StandardError.ReadToEndAsync();

        if (!proc.WaitForExit(10000))
        {
            try { proc.Kill(); } catch { }
            throw new IOException($"mklink /J timed out while linking {fullJunction} -> {fullTarget}");
        }

        string stdErr = stdErrTask.GetAwaiter().GetResult().Trim();
        string stdOut = stdOutTask.GetAwaiter().GetResult().Trim();

        if (proc.ExitCode != 0 || !IsReparsePoint(fullJunction))
            throw new IOException($"mklink /J failed ({proc.ExitCode}): {(string.IsNullOrWhiteSpace(stdErr) ? stdOut : stdErr)}");

        string? actualTarget = GetJunctionTarget(fullJunction);
        if (!PathsEqual(actualTarget, fullTarget))
            throw new IOException($"Junction created at {fullJunction} points to unexpected target '{actualTarget}' instead of '{fullTarget}'.");
    }

    /// <summary>
    /// Verifies that junctionPath is a live NTFS junction resolving to expectedTarget
    /// AND that a real write through junctionPath physically lands inside expectedTarget.
    /// </summary>
    public static bool VerifyJunctionRedirect(string junctionPath, string expectedTarget, out string? failureReason)
    {
        failureReason = null;
        string fullJunction = Path.GetFullPath(junctionPath).TrimEnd('\\');
        string fullTarget = Path.GetFullPath(expectedTarget).TrimEnd('\\');

        if (!DirectoryExistsRaw(fullJunction))
        {
            failureReason = $"Junction path does not exist: {fullJunction}";
            return false;
        }

        if (!IsReparsePoint(fullJunction))
        {
            failureReason = $"Path is a normal directory, not a junction: {fullJunction}";
            return false;
        }

        string? actualTarget = GetJunctionTarget(fullJunction);
        if (!PathsEqual(actualTarget, fullTarget))
        {
            failureReason = $"Junction points to '{actualTarget ?? "<unknown>"}' instead of '{fullTarget}'.";
            return false;
        }

        if (!Directory.Exists(fullTarget))
        {
            failureReason = $"Junction target directory does not exist: {fullTarget}";
            return false;
        }

        string probeName = $".nvcm_probe_{Guid.NewGuid():N}.tmp";
        string probeViaJunction = Path.Combine(fullJunction, probeName);
        string probeAtTarget = Path.Combine(fullTarget, probeName);
        string token = $"nvcm-{Guid.NewGuid():N}";

        try
        {
            File.WriteAllText(probeViaJunction, token);

            if (!File.Exists(probeAtTarget))
            {
                failureReason = $"Write through junction ({fullJunction}) did not appear at target ({fullTarget}).";
                return false;
            }

            string readBack = File.ReadAllText(probeAtTarget);
            if (!string.Equals(readBack, token, StringComparison.Ordinal))
            {
                failureReason = $"Probe content mismatch between junction and target.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            failureReason = $"Live I/O redirect probe failed: {ex.Message}";
            return false;
        }
        finally
        {
            try { if (File.Exists(probeViaJunction)) File.Delete(probeViaJunction); } catch { }
            try { if (File.Exists(probeAtTarget)) File.Delete(probeAtTarget); } catch { }
        }
    }

    public static void RemoveJunctionOnly(string junctionPath)
    {
        string full = Path.GetFullPath(junctionPath).TrimEnd('\\');
        if (!IsReparsePoint(full))
            throw new InvalidOperationException($"Refusing to call RemoveJunctionOnly on non-reparse directory: {full}");

        Directory.Delete(full, recursive: false);
    }

    /// <summary>
    /// Safely deletes a real directory tree. Any child junctions encountered inside are unlinked
    /// WITHOUT traversing into their targets.
    /// </summary>
    public static void SafeDeleteRealDirectory(string dirPath)
    {
        string full = Path.GetFullPath(dirPath).TrimEnd('\\');
        if (!DirectoryExistsRaw(full))
            return;

        if (IsReparsePoint(full))
        {
            RemoveJunctionOnly(full);
            return;
        }

        foreach (string subDir in Directory.GetDirectories(full))
        {
            if (IsReparsePoint(subDir))
                RemoveJunctionOnly(subDir);
            else
                SafeDeleteRealDirectory(subDir);
        }

        foreach (string file in Directory.GetFiles(full))
        {
            var attrs = File.GetAttributes(file);
            if (attrs.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
            File.Delete(file);
        }

        Directory.Delete(full, recursive: false);
    }

    public static bool EnsureLowIntegrityLevel(string directoryPath, Action<string>? log = null)
    {
        try
        {
            string full = Path.GetFullPath(directoryPath).TrimEnd('\\');
            Directory.CreateDirectory(full);

            if (HasLowIntegrityLevel(full))
                return true;

            var psi = new ProcessStartInfo
            {
                FileName = "icacls.exe",
                Arguments = $"\"{full}\" /setintegritylevel (OI)(CI)L",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return false;

            Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> errTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(10000))
            {
                try { proc.Kill(); } catch { }
                return false;
            }

            _ = outTask.GetAwaiter().GetResult();
            string err = errTask.GetAwaiter().GetResult().Trim();

            if (proc.ExitCode == 0 && HasLowIntegrityLevel(full))
            {
                log?.Invoke($"Applied Low Mandatory Integrity Level ACL to {full} (required for sandboxed LocalLow apps).");
                return true;
            }

            log?.Invoke($"Warning: Could not apply Low Mandatory Integrity Level to {full} (exit {proc.ExitCode}: {err}).");
            return false;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Warning: Low Integrity Level ACL check failed for {directoryPath}: {ex.Message}");
            return false;
        }
    }

    public static bool HasLowIntegrityLevel(string directoryPath)
    {
        try
        {
            string full = Path.GetFullPath(directoryPath).TrimEnd('\\');
            if (!Directory.Exists(full))
                return false;

            var psi = new ProcessStartInfo
            {
                FileName = "icacls.exe",
                Arguments = $"\"{full}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return false;

            Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> errTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(5000))
            {
                try { proc.Kill(); } catch { }
                return false;
            }

            string output = outTask.GetAwaiter().GetResult();
            _ = errTask.GetAwaiter().GetResult();
            return proc.ExitCode == 0 && output.Contains("Low Mandatory Level", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsDirectoryWritable(string directoryPath, out string? error)
    {
        error = null;
        string full = Path.GetFullPath(directoryPath).TrimEnd('\\');
        string probe = Path.Combine(full, $".nvcm_writecheck_{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(full);
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            try { if (File.Exists(probe)) File.Delete(probe); } catch { }
            return false;
        }
    }

    public static string? GetUserEnvironmentVariable(string name)
    {
        try
        {
            return Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
        }
        catch
        {
            return null;
        }
    }

    public static void SetUserEnvironmentVariableAndBroadcast(string name, string? value)
    {
        Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User);
        Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.Process);
        SendMessageTimeoutW(HWND_BROADCAST, WM_SETTINGCHANGE, UIntPtr.Zero, "Environment", SMTO_ABORTIFHUNG, 1500, out _);
    }

    public static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return false;
        try
        {
            return string.Equals(
                Path.GetFullPath(a).TrimEnd('\\'),
                Path.GetFullPath(b).TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
