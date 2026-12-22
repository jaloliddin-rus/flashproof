using FlashProof.Coordination;
using FlashProof.Core;
using FlashProof.Windows;

namespace FlashProof.ViewModels;

/// <summary>Deletes what earlier tests left on a drive (design §5.3): asks first, then shows how far it is and how it ended.</summary>
public sealed class DeleteViewModel : Screen
{
    readonly MainViewModel main;
    readonly ScannedDevice device;
    readonly VolumeInfo volume;
    readonly IReadOnlyList<string> folders;
    readonly string name;
    bool deleting;
    string? outcome;

    public DeleteViewModel(MainViewModel main, ScannedDevice device)
    {
        this.main = main;
        this.device = device;
        var disk = device.Report?.Disk ?? throw new ArgumentException("The drive has no report.", nameof(device));
        volume = Eligibility.TestVolume(disk) ?? throw new ArgumentException("The drive has no test volume.", nameof(device));
        folders = device.DeletableFolders ?? throw new ArgumentException("The drive has nothing to delete.", nameof(device));
        name = DeviceCard.DisplayName(device);
        DeviceLine = Text.DeviceLine(name, disk.Size, volume);
        BackCommand = new Command(main.ShowHome);
        DeleteCommand = new Command(Delete);
        StopCommand = new Command(main.Coordinator.Stop);
        KeepWaitingCommand = new Command(main.Coordinator.KeepWaiting);
    }

    public string DeviceLine { get; }
    public string WhatIsDeleted => Text.WhatIsDeleted(folders);
    public Command BackCommand { get; }
    public Command DeleteCommand { get; }
    public Command StopCommand { get; }
    public Command KeepWaitingCommand { get; }

    /// <summary>For a screen reader: the last thing it says before anything is deleted.</summary>
    public string DeleteName => Text.ButtonFor(Text.DeleteTestFiles, DeviceLine);

    public bool IsAsking => !deleting && outcome is null;

    /// <summary>False for the moment a scan of the drive list still takes.</summary>
    public bool CanDelete => IsAsking && main.Coordinator.State == CoordinatorState.Idle;

    /// <summary>It runs. The way off this screen is hidden meanwhile: Stop and the watchdog's notices are only here.</summary>
    public bool IsDeleting => deleting;

    public double Percent => main.Coordinator.Progress is { Phase: WorkPhase.DeleteFiles, Total: > 0 } p ? 100.0 * p.Done / p.Total : 0;

    public string Progress => main.Coordinator.Progress is { Phase: WorkPhase.DeleteFiles } p ? Text.DeleteProgress(p.Done, p.Total) : Text.Starting;

    public bool IsNotResponding => deleting && main.Coordinator.Responsiveness == Responsiveness.NotResponding;

    public bool IsStopping => deleting && main.Coordinator.State == CoordinatorState.Stopping && !IsStuck;

    public bool IsStuck => deleting && main.Coordinator.Stuck;

    public string StuckText => Text.StuckReading(name);

    public bool CanStop => deleting && main.Coordinator.State == CoordinatorState.DeletingTestFiles && !IsNotResponding;

    /// <summary>How it ended; null until then.</summary>
    public string? Outcome => outcome;

    void Delete()
    {
        if (!CanDelete)
            return;
        deleting = true;
        main.Coordinator.DeleteTestFiles(device.Device.InstanceId, volume.GuidPath, folders);
    }

    public override void Update()
    {
        if (deleting && main.Coordinator.State == CoordinatorState.Idle)
        {
            deleting = false;
            outcome = main.Coordinator.TestFilesDeleted ? Text.TestFilesDeleted
                : main.Coordinator.Error is { Code: not WorkerErrors.Cancelled } error ? Text.DeleteFailed(error.Text)
                : Text.DeleteStopped; // no error at all: the worker had to be killed
        }
        base.Update();
    }
}
