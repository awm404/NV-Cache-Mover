using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NvidiaCacheMover.Models;

public enum CacheLinkState
{
    NotCreatedYet,
    LocalOnDefaultDrive,
    LinkedToTarget,
    LinkedSharedRoot,
    LinkedElsewhere,
    BrokenLink
}

public enum MigrationActionKind
{
    AlreadyMoved,
    Moved,
    Repointed,
    CreatedLink,
    RepairedBrokenLink,
    Restored,
    AlreadyLocal,
    Failed
}

public sealed class CacheVerificationResult
{
    public required string ItemId { get; init; }
    public required string DisplayName { get; init; }
    public required CacheLinkState State { get; init; }
    public bool IsHealthy { get; init; }
    public bool JunctionExists { get; init; }
    public bool TargetMatchesDesired { get; init; }
    public bool TargetDirectoryExists { get; init; }
    public bool IoRedirectVerified { get; init; }
    public bool EnvVarVerified { get; init; } = true;
    public bool IntegrityLevelVerified { get; init; } = true;
    public string? ActualTarget { get; init; }
    public string? DesiredTarget { get; init; }
    public List<string> Warnings { get; init; } = [];
    public List<string> Errors { get; init; } = [];
}

public sealed class MigrationItemOutcome
{
    public required string ItemId { get; init; }
    public required string DisplayName { get; init; }
    public required MigrationActionKind Action { get; init; }
    public int FilesCopied { get; init; }
    public int FilesSkippedIdentical { get; init; }
    public int FilesPreservedNewerAtTarget { get; init; }
    public long BytesCopied { get; init; }
    public string? TargetPath { get; init; }
    public CacheVerificationResult? Verification { get; init; }
    public string? ErrorMessage { get; init; }

    public bool Succeeded => Action != MigrationActionKind.Failed;
}

public sealed class MigrationBatchResult
{
    public List<MigrationItemOutcome> Outcomes { get; init; } = [];

    public int SucceededCount => Outcomes.Count(o => o.Succeeded);
    public int AlreadyDoneCount => Outcomes.Count(o => o.Action is MigrationActionKind.AlreadyMoved or MigrationActionKind.AlreadyLocal);
    public int ChangedCount => Outcomes.Count(o => o.Action is MigrationActionKind.Moved or MigrationActionKind.Repointed or MigrationActionKind.CreatedLink or MigrationActionKind.RepairedBrokenLink or MigrationActionKind.Restored);
    public int FailedCount => Outcomes.Count(o => o.Action == MigrationActionKind.Failed);
    public bool AllSucceeded => FailedCount == 0;
}

public sealed class MigrationPlanItem
{
    public required string ItemId { get; init; }
    public required string DisplayName { get; init; }
    public required CacheLinkState CurrentState { get; init; }
    public required string CurrentPhysicalPath { get; init; }
    public required string DesiredTargetPath { get; init; }
    public required MigrationActionKind PlannedAction { get; init; }
    public required string Summary { get; init; }
    public bool HasTargetOverlap { get; init; }
}

public sealed class CacheItemModel : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private CacheLinkState _state;
    private string _statusText = "Checking...";
    private string _badgeLabel = "CHECKING";
    private string _currentPhysicalPath = "";
    private string _verificationSummary = "";
    private bool _hasTargetOverlap;
    private long _sizeBytes;
    private string _sizeText = "0 MB";

    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required string Description { get; init; }
    public required string DefaultSystemPath { get; init; }
    public required string TargetSubfolderName { get; init; }
    public required string IconData { get; init; }
    public string[] ExpectedChildFolders { get; init; } = [];
    public string[] ExcludedSiblingFoldersWhenSharedRoot { get; init; } = [];
    public bool SetsOpenGlEnvVar { get; init; }
    public bool RequiresLowIntegrity { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public CacheLinkState State
    {
        get => _state;
        set
        {
            if (_state != value)
            {
                _state = value;
                BadgeLabel = value switch
                {
                    CacheLinkState.LinkedToTarget => "LINKED",
                    CacheLinkState.LinkedSharedRoot => "SHARED ROOT",
                    CacheLinkState.LinkedElsewhere => "OTHER LINK",
                    CacheLinkState.BrokenLink => "BROKEN",
                    CacheLinkState.NotCreatedYet => "STANDBY",
                    _ => "LOCAL C:"
                };
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsLinked));
                OnPropertyChanged(nameof(IsLinkedToCurrentTarget));
                OnPropertyChanged(nameof(IsBrokenLink));
                OnPropertyChanged(nameof(NeedsMigration));
            }
        }
    }

    public bool IsLinked => _state is CacheLinkState.LinkedToTarget
        or CacheLinkState.LinkedSharedRoot
        or CacheLinkState.LinkedElsewhere
        or CacheLinkState.BrokenLink;

    public bool IsLinkedToCurrentTarget => _state == CacheLinkState.LinkedToTarget;
    public bool IsBrokenLink => _state == CacheLinkState.BrokenLink;
    public bool NeedsMigration => _state != CacheLinkState.LinkedToTarget;

    public string BadgeLabel
    {
        get => _badgeLabel;
        private set { if (_badgeLabel != value) { _badgeLabel = value; OnPropertyChanged(); } }
    }

    public string StatusText
    {
        get => _statusText;
        set { if (_statusText != value) { _statusText = value; OnPropertyChanged(); } }
    }

    public string VerificationSummary
    {
        get => _verificationSummary;
        set { if (_verificationSummary != value) { _verificationSummary = value; OnPropertyChanged(); } }
    }

    public bool HasTargetOverlap
    {
        get => _hasTargetOverlap;
        set { if (_hasTargetOverlap != value) { _hasTargetOverlap = value; OnPropertyChanged(); } }
    }

    public string CurrentPhysicalPath
    {
        get => _currentPhysicalPath;
        set { if (_currentPhysicalPath != value) { _currentPhysicalPath = value; OnPropertyChanged(); } }
    }

    public long SizeBytes
    {
        get => _sizeBytes;
        set
        {
            if (_sizeBytes != value)
            {
                _sizeBytes = value;
                SizeText = FormatBytes(value);
                OnPropertyChanged();
            }
        }
    }

    public string SizeText
    {
        get => _sizeText;
        private set { if (_sizeText != value) { _sizeText = value; OnPropertyChanged(); } }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 MB";
        double mb = bytes / (1024.0 * 1024.0);
        if (mb >= 1024.0)
            return $"{mb / 1024.0:F2} GB";
        if (mb >= 1.0)
            return $"{mb:F1} MB";
        return $"{bytes / 1024.0:F0} KB";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class DriveCardModel : INotifyPropertyChanged
{
    private bool _isSelectedDrive;

    public required string DriveRoot { get; init; }
    public required string DriveLetter { get; init; }
    public required string VolumeName { get; init; }
    public required string FreeText { get; init; }
    public required double UsedRatio { get; init; }
    public required bool IsSystemDrive { get; init; }
    public string SuggestedPath => System.IO.Path.Combine(DriveRoot, "NVIDIA_Cache");

    public bool IsSelectedDrive
    {
        get => _isSelectedDrive;
        set { if (_isSelectedDrive != value) { _isSelectedDrive = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
