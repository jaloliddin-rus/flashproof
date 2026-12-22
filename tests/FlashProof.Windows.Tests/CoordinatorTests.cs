using System.ComponentModel;
using System.Text;
using System.Threading.Channels;
using FlashProof.Coordination;
using FlashProof.Core;
using FlashProof.Tests.Emulator;
using FlashProof.ViewModels;

namespace FlashProof.Windows.Tests;

// Design §3, §4 and §5.4: the app's coordinator. Scripted workers and a clock that moves only when told to check the
// watchdog and Stop to the second; the real worker over a simulated drive checks whole operations.
public sealed class CoordinatorTests : IAsyncLifetime
{
    const long MiB = 1 << 20;
    readonly TestClock clock = new();
    readonly ManualDispatcher dispatcher = new();
    readonly FakeDevices devices = new();
    readonly List<ScriptedWorker> scripted = [];
    readonly List<InProcessWorker> real = [];
    readonly Coordinator coordinator;
    Func<IWorkerConnection> startWorker;
    int changes;

    public CoordinatorTests()
    {
        startWorker = () =>
        {
            var worker = new ScriptedWorker();
            scripted.Add(worker);
            return worker;
        };
        coordinator = new Coordinator(() => startWorker(), clock, dispatcher.Post);
        coordinator.Changed += () => changes++;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        coordinator.Dispose(); // closes each worker's stdin, which ends it
        await Task.WhenAll(real.Select(w => w.Run)).WaitAsync(TimeSpan.FromSeconds(30));
        devices.Dispose();
    }

    ScriptedWorker Worker => scripted[^1];

    /// <summary>Workers from now on run the real worker loop over <see cref="devices"/>.</summary>
    void UseRealWorker() => startWorker = () =>
    {
        var worker = new InProcessWorker(devices);
        real.Add(worker);
        return worker;
    };

    /// <summary>The scripted worker sends these, and the coordinator handles them.</summary>
    async Task EmitAsync(params WorkerMessage[] messages)
    {
        foreach (var message in messages)
            Worker.Emit(message);
        await dispatcher.RunAsync(messages.Length);
    }

    /// <summary>Time passes with the worker alive but no progress, and the watchdog looks every second.</summary>
    async Task HeartbeatsForAsync(int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await EmitAsync(new HeartbeatMessage());
            coordinator.Tick();
        }
    }

    void After(double seconds)
    {
        clock.Advance(TimeSpan.FromSeconds(seconds));
        coordinator.Tick();
    }

    Task UntilIdleAsync() => dispatcher.RunUntilAsync(() => coordinator.State == CoordinatorState.Idle);

    static ResultMessage Result(VerdictResult verdict, TestEvidence? evidence = null) =>
        new(new TestResult { SessionId = "session-1", Verdict = verdict, Evidence = evidence ?? new() }, "journal.json");

    static VerdictResult Interrupted(InterruptReason why) => new(Verdict.Interrupted, CapacityResult.NotChecked, 0, InterruptReason: why);

    static readonly VerdictResult Passed = new(Verdict.PassedCapacityConfirmed, CapacityResult.Confirmed, 0.99);

    [Fact]
    public async Task A_scan_keeps_the_devices_and_returns_to_idle()
    {
        coordinator.Scan();
        Assert.Equal(CoordinatorState.Scanning, coordinator.State);
        Assert.IsType<ScanCommand>(Assert.Single(Worker.Received));

        await EmitAsync(new HelloMessage(WorkerProtocol.Version, "1"), new DevicesMessage([], [new ProblemDevice(@"USB\VID_05DC&PID_A838\X", "Lexar", 43)]));

        Assert.Equal(CoordinatorState.Idle, coordinator.State);
        Assert.Equal(43, Assert.Single(coordinator.Devices!.ProblemDevices).ProblemCode);
    }

    [Fact]
    public async Task Closing_the_window_during_a_test_asks_first()
    {
        var main = new MainViewModel(coordinator, clock, new NoFiles());
        await EmitAsync(new HelloMessage(WorkerProtocol.Version, "1"), new DevicesMessage([], []));
        Assert.True(main.CanClose()); // nothing runs
        var report = Inspection.Report(EligibilityTests.SanDisk(), EligibilityTests.Pc, []);
        main.StartTest(new ScannedDevice(report.Disk.Device, report.Status, report, null, null), devices.Spec());
        var test = Assert.IsType<TestViewModel>(main.Current);
        int closes = 0;
        main.CloseConfirmed += () => closes++;

        Assert.False(main.CanClose());
        Assert.True(test.ConfirmingStop);
        Assert.Equal(Text.CloseConfirm, test.StopQuestion);
        test.StopNoCommand.Execute(null);
        Assert.False(test.ConfirmingStop);

        Assert.False(main.CanClose());
        test.StopYesCommand.Execute(null);
        Assert.Equal(1, closes);
        Assert.True(main.CanClose());
        Assert.DoesNotContain(Worker.Received, c => c is CancelCommand); // closing stops it as "app closed" (design §5.4)
    }

    [Fact]
    public async Task The_confirmation_and_Inspect_screens_name_an_earlier_tests_files()
    {
        var main = new MainViewModel(coordinator, clock, new NoFiles());
        await EmitAsync(new HelloMessage(WorkerProtocol.Version, "1"), new DevicesMessage([], []));
        var report = Inspection.Report(EligibilityTests.SanDisk(volumes: [EligibilityTests.Ventoy(free: 68_600_000)]), EligibilityTests.Pc, []);
        var drive = new ScannedDevice(report.Disk.Device, report.Status, report, devices.Drive.ReadIdentity(), null);
        var leftovers = drive with { TestFolders = ["FlashProof-a"] };

        Assert.Null(new ConfirmViewModel(main, drive, () => { }).EarlierTestFiles);
        Assert.StartsWith("An earlier test left its files on this drive, in the folder FlashProof-a.", new ConfirmViewModel(main, leftovers, () => { }).EarlierTestFiles);
        Assert.Contains("in the folder FlashProof-a.", new InspectViewModel(main, leftovers).StatusAdvice);
        Assert.DoesNotContain("Copy some files off", new InspectViewModel(main, leftovers).StatusAdvice);
    }

    [Fact]
    public async Task The_confirmation_screen_says_what_a_test_can_cost_and_leave_behind()
    {
        var main = new MainViewModel(coordinator, clock, new NoFiles());
        await EmitAsync(new HelloMessage(WorkerProtocol.Version, "1"), new DevicesMessage([], []));
        var report = Inspection.Report(EligibilityTests.SanDisk(), EligibilityTests.Pc, []);

        var confirm = new ConfirmViewModel(main, new ScannedDevice(report.Disk.Device, null, report, devices.Drive.ReadIdentity(), null), () => { });

        Assert.Equal("FlashProof will fill the free space on E: with test files in a folder of its own, and read them all back. If the drive passes, it deletes them. " +
            "If the test stops or finds a problem, they stay on the drive for you to delete. Your existing files are kept.", confirm.WhatIsWritten);
        Assert.Equal("If this drive is fake or failing, writing to it can damage the files on it. " +
            "The test also overwrites the free space, so deleted files can't be recovered afterwards.", Text.FakeDamageWarning);
    }

    [Fact]
    public async Task No_progress_for_15_s_is_slow_and_for_60_s_not_responding()
    {
        coordinator.StartTest(devices.Spec());

        await HeartbeatsForAsync(14);
        Assert.Equal(Responsiveness.Ok, coordinator.Responsiveness);
        await HeartbeatsForAsync(1);
        Assert.Equal(Responsiveness.Slow, coordinator.Responsiveness);
        await HeartbeatsForAsync(44);
        Assert.Equal(Responsiveness.Slow, coordinator.Responsiveness);
        await HeartbeatsForAsync(1);
        Assert.Equal(Responsiveness.NotResponding, coordinator.Responsiveness);
    }

    [Fact]
    public async Task Progress_clears_the_notice()
    {
        coordinator.StartTest(devices.Spec());
        await HeartbeatsForAsync(60);
        Assert.Equal(Responsiveness.NotResponding, coordinator.Responsiveness);

        await EmitAsync(new ProgressMessage(WorkPhase.Write, 4 * MiB, 64 * MiB, 1e6));
        coordinator.Tick();

        Assert.Equal(Responsiveness.Ok, coordinator.Responsiveness);
        Assert.Equal(4 * MiB, coordinator.Progress?.Done);
    }

    [Fact]
    public async Task Progress_that_doesnt_move_isnt_progress()
    {
        coordinator.StartTest(devices.Spec());
        var same = new ProgressMessage(WorkPhase.Write, 4 * MiB, 64 * MiB, 0);
        await EmitAsync(same);

        for (int i = 0; i < 15; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await EmitAsync(same);
            coordinator.Tick();
        }

        Assert.Equal(Responsiveness.Slow, coordinator.Responsiveness);
    }

    [Fact]
    public void No_heartbeat_for_10_s_is_not_responding()
    {
        coordinator.StartTest(devices.Spec());

        After(9.5);
        Assert.Equal(Responsiveness.Ok, coordinator.Responsiveness);
        After(0.5);
        Assert.Equal(Responsiveness.NotResponding, coordinator.Responsiveness);
    }

    [Fact]
    public void Keep_waiting_restarts_the_watchdog()
    {
        coordinator.StartTest(devices.Spec());
        After(10);

        coordinator.KeepWaiting();
        Assert.Equal(Responsiveness.Ok, coordinator.Responsiveness);
        After(9.5);
        Assert.Equal(Responsiveness.Ok, coordinator.Responsiveness);
        After(0.5);
        Assert.Equal(Responsiveness.NotResponding, coordinator.Responsiveness);
    }

    [Fact]
    public void The_watchdog_sleeps_while_nothing_runs()
    {
        After(120);

        Assert.Equal(Responsiveness.Ok, coordinator.Responsiveness);
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task Stop_sends_cancel_and_the_result_ends_the_test()
    {
        coordinator.StartTest(devices.Spec());

        coordinator.Stop();
        Assert.Equal(CoordinatorState.Stopping, coordinator.State);
        Assert.IsType<CancelCommand>(Worker.Received[^1]);
        await EmitAsync(Result(Interrupted(InterruptReason.Cancelled)));

        Assert.Equal(CoordinatorState.Idle, coordinator.State);
        Assert.Equal(InterruptReason.Cancelled, coordinator.Outcome?.Verdict.InterruptReason);
        Assert.False(Worker.Killed);
    }

    [Fact]
    public async Task A_worker_that_ignores_Stop_is_killed_after_10_s_and_the_test_is_interrupted()
    {
        coordinator.StartTest(devices.Spec());
        coordinator.Stop();

        After(9.5);
        Assert.False(Worker.Killed);
        After(0.5);
        Assert.True(Worker.Killed);
        await dispatcher.RunAsync(); // the worker exits

        Assert.Equal(CoordinatorState.Idle, coordinator.State);
        Assert.Equal(Verdict.Interrupted, coordinator.Outcome?.Verdict.Verdict);
        Assert.Equal(InterruptReason.Cancelled, coordinator.Outcome?.Verdict.InterruptReason);
        Assert.Null(coordinator.Outcome?.Result);
        Assert.Null(coordinator.Error);
        Assert.False(coordinator.Stuck);
    }

    [Fact]
    public async Task A_worker_still_there_30_s_after_Stop_means_the_drive_is_stuck()
    {
        coordinator.StartTest(devices.Spec());
        Worker.ExitsWhenKilled = false; // stuck in I/O that can't be cancelled
        coordinator.Stop();

        After(29.5);
        Assert.True(Worker.Killed);
        Assert.False(coordinator.Stuck);
        After(0.5);
        Assert.True(coordinator.Stuck);
        Assert.Equal(CoordinatorState.Stopping, coordinator.State);

        Worker.Exit(); // the user unplugged the drive, so the I/O failed and the worker could exit
        await dispatcher.RunAsync();
        Assert.Equal(CoordinatorState.Idle, coordinator.State);
        Assert.False(coordinator.Stuck);
    }

    [Fact]
    public async Task A_worker_that_dies_mid_test_leaves_it_unfinished_and_the_next_operation_starts_a_new_one()
    {
        coordinator.StartTest(devices.Spec());

        Worker.Exit();
        await dispatcher.RunAsync();

        Assert.Equal(CoordinatorState.Idle, coordinator.State);
        Assert.Equal(Coordinator.WorkerLost, coordinator.Error?.Code);
        Assert.Equal(InterruptReason.Unfinished, coordinator.Outcome?.Verdict.InterruptReason);
        Assert.True(scripted[0].Disposed);

        coordinator.Scan();
        Assert.Equal(2, scripted.Count);
        Assert.IsType<ScanCommand>(Assert.Single(Worker.Received));
    }

    [Fact]
    public async Task A_refused_start_returns_to_idle_with_the_reason()
    {
        coordinator.StartTest(devices.Spec());

        await EmitAsync(new ErrorMessage(WorkerErrors.NotReady, "The drive can't be tested."));

        Assert.Equal(CoordinatorState.Idle, coordinator.State);
        Assert.Equal(WorkerErrors.NotReady, coordinator.Error?.Code);
        Assert.Null(coordinator.Outcome);
    }

    [Fact]
    public async Task A_test_stopped_before_it_began_is_interrupted()
    {
        coordinator.StartTest(devices.Spec());
        coordinator.Stop();

        await EmitAsync(new ErrorMessage(WorkerErrors.Cancelled, "Stopped before it started."));

        Assert.Equal(InterruptReason.Cancelled, coordinator.Outcome?.Verdict.InterruptReason);
    }

    [Fact]
    public async Task Replies_to_a_command_dont_end_the_operation()
    {
        coordinator.StartTest(devices.Spec());

        await EmitAsync(new ErrorMessage(WorkerErrors.NothingToCancel, "Nothing is running."));

        Assert.Equal(CoordinatorState.Testing, coordinator.State);
        Assert.Null(coordinator.Error);
    }

    [Fact]
    public void Only_one_operation_runs_at_a_time()
    {
        coordinator.Scan();

        Assert.Throws<InvalidOperationException>(() => coordinator.StartTest(devices.Spec()));
        Assert.Single(Worker.Received);
    }

    [Fact]
    public async Task Speed_samples_are_kept_for_the_chart_until_the_next_test()
    {
        coordinator.StartTest(devices.Spec());
        await EmitAsync(new SampleMessage(TestPhase.Write, 0, 4 * MiB, 0.5), Result(Passed));

        Assert.Single(coordinator.Samples);
        coordinator.StartTest(devices.Spec("session-2"));
        Assert.Empty(coordinator.Samples);
        Assert.Null(coordinator.Outcome);
    }

    [Fact]
    public async Task Closing_tells_the_worker_to_stop_and_ignores_what_it_still_sends()
    {
        coordinator.StartTest(devices.Spec());

        coordinator.Dispose();
        Assert.True(Worker.Disposed);
        int before = changes;
        await EmitAsync(Result(Interrupted(InterruptReason.AppClosed)));

        Assert.Equal(before, changes);
        Assert.Null(coordinator.Outcome);
    }

    [Fact]
    public void A_worker_that_cant_start_is_reported()
    {
        startWorker = () => throw new Win32Exception(2);

        coordinator.Scan();

        Assert.Equal(CoordinatorState.Idle, coordinator.State);
        Assert.Equal(Coordinator.WorkerDidNotStart, coordinator.Error?.Code);
    }

    [Fact]
    public void A_drive_that_vanished_mid_test_is_asked_about()
    {
        var evidence = new TestEvidence { DiskSize = 64 * MiB, WrittenBytes = 8 * MiB };
        evidence.Errors.Add(new IoError(TestPhase.Write, 8 * MiB, IoErrorKind.DeviceRemoved, 1167, "The device is not connected."));
        var outcome = TestOutcome.From(Result(VerdictEngine.Decide(evidence), evidence));

        Assert.True(outcome.AskIfUnplugged);
        Assert.Equal(Verdict.ConnectionProblemSuspected, outcome.Verdict.Verdict);
        var yes = outcome.Answer(unplugged: true);
        Assert.Equal(InterruptReason.UserUnplugged, yes.Verdict.InterruptReason);
        Assert.False(yes.AskIfUnplugged);
        Assert.Equal(Verdict.ConnectionProblemSuspected, outcome.Answer(unplugged: false).Verdict.Verdict);
    }

    [Fact]
    public void Safely_remove_isnt_asked_about()
    {
        var outcome = TestOutcome.From(Result(Interrupted(InterruptReason.UserUnplugged)));

        Assert.False(outcome.AskIfUnplugged);
    }

    [Fact]
    public async Task A_full_test_runs_through_the_real_worker_to_its_verdict()
    {
        UseRealWorker();

        coordinator.StartTest(devices.Spec());
        await UntilIdleAsync();

        Assert.Null(coordinator.Error);
        Assert.Equal(Verdict.PassedCapacityConfirmed, coordinator.Outcome?.Verdict.Verdict);
        Assert.Contains(coordinator.Samples, s => s.Phase == TestPhase.Write);
        Assert.Contains(coordinator.Samples, s => s.Phase == TestPhase.Verify);
        Assert.Equal(WorkPhase.Verify, coordinator.Progress?.Phase);
    }

    [Fact]
    public async Task Stop_ends_a_real_test_as_cancelled()
    {
        UseRealWorker();
        devices.Drive = new SimulatedDevice(64 * MiB) { HangAt = 20 * MiB, HangHonoursCancellation = true };
        coordinator.StartTest(devices.Spec());
        await devices.Drive.HangReached.WaitAsync(TimeSpan.FromSeconds(30));

        coordinator.Stop();
        await UntilIdleAsync();

        Assert.Equal(InterruptReason.Cancelled, coordinator.Outcome?.Verdict.InterruptReason);
        Assert.NotNull(coordinator.Outcome?.Result); // the worker's own result, with its evidence
    }

    [Fact]
    public async Task A_drive_pulled_out_mid_test_is_asked_about()
    {
        UseRealWorker();
        devices.Drive = new SimulatedDevice(64 * MiB) { DisconnectAfterBytesWritten = 20 * MiB };

        coordinator.StartTest(devices.Spec());
        await UntilIdleAsync();

        Assert.True(coordinator.Outcome?.AskIfUnplugged);
        Assert.False(coordinator.Outcome?.StayedPluggedIn);
    }

    [Fact]
    public async Task A_drive_that_lost_its_volume_but_stayed_plugged_in_isnt_asked_about()
    {
        // The ADATA on 13 Nov: a retried I/O, then error 1006, and the drive never left Windows' device list.
        UseRealWorker();
        devices.Drive = new SimulatedDevice(64 * MiB) { VolumeLostAfterBytesWritten = 20 * MiB };

        coordinator.StartTest(devices.Spec());
        await UntilIdleAsync();

        Assert.False(coordinator.Outcome?.AskIfUnplugged);
        Assert.True(coordinator.Outcome?.StayedPluggedIn);
        Assert.Equal(Verdict.ConnectionProblemSuspected, coordinator.Outcome?.Verdict.Verdict);
    }

    [Fact]
    public async Task A_drive_that_overwrote_its_own_layout_gets_data_errors_in_the_result_and_the_journal()
    {
        // The ADATA's retest on 13 Nov: the volume was lost while it stayed plugged in, and its partition table was gone.
        UseRealWorker();
        devices.Drive = new SimulatedDevice(64 * MiB) { VolumeLostAfterBytesWritten = 20 * MiB };
        devices.LayoutChangedAnswer = true;

        coordinator.StartTest(devices.Spec());
        await UntilIdleAsync();

        Assert.False(coordinator.Outcome?.AskIfUnplugged);
        Assert.Equal(Verdict.DataErrors, coordinator.Outcome?.Verdict.Verdict);
        Assert.True(coordinator.Outcome?.Result?.Evidence.LayoutChanged);
        var journal = JournalStore.Load(coordinator.Outcome!.JournalPath!);
        Assert.Equal(Verdict.DataErrors, journal.Result?.Verdict.Verdict);
        Assert.True(journal.Result?.Evidence.LayoutChanged);
    }

    [Fact]
    public void A_result_from_a_drive_that_stayed_plugged_in_isnt_asked_about()
    {
        var evidence = new TestEvidence { DiskSize = 64 * MiB, WrittenBytes = 8 * MiB };
        evidence.Errors.Add(new IoError(TestPhase.Write, 8 * MiB, IoErrorKind.DeviceRemoved, 1006, "The volume for a file has been externally altered."));
        var outcome = TestOutcome.From(Result(VerdictEngine.Decide(evidence), evidence) with { StayedPluggedIn = true });

        Assert.False(outcome.AskIfUnplugged);
        Assert.True(outcome.StayedPluggedIn);
        Assert.Equal(Verdict.ConnectionProblemSuspected, outcome.Verdict.Verdict);
    }

    [Fact]
    public async Task Waiting_for_a_replug_isnt_a_stall_but_a_silent_worker_still_is()
    {
        coordinator.StartTest(devices.Spec() with { ReplugBeforeVerify = true });
        await EmitAsync(new ReplugMessage(ReplugStep.ReadyToEject));

        await HeartbeatsForAsync(120); // the user takes their time
        Assert.Equal(Responsiveness.Ok, coordinator.Responsiveness);
        Assert.Equal(ReplugStep.ReadyToEject, coordinator.Replug?.Step);
        coordinator.Eject();
        Assert.IsType<EjectCommand>(Worker.Received[^1]);
        await EmitAsync(new ErrorMessage(WorkerErrors.NothingToEject, "The drive is open."));
        Assert.Equal(CoordinatorState.Testing, coordinator.State);
        After(10);
        Assert.Equal(Responsiveness.NotResponding, coordinator.Responsiveness);

        await EmitAsync(new ProgressMessage(WorkPhase.Verify, 4 * MiB, 64 * MiB, 1e6));
        coordinator.Tick();
        Assert.Null(coordinator.Replug);
        Assert.Equal(Responsiveness.Ok, coordinator.Responsiveness);
    }

    [Fact]
    public async Task The_test_screen_walks_the_user_through_the_replug()
    {
        var main = new MainViewModel(coordinator, clock, new NoFiles());
        await EmitAsync(new HelloMessage(WorkerProtocol.Version, "1"), new DevicesMessage([], []));
        var report = Inspection.Report(EligibilityTests.SanDisk(), EligibilityTests.Pc, []);
        main.StartTest(new ScannedDevice(report.Disk.Device, report.Status, report, null, null), devices.Spec() with { ReplugBeforeVerify = true });
        var test = Assert.IsType<TestViewModel>(main.Current);

        await EmitAsync(new ProgressMessage(WorkPhase.Write, 4 * MiB, 64 * MiB, 1e6));
        Assert.Equal("Step 1 of 3: writing test data", test.PhaseText);
        Assert.False(test.IsReplugging);

        await EmitAsync(new ReplugMessage(ReplugStep.ReadyToEject));
        Assert.Equal(Text.ReplugPhase, test.PhaseText);
        Assert.True(test.CanEject);
        test.EjectCommand.Execute(null);
        Assert.IsType<EjectCommand>(Worker.Received[^1]);
        await EmitAsync(new ReplugMessage(ReplugStep.EjectFailed, "notepad.exe"));
        Assert.Contains("notepad.exe is using it", test.ReplugText);
        Assert.True(test.CanEject);
        Assert.False(test.ReplugLine2);
        await EmitAsync(new ReplugMessage(ReplugStep.EjectFailed, "notepad.exe")); // "Eject now" again, and the same answer
        Assert.True(test.ReplugLine2); // the other line shows it, so a screen reader says it again
        test.Update();
        Assert.True(test.ReplugLine2); // no new answer
        await EmitAsync(new ReplugMessage(ReplugStep.Ejected));
        Assert.False(test.CanEject);
        Assert.StartsWith("Unplug the drive now", test.ReplugText);
        Assert.True(test.CanStop); // Stop is the way out of the wait

        await EmitAsync(new ProgressMessage(WorkPhase.Verify, 4 * MiB, 64 * MiB, 1e6));
        Assert.False(test.IsReplugging);
        Assert.Equal("Step 3 of 3: reading everything back and checking it", test.PhaseText);
    }

    [Fact]
    public async Task A_replugged_test_runs_through_the_real_worker()
    {
        UseRealWorker();
        coordinator.StartTest(devices.Spec() with { ReplugBeforeVerify = true });
        await dispatcher.RunUntilAsync(() => coordinator.Replug?.Step == ReplugStep.ReadyToEject);

        coordinator.Eject();
        await dispatcher.RunUntilAsync(() => coordinator.Replug?.Step == ReplugStep.Ejected);
        devices.PlugIn();
        await UntilIdleAsync();

        Assert.Null(coordinator.Error);
        Assert.Equal(Verdict.PassedCapacityConfirmed, coordinator.Outcome?.Verdict.Verdict);
        Assert.True(coordinator.Outcome?.Result?.Evidence.Replugged);
        Assert.Null(coordinator.Replug);
    }

    [Fact]
    public async Task Operations_follow_each_other_without_waiting()
    {
        UseRealWorker();

        for (int i = 0; i < 20; i++)
        {
            coordinator.Scan();
            await UntilIdleAsync();
            Assert.Null(coordinator.Error);
        }
        coordinator.ReadFiles(FakeDevices.DriveId, FakeDevices.VolumeGuidPath);
        await UntilIdleAsync();
        coordinator.StartTest(devices.Spec());
        await UntilIdleAsync();

        Assert.Equal(3, coordinator.Files?.FilesRead);
        Assert.Equal(Verdict.PassedCapacityConfirmed, coordinator.Outcome?.Verdict.Verdict);
        Assert.Single(real); // one worker did it all
    }

    /// <summary>The app's screens over this coordinator, after the first scan.</summary>
    async Task<MainViewModel> OpenAppAsync(IUserFiles? files = null)
    {
        var main = new MainViewModel(coordinator, clock, files ?? new NoFiles());
        await EmitAsync(new HelloMessage(WorkerProtocol.Version, "1"), new DevicesMessage([], []));
        return main;
    }

    /// <summary>A Ready drive as the scan reports it.</summary>
    static ScannedDevice Drive(string product = "SanDisk 3.2Gen1", DiskInfo? disk = null, IReadOnlyList<DiskEvent>? events = null, bool eventsRead = true)
    {
        disk ??= EligibilityTests.SanDisk();
        disk = disk with { Descriptor = disk.Descriptor with { Product = product } };
        var report = Inspection.Report(disk, EligibilityTests.Pc, eventsRead ? events ?? [] : null);
        var identity = new VolumeIdentity(disk.Device.InstanceId, product, "0001", disk.Size, 512, 512, default, 1, disk.PartitionTableId, FakeDevices.VolumeGuidPath, 1);
        return new ScannedDevice(disk.Device, report.Status, report, report.Status is null ? identity : null, null);
    }

    static readonly DiskEvent BadBlock = new(DiskEventKind.BadBlock, DateTimeOffset.UnixEpoch, 2, DiskEventMatch.ThisPlugIn);

    /// <summary>Opens Inspect for the drive and starts "Read every file" on its first volume.</summary>
    static InspectViewModel ReadFirstVolume(MainViewModel main, ScannedDevice drive)
    {
        main.ShowInspect(drive);
        var inspect = Assert.IsType<InspectViewModel>(main.Current);
        inspect.Volumes[0].ReadCommand.Execute(null);
        return inspect;
    }

    [Fact]
    public async Task The_drive_list_updates_by_itself_and_keeps_the_cards_that_didnt_change()
    {
        var main = await OpenAppAsync();
        var home = Assert.IsType<HomeViewModel>(main.Current);
        Assert.True(home.ShowNoDrives);

        Assert.True(main.DevicesChanged());
        Assert.False(main.DevicesChanged()); // that scan may have started too early: asked again later
        Assert.Equal(2, Worker.Received.OfType<ScanCommand>().Count());
        Assert.False(home.IsScanning); // no "Looking for drives": it would interrupt a screen reader
        Assert.True(home.CanRefresh);
        var stick = Drive("Stick A");
        await EmitAsync(new DevicesMessage([stick], []));
        var card = Assert.Single(home.Cards);
        Assert.False(home.ShowNoDrives);

        // Plugged in again: it looks the same, so its card stays, and its buttons open the drive as it is now.
        Assert.True(main.DevicesChanged());
        Assert.Same(card, Assert.Single(home.Cards));
        var again = stick with { Identity = stick.Identity! with { MediaChangeCount = 7 } };
        await EmitAsync(new DevicesMessage([again], []));
        Assert.Same(card, Assert.Single(home.Cards));
        card.TestCommand!.Execute(null);
        var confirm = Assert.IsType<ConfirmViewModel>(main.Current);
        confirm.BackedUp = true;
        confirm.StartCommand.Execute(null);
        Assert.Equal(7u, Assert.IsType<StartCommand>(Worker.Received[^1]).Spec.ConfirmedIdentity.MediaChangeCount);

        int commands = Worker.Received.Count;
        Assert.True(main.DevicesChanged()); // never during a test (design §5.4)
        Assert.Equal(commands, Worker.Received.Count);
    }

    [Fact]
    public async Task Refresh_while_the_list_looks_again_shows_that_scan()
    {
        var main = await OpenAppAsync();
        main.DevicesChanged();

        ((HomeViewModel)main.Current).RefreshCommand.Execute(null);
        Assert.True(((HomeViewModel)main.Current).IsScanning);
        await EmitAsync(new DevicesMessage([Drive()], []));

        Assert.Single(((HomeViewModel)main.Current).Cards);
    }

    /// <summary>Opens "Delete test files" from the drive's card.</summary>
    async Task<DeleteViewModel> OpenDeleteAsync(MainViewModel main)
    {
        main.DevicesChanged();
        await EmitAsync(new DevicesMessage([Drive() with { TestFolders = ["FlashProof-a"], DeletableFolders = ["FlashProof-a"] }], []));
        ((HomeViewModel)main.Current).Cards[0].DeleteCommand!.Execute(null);
        return Assert.IsType<DeleteViewModel>(main.Current);
    }

    [Fact]
    public async Task Test_files_are_deleted_only_after_the_user_said_so()
    {
        var main = await OpenAppAsync();
        var delete = await OpenDeleteAsync(main);
        Assert.Contains("only the files that an earlier FlashProof test wrote, in the folder FlashProof-a.", delete.WhatIsDeleted);
        Assert.True(delete.CanDelete);
        Assert.IsType<ScanCommand>(Worker.Received[^1]);

        delete.DeleteCommand.Execute(null);
        Assert.Equal(["FlashProof-a"], Assert.IsType<DeleteTestFilesCommand>(Worker.Received[^1]).Folders);
        Assert.True(delete.IsDeleting);
        await EmitAsync(new ProgressMessage(WorkPhase.DeleteFiles, 1, 4, null));
        Assert.Equal((25, "Deleted 1 of 4 test files…"), (delete.Percent, delete.Progress));
        await EmitAsync(new TestFilesDeletedMessage());

        Assert.False(delete.IsDeleting);
        Assert.False(delete.IsAsking);
        Assert.Equal(Text.TestFilesDeleted, delete.Outcome);
        delete.BackCommand.Execute(null);
        Assert.IsType<ScanCommand>(Worker.Received[^1]);
    }

    [Theory]
    [InlineData(false, WorkerErrors.IoFailed, "Not everything could be deleted. The device is not connected. Go back")]
    [InlineData(true, WorkerErrors.Cancelled, "Stopped. Some of the test files may still be on the drive.")]
    [InlineData(true, null, "Stopped. Some of the test files may still be on the drive.")] // killed
    [InlineData(false, null, "Not everything could be deleted. The worker stopped unexpectedly. Go back")]
    public async Task A_deletion_that_didnt_finish_never_says_it_did(bool stop, string? error, string expected)
    {
        var main = await OpenAppAsync();
        var delete = await OpenDeleteAsync(main);
        delete.DeleteCommand.Execute(null);
        if (stop)
            delete.StopCommand.Execute(null);

        if (error is null)
            Worker.Exit();
        else
            Worker.Emit(new ErrorMessage(error, "The device is not connected."));
        await dispatcher.RunAsync();

        Assert.StartsWith(expected, delete.Outcome);
    }

    [Fact]
    public async Task A_test_that_cant_start_shows_the_error_never_the_last_drives_result()
    {
        var main = await OpenAppAsync();
        main.StartTest(Drive("Stick A"), devices.Spec());
        await EmitAsync(new ProgressMessage(WorkPhase.Verify, 64 * MiB, 64 * MiB, 1e6), new SampleMessage(TestPhase.Verify, 0, 4 * MiB, 0.5), Result(Passed),
            new ReplugMessage(ReplugStep.Ejected)); // an answer to Eject now that came late
        Assert.Equal("Passed: capacity confirmed", Assert.IsType<ResultViewModel>(main.Current).Title);
        Worker.Exit(); // killed or crashed while nothing ran
        await dispatcher.RunAsync();
        startWorker = () => throw new IOException("Access is denied.");

        main.StartTest(Drive("Stick B"), devices.Spec("session-2"));

        var test = Assert.IsType<TestViewModel>(main.Current);
        Assert.Equal("The test couldn't start. Access is denied.", test.Error);
        Assert.False(test.IsRunning);
        Assert.Empty(test.ReadSlices);
        Assert.Null(coordinator.Outcome);
        Assert.Null(coordinator.Progress);
        Assert.Null(coordinator.Replug);
    }

    [Fact]
    public async Task A_screen_reader_is_told_which_drive_each_button_is_for()
    {
        var main = await OpenAppAsync();
        var drive = Drive();

        var card = new DeviceCard(drive, () => { }, () => { }, () => { });
        Assert.Equal("Inspect, SanDisk 3.2Gen1, 61.5 GB · E: Ventoy", card.InspectName);
        Assert.Equal("Full test, SanDisk 3.2Gen1, 61.5 GB · E: Ventoy", card.TestName);
        Assert.Equal("Delete test files, SanDisk 3.2Gen1, 61.5 GB · E: Ventoy", card.DeleteName);
        Assert.Equal("Inspect, SD/MMC", new DeviceCard(Drive("SD/MMC", EligibilityTests.SanDisk(media: false)), () => { }, () => { }, () => { }).InspectName); // no card, so no size
        Assert.Equal("Start the Full test, SanDisk 3.2Gen1, 61.5 GB, E: Ventoy", new ConfirmViewModel(main, drive, () => { }).StartName);
        Assert.Equal("Read every file, (no letter) VTOYEFI · FAT · 34 MB, 1 MB free", new InspectViewModel(main, drive).Volumes[1].ReadName);
    }

    [Fact]
    public async Task Of_a_running_tests_steps_only_reading_back_is_said()
    {
        var main = await OpenAppAsync();
        main.StartTest(Drive(), devices.Spec());
        var test = Assert.IsType<TestViewModel>(main.Current);

        foreach (var phase in new[] { WorkPhase.Write, WorkPhase.EarlyCheck, WorkPhase.Write }) // the early check runs after every file
        {
            await EmitAsync(new ProgressMessage(phase, 1 * MiB, 64 * MiB, 1e6));
            Assert.False(test.IsReadingBack);
        }
        await EmitAsync(new ProgressMessage(WorkPhase.Verify, 16 * MiB, 64 * MiB, 1e6));
        Assert.True(test.IsReadingBack);
        Assert.Equal(25, test.Percent);
    }

    [Theory]
    [InlineData(Verdict.PassedCapacityConfirmed, "✓", true, false, false)]
    [InlineData(Verdict.PassedCapacityNotChecked, "!", false, true, false)]
    [InlineData(Verdict.FakeCapacity, "✗", false, false, true)]
    [InlineData(Verdict.NotStoringData, "✗", false, false, true)]
    [InlineData(Verdict.DataErrors, "✗", false, false, true)]
    [InlineData(Verdict.ConnectionProblemSuspected, "!", false, false, false)]
    [InlineData(Verdict.Interrupted, "!", false, false, false)]
    public async Task Only_a_confirmed_capacity_looks_like_a_full_pass(Verdict verdict, string symbol, bool good, bool caution, bool bad)
    {
        var result = new ResultViewModel(await OpenAppAsync(), Drive(), new TestOutcome(new VerdictResult(verdict, CapacityResult.NotChecked, 0), null, null, false));

        Assert.Equal($"{symbol} {Text.Title(verdict)}", result.Heading);
        Assert.Equal((good, caution, bad), (result.IsGood, result.IsCaution, result.IsBad));
    }

    [Theory]
    [InlineData(FillEnd.EarlyFakeCheck, 33)]
    [InlineData(FillEnd.Stopped, 33)]
    [InlineData(FillEnd.PlanReached, 2000)]
    [InlineData(FillEnd.DiskFull, 2000)]
    public async Task The_chart_of_a_test_that_ended_early_spans_what_was_written_not_the_claimed_size(FillEnd end, long gigabytes)
    {
        var evidence = new TestEvidence { PlannedBytes = 2000 * 1_000_000_000L, WrittenBytes = 33 * 1_000_000_000L, FillEnd = end };

        var result = new ResultViewModel(await OpenAppAsync(), Drive(), TestOutcome.From(Result(Passed, evidence)));

        Assert.Equal(gigabytes * 1_000_000_000, result.ChartBytes);
    }

    [Fact]
    public async Task A_read_that_cant_start_shows_the_error_never_the_last_volumes_files()
    {
        var main = await OpenAppAsync();
        var inspect = ReadFirstVolume(main, Drive());
        await EmitAsync(new FilesMessage(new FileReadResult(3, 300, 0, [])));
        Assert.EndsWith("Read 3 files (300 bytes). All of them could be read.", inspect.ReadMessage);
        Worker.Exit();
        await dispatcher.RunAsync();
        startWorker = () => throw new IOException("Access is denied.");

        inspect.Volumes[1].ReadCommand.Execute(null);

        Assert.Equal("Access is denied.", inspect.ReadMessage);
        Assert.False(inspect.IsReading);
    }

    public enum TestEnd
    {
        Killed,
        WorkerLost,
        ErrorAfterProgress,
        ErrorAfterProgressAndStop,
    }

    [Theory]
    [InlineData(TestEnd.Killed, "The test was stopped.")]
    [InlineData(TestEnd.WorkerLost, "The test stopped unexpectedly.")]
    [InlineData(TestEnd.ErrorAfterProgress, "The test stopped unexpectedly.")]
    [InlineData(TestEnd.ErrorAfterProgressAndStop, "The test was stopped.")]
    public async Task A_test_that_ends_without_a_result_says_its_files_may_be_on_the_drive(TestEnd end, string why)
    {
        var main = await OpenAppAsync();
        main.StartTest(Drive(), devices.Spec("20261222-080000-9f3a"));
        await EmitAsync(new ProgressMessage(WorkPhase.Write, 30 * MiB, 64 * MiB, 1e6));
        if (end is TestEnd.Killed or TestEnd.ErrorAfterProgressAndStop)
            coordinator.Stop();
        if (end == TestEnd.Killed)
            After(10);
        else if (end == TestEnd.WorkerLost)
            Worker.Exit();
        else
            Worker.Emit(new ErrorMessage(WorkerErrors.Internal, "IOException: There is not enough space on the disk."));
        await dispatcher.RunAsync();

        var result = Assert.IsType<ResultViewModel>(main.Current);
        Assert.Equal("Interrupted", result.Title);
        Assert.Equal($"No result. Don't rely on this run. {why}", result.Explanation);
        Assert.Equal("Test files may still be on the drive, in the folder FlashProof-20261222-080000-9f3a. If they are, FlashProof's list of drives has a button that deletes them.",
            result.FilesKept);
        Assert.Contains(result.FilesKept!, result.ReportText());
    }

    [Fact]
    public async Task A_test_that_never_wrote_says_nothing_about_test_files()
    {
        var main = await OpenAppAsync();
        main.StartTest(Drive(), devices.Spec());
        await EmitAsync(new ErrorMessage(WorkerErrors.NotReady, "The drive can't be tested."));
        Assert.Equal("The test couldn't start. The drive can't be tested.", Assert.IsType<TestViewModel>(main.Current).Error);

        main.StartTest(Drive(), devices.Spec("session-2"));
        coordinator.Stop();
        await EmitAsync(new ErrorMessage(WorkerErrors.Cancelled, "Stopped before it started."));
        var stopped = Assert.IsType<ResultViewModel>(main.Current);
        Assert.Equal("No result. Don't rely on this run. The test was stopped.", stopped.Explanation);
        Assert.Null(stopped.FilesKept);
    }

    [Fact]
    public async Task The_questions_before_stopping_say_that_the_test_files_stay()
    {
        var main = await OpenAppAsync();
        main.StartTest(Drive(), devices.Spec());
        var test = Assert.IsType<TestViewModel>(main.Current);

        test.StopCommand.Execute(null);
        Assert.Equal("Stop the test? You'll get no result from this run, and the test files stay on the drive for you to delete.", test.StopQuestion);
        test.StopNoCommand.Execute(null);
        Assert.False(main.CanClose());
        Assert.Equal("Close FlashProof? This stops the test. You'll get no result from this run, and the test files stay on the drive, " +
            "in a folder whose name starts with FlashProof-.", test.StopQuestion);
    }

    [Fact]
    public async Task Inspect_shows_the_watchdog_and_Stop_while_it_reads_files()
    {
        var main = await OpenAppAsync();
        var inspect = ReadFirstVolume(main, Drive());
        Assert.True(inspect.IsReading);
        Assert.False(inspect.CanTest);

        await HeartbeatsForAsync(15);
        Assert.True(inspect.IsSlow);
        Assert.True(inspect.CanStop);
        await HeartbeatsForAsync(45);
        Assert.True(inspect.IsNotResponding);
        Assert.False(inspect.IsSlow);
        Assert.False(inspect.CanStop); // the notice has a Stop of its own, next to Keep waiting

        inspect.KeepWaitingCommand.Execute(null);
        Assert.False(inspect.IsNotResponding);
        Assert.True(inspect.CanStop);

        Worker.ExitsWhenKilled = false; // stuck in I/O that can't be cancelled
        inspect.StopCommand.Execute(null);
        Assert.True(inspect.IsStopping);
        Assert.False(inspect.CanStop);
        After(30);
        Assert.True(inspect.IsStuck);
        Assert.False(inspect.IsStopping);
        Assert.Equal("The drive SanDisk 3.2Gen1 is stuck. Unplug it.", inspect.StuckText);

        Worker.Exit(); // the user unplugged it
        await dispatcher.RunAsync();
        Assert.False(inspect.IsReading);
        Assert.False(inspect.IsStuck);
        Assert.Equal("The read was stopped.", inspect.ReadMessage);
    }

    [Fact]
    public async Task Inspect_opened_while_something_runs_doesnt_start_a_read()
    {
        var main = new MainViewModel(coordinator, clock, new NoFiles()); // the first scan is running
        main.ShowInspect(Drive());
        var inspect = Assert.IsType<InspectViewModel>(main.Current);

        Assert.False(inspect.Volumes[0].CanRead);
        inspect.Volumes[0].ReadCommand.Execute(null);
        Assert.False(inspect.IsReading);
        Assert.IsType<ScanCommand>(Assert.Single(Worker.Received));

        await EmitAsync(new HelloMessage(WorkerProtocol.Version, "1"), new DevicesMessage([], []));
        Assert.True(inspect.Volumes[0].CanRead);
    }

    [Fact]
    public async Task A_drive_lost_during_the_read_is_a_problem_of_its_own_not_a_list_of_unreadable_files()
    {
        const string Lost = "The drive disappeared while its files were being read. Plug it back in, go back to your drives, and try again.";
        var main = await OpenAppAsync();
        var inspect = ReadFirstVolume(main, Drive());
        Assert.True(inspect.NoProblemsFound);

        await EmitAsync(new FilesMessage(new FileReadResult(100, 3_000_000_000, 0, [], DriveLost: true)));

        Assert.False(inspect.NoProblemsFound);
        Assert.Equal([Lost], inspect.Problems);
        Assert.Empty(inspect.UnreadableFiles);
        Assert.EndsWith($": {Lost} Read 100 files (3.0 GB).", inspect.ReadMessage);
        Assert.False(inspect.ShowStatus); // "Ready to test" is no longer true
        Assert.False(inspect.CanTest);
        Assert.False(inspect.CanRead);
        string report = inspect.ReportText();
        Assert.Contains($"Found:     {Lost}", report);
        Assert.DoesNotContain("Status:", report); // "Ready to test" is no longer true
        Assert.DoesNotContain(Text.NoProblemsFound, report);
        Assert.DoesNotContain("could be read", report);
    }

    [Fact]
    public async Task Back_from_the_confirmation_returns_to_the_same_Inspect_with_what_it_read()
    {
        var main = await OpenAppAsync();
        var inspect = ReadFirstVolume(main, Drive());
        await EmitAsync(new FilesMessage(new FileReadResult(900, 5_000_000_000, 0, [new UnreadableFile(@"DCIM\1.JPG", IsFolder: false, 23)])));
        int updates = 0;
        inspect.PropertyChanged += (_, _) => updates++;
        Assert.True(inspect.ReadJustEnded);

        inspect.TestCommand.Execute(null);
        Assert.IsType<ConfirmViewModel>(main.Current).BackCommand.Execute(null);

        Assert.Same(inspect, main.Current);
        Assert.Equal(1, updates);
        Assert.False(inspect.ReadJustEnded); // a screen reader isn't told it as news again
        Assert.False(inspect.NoProblemsFound);
        Assert.Single(inspect.UnreadableFiles);
    }

    public static TheoryData<Exception> ExportFailures => [new System.Runtime.InteropServices.COMException("OpenClipboard Failed"), new Win32Exception(5), new IOException("The disk is full.")];

    [Theory]
    [MemberData(nameof(ExportFailures))]
    public async Task A_report_that_cant_be_copied_or_saved_says_so_and_nothing_escapes(Exception failure)
    {
        var main = await OpenAppAsync(new FailingFiles(failure));
        main.ShowInspect(Drive());
        var inspect = Assert.IsType<InspectViewModel>(main.Current);
        main.ShowResult(Drive(), TestOutcome.From(Result(Passed)));
        var result = Assert.IsType<ResultViewModel>(main.Current);

        // An exception that escapes these ends the app, and here it fails the test.
        inspect.CopyCommand.Execute(null);
        result.CopyCommand.Execute(null);
        Assert.Equal("The report couldn't be copied: another program may be using the clipboard. Try again.", inspect.ExportMessage);
        Assert.Equal(inspect.ExportMessage, result.ExportMessage);

        inspect.SaveCommand.Execute(null);
        result.SaveCommand.Execute(null);
        Assert.Equal(Text.SaveFailed(failure.Message), inspect.ExportMessage);
        Assert.Equal(Text.SaveFailed(failure.Message), result.ExportMessage);
    }

    [Fact]
    public async Task A_failing_drive_with_files_is_told_to_copy_them_first_not_to_run_the_Full_test()
    {
        var main = await OpenAppAsync();
        InspectViewModel Inspect(ScannedDevice drive)
        {
            main.ShowInspect(drive);
            return Assert.IsType<InspectViewModel>(main.Current);
        }
        var holdsFiles = EligibilityTests.SanDisk(volumes: EligibilityTests.Ventoy(free: 10_000_000_000));

        var healthy = Inspect(Drive(disk: holdsFiles));
        Assert.True(healthy.ShowHoldsFilesAdvice);
        Assert.False(healthy.ShowCopyFirstAdvice);
        Assert.Equal("Full test", healthy.TestName);
        var failing = Inspect(Drive(disk: holdsFiles, events: [BadBlock]));
        Assert.True(failing.ShowCopyFirstAdvice);
        Assert.False(failing.ShowHoldsFilesAdvice); // one notice, not two
        Assert.True(failing.CanTest);
        Assert.StartsWith("Full test, If you need the files on this drive, copy them off first.", failing.TestName);
        Assert.True(Inspect(Drive(events: [BadBlock])).ShowCopyFirstAdvice); // however few files it holds

        Assert.False(Inspect(Drive(eventsRead: false)).ShowCopyFirstAdvice); // the PC's own log, not the drive
        Assert.False(Inspect(Drive(disk: EligibilityTests.SanDisk(media: false))).ShowCopyFirstAdvice);
        Assert.False(Inspect(Drive(disk: EligibilityTests.SanDisk(writeProtected: true))).ShowCopyFirstAdvice); // it can't be tested anyway
    }

    [Fact]
    public async Task Inspects_advice_stays_while_a_read_runs_and_changes_with_what_it_finds()
    {
        var main = await OpenAppAsync();
        var inspect = ReadFirstVolume(main, Drive(disk: EligibilityTests.SanDisk(volumes: EligibilityTests.Ventoy(free: 10_000_000_000))));
        Assert.True(inspect.ShowHoldsFilesAdvice);

        await EmitAsync(new FilesMessage(new FileReadResult(9, 900, 0, [new UnreadableFile(@"DCIM\1.JPG", IsFolder: false, 23)])));
        Assert.True(inspect.ShowCopyFirstAdvice);
        Assert.False(inspect.ShowHoldsFilesAdvice);

        inspect.Volumes[0].ReadCommand.Execute(null);
        Assert.True(inspect.IsReading);
        Assert.True(inspect.ShowCopyFirstAdvice);
        await EmitAsync(new FilesMessage(new FileReadResult(3, 300, 0, [], DriveLost: true)));
        Assert.True(inspect.ShowCopyFirstAdvice);
    }

    /// <summary>A clock that moves only when told to, with no timer: the tests run the watchdog with <see cref="Coordinator.Tick"/>.</summary>
    sealed class TestClock : TimeProvider
    {
        long ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => ticks;

        public void Advance(TimeSpan by) => ticks += by.Ticks;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new NoTimer();

        sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>The UI thread's queue: the coordinator's work runs only when the test lets it.</summary>
    sealed class ManualDispatcher
    {
        readonly Channel<Action> queue = Channel.CreateUnbounded<Action>();

        public void Post(Action action) => queue.Writer.TryWrite(action);

        /// <summary>Runs the next actions, waiting for each: one per message the worker sent, or for its exit.</summary>
        public async Task RunAsync(int count = 1)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            for (int i = 0; i < count; i++)
                (await queue.Reader.ReadAsync(cts.Token))();
        }

        public async Task RunUntilAsync(Func<bool> done)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!done())
                (await queue.Reader.ReadAsync(cts.Token))();
        }
    }

    sealed class NoFiles : IUserFiles
    {
        public Task CopyAsync(string text) => Task.CompletedTask;

        public Task<string?> SaveAsync(string suggestedName, string text) => Task.FromResult<string?>(null);
    }

    /// <summary>A clipboard and a save dialog that fail.</summary>
    sealed class FailingFiles(Exception failure) : IUserFiles
    {
        public Task CopyAsync(string text) => Task.FromException(failure);

        public Task<string?> SaveAsync(string suggestedName, string text) => Task.FromException<string?>(failure);
    }

    /// <summary>A worker the test speaks for.</summary>
    sealed class ScriptedWorker : IWorkerConnection
    {
        readonly Channel<string> lines = Channel.CreateUnbounded<string>();

        public List<WorkerCommand> Received { get; } = [];
        public bool ExitsWhenKilled { get; set; } = true;
        public bool Killed { get; private set; }
        public bool Disposed { get; private set; }

        public void Emit(WorkerMessage message) => lines.Writer.TryWrite(WorkerProtocol.Serialize(message));

        public void Exit() => lines.Writer.TryComplete();

        public async Task<string?> ReadLineAsync() => await lines.Reader.WaitToReadAsync() && lines.Reader.TryRead(out string? line) ? line : null;

        public void Send(string line) => Received.Add(WorkerProtocol.ParseCommand(line));

        public void Kill()
        {
            Killed = true;
            if (ExitsWhenKilled)
                Exit();
        }

        public void Dispose() => Disposed = true;
    }

    /// <summary>The real worker loop, in this process, with lines passed through memory instead of pipes.</summary>
    sealed class InProcessWorker : IWorkerConnection
    {
        readonly Channel<string> input = Channel.CreateUnbounded<string>();
        readonly Channel<string> output = Channel.CreateUnbounded<string>();

        public InProcessWorker(IWorkerDevices devices) =>
            Run = Task.Run(() => new Worker(new LineReader(input.Reader), new LineWriter(output.Writer), devices).RunAsync())
                .ContinueWith(_ => output.Writer.TryComplete(), TaskScheduler.Default);

        /// <summary>The worker loop; it ends once its stdin is closed.</summary>
        public Task Run { get; }

        public async Task<string?> ReadLineAsync() => await output.Reader.WaitToReadAsync() && output.Reader.TryRead(out string? line) ? line : null;

        public void Send(string line) => input.Writer.TryWrite(line);

        /// <summary>As if the process ended; nothing in this process can end the worker's own threads.</summary>
        public void Kill() => output.Writer.TryComplete();

        public void Dispose() => input.Writer.TryComplete();

        sealed class LineReader(ChannelReader<string> lines) : TextReader
        {
            public override async Task<string?> ReadLineAsync() => await lines.WaitToReadAsync() && lines.TryRead(out string? line) ? line : null;
        }

        sealed class LineWriter(ChannelWriter<string> lines) : TextWriter
        {
            public override Encoding Encoding => Encoding.UTF8;

            public override void WriteLine(string? value) => lines.TryWrite(value!);
        }
    }
}
