using System.Diagnostics;
using System.IO;
using NvidiaCacheMover.Models;
using NvidiaCacheMover.Services;
using Xunit;

namespace NvidiaCacheMover.Tests;

public sealed class CacheMigrationTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly string _fakeSourceRoot;
    private readonly string _fakeTargetRootA;
    private readonly string _fakeTargetRootB;
    private readonly CacheMigrationService _service;

    public CacheMigrationTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), $"nvcm_test_{Guid.NewGuid():N}");
        _fakeSourceRoot = Path.Combine(_sandboxRoot, "FakeC");
        _fakeTargetRootA = Path.Combine(_sandboxRoot, "TargetA_Cache");
        _fakeTargetRootB = Path.Combine(_sandboxRoot, "TargetB_Cache");

        Directory.CreateDirectory(_fakeSourceRoot);
        Directory.CreateDirectory(_fakeTargetRootA);
        Directory.CreateDirectory(_fakeTargetRootB);

        // Disable real user env-var mutation so tests are 100% isolated from the live OS
        _service = new CacheMigrationService(new CacheMigrationOptions
        {
            ManageEnvironmentVariables = false,
            ManageIntegrityLevels = true
        });
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_sandboxRoot))
                JunctionHelper.SafeDeleteRealDirectory(_sandboxRoot);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private CacheItemModel CreateSandboxItem(
        string id,
        string relativeSource,
        string targetSubfolder,
        string[]? expectedChildren = null,
        string[]? excludedSiblings = null,
        bool requiresLowIntegrity = false)
    {
        return new CacheItemModel
        {
            Id = id,
            DisplayName = $"Test {id}",
            Description = "Sandbox test module",
            DefaultSystemPath = Path.Combine(_fakeSourceRoot, relativeSource),
            TargetSubfolderName = targetSubfolder,
            IconData = "",
            ExpectedChildFolders = expectedChildren ?? [],
            ExcludedSiblingFoldersWhenSharedRoot = excludedSiblings ?? [],
            RequiresLowIntegrity = requiresLowIntegrity
        };
    }

    [Fact]
    public async Task Move_LocalFolder_CopiesFiles_CreatesVerifiedJunction_AndCleansBackup()
    {
        var item = CreateSandboxItem("local_nvidia", @"Local\NVIDIA", "Local_NVIDIA", ["DXCache", "GLCache"]);
        Directory.CreateDirectory(Path.Combine(item.DefaultSystemPath, "DXCache"));
        Directory.CreateDirectory(Path.Combine(item.DefaultSystemPath, "GLCache"));
        await File.WriteAllTextAsync(Path.Combine(item.DefaultSystemPath, "DXCache", "shader1.nvbin"), "shader-data-1");
        await File.WriteAllTextAsync(Path.Combine(item.DefaultSystemPath, "GLCache", "header.nvph"), "gl-header");

        var logs = new List<string>();
        var batch = await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootA, logs.Add, new Progress<double>());

        Assert.True(batch.AllSucceeded);
        var outcome = Assert.Single(batch.Outcomes);
        Assert.Equal(MigrationActionKind.Moved, outcome.Action);
        Assert.Equal(2, outcome.FilesCopied);
        Assert.NotNull(outcome.Verification);
        Assert.True(outcome.Verification!.IsHealthy);
        Assert.True(outcome.Verification.IoRedirectVerified);

        string desiredTarget = Path.Combine(_fakeTargetRootA, "Local_NVIDIA");
        Assert.Equal(CacheLinkState.LinkedToTarget, item.State);
        Assert.True(JunctionHelper.IsReparsePoint(item.DefaultSystemPath));
        Assert.True(JunctionHelper.PathsEqual(JunctionHelper.GetJunctionTarget(item.DefaultSystemPath), desiredTarget));
        Assert.Equal("shader-data-1", await File.ReadAllTextAsync(Path.Combine(desiredTarget, "DXCache", "shader1.nvbin")));
        Assert.Equal("gl-header", await File.ReadAllTextAsync(Path.Combine(item.DefaultSystemPath, "GLCache", "header.nvph")));

        // Verify no leftover backup folders exist next to DefaultSystemPath
        string parentDir = Path.GetDirectoryName(item.DefaultSystemPath)!;
        Assert.DoesNotContain(Directory.GetDirectories(parentDir), d => d.Contains(".nvcm_backup_", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Move_WhenAlreadyMoved_DetectsAlreadyMoved_CopiesZeroFiles_AndVerifiesHealthy()
    {
        var item = CreateSandboxItem("d3dscache", @"Local\D3DSCache", "D3DSCache");
        Directory.CreateDirectory(item.DefaultSystemPath);
        await File.WriteAllTextAsync(Path.Combine(item.DefaultSystemPath, "pipe.bin"), "pipeline-state");

        var first = await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootA, _ => { }, new Progress<double>());
        Assert.Equal(MigrationActionKind.Moved, first.Outcomes[0].Action);

        // Run a second time against the same destination
        var second = await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootA, _ => { }, new Progress<double>());
        Assert.True(second.AllSucceeded);
        Assert.Equal(0, second.ChangedCount);
        Assert.Equal(1, second.AlreadyDoneCount);

        var secondOutcome = Assert.Single(second.Outcomes);
        Assert.Equal(MigrationActionKind.AlreadyMoved, secondOutcome.Action);
        Assert.Equal(0, secondOutcome.FilesCopied);
        Assert.NotNull(secondOutcome.Verification);
        Assert.True(secondOutcome.Verification!.IsHealthy);
        Assert.True(secondOutcome.Verification.IoRedirectVerified);
    }

    [Fact]
    public async Task Move_RepointFromTargetAToTargetB_TransfersFiles_UpdatesJunction_AndCleansOldTarget()
    {
        var item = CreateSandboxItem("computecache", @"Roaming\NVIDIA\ComputeCache", "ComputeCache");
        Directory.CreateDirectory(item.DefaultSystemPath);
        await File.WriteAllTextAsync(Path.Combine(item.DefaultSystemPath, "kernel.ptx"), "cuda-kernel");

        await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootA, _ => { }, new Progress<double>());
        string targetA = Path.Combine(_fakeTargetRootA, "ComputeCache");
        Assert.True(Directory.Exists(targetA));

        // Refresh against Target B should show LinkedElsewhere (NOT LinkedToTarget!)
        _service.RefreshSingleItem(item, _fakeTargetRootB);
        Assert.Equal(CacheLinkState.LinkedElsewhere, item.State);
        Assert.Equal("OTHER LINK", item.BadgeLabel);

        // Now move to Target B
        var repointBatch = await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootB, _ => { }, new Progress<double>());
        Assert.True(repointBatch.AllSucceeded);
        Assert.Equal(MigrationActionKind.Repointed, repointBatch.Outcomes[0].Action);
        Assert.Equal(1, repointBatch.Outcomes[0].FilesCopied);

        string targetB = Path.Combine(_fakeTargetRootB, "ComputeCache");
        Assert.Equal(CacheLinkState.LinkedToTarget, item.State);
        Assert.True(JunctionHelper.PathsEqual(JunctionHelper.GetJunctionTarget(item.DefaultSystemPath), targetB));
        Assert.Equal("cuda-kernel", await File.ReadAllTextAsync(Path.Combine(targetB, "kernel.ptx")));
        Assert.False(Directory.Exists(targetA));
    }

    [Fact]
    public async Task Move_SharedLegacyRoot_IsolatesIntoSubfolder_AndPreservesExcludedSiblings()
    {
        var item = CreateSandboxItem(
            "local_nvidia",
            @"Local\NVIDIA",
            "Local_NVIDIA",
            expectedChildren: ["DXCache", "GLCache"],
            excludedSiblings: ["Local_NVIDIA", "D3DSCache", "ComputeCache", "ota-artifacts"]);

        // Simulate legacy layout: C:\...\Local\NVIDIA -> TargetA_Cache directly, with sibling folders inside TargetA_Cache
        Directory.CreateDirectory(Path.Combine(_fakeTargetRootA, "DXCache"));
        Directory.CreateDirectory(Path.Combine(_fakeTargetRootA, "D3DSCache"));
        Directory.CreateDirectory(Path.Combine(_fakeTargetRootA, "ComputeCache"));
        await File.WriteAllTextAsync(Path.Combine(_fakeTargetRootA, "DXCache", "dx.bin"), "dx-content");
        await File.WriteAllTextAsync(Path.Combine(_fakeTargetRootA, "D3DSCache", "sibling.bin"), "must-stay-in-d3ds");
        await File.WriteAllTextAsync(Path.Combine(_fakeTargetRootA, "ComputeCache", "cuda.bin"), "must-stay-in-compute");

        JunctionHelper.CreateJunction(item.DefaultSystemPath, _fakeTargetRootA);

        // Status check must classify as LinkedSharedRoot (distinct from LinkedToTarget)
        _service.RefreshSingleItem(item, _fakeTargetRootA);
        Assert.Equal(CacheLinkState.LinkedSharedRoot, item.State);
        Assert.Equal("SHARED ROOT", item.BadgeLabel);

        // Relocating isolates DXCache into Local_NVIDIA while preserving D3DSCache & ComputeCache untouched
        var batch = await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootA, _ => { }, new Progress<double>());
        Assert.True(batch.AllSucceeded);
        Assert.Equal(MigrationActionKind.Repointed, batch.Outcomes[0].Action);

        string isolatedTarget = Path.Combine(_fakeTargetRootA, "Local_NVIDIA");
        Assert.Equal(CacheLinkState.LinkedToTarget, item.State);
        Assert.True(JunctionHelper.PathsEqual(JunctionHelper.GetJunctionTarget(item.DefaultSystemPath), isolatedTarget));
        Assert.Equal("dx-content", await File.ReadAllTextAsync(Path.Combine(isolatedTarget, "DXCache", "dx.bin")));

        // Sibling folders must NOT have been copied into Local_NVIDIA and MUST still exist in TargetA_Cache
        Assert.False(Directory.Exists(Path.Combine(isolatedTarget, "D3DSCache")));
        Assert.False(Directory.Exists(Path.Combine(isolatedTarget, "ComputeCache")));
        Assert.Equal("must-stay-in-d3ds", await File.ReadAllTextAsync(Path.Combine(_fakeTargetRootA, "D3DSCache", "sibling.bin")));
        Assert.Equal("must-stay-in-compute", await File.ReadAllTextAsync(Path.Combine(_fakeTargetRootA, "ComputeCache", "cuda.bin")));
    }

    [Fact]
    public async Task RefreshAndVerify_DetectsBrokenJunction_AndMoveRepairsIt()
    {
        var item = CreateSandboxItem("ota_artifacts", @"ProgramData\ota-artifacts", "ota-artifacts");
        string desiredTarget = Path.Combine(_fakeTargetRootA, "ota-artifacts");
        Directory.CreateDirectory(desiredTarget);
        JunctionHelper.CreateJunction(item.DefaultSystemPath, desiredTarget);

        // Delete the target behind the junction to simulate a broken/dangling link
        Directory.Delete(desiredTarget, recursive: true);

        _service.RefreshSingleItem(item, _fakeTargetRootA);
        Assert.Equal(CacheLinkState.BrokenLink, item.State);
        Assert.Equal("BROKEN", item.BadgeLabel);

        var verifyBefore = _service.VerifyItem(item, _fakeTargetRootA);
        Assert.False(verifyBefore.IsHealthy);
        Assert.NotEmpty(verifyBefore.Errors);

        // Moving repairs the broken junction automatically
        var batch = await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootA, _ => { }, new Progress<double>());
        Assert.True(batch.AllSucceeded);
        Assert.Equal(MigrationActionKind.RepairedBrokenLink, batch.Outcomes[0].Action);
        Assert.Equal(CacheLinkState.LinkedToTarget, item.State);
        Assert.True(batch.Outcomes[0].Verification!.IsHealthy);
        Assert.True(Directory.Exists(desiredTarget));
    }

    [Fact]
    public async Task Move_TargetOverlap_PreservesNewerFilesAtDestination_AndCopiesUniqueSourceFiles()
    {
        var item = CreateSandboxItem("computecache", @"Roaming\NVIDIA\ComputeCache", "ComputeCache");
        Directory.CreateDirectory(item.DefaultSystemPath);

        string desiredTarget = Path.Combine(_fakeTargetRootA, "ComputeCache");
        Directory.CreateDirectory(desiredTarget);

        // Older file on C:, newer file with same name already on Target
        string srcShared = Path.Combine(item.DefaultSystemPath, "shared.bin");
        string dstShared = Path.Combine(desiredTarget, "shared.bin");
        await File.WriteAllTextAsync(srcShared, "old-content-from-c");
        await File.WriteAllTextAsync(dstShared, "brand-new-content-already-at-target");
        File.SetLastWriteTimeUtc(srcShared, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(dstShared, DateTime.UtcNow);

        // Unique file only on C:
        await File.WriteAllTextAsync(Path.Combine(item.DefaultSystemPath, "only_on_c.bin"), "unique-c");

        _service.RefreshSingleItem(item, _fakeTargetRootA);
        Assert.True(item.HasTargetOverlap);

        var batch = await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootA, _ => { }, new Progress<double>());
        Assert.True(batch.AllSucceeded);
        Assert.Equal(1, batch.Outcomes[0].FilesCopied);
        Assert.Equal(1, batch.Outcomes[0].FilesPreservedNewerAtTarget);

        // Newer target file preserved, unique source file merged in
        Assert.Equal("brand-new-content-already-at-target", await File.ReadAllTextAsync(dstShared));
        Assert.Equal("unique-c", await File.ReadAllTextAsync(Path.Combine(desiredTarget, "only_on_c.bin")));
    }

    [Fact]
    public async Task Move_NotCreatedYet_PreCreatesTargetAndExpectedSubfolders_AndLinks()
    {
        var item = CreateSandboxItem("local_nvidia", @"Local\NVIDIA_New", "Local_NVIDIA", ["DXCache", "GLCache"]);
        Assert.False(Directory.Exists(item.DefaultSystemPath));

        _service.RefreshSingleItem(item, _fakeTargetRootA);
        Assert.Equal(CacheLinkState.NotCreatedYet, item.State);

        var batch = await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootA, _ => { }, new Progress<double>());
        Assert.True(batch.AllSucceeded);
        Assert.Equal(MigrationActionKind.CreatedLink, batch.Outcomes[0].Action);
        Assert.True(batch.Outcomes[0].Verification!.IsHealthy);
        Assert.True(Directory.Exists(Path.Combine(_fakeTargetRootA, "Local_NVIDIA", "DXCache")));
        Assert.True(Directory.Exists(Path.Combine(_fakeTargetRootA, "Local_NVIDIA", "GLCache")));
    }

    [Fact]
    public async Task Move_WithChildJunction_MergesChildTargetAndUpgradesToParentJunction()
    {
        var item = CreateSandboxItem("locallow_nvidia", @"LocalLow\NVIDIA", "LocalLow_NVIDIA", ["DXCache"], requiresLowIntegrity: true);
        Directory.CreateDirectory(item.DefaultSystemPath);

        // Simulate legacy child junction: LocalLow\NVIDIA\DXCache -> TargetA_Cache\LocalLow_DXCache
        string legacyChildTarget = Path.Combine(_fakeTargetRootA, "LocalLow_DXCache");
        Directory.CreateDirectory(legacyChildTarget);
        await File.WriteAllTextAsync(Path.Combine(legacyChildTarget, "browser_shader.nvbin"), "webview-shader");
        JunctionHelper.CreateJunction(Path.Combine(item.DefaultSystemPath, "DXCache"), legacyChildTarget);

        _service.RefreshSingleItem(item, _fakeTargetRootA);
        Assert.Equal(CacheLinkState.LinkedElsewhere, item.State);

        var batch = await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootA, _ => { }, new Progress<double>());
        Assert.True(batch.AllSucceeded);
        Assert.Equal(MigrationActionKind.Moved, batch.Outcomes[0].Action);

        string desiredTarget = Path.Combine(_fakeTargetRootA, "LocalLow_NVIDIA");
        Assert.True(JunctionHelper.IsReparsePoint(item.DefaultSystemPath));
        Assert.True(JunctionHelper.PathsEqual(JunctionHelper.GetJunctionTarget(item.DefaultSystemPath), desiredTarget));
        Assert.Equal("webview-shader", await File.ReadAllTextAsync(Path.Combine(desiredTarget, "DXCache", "browser_shader.nvbin")));
        Assert.True(JunctionHelper.HasLowIntegrityLevel(desiredTarget));
        Assert.True(batch.Outcomes[0].Verification!.IntegrityLevelVerified);
    }

    [Fact]
    public async Task Restore_LinkedModule_CopiesFilesBack_RemovesJunction_AndSecondRestoreReportsAlreadyLocal()
    {
        var item = CreateSandboxItem("d3dscache", @"Local\D3DSCache", "D3DSCache");
        Directory.CreateDirectory(item.DefaultSystemPath);
        await File.WriteAllTextAsync(Path.Combine(item.DefaultSystemPath, "cache.bin"), "restore-me");

        await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootA, _ => { }, new Progress<double>());
        Assert.True(JunctionHelper.IsReparsePoint(item.DefaultSystemPath));

        var restore1 = await _service.RestoreSelectedToDefaultAsync([item], _fakeTargetRootA, _ => { }, new Progress<double>());
        Assert.True(restore1.AllSucceeded);
        Assert.Equal(MigrationActionKind.Restored, restore1.Outcomes[0].Action);
        Assert.False(JunctionHelper.IsReparsePoint(item.DefaultSystemPath));
        Assert.Equal(CacheLinkState.LocalOnDefaultDrive, item.State);
        Assert.Equal("restore-me", await File.ReadAllTextAsync(Path.Combine(item.DefaultSystemPath, "cache.bin")));
        Assert.False(Directory.Exists(Path.Combine(_fakeTargetRootA, "D3DSCache")));

        // Second restore detects it is already local
        var restore2 = await _service.RestoreSelectedToDefaultAsync([item], _fakeTargetRootA, _ => { }, new Progress<double>());
        Assert.True(restore2.AllSucceeded);
        Assert.Equal(MigrationActionKind.AlreadyLocal, restore2.Outcomes[0].Action);
    }

    [Fact]
    public async Task PlanMigration_DryRun_DoesNotModifyFilesystem_AndAccuratelyClassifiesEachState()
    {
        var localItem = CreateSandboxItem("d3dscache", @"Local\D3DSCache", "D3DSCache");
        Directory.CreateDirectory(localItem.DefaultSystemPath);
        await File.WriteAllTextAsync(Path.Combine(localItem.DefaultSystemPath, "a.bin"), "abc");

        var linkedItem = CreateSandboxItem("computecache", @"Roaming\ComputeCache", "ComputeCache");
        string linkedTarget = Path.Combine(_fakeTargetRootA, "ComputeCache");
        Directory.CreateDirectory(linkedTarget);
        JunctionHelper.CreateJunction(linkedItem.DefaultSystemPath, linkedTarget);

        var standbyItem = CreateSandboxItem("ota_artifacts", @"ProgramData\ota-artifacts", "ota-artifacts");

        var plan = _service.PlanMigration([localItem, linkedItem, standbyItem], _fakeTargetRootA);

        Assert.Equal(3, plan.Count);
        Assert.Equal(MigrationActionKind.Moved, plan[0].PlannedAction);
        Assert.Equal(MigrationActionKind.AlreadyMoved, plan[1].PlannedAction);
        Assert.Equal(MigrationActionKind.CreatedLink, plan[2].PlannedAction);

        // Confirm dry-run did not mutate filesystem
        Assert.False(JunctionHelper.IsReparsePoint(localItem.DefaultSystemPath));
        Assert.False(Directory.Exists(Path.Combine(_fakeTargetRootA, "D3DSCache")));
        Assert.False(Directory.Exists(standbyItem.DefaultSystemPath));
    }

    [Fact]
    public void ValidateTargetRoot_RejectsBareDriveRoot_AndPathInsideSource()
    {
        var item = CreateSandboxItem("local_nvidia", @"Local\NVIDIA", "Local_NVIDIA");
        string driveRoot = Path.GetPathRoot(_sandboxRoot)!;

        Assert.Throws<InvalidOperationException>(() => CacheMigrationService.ValidateTargetRoot(driveRoot, [item]));
        Assert.Throws<InvalidOperationException>(() => CacheMigrationService.ValidateTargetRoot(item.DefaultSystemPath, [item]));
        Assert.Throws<InvalidOperationException>(() => CacheMigrationService.ValidateTargetRoot(Path.Combine(item.DefaultSystemPath, "Sub"), [item]));
    }

    [Fact]
    public async Task LiveHandleUnlocker_ReleasesFileHandleHeldByChildProcess_AndAllowsMove()
    {
        var item = CreateSandboxItem("local_nvidia", @"Local\NVIDIA_Locked", "Local_NVIDIA");
        Directory.CreateDirectory(item.DefaultSystemPath);
        string lockedFile = Path.Combine(item.DefaultSystemPath, "active_shader.nvph");
        await File.WriteAllTextAsync(lockedFile, "locked-shader-header");

        string readySignal = Path.Combine(_sandboxRoot, "locker_ready.txt");
        string psCommand =
            $"$fs = [System.IO.File]::Open('{lockedFile.Replace("'", "''")}', 'Open', 'ReadWrite', 'None'); " +
            $"[System.IO.File]::WriteAllText('{readySignal.Replace("'", "''")}', 'ready'); " +
            $"Start-Sleep -Seconds 30; " +
            $"$fs.Close()";

        using var lockerProc = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -Command \"{psCommand}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });

        Assert.NotNull(lockerProc);

        try
        {
            // Wait up to 8 seconds for child process to acquire the exclusive lock
            var sw = Stopwatch.StartNew();
            while (!File.Exists(readySignal) && sw.Elapsed < TimeSpan.FromSeconds(8))
                await Task.Delay(50);

            Assert.True(File.Exists(readySignal), "Child locker process did not signal ready in time.");
            Assert.True(LiveHandleUnlocker.IsFileLocked(lockedFile), "Expected file to be exclusively locked by child process.");

            var logs = new List<string>();
            var detectedPids = LiveHandleUnlocker.GetLockingProcessIds(item.DefaultSystemPath);
            var batch = await _service.MoveAndLinkSelectedAsync([item], _fakeTargetRootA, logs.Add, new Progress<double>());

            Assert.True(
                batch.AllSucceeded,
                $"Move failed despite LiveHandleUnlocker (lockerPid={lockerProc.Id}, detectedPids=[{string.Join(",", detectedPids)}]): {batch.Outcomes[0].ErrorMessage}\nLogs:\n{string.Join("\n", logs)}");
            Assert.Equal(MigrationActionKind.Moved, batch.Outcomes[0].Action);
            Assert.True(batch.Outcomes[0].Verification!.IsHealthy);
            Assert.Equal("locked-shader-header", await File.ReadAllTextAsync(Path.Combine(_fakeTargetRootA, "Local_NVIDIA", "active_shader.nvph")));
        }
        finally
        {
            try
            {
                if (!lockerProc.HasExited)
                    lockerProc.Kill(entireProcessTree: true);
            }
            catch { }
        }
    }

    [Fact]
    public async Task Move_BatchWithMixedStates_ReportsExactMovedAlreadyMovedAndCreatedCounts()
    {
        var localItem = CreateSandboxItem("d3dscache", @"Local\D3DSCache", "D3DSCache");
        Directory.CreateDirectory(localItem.DefaultSystemPath);
        await File.WriteAllTextAsync(Path.Combine(localItem.DefaultSystemPath, "s.bin"), "data");

        var alreadyLinked = CreateSandboxItem("computecache", @"Roaming\ComputeCache", "ComputeCache");
        string alreadyTarget = Path.Combine(_fakeTargetRootA, "ComputeCache");
        Directory.CreateDirectory(alreadyTarget);
        JunctionHelper.CreateJunction(alreadyLinked.DefaultSystemPath, alreadyTarget);

        var standbyItem = CreateSandboxItem("ota_artifacts", @"ProgramData\ota-artifacts", "ota-artifacts");

        var batch = await _service.MoveAndLinkSelectedAsync(
            [localItem, alreadyLinked, standbyItem],
            _fakeTargetRootA,
            _ => { },
            new Progress<double>());

        Assert.True(batch.AllSucceeded);
        Assert.Equal(3, batch.SucceededCount);
        Assert.Equal(2, batch.ChangedCount);      // localItem (Moved) + standbyItem (CreatedLink)
        Assert.Equal(1, batch.AlreadyDoneCount);  // alreadyLinked (AlreadyMoved)
        Assert.Equal(0, batch.FailedCount);
        Assert.Equal(MigrationActionKind.Moved, batch.Outcomes[0].Action);
        Assert.Equal(MigrationActionKind.AlreadyMoved, batch.Outcomes[1].Action);
        Assert.Equal(MigrationActionKind.CreatedLink, batch.Outcomes[2].Action);

        // Second run over all 3 must report 3/3 AlreadyMoved and 0 Changed
        var rerun = await _service.MoveAndLinkSelectedAsync(
            [localItem, alreadyLinked, standbyItem],
            _fakeTargetRootA,
            _ => { },
            new Progress<double>());

        Assert.True(rerun.AllSucceeded);
        Assert.Equal(0, rerun.ChangedCount);
        Assert.Equal(3, rerun.AlreadyDoneCount);
    }
}
