using System.IO;
using NvidiaCacheMover.Models;

namespace NvidiaCacheMover.Services;

public sealed class CacheMigrationOptions
{
    public bool ManageEnvironmentVariables { get; init; } = true;
    public bool ManageIntegrityLevels { get; init; } = true;
}

public sealed class CacheMigrationService
{
    public const string OpenGlCacheEnvVar = "__GL_SHADER_DISK_CACHE_PATH";
    private readonly CacheMigrationOptions _options;

    public CacheMigrationService(CacheMigrationOptions? options = null)
    {
        _options = options ?? new CacheMigrationOptions();
    }

    public List<CacheItemModel> CreateDefaultItems()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        return
        [
            new CacheItemModel
            {
                Id = "local_nvidia",
                DisplayName = "NVIDIA Shader Cache (DXCache & GLCache)",
                Description = @"Primary DirectX & OpenGL shader caches (%LOCALAPPDATA%\NVIDIA) · Update-proof parent link",
                DefaultSystemPath = Path.Combine(localAppData, "NVIDIA"),
                TargetSubfolderName = "Local_NVIDIA",
                IconData = "M4,6 C4,4.895 4.895,4 6,4 L18,4 C19.105,4 20,4.895 20,6 L20,18 C20,19.105 19.105,20 18,20 L6,20 C4.895,20 4,19.105 4,18 Z M8,8 L8,16 L16,16 L16,8 Z M9,1 L9,3 M15,1 L15,3 M9,21 L9,23 M15,21 L15,23 M1,9 L3,9 M1,15 L3,15 M21,9 L23,9 M21,15 L23,15",
                ExpectedChildFolders = ["DXCache", "GLCache"],
                ExcludedSiblingFoldersWhenSharedRoot =
                [
                    "Local_NVIDIA",
                    "D3DSCache",
                    "ComputeCache",
                    "LocalLow_DXCache",
                    "LocalLow_NVIDIA",
                    "ota-artifacts"
                ],
                SetsOpenGlEnvVar = true
            },
            new CacheItemModel
            {
                Id = "d3dscache",
                DisplayName = "DirectX System Shader Cache (D3DSCache)",
                Description = @"Windows Direct3D pipeline state cache (%LOCALAPPDATA%\D3DSCache)",
                DefaultSystemPath = Path.Combine(localAppData, "D3DSCache"),
                TargetSubfolderName = "D3DSCache",
                IconData = "M12,2 L2,7 L12,12 L22,7 L12,2 Z M2,12 L12,17 L22,12 M2,17 L12,22 L22,17"
            },
            new CacheItemModel
            {
                Id = "locallow_nvidia",
                DisplayName = "Sandboxed / WebView Shader Cache (LocalLow)",
                Description = @"Low-integrity GPU shader cache (AppData\LocalLow\NVIDIA) · Browsers & overlays",
                DefaultSystemPath = Path.Combine(userProfile, "AppData", "LocalLow", "NVIDIA"),
                TargetSubfolderName = "LocalLow_NVIDIA",
                IconData = "M12,22 C12,22 20,18 20,12 L20,5 L12,2 L4,5 L4,12 C4,18 12,22 12,22 Z M9,12 L11,14 L15,10",
                ExpectedChildFolders = ["DXCache"],
                RequiresLowIntegrity = true
            },
            new CacheItemModel
            {
                Id = "computecache",
                DisplayName = "NVIDIA CUDA / Compute Cache",
                Description = @"Compute & AI kernel compilation cache (%APPDATA%\NVIDIA\ComputeCache)",
                DefaultSystemPath = Path.Combine(roamingAppData, "NVIDIA", "ComputeCache"),
                TargetSubfolderName = "ComputeCache",
                IconData = "M13,2 L3,14 L12,14 L11,22 L21,10 L12,10 L13,2 Z"
            },
            new CacheItemModel
            {
                Id = "ota_artifacts",
                DisplayName = "NVIDIA App Driver Update Cache (ota-artifacts)",
                Description = @"Downloaded Game Ready / Studio driver packages (ProgramData\...\UpdateFramework\ota-artifacts)",
                DefaultSystemPath = Path.Combine(programData, "NVIDIA Corporation", "NVIDIA App", "UpdateFramework", "ota-artifacts"),
                TargetSubfolderName = "ota-artifacts",
                IconData = "M21,15 L21,19 C21,20.1 20.1,21 19,21 L5,21 C3.9,21 3,20.1 3,19 L3,15 M7,10 L12,15 L17,10 M12,15 L12,3"
            }
        ];
    }

    public List<DriveCardModel> GetFixedNtfsDrives()
    {
        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var cards = new List<DriveCardModel>();

        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed)
                    continue;
                if (!string.Equals(d.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                    continue;

                double totalGb = d.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double freeGb = d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                double usedRatio = totalGb > 0 ? Math.Clamp((totalGb - freeGb) / totalGb, 0.0, 1.0) : 0.0;
                bool isSys = JunctionHelper.PathsEqual(d.Name, sysRoot);

                string vol = string.IsNullOrWhiteSpace(d.VolumeLabel)
                    ? (isSys ? "System" : "Local Disk")
                    : d.VolumeLabel;

                cards.Add(new DriveCardModel
                {
                    DriveRoot = d.Name,
                    DriveLetter = d.Name.TrimEnd('\\'),
                    VolumeName = vol,
                    FreeText = $"{freeGb:F1} GB free · {totalGb:F0} GB",
                    UsedRatio = usedRatio,
                    IsSystemDrive = isSys
                });
            }
            catch
            {
                // Ignore inaccessible drives
            }
        }

        return cards;
    }

    public string DetectInitialTargetRoot(IReadOnlyList<CacheItemModel> items)
    {
        foreach (var item in items)
        {
            string? target = JunctionHelper.GetJunctionTarget(item.DefaultSystemPath);
            if (!string.IsNullOrWhiteSpace(target))
            {
                string leaf = Path.GetFileName(target.TrimEnd('\\'));
                if (string.Equals(leaf, item.TargetSubfolderName, StringComparison.OrdinalIgnoreCase))
                {
                    string? parent = Path.GetDirectoryName(target.TrimEnd('\\'));
                    if (!string.IsNullOrWhiteSpace(parent))
                        return parent;
                }
                if (item.Id == "local_nvidia")
                    return target;
            }
        }

        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var bestNonSystem = DriveInfo.GetDrives()
            .Where(d => d.IsReady && d.DriveType == DriveType.Fixed &&
                        string.Equals(d.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase) &&
                        !JunctionHelper.PathsEqual(d.Name, sysRoot))
            .OrderByDescending(d => d.AvailableFreeSpace)
            .FirstOrDefault();

        if (bestNonSystem != null)
            return Path.Combine(bestNonSystem.Name, "NVIDIA_Cache");

        return @"D:\NVIDIA_Cache";
    }

    public Task RefreshAllAsync(IEnumerable<CacheItemModel> items, string targetRoot)
    {
        return Task.Run(() =>
        {
            foreach (var item in items)
            {
                RefreshSingleItem(item, targetRoot);
            }
        });
    }

    public void RefreshSingleItem(CacheItemModel item, string targetRoot)
    {
        string normalizedRoot = SafeNormalizeRoot(targetRoot);
        string desiredTarget = Path.Combine(normalizedRoot, item.TargetSubfolderName);
        var excluded = item.ExcludedSiblingFoldersWhenSharedRoot.Length > 0
            ? new HashSet<string>(item.ExcludedSiblingFoldersWhenSharedRoot, StringComparer.OrdinalIgnoreCase)
            : null;

        item.HasTargetOverlap = false;
        item.VerificationSummary = "";

        if (!JunctionHelper.DirectoryExistsRaw(item.DefaultSystemPath))
        {
            item.State = CacheLinkState.NotCreatedYet;
            item.CurrentPhysicalPath = item.DefaultSystemPath;
            item.StatusText = "Not created yet (will pre-link on move)";
            item.SizeBytes = 0;
            CheckTargetOverlap(item, desiredTarget);
            return;
        }

        if (JunctionHelper.IsReparsePoint(item.DefaultSystemPath))
        {
            string? actualTarget = JunctionHelper.GetJunctionTarget(item.DefaultSystemPath);
            item.CurrentPhysicalPath = actualTarget ?? item.DefaultSystemPath;

            bool targetExists = !string.IsNullOrWhiteSpace(actualTarget) && Directory.Exists(actualTarget);
            bool isDesired = JunctionHelper.PathsEqual(actualTarget, desiredTarget);
            bool isSharedLegacyRoot = item.Id == "local_nvidia" && JunctionHelper.PathsEqual(actualTarget, normalizedRoot);

            if (!targetExists)
            {
                item.State = CacheLinkState.BrokenLink;
                item.StatusText = $"BROKEN LINK -> {actualTarget ?? "<unresolvable>"} (target missing)";
                item.VerificationSummary = "Target folder missing - run Relocate to repair junction";
                item.SizeBytes = 0;
                return;
            }

            if (isDesired)
            {
                item.State = CacheLinkState.LinkedToTarget;
                item.StatusText = $"Linked -> {actualTarget}";
                item.VerificationSummary = "Matches selected destination";
            }
            else if (isSharedLegacyRoot)
            {
                item.State = CacheLinkState.LinkedSharedRoot;
                item.StatusText = $"Shared Root -> {actualTarget} (isolate into {item.TargetSubfolderName})";
                CheckTargetOverlap(item, desiredTarget);
            }
            else
            {
                item.State = CacheLinkState.LinkedElsewhere;
                item.StatusText = $"Linked Elsewhere -> {actualTarget}";
                CheckTargetOverlap(item, desiredTarget);
            }

            item.SizeBytes = ComputeDirectorySize(actualTarget!, isSharedLegacyRoot ? excluded : null);
            return;
        }

        // Real folder on C:, check if it contains child junctions (e.g., LocalLow\NVIDIA\DXCache)
        string? childJunctionTarget = FindFirstChildJunctionTarget(item.DefaultSystemPath);
        if (childJunctionTarget != null)
        {
            item.State = CacheLinkState.LinkedElsewhere;
            item.CurrentPhysicalPath = childJunctionTarget;
            item.StatusText = $"Subfolder Linked -> {childJunctionTarget} (upgrade to parent link)";
            item.SizeBytes = ComputeDirectorySizeIncludingChildJunctions(item.DefaultSystemPath);
            CheckTargetOverlap(item, desiredTarget);
            return;
        }

        item.State = CacheLinkState.LocalOnDefaultDrive;
        item.CurrentPhysicalPath = item.DefaultSystemPath;
        item.StatusText = "On C: (Default - not moved yet)";
        item.SizeBytes = ComputeDirectorySize(item.DefaultSystemPath, null);
        CheckTargetOverlap(item, desiredTarget);
    }

    public Task<List<CacheVerificationResult>> VerifyAllAsync(
        IEnumerable<CacheItemModel> items,
        string targetRoot,
        Action<string>? log = null)
    {
        return Task.Run(() =>
        {
            var results = new List<CacheVerificationResult>();
            foreach (var item in items)
            {
                var res = VerifyItem(item, targetRoot, log);
                results.Add(res);
            }
            return results;
        });
    }

    public CacheVerificationResult VerifyItem(CacheItemModel item, string targetRoot, Action<string>? log = null)
    {
        string normalizedRoot = SafeNormalizeRoot(targetRoot);
        string desiredTarget = Path.Combine(normalizedRoot, item.TargetSubfolderName);
        RefreshSingleItem(item, normalizedRoot);

        var warnings = new List<string>();
        var errors = new List<string>();

        string sysPath = Path.GetFullPath(item.DefaultSystemPath).TrimEnd('\\');
        bool junctionExists = JunctionHelper.IsReparsePoint(sysPath);
        string? actualTarget = junctionExists ? JunctionHelper.GetJunctionTarget(sysPath) : null;
        bool targetMatchesDesired = junctionExists && JunctionHelper.PathsEqual(actualTarget, desiredTarget);
        bool targetDirExists = !string.IsNullOrWhiteSpace(actualTarget) && Directory.Exists(actualTarget);
        bool ioRedirectVerified = false;
        bool envVarVerified = true;
        bool integrityVerified = true;

        if (item.State == CacheLinkState.BrokenLink)
        {
            errors.Add($"Junction points to missing target: {actualTarget ?? "<unknown>"}");
        }
        else if (junctionExists && targetDirExists)
        {
            ioRedirectVerified = JunctionHelper.VerifyJunctionRedirect(sysPath, actualTarget!, out string? ioErr);
            if (!ioRedirectVerified)
                errors.Add(ioErr ?? "Junction I/O redirect verification failed.");

            if (!targetMatchesDesired)
            {
                warnings.Add(item.State == CacheLinkState.LinkedSharedRoot
                    ? $"Linked to shared root ({actualTarget}) instead of dedicated subfolder ({desiredTarget})."
                    : $"Linked to different path ({actualTarget}) instead of {desiredTarget}.");
            }

            if (item.SetsOpenGlEnvVar && _options.ManageEnvironmentVariables)
            {
                string expectedGl = Path.Combine(actualTarget!, "GLCache");
                string? currentEnv = JunctionHelper.GetUserEnvironmentVariable(OpenGlCacheEnvVar);
                if (!JunctionHelper.PathsEqual(currentEnv, expectedGl))
                {
                    envVarVerified = false;
                    warnings.Add($"{OpenGlCacheEnvVar} is '{currentEnv ?? "<unset>"}' (expected '{expectedGl}').");
                }
            }

            if (item.RequiresLowIntegrity && _options.ManageIntegrityLevels)
            {
                integrityVerified = JunctionHelper.HasLowIntegrityLevel(actualTarget!);
                if (!integrityVerified)
                    warnings.Add($"Target {actualTarget} is missing Low Mandatory Integrity Level ACL (sandboxed apps may fail to write).");
            }
        }
        else if (item.State == CacheLinkState.LocalOnDefaultDrive)
        {
            warnings.Add("Still stored locally on default drive (not moved yet).");
        }
        else if (item.State == CacheLinkState.NotCreatedYet)
        {
            warnings.Add("Folder does not exist yet on default drive.");
        }
        else if (item.State == CacheLinkState.LinkedElsewhere)
        {
            warnings.Add($"Only a child subfolder is linked ({item.CurrentPhysicalPath}), not the parent folder.");
        }

        if (item.HasTargetOverlap)
        {
            long overlapBytes = ComputeDirectorySize(desiredTarget, null);
            warnings.Add($"Destination {desiredTarget} already has {CacheItemModel.FormatBytes(overlapBytes)} of files (will be merged safely on move).");
        }

        bool isHealthy = item.State == CacheLinkState.LinkedToTarget
                         && junctionExists
                         && targetMatchesDesired
                         && targetDirExists
                         && ioRedirectVerified
                         && errors.Count == 0;

        if (isHealthy)
        {
            item.VerificationSummary = warnings.Count == 0
                ? "Verified OK (junction + live I/O redirect)"
                : $"Verified with note: {warnings[0]}";
        }
        else if (errors.Count > 0)
        {
            item.VerificationSummary = $"FAILED: {errors[0]}";
        }
        else if (warnings.Count > 0)
        {
            item.VerificationSummary = warnings[0];
        }

        log?.Invoke(isHealthy
            ? $"[VERIFY OK] {item.DisplayName} -> {actualTarget}" + (warnings.Count > 0 ? $" (Note: {string.Join("; ", warnings)})" : "")
            : $"[VERIFY {(errors.Count > 0 ? "FAIL" : "INFO")}] {item.DisplayName}: {string.Join("; ", errors.Concat(warnings))}");

        return new CacheVerificationResult
        {
            ItemId = item.Id,
            DisplayName = item.DisplayName,
            State = item.State,
            IsHealthy = isHealthy,
            JunctionExists = junctionExists,
            TargetMatchesDesired = targetMatchesDesired,
            TargetDirectoryExists = targetDirExists,
            IoRedirectVerified = ioRedirectVerified,
            EnvVarVerified = envVarVerified,
            IntegrityLevelVerified = integrityVerified,
            ActualTarget = actualTarget,
            DesiredTarget = desiredTarget,
            Warnings = warnings,
            Errors = errors
        };
    }

    public List<MigrationPlanItem> PlanMigration(IReadOnlyList<CacheItemModel> selectedItems, string targetRoot)
    {
        ValidateTargetRoot(targetRoot, selectedItems, checkWritable: false);
        string normalizedRoot = Path.GetFullPath(targetRoot).TrimEnd('\\');
        var plan = new List<MigrationPlanItem>();

        foreach (var item in selectedItems)
        {
            RefreshSingleItem(item, normalizedRoot);
            string desiredTarget = Path.Combine(normalizedRoot, item.TargetSubfolderName);

            (MigrationActionKind action, string summary) = item.State switch
            {
                CacheLinkState.LinkedToTarget => (
                    MigrationActionKind.AlreadyMoved,
                    $"Already moved to {desiredTarget} - will verify junction, I/O & env vars only"),
                CacheLinkState.BrokenLink => (
                    MigrationActionKind.RepairedBrokenLink,
                    $"Broken link - will recreate target & repair junction -> {desiredTarget}"),
                CacheLinkState.LinkedSharedRoot => (
                    MigrationActionKind.Repointed,
                    $"Shared root ({item.CurrentPhysicalPath}) - will isolate into {desiredTarget} ({item.SizeText})"),
                CacheLinkState.LinkedElsewhere when JunctionHelper.IsReparsePoint(item.DefaultSystemPath) => (
                    MigrationActionKind.Repointed,
                    $"Linked elsewhere ({item.CurrentPhysicalPath}) - will copy ({item.SizeText}) & repoint -> {desiredTarget}"),
                CacheLinkState.NotCreatedYet => (
                    MigrationActionKind.CreatedLink,
                    $"Not created yet - will pre-create {desiredTarget} & link"),
                _ => (
                    MigrationActionKind.Moved,
                    $"Local on default drive ({item.SizeText}) - will copy, verify, atomically swap & link -> {desiredTarget}")
            };

            plan.Add(new MigrationPlanItem
            {
                ItemId = item.Id,
                DisplayName = item.DisplayName,
                CurrentState = item.State,
                CurrentPhysicalPath = item.CurrentPhysicalPath,
                DesiredTargetPath = desiredTarget,
                PlannedAction = action,
                Summary = summary,
                HasTargetOverlap = item.HasTargetOverlap
            });
        }

        return plan;
    }

    public async Task<MigrationBatchResult> MoveAndLinkSelectedAsync(
        IReadOnlyList<CacheItemModel> selectedItems,
        string targetRoot,
        Action<string> log,
        IProgress<double> progress)
    {
        ValidateTargetRoot(targetRoot, selectedItems);

        return await Task.Run(() =>
        {
            string normalizedRoot = Path.GetFullPath(targetRoot).TrimEnd('\\');
            Directory.CreateDirectory(normalizedRoot);

            ValidateAvailableSpaceForMove(selectedItems, normalizedRoot);

            var batch = new MigrationBatchResult();
            int total = selectedItems.Count;

            for (int i = 0; i < total; i++)
            {
                var item = selectedItems[i];
                progress.Report((double)i / total * 100.0);

                log($"--- [{i + 1}/{total}] {item.DisplayName} ---");
                MigrationItemOutcome outcome;
                try
                {
                    outcome = MigrateSingleItem(item, normalizedRoot, log);
                }
                catch (Exception ex)
                {
                    log($"ERROR [{item.DisplayName}]: {ex.Message}");
                    outcome = new MigrationItemOutcome
                    {
                        ItemId = item.Id,
                        DisplayName = item.DisplayName,
                        Action = MigrationActionKind.Failed,
                        TargetPath = Path.Combine(normalizedRoot, item.TargetSubfolderName),
                        ErrorMessage = ex.Message
                    };
                }

                RefreshSingleItem(item, normalizedRoot);
                if (outcome.Verification != null && outcome.Succeeded)
                {
                    item.VerificationSummary = outcome.Action == MigrationActionKind.AlreadyMoved
                        ? "Already moved - verified OK"
                        : "Moved & verified OK (junction + I/O probe)";
                }
                else if (!outcome.Succeeded)
                {
                    item.VerificationSummary = $"FAILED: {outcome.ErrorMessage}";
                }

                batch.Outcomes.Add(outcome);
                progress.Report((double)(i + 1) / total * 100.0);
            }

            log($"=== Summary: {batch.ChangedCount} migrated, {batch.AlreadyDoneCount} already moved, {batch.FailedCount} failed ===");
            return batch;
        });
    }

    public async Task<MigrationBatchResult> RestoreSelectedToDefaultAsync(
        IReadOnlyList<CacheItemModel> selectedItems,
        string targetRoot,
        Action<string> log,
        IProgress<double> progress)
    {
        return await Task.Run(() =>
        {
            string normalizedRoot = SafeNormalizeRoot(targetRoot);
            var batch = new MigrationBatchResult();
            int total = selectedItems.Count;

            for (int i = 0; i < total; i++)
            {
                var item = selectedItems[i];
                progress.Report((double)i / total * 100.0);

                log($"--- [{i + 1}/{total}] Restoring {item.DisplayName} to default ---");
                MigrationItemOutcome outcome;
                try
                {
                    outcome = RestoreSingleItem(item, log);
                }
                catch (Exception ex)
                {
                    log($"ERROR restoring [{item.DisplayName}]: {ex.Message}");
                    outcome = new MigrationItemOutcome
                    {
                        ItemId = item.Id,
                        DisplayName = item.DisplayName,
                        Action = MigrationActionKind.Failed,
                        TargetPath = item.DefaultSystemPath,
                        ErrorMessage = ex.Message
                    };
                }

                RefreshSingleItem(item, normalizedRoot);
                batch.Outcomes.Add(outcome);
                progress.Report((double)(i + 1) / total * 100.0);
            }

            log($"=== Restore Summary: {batch.ChangedCount} restored, {batch.AlreadyDoneCount} already local, {batch.FailedCount} failed ===");
            return batch;
        });
    }

    public async Task<long> CleanOtaArtifactsAsync(CacheItemModel otaItem, string targetRoot, Action<string> log)
    {
        return await Task.Run(() =>
        {
            RefreshSingleItem(otaItem, targetRoot);
            string physPath = otaItem.CurrentPhysicalPath;
            if (string.IsNullOrWhiteSpace(physPath) || !Directory.Exists(physPath))
            {
                RefreshSingleItem(otaItem, targetRoot);
                return 0L;
            }

            long before = ComputeDirectorySize(physPath, null);
            if (before == 0)
            {
                log("Driver update installer cache (ota-artifacts) is already empty (0 MB).");
                return 0L;
            }

            LiveHandleUnlocker.UnlockDirectory(physPath, log);

            foreach (string subDir in Directory.GetDirectories(physPath))
                JunctionHelper.SafeDeleteRealDirectory(subDir);

            foreach (string file in Directory.GetFiles(physPath))
            {
                var attrs = File.GetAttributes(file);
                if (attrs.HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                File.Delete(file);
            }

            RefreshSingleItem(otaItem, targetRoot);
            long freed = Math.Max(0, before - otaItem.SizeBytes);
            log($"Cleaned {CacheItemModel.FormatBytes(freed)} from driver installer cache ({physPath}).");
            return freed;
        });
    }

    public static void ValidateTargetRoot(string targetRoot, IReadOnlyList<CacheItemModel> items, bool checkWritable = true)
    {
        if (string.IsNullOrWhiteSpace(targetRoot))
            throw new InvalidOperationException("Please choose a destination folder first.");

        string fullRoot = Path.GetFullPath(targetRoot).TrimEnd('\\');
        string? driveRoot = Path.GetPathRoot(fullRoot);
        if (string.IsNullOrWhiteSpace(driveRoot))
            throw new InvalidOperationException("Destination path must include a drive letter (e.g., D:\\NVIDIA_Cache).");

        // Disallow targeting the bare drive root (e.g., D:\) to prevent accidental sibling collisions
        if (JunctionHelper.PathsEqual(fullRoot, driveRoot))
            throw new InvalidOperationException($"Destination must be a dedicated subfolder (e.g., {driveRoot}NVIDIA_Cache), not the bare drive root {driveRoot}.");

        var drive = new DriveInfo(driveRoot);
        if (!drive.IsReady)
            throw new InvalidOperationException($"Drive {driveRoot} is not ready.");

        if (!string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Drive {driveRoot} uses {drive.DriveFormat}. NTFS is required for Directory Junctions.");

        foreach (var item in items)
        {
            string sysFull = Path.GetFullPath(item.DefaultSystemPath).TrimEnd('\\');
            if (fullRoot.StartsWith(sysFull + "\\", StringComparison.OrdinalIgnoreCase) ||
                JunctionHelper.PathsEqual(fullRoot, sysFull))
            {
                throw new InvalidOperationException($"Destination cannot be inside the default cache folder ({sysFull}).");
            }
        }

        if (checkWritable && !JunctionHelper.IsDirectoryWritable(fullRoot, out string? writeErr))
            throw new InvalidOperationException($"Destination folder '{fullRoot}' is not writable: {writeErr}");
    }

    private void ValidateAvailableSpaceForMove(IReadOnlyList<CacheItemModel> items, string normalizedRoot)
    {
        string? destDriveRoot = Path.GetPathRoot(normalizedRoot);
        if (string.IsNullOrWhiteSpace(destDriveRoot))
            return;

        long bytesNeeded = 0;
        foreach (var item in items)
        {
            RefreshSingleItem(item, normalizedRoot);
            if (item.State == CacheLinkState.LinkedToTarget || item.State == CacheLinkState.NotCreatedYet || item.State == CacheLinkState.BrokenLink)
                continue;

            string? srcDriveRoot = Path.GetPathRoot(item.CurrentPhysicalPath);
            // Only count cross-volume copies plus shared-root isolation copies
            if (!JunctionHelper.PathsEqual(srcDriveRoot, destDriveRoot) || item.State == CacheLinkState.LinkedSharedRoot)
                bytesNeeded += item.SizeBytes;
        }

        if (bytesNeeded <= 0)
            return;

        var destDrive = new DriveInfo(destDriveRoot);
        const long safetyBufferBytes = 64L * 1024 * 1024; // 64 MB margin
        if (destDrive.AvailableFreeSpace < bytesNeeded + safetyBufferBytes)
        {
            throw new IOException(
                $"Insufficient free space on {destDriveRoot}: need ~{CacheItemModel.FormatBytes(bytesNeeded + safetyBufferBytes)}, " +
                $"available {CacheItemModel.FormatBytes(destDrive.AvailableFreeSpace)}.");
        }
    }

    private MigrationItemOutcome MigrateSingleItem(CacheItemModel item, string normalizedRoot, Action<string> log)
    {
        string sysPath = Path.GetFullPath(item.DefaultSystemPath).TrimEnd('\\');
        string desiredTarget = Path.Combine(normalizedRoot, item.TargetSubfolderName);

        var excludedSet = item.ExcludedSiblingFoldersWhenSharedRoot.Length > 0
            ? new HashSet<string>(item.ExcludedSiblingFoldersWhenSharedRoot, StringComparer.OrdinalIgnoreCase)
            : null;

        // Case 1: Already a reparse point at sysPath
        if (JunctionHelper.IsReparsePoint(sysPath))
        {
            string? currentTarget = JunctionHelper.GetJunctionTarget(sysPath);
            bool targetWasMissing = string.IsNullOrWhiteSpace(currentTarget) || !Directory.Exists(currentTarget);

            // 1a: Already linked to the exact desired subfolder
            if (JunctionHelper.PathsEqual(currentTarget, desiredTarget))
            {
                Directory.CreateDirectory(desiredTarget);
                EnsureExpectedSubfolders(desiredTarget, item.ExpectedChildFolders);
                ApplyLowIntegrityIfNeeded(item, desiredTarget, log);
                ApplyEnvVarsIfNeeded(item, desiredTarget, log);

                var verify = VerifyItem(item, normalizedRoot, log);
                if (!verify.IsHealthy)
                    throw new IOException($"Post-check verification failed for already-linked junction: {string.Join("; ", verify.Errors)}");

                MigrationActionKind kind = targetWasMissing
                    ? MigrationActionKind.RepairedBrokenLink
                    : MigrationActionKind.AlreadyMoved;

                log(targetWasMissing
                    ? $"Repaired missing target directory for {sysPath} -> {desiredTarget}. Verified OK."
                    : $"Already moved to {desiredTarget}. Verified OK (junction + live I/O redirect).");

                return new MigrationItemOutcome
                {
                    ItemId = item.Id,
                    DisplayName = item.DisplayName,
                    Action = kind,
                    TargetPath = desiredTarget,
                    Verification = verify
                };
            }

            // 1b: Linked to a different path, shared legacy root, or broken target
            Directory.CreateDirectory(desiredTarget);
            var copyStats = new CopyStats();

            if (!targetWasMissing && !string.IsNullOrWhiteSpace(currentTarget))
            {
                bool isSharedRoot = JunctionHelper.PathsEqual(currentTarget, normalizedRoot);
                var activeExclude = isSharedRoot ? excludedSet : null;

                log($"Copying existing cache from {currentTarget} -> {desiredTarget}...");
                CopyDirectoryWithStats(currentTarget, desiredTarget, activeExclude, copyStats);

                if (copyStats.Failures > 0)
                {
                    LiveHandleUnlocker.UnlockDirectory(currentTarget, log, activeExclude);
                    copyStats.Failures = 0;
                    CopyDirectoryWithStats(currentTarget, desiredTarget, activeExclude, copyStats);
                }

                if (copyStats.Failures > 0)
                    throw new IOException($"{copyStats.Failures} file(s) in {currentTarget} could not be copied because a process still holds a lock.");

                VerifySourcePresentAtDestination(currentTarget, desiredTarget, activeExclude, resolveChildJunctions: false);
                log($"Verified copied files ({copyStats.FilesCopied} copied, {copyStats.FilesSkippedIdentical} already identical, {copyStats.FilesPreservedNewerAtTarget} newer kept at destination).");

                RepointJunctionWithRollback(sysPath, currentTarget, desiredTarget, log);

                EnsureExpectedSubfolders(desiredTarget, item.ExpectedChildFolders);
                ApplyLowIntegrityIfNeeded(item, desiredTarget, log);
                ApplyEnvVarsIfNeeded(item, desiredTarget, log);

                var verify = VerifyItem(item, normalizedRoot, log);
                if (!verify.IsHealthy)
                {
                    // Roll back junction to previous target
                    TryRestoreOldJunction(sysPath, currentTarget, log);
                    throw new IOException($"Post-repoint verification failed: {string.Join("; ", verify.Errors)}");
                }

                // Only clean up old source after new link is verified, and never clean a drive root
                if (!IsBareDriveRoot(currentTarget))
                    CleanupMigratedSource(currentTarget, activeExclude, log);

                return new MigrationItemOutcome
                {
                    ItemId = item.Id,
                    DisplayName = item.DisplayName,
                    Action = MigrationActionKind.Repointed,
                    FilesCopied = copyStats.FilesCopied,
                    FilesSkippedIdentical = copyStats.FilesSkippedIdentical,
                    FilesPreservedNewerAtTarget = copyStats.FilesPreservedNewerAtTarget,
                    BytesCopied = copyStats.BytesCopied,
                    TargetPath = desiredTarget,
                    Verification = verify
                };
            }
            else
            {
                // Broken link pointing to missing non-desired target -> repair directly to desiredTarget
                JunctionHelper.RemoveJunctionOnly(sysPath);
                JunctionHelper.CreateJunction(sysPath, desiredTarget);
                EnsureExpectedSubfolders(desiredTarget, item.ExpectedChildFolders);
                ApplyLowIntegrityIfNeeded(item, desiredTarget, log);
                ApplyEnvVarsIfNeeded(item, desiredTarget, log);

                var verify = VerifyItem(item, normalizedRoot, log);
                if (!verify.IsHealthy)
                    throw new IOException($"Post-repair verification failed: {string.Join("; ", verify.Errors)}");

                log($"Repaired broken junction: {sysPath} -> {desiredTarget}. Verified OK.");
                return new MigrationItemOutcome
                {
                    ItemId = item.Id,
                    DisplayName = item.DisplayName,
                    Action = MigrationActionKind.RepairedBrokenLink,
                    TargetPath = desiredTarget,
                    Verification = verify
                };
            }
        }

        // Case 2: Path does not exist yet on C:
        if (!JunctionHelper.DirectoryExistsRaw(sysPath))
        {
            Directory.CreateDirectory(desiredTarget);
            EnsureExpectedSubfolders(desiredTarget, item.ExpectedChildFolders);
            ApplyLowIntegrityIfNeeded(item, desiredTarget, log);
            JunctionHelper.CreateJunction(sysPath, desiredTarget);
            ApplyEnvVarsIfNeeded(item, desiredTarget, log);

            var verify = VerifyItem(item, normalizedRoot, log);
            if (!verify.IsHealthy)
                throw new IOException($"Post-link verification failed: {string.Join("; ", verify.Errors)}");

            log($"Created & verified junction: {sysPath} -> {desiredTarget}");
            return new MigrationItemOutcome
            {
                ItemId = item.Id,
                DisplayName = item.DisplayName,
                Action = MigrationActionKind.CreatedLink,
                TargetPath = desiredTarget,
                Verification = verify
            };
        }

        // Case 3: Real directory on C: (possibly containing child junctions like LocalLow\NVIDIA\DXCache)
        Directory.CreateDirectory(desiredTarget);
        var childJunctionTargets = GetChildJunctionTargets(sysPath);
        var stats = new CopyStats();

        log($"Copying cache files from {sysPath} -> {desiredTarget}...");
        CopyDirectoryResolvingChildJunctionsWithStats(sysPath, desiredTarget, stats);

        if (stats.Failures > 0)
        {
            LiveHandleUnlocker.UnlockDirectory(sysPath, log);
            foreach (string childTarget in childJunctionTargets)
            {
                if (!JunctionHelper.PathsEqual(childTarget, desiredTarget))
                    LiveHandleUnlocker.UnlockDirectory(childTarget, log);
            }

            stats.Failures = 0;
            CopyDirectoryResolvingChildJunctionsWithStats(sysPath, desiredTarget, stats);
        }

        if (stats.Failures > 0)
            throw new IOException($"{stats.Failures} file(s) in {sysPath} are still locked and could not be copied.");

        // Verify every single file from source is intact at destination BEFORE touching sysPath
        VerifySourcePresentAtDestination(sysPath, desiredTarget, null, resolveChildJunctions: true);
        log($"Pre-swap file verification passed ({stats.FilesCopied} copied, {stats.FilesSkippedIdentical} identical, {stats.FilesPreservedNewerAtTarget} newer kept at destination).");

        // Atomic swap: move sysPath -> backupPath on the same NTFS volume, then link & verify, with rollback on any error
        string backupPath = $"{sysPath}.nvcm_backup_{Guid.NewGuid():N}"[..Math.Min(sysPath.Length + 21, 240)];
        MoveDirectoryAsideWithUnlockRetry(sysPath, backupPath, log);

        CacheVerificationResult postVerify;
        try
        {
            JunctionHelper.CreateJunction(sysPath, desiredTarget);
            EnsureExpectedSubfolders(desiredTarget, item.ExpectedChildFolders);
            ApplyLowIntegrityIfNeeded(item, desiredTarget, log);

            postVerify = VerifyItem(item, normalizedRoot, log);
            if (!postVerify.IsHealthy)
                throw new IOException($"Post-swap verification failed: {string.Join("; ", postVerify.Errors)}");
        }
        catch
        {
            // Roll back completely so the user never loses their original folder
            try
            {
                if (JunctionHelper.IsReparsePoint(sysPath))
                    JunctionHelper.RemoveJunctionOnly(sysPath);
                if (!JunctionHelper.DirectoryExistsRaw(sysPath) && Directory.Exists(backupPath))
                {
                    Directory.Move(backupPath, sysPath);
                    log($"Rolled back original folder to {sysPath}.");
                }
            }
            catch (Exception rbEx)
            {
                log($"CRITICAL: Rollback of {backupPath} -> {sysPath} failed: {rbEx.Message}");
            }
            throw;
        }

        ApplyEnvVarsIfNeeded(item, desiredTarget, log);
        log($"Moved & verified: {sysPath} -> {desiredTarget}");

        // Clean up backup folder now that junction is live and verified
        try
        {
            JunctionHelper.SafeDeleteRealDirectory(backupPath);
        }
        catch (Exception cleanEx)
        {
            // Try unlocking backup folder once, then log non-fatal note
            try
            {
                LiveHandleUnlocker.UnlockDirectory(backupPath, log);
                JunctionHelper.SafeDeleteRealDirectory(backupPath);
            }
            catch
            {
                log($"Note: Junction is live & verified, but temporary backup {backupPath} could not be removed yet ({cleanEx.Message}).");
            }
        }

        foreach (string childTarget in childJunctionTargets)
        {
            if (!JunctionHelper.PathsEqual(childTarget, desiredTarget) && Directory.Exists(childTarget) && !IsBareDriveRoot(childTarget))
            {
                try
                {
                    JunctionHelper.SafeDeleteRealDirectory(childTarget);
                    log($"Cleaned old subfolder target: {childTarget}");
                }
                catch
                {
                    // Non-fatal if old folder cannot be removed immediately
                }
            }
        }

        return new MigrationItemOutcome
        {
            ItemId = item.Id,
            DisplayName = item.DisplayName,
            Action = MigrationActionKind.Moved,
            FilesCopied = stats.FilesCopied,
            FilesSkippedIdentical = stats.FilesSkippedIdentical,
            FilesPreservedNewerAtTarget = stats.FilesPreservedNewerAtTarget,
            BytesCopied = stats.BytesCopied,
            TargetPath = desiredTarget,
            Verification = postVerify
        };
    }

    private MigrationItemOutcome RestoreSingleItem(CacheItemModel item, Action<string> log)
    {
        string sysPath = Path.GetFullPath(item.DefaultSystemPath).TrimEnd('\\');
        if (!JunctionHelper.IsReparsePoint(sysPath))
        {
            log($"{sysPath} is already a normal local folder.");
            if (item.SetsOpenGlEnvVar && _options.ManageEnvironmentVariables)
                JunctionHelper.SetUserEnvironmentVariableAndBroadcast(OpenGlCacheEnvVar, null);

            return new MigrationItemOutcome
            {
                ItemId = item.Id,
                DisplayName = item.DisplayName,
                Action = MigrationActionKind.AlreadyLocal,
                TargetPath = sysPath
            };
        }

        string? currentTarget = JunctionHelper.GetJunctionTarget(sysPath);
        string stagingPath = $"{sysPath}.nvcm_restore_{Guid.NewGuid():N}"[..Math.Min(sysPath.Length + 22, 240)];
        if (JunctionHelper.DirectoryExistsRaw(stagingPath))
            JunctionHelper.SafeDeleteRealDirectory(stagingPath);

        Directory.CreateDirectory(stagingPath);

        var excludedSet = item.ExcludedSiblingFoldersWhenSharedRoot.Length > 0
            ? new HashSet<string>(item.ExcludedSiblingFoldersWhenSharedRoot, StringComparer.OrdinalIgnoreCase)
            : null;

        var stats = new CopyStats();
        bool sourceExisted = !string.IsNullOrWhiteSpace(currentTarget) && Directory.Exists(currentTarget);

        try
        {
            if (sourceExisted)
            {
                // Verify enough free space on the restore drive
                string? restoreDriveRoot = Path.GetPathRoot(sysPath);
                if (!string.IsNullOrWhiteSpace(restoreDriveRoot))
                {
                    long bytesNeeded = ComputeDirectorySize(currentTarget!, excludedSet);
                    var restoreDrive = new DriveInfo(restoreDriveRoot);
                    const long margin = 64L * 1024 * 1024;
                    if (restoreDrive.AvailableFreeSpace < bytesNeeded + margin)
                    {
                        throw new IOException(
                            $"Insufficient free space on {restoreDriveRoot} to restore: need ~{CacheItemModel.FormatBytes(bytesNeeded + margin)}, " +
                            $"available {CacheItemModel.FormatBytes(restoreDrive.AvailableFreeSpace)}.");
                    }
                }

                log($"Copying cache back from {currentTarget} -> {sysPath}...");
                CopyDirectoryWithStats(currentTarget!, stagingPath, excludedSet, stats);

                if (stats.Failures > 0)
                {
                    LiveHandleUnlocker.UnlockDirectory(currentTarget!, log, excludedSet);
                    stats.Failures = 0;
                    CopyDirectoryWithStats(currentTarget!, stagingPath, excludedSet, stats);
                }

                if (stats.Failures > 0)
                    throw new IOException($"{stats.Failures} file(s) in {currentTarget} could not be copied back.");

                VerifySourcePresentAtDestination(currentTarget!, stagingPath, excludedSet, resolveChildJunctions: false);
            }

            // Atomic swap back with rollback if Directory.Move fails
            JunctionHelper.RemoveJunctionOnly(sysPath);
            try
            {
                Directory.Move(stagingPath, sysPath);
            }
            catch
            {
                if (!JunctionHelper.DirectoryExistsRaw(sysPath) && !string.IsNullOrWhiteSpace(currentTarget))
                {
                    try
                    {
                        JunctionHelper.CreateJunction(sysPath, currentTarget);
                        log($"Rolled back junction {sysPath} -> {currentTarget}.");
                    }
                    catch { }
                }
                throw;
            }
        }
        catch
        {
            try
            {
                if (Directory.Exists(stagingPath))
                    JunctionHelper.SafeDeleteRealDirectory(stagingPath);
            }
            catch { }
            throw;
        }

        EnsureExpectedSubfolders(sysPath, item.ExpectedChildFolders);
        ApplyLowIntegrityIfNeeded(item, sysPath, log);

        if (JunctionHelper.IsReparsePoint(sysPath) || !Directory.Exists(sysPath))
            throw new IOException($"Restore verification failed: {sysPath} is not a local directory.");

        if (item.SetsOpenGlEnvVar && _options.ManageEnvironmentVariables)
            JunctionHelper.SetUserEnvironmentVariableAndBroadcast(OpenGlCacheEnvVar, null);

        if (sourceExisted && !IsBareDriveRoot(currentTarget!))
            CleanupMigratedSource(currentTarget!, excludedSet, log);

        log($"Restored & verified {sysPath} as a local folder ({stats.FilesCopied} file(s) restored).");
        return new MigrationItemOutcome
        {
            ItemId = item.Id,
            DisplayName = item.DisplayName,
            Action = MigrationActionKind.Restored,
            FilesCopied = stats.FilesCopied,
            BytesCopied = stats.BytesCopied,
            TargetPath = sysPath
        };
    }

    private static void RepointJunctionWithRollback(string sysPath, string previousTarget, string newTarget, Action<string> log)
    {
        JunctionHelper.RemoveJunctionOnly(sysPath);
        try
        {
            JunctionHelper.CreateJunction(sysPath, newTarget);
            log($"Updated junction: {sysPath} -> {newTarget}");
        }
        catch
        {
            TryRestoreOldJunction(sysPath, previousTarget, log);
            throw;
        }
    }

    private static void TryRestoreOldJunction(string sysPath, string previousTarget, Action<string> log)
    {
        try
        {
            if (JunctionHelper.IsReparsePoint(sysPath))
                JunctionHelper.RemoveJunctionOnly(sysPath);
            if (!JunctionHelper.DirectoryExistsRaw(sysPath))
            {
                JunctionHelper.CreateJunction(sysPath, previousTarget);
                log($"Rolled back junction to previous target: {sysPath} -> {previousTarget}");
            }
        }
        catch (Exception ex)
        {
            log($"CRITICAL: Could not roll back junction {sysPath} -> {previousTarget}: {ex.Message}");
        }
    }

    private static void MoveDirectoryAsideWithUnlockRetry(string sysPath, string backupPath, Action<string> log)
    {
        try
        {
            Directory.Move(sysPath, backupPath);
            return;
        }
        catch (Exception firstEx) when (firstEx is IOException or UnauthorizedAccessException)
        {
            log($"Source folder busy during atomic swap ({firstEx.Message}). Releasing directory/file handles and retrying...");
            LiveHandleUnlocker.UnlockDirectory(sysPath, log);
            Thread.Sleep(150);
            Directory.Move(sysPath, backupPath);
        }
    }

    private void CheckTargetOverlap(CacheItemModel item, string desiredTarget)
    {
        if (!Directory.Exists(desiredTarget))
            return;

        long existingBytes = ComputeDirectorySize(desiredTarget, null);
        if (existingBytes > 0)
        {
            item.HasTargetOverlap = true;
            item.VerificationSummary = $"Destination already has {CacheItemModel.FormatBytes(existingBytes)} (safe merge on move)";
        }
    }

    private static void EnsureExpectedSubfolders(string baseDir, string[] childNames)
    {
        Directory.CreateDirectory(baseDir);
        foreach (string child in childNames)
            Directory.CreateDirectory(Path.Combine(baseDir, child));
    }

    private void ApplyLowIntegrityIfNeeded(CacheItemModel item, string targetDir, Action<string> log)
    {
        if (!item.RequiresLowIntegrity || !_options.ManageIntegrityLevels)
            return;

        JunctionHelper.EnsureLowIntegrityLevel(targetDir, log);
    }

    private void ApplyEnvVarsIfNeeded(CacheItemModel item, string desiredTarget, Action<string> log)
    {
        if (!item.SetsOpenGlEnvVar || !_options.ManageEnvironmentVariables)
            return;

        string glPath = Path.Combine(desiredTarget, "GLCache");
        Directory.CreateDirectory(glPath);
        string? current = JunctionHelper.GetUserEnvironmentVariable(OpenGlCacheEnvVar);
        if (!JunctionHelper.PathsEqual(current, glPath))
        {
            JunctionHelper.SetUserEnvironmentVariableAndBroadcast(OpenGlCacheEnvVar, glPath);
            log($"Updated {OpenGlCacheEnvVar} = {glPath}");
        }
    }

    private static void CleanupMigratedSource(string sourceDir, HashSet<string>? excludedTopSubdirs, Action<string> log)
    {
        try
        {
            if (!Directory.Exists(sourceDir) || IsBareDriveRoot(sourceDir))
                return;

            if (excludedTopSubdirs is { Count: > 0 })
            {
                foreach (string subDir in Directory.GetDirectories(sourceDir))
                {
                    string name = Path.GetFileName(subDir);
                    if (excludedTopSubdirs.Contains(name))
                        continue;
                    JunctionHelper.SafeDeleteRealDirectory(subDir);
                }

                foreach (string file in Directory.GetFiles(sourceDir))
                {
                    var attrs = File.GetAttributes(file);
                    if (attrs.HasFlag(FileAttributes.ReadOnly))
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                    File.Delete(file);
                }
            }
            else
            {
                JunctionHelper.SafeDeleteRealDirectory(sourceDir);
            }
        }
        catch (Exception ex)
        {
            log($"Note: Some old source files in {sourceDir} will be cleaned up on next run ({ex.Message}).");
        }
    }

    private sealed class CopyStats
    {
        public int FilesCopied;
        public int FilesSkippedIdentical;
        public int FilesPreservedNewerAtTarget;
        public long BytesCopied;
        public int Failures;
    }

    private static void CopySingleFileSmart(string srcFile, string destFile, CopyStats stats)
    {
        try
        {
            var srcInfo = new FileInfo(srcFile);
            if (File.Exists(destFile))
            {
                var dstInfo = new FileInfo(destFile);
                double diffSec = Math.Abs((srcInfo.LastWriteTimeUtc - dstInfo.LastWriteTimeUtc).TotalSeconds);

                if (srcInfo.Length == dstInfo.Length && diffSec <= 2.0)
                {
                    stats.FilesSkippedIdentical++;
                    return;
                }

                // Preserve strictly newer file already present at destination during a merge
                if (dstInfo.LastWriteTimeUtc > srcInfo.LastWriteTimeUtc.AddSeconds(2.0))
                {
                    stats.FilesPreservedNewerAtTarget++;
                    return;
                }

                if (dstInfo.Attributes.HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(destFile, dstInfo.Attributes & ~FileAttributes.ReadOnly);
            }

            File.Copy(srcFile, destFile, overwrite: true);
            try { File.SetLastWriteTimeUtc(destFile, srcInfo.LastWriteTimeUtc); } catch { }
            stats.FilesCopied++;
            stats.BytesCopied += srcInfo.Length;
        }
        catch
        {
            stats.Failures++;
        }
    }

    private static void CopyDirectoryWithStats(
        string sourceDir,
        string destDir,
        HashSet<string>? excludedTopSubdirs,
        CopyStats stats,
        bool isRoot = true)
    {
        Directory.CreateDirectory(destDir);

        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(destDir, Path.GetFileName(file));
            CopySingleFileSmart(file, destFile, stats);
        }

        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string dirName = Path.GetFileName(subDir);
            if (isRoot && excludedTopSubdirs != null && excludedTopSubdirs.Contains(dirName))
                continue;

            if (JunctionHelper.IsReparsePoint(subDir))
                continue;

            CopyDirectoryWithStats(subDir, Path.Combine(destDir, dirName), null, stats, isRoot: false);
        }
    }

    private static void CopyDirectoryResolvingChildJunctionsWithStats(
        string sourceDir,
        string destDir,
        CopyStats stats)
    {
        Directory.CreateDirectory(destDir);

        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(destDir, Path.GetFileName(file));
            CopySingleFileSmart(file, destFile, stats);
        }

        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string dirName = Path.GetFileName(subDir);
            string nextDest = Path.Combine(destDir, dirName);

            if (JunctionHelper.IsReparsePoint(subDir))
            {
                string? target = JunctionHelper.GetJunctionTarget(subDir);
                if (!string.IsNullOrWhiteSpace(target) && Directory.Exists(target) && !JunctionHelper.PathsEqual(target, nextDest))
                {
                    CopyDirectoryWithStats(target, nextDest, null, stats, isRoot: false);
                }
            }
            else
            {
                CopyDirectoryResolvingChildJunctionsWithStats(subDir, nextDest, stats);
            }
        }
    }

    /// <summary>
    /// Walks sourceDir and verifies every source file exists at destDir with either matching length
    /// or a strictly newer timestamp at destDir (safe merge). Throws IOException if any file is missing or incomplete.
    /// </summary>
    private static void VerifySourcePresentAtDestination(
        string sourceDir,
        string destDir,
        HashSet<string>? excludedTopSubdirs,
        bool resolveChildJunctions,
        bool isRoot = true)
    {
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(destDir, Path.GetFileName(file));
            if (!File.Exists(destFile))
                throw new IOException($"Copy verification failed: missing destination file '{destFile}'.");

            var srcInfo = new FileInfo(file);
            var dstInfo = new FileInfo(destFile);
            bool sizeMatches = srcInfo.Length == dstInfo.Length;
            bool destIsNewer = dstInfo.LastWriteTimeUtc > srcInfo.LastWriteTimeUtc.AddSeconds(2.0);
            if (!sizeMatches && !destIsNewer)
            {
                throw new IOException(
                    $"Copy verification failed: size mismatch for '{destFile}' (source {srcInfo.Length} B vs dest {dstInfo.Length} B).");
            }
        }

        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string dirName = Path.GetFileName(subDir);
            if (isRoot && excludedTopSubdirs != null && excludedTopSubdirs.Contains(dirName))
                continue;

            string nextDest = Path.Combine(destDir, dirName);
            if (JunctionHelper.IsReparsePoint(subDir))
            {
                if (!resolveChildJunctions)
                    continue;

                string? target = JunctionHelper.GetJunctionTarget(subDir);
                if (!string.IsNullOrWhiteSpace(target) && Directory.Exists(target) && !JunctionHelper.PathsEqual(target, nextDest))
                    VerifySourcePresentAtDestination(target, nextDest, null, resolveChildJunctions: false, isRoot: false);
            }
            else
            {
                VerifySourcePresentAtDestination(subDir, nextDest, null, resolveChildJunctions, isRoot: false);
            }
        }
    }

    private static bool IsBareDriveRoot(string path)
    {
        try
        {
            string full = Path.GetFullPath(path).TrimEnd('\\');
            string? root = Path.GetPathRoot(full);
            return !string.IsNullOrWhiteSpace(root) && JunctionHelper.PathsEqual(full, root);
        }
        catch
        {
            return false;
        }
    }

    private static string SafeNormalizeRoot(string targetRoot)
    {
        try
        {
            return Path.GetFullPath(string.IsNullOrWhiteSpace(targetRoot) ? @"D:\NVIDIA_Cache" : targetRoot).TrimEnd('\\');
        }
        catch
        {
            return @"D:\NVIDIA_Cache";
        }
    }

    private static string? FindFirstChildJunctionTarget(string dirPath)
    {
        try
        {
            foreach (string sub in Directory.GetDirectories(dirPath))
            {
                string? target = JunctionHelper.GetJunctionTarget(sub);
                if (!string.IsNullOrWhiteSpace(target))
                    return target;
            }
        }
        catch
        {
            // Ignore
        }
        return null;
    }

    private static List<string> GetChildJunctionTargets(string dirPath)
    {
        var list = new List<string>();
        try
        {
            foreach (string sub in Directory.GetDirectories(dirPath))
            {
                string? target = JunctionHelper.GetJunctionTarget(sub);
                if (!string.IsNullOrWhiteSpace(target))
                    list.Add(target);
            }
        }
        catch
        {
            // Ignore
        }
        return list;
    }

    private static long ComputeDirectorySize(string dirPath, HashSet<string>? excludedTopSubdirs)
    {
        long total = 0;
        var stack = new Stack<(string Path, bool IsRoot)>();
        stack.Push((dirPath, true));

        while (stack.Count > 0)
        {
            var (cur, isRoot) = stack.Pop();
            try
            {
                var di = new DirectoryInfo(cur);
                foreach (var fi in di.EnumerateFiles())
                    total += fi.Length;

                foreach (var sub in di.EnumerateDirectories())
                {
                    if (isRoot && excludedTopSubdirs != null && excludedTopSubdirs.Contains(sub.Name))
                        continue;
                    if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        continue;
                    stack.Push((sub.FullName, false));
                }
            }
            catch
            {
                // Ignore inaccessible subfolders
            }
        }

        return total;
    }

    private static long ComputeDirectorySizeIncludingChildJunctions(string dirPath)
    {
        long total = 0;
        try
        {
            var di = new DirectoryInfo(dirPath);
            foreach (var fi in di.EnumerateFiles())
                total += fi.Length;

            foreach (var sub in di.EnumerateDirectories())
            {
                if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    string? target = JunctionHelper.GetJunctionTarget(sub.FullName);
                    if (!string.IsNullOrWhiteSpace(target) && Directory.Exists(target))
                        total += ComputeDirectorySize(target, null);
                }
                else
                {
                    total += ComputeDirectorySize(sub.FullName, null);
                }
            }
        }
        catch
        {
            // Ignore
        }
        return total;
    }
}
