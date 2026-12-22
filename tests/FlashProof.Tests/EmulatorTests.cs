using FlashProof.Core;
using FlashProof.Tests.Emulator;
using static FlashProof.Tests.Emulator.Harness;

namespace FlashProof.Tests;

// Design §8: the full test on every emulated behaviour, with the required results. Drives are 64 MiB; the volume's
// data area starts at 512 KiB, so an empty drive has 63.5 MiB free and the test covers 63 MiB (98% of the disk).
public class EmulatorTests
{
    // ---- Genuine drive

    [Fact]
    public async Task Genuine_empty_drive_passes_with_capacity_confirmed()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.PassedCapacityConfirmed, result.Verdict.Verdict);
        Assert.Equal(CapacityResult.Confirmed, result.Verdict.Capacity);
        Assert.Equal(63 * MiB, result.Evidence.VerifiedBytes);
        Assert.Equal(FillEnd.PlanReached, result.Evidence.FillEnd);
        Assert.Equal(0, result.Evidence.EarlyCheckBadSamples);

        // After a pass the test files and their folder are gone. The journal is on the host, never on the device.
        Assert.False(result.TestFilesKept);
        Assert.Empty(device.FileNames);
        Assert.Empty(device.FolderNames);
        var journal = JournalStore.Load(host.JournalPath);
        Assert.Equal(JournalStatus.Finished, journal.Status);
        Assert.Equal(8, journal.Files.Count);
        Assert.Equal(Verdict.PassedCapacityConfirmed, journal.Result!.Verdict.Verdict);
    }

    [Fact]
    public async Task Genuine_drive_keeps_existing_files_byte_identical_and_capacity_is_not_confirmed_under_95_percent()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        device.AddExistingFile("old.bin", 5 * MiB, seed: 1);
        var photos = device.AddExistingFile("photos.bin", 3 * MiB, seed: 2);
        var notes = device.AddExistingFile("notes.txt", 2 * MiB, seed: 3);
        device.DeleteFile("old.bin"); // leaves a hole, so the test files are fragmented around the user's files

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.PassedCapacityNotChecked, result.Verdict.Verdict);
        Assert.Equal(CapacityResult.NotChecked, result.Verdict.Capacity);
        Assert.InRange(result.Verdict.Coverage, 0.90, 0.95); // 58 MiB of 64 MiB
        Assert.Equal(photos, await device.ReadFileFromDiskAsync("photos.bin"));
        Assert.Equal(notes, await device.ReadFileFromDiskAsync("notes.txt"));
        Assert.Equal(["notes.txt", "photos.bin"], device.FileNames.Order());
        Assert.True(JournalStore.Load(host.JournalPath).Files[0].Extents.Count > 1);
    }

    [Fact]
    public async Task Test_files_can_be_kept_after_a_pass_and_are_only_in_the_session_folder()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);

        var result = await RunAsync(device, host, keepTestFiles: true);

        Assert.Equal(Verdict.PassedCapacityConfirmed, result.Verdict.Verdict);
        Assert.True(result.TestFilesKept);
        Assert.Equal(8, device.FileNames.Count);
        Assert.All(device.FileNames, name => Assert.StartsWith("FlashProof-test", name));
    }

    [Fact]
    public async Task Disk_full_ends_the_fill_normally()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { ExtraReportedFreeSpace = 8 * MiB };

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.PassedCapacityConfirmed, result.Verdict.Verdict);
        Assert.Equal(FillEnd.DiskFull, result.Evidence.FillEnd);
        Assert.Equal(71 * MiB, result.Evidence.PlannedBytes);
        Assert.Equal(127 * MiB / 2, result.Evidence.WrittenBytes); // everything that fits
        Assert.Equal(127 * MiB / 2, result.Evidence.VerifiedBytes);
    }

    // ---- Fakes

    [Theory]
    [InlineData(16 * MiB)]
    [InlineData(20 * MiB + 1536)] // not a power of two, nor a multiple of 4 KiB
    public async Task Wraparound_fake_is_fake_capacity_with_its_real_size(long realCapacity)
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { Flash = FlashKind.Wraparound, RealCapacity = realCapacity };

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.FakeCapacity, result.Verdict.Verdict);
        Assert.Equal(CapacityResult.Fake, result.Verdict.Capacity);
        Assert.Equal(realCapacity, result.Verdict.RealCapacityBytes);
        Assert.Equal(FillEnd.EarlyFakeCheck, result.Evidence.FillEnd);
        Assert.True(result.Evidence.WrittenBytes < result.Evidence.PlannedBytes);
        Assert.True(result.TestFilesKept);
    }

    [Fact]
    public async Task Wraparound_fake_is_caught_by_the_early_check_at_the_design_sizes()
    {
        // A "4 GiB" drive with about 100 MiB of real flash, with the design's 1 GiB files and 4 MiB I/Os.
        // The first early check stops the fill; the data written by then has wrapped about ten times.
        using var host = new HostFolder();
        const long real = 100 * MiB + 1536;
        var device = new SimulatedDevice(4096 * MiB) { Flash = FlashKind.Wraparound, RealCapacity = real };

        var result = await RunAsync(device, host, new FullTestOptions());

        Assert.Equal(Verdict.FakeCapacity, result.Verdict.Verdict);
        Assert.Equal(real, result.Verdict.RealCapacityBytes);
        Assert.Equal(FillEnd.EarlyFakeCheck, result.Evidence.FillEnd);
        Assert.Equal(1024 * MiB, result.Evidence.WrittenBytes);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0xFF)]
    public async Task Limbo_fake_is_fake_capacity_from_where_it_drops_writes(byte erased)
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB, erasedByte: erased) { Flash = FlashKind.Limbo, RealCapacity = 24 * MiB };

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.FakeCapacity, result.Verdict.Verdict);
        Assert.Equal(24 * MiB, result.Verdict.RealCapacityBytes);
        Assert.True(result.Evidence.Counts.Blank > 0);
        Assert.Equal(FillEnd.EarlyFakeCheck, result.Evidence.FillEnd);
    }

    [Fact]
    public async Task Limbo_fake_returning_an_older_sessions_records_is_fake_capacity()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { Flash = FlashKind.Limbo, RealCapacity = 24 * MiB };
        device.FillWithStaleRecords(oldSeed: 42, offset: 24 * MiB, length: 40 * MiB);

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.FakeCapacity, result.Verdict.Verdict);
        Assert.Equal(24 * MiB, result.Verdict.RealCapacityBytes);
        Assert.True(result.Evidence.Counts.Stale > 0);
        Assert.Equal(0, result.Evidence.Counts.Blank);
    }

    [Fact]
    public async Task RAM_cache_fake_with_no_real_flash_is_not_storing_data()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { Flash = FlashKind.RamCache, RealCapacity = 0, CacheBytes = 1 * MiB };

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.NotStoringData, result.Verdict.Verdict);
        Assert.Equal(CapacityResult.NotChecked, result.Verdict.Capacity);
        Assert.Equal(1 * MiB / TestRecord.Size, result.Evidence.Counts.Ok); // only the cached last 1 MiB read back
    }

    [Fact]
    public async Task RAM_cache_fake_with_some_real_flash_is_fake_capacity()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { Flash = FlashKind.RamCache, RealCapacity = 24 * MiB, CacheBytes = 2 * MiB };

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.FakeCapacity, result.Verdict.Verdict);
        Assert.Equal(24 * MiB, result.Verdict.RealCapacityBytes);
    }

    [Fact]
    public async Task Wraparound_fake_whose_real_flash_is_filled_by_files_is_data_errors()
    {
        // The test space all maps onto the real flash that the user's file occupies, so every record reads back
        // correctly. Only that file, read before and after the test, tells this drive from a genuine one: the test
        // destroyed it, which is why the app asks for a backup first (design §5.3).
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { Flash = FlashKind.Wraparound, RealCapacity = 32 * MiB };
        var original = device.AddExistingFile("movie.mkv", 63 * MiB / 2, seed: 7);

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.DataErrors, result.Verdict.Verdict);
        Assert.Equal(CapacityResult.NotChecked, result.Verdict.Capacity);
        Assert.Equal(0, result.Evidence.Counts.NotOk);
        Assert.True(result.Evidence.ExistingFilesChanged);
        Assert.NotEqual(original, await device.ReadFileFromDiskAsync("movie.mkv"));
    }

    [Fact]
    public async Task Nearly_full_fake_is_data_errors_even_when_the_test_overwrites_under_1_percent_of_its_files()
    {
        for (ulong seed = 1; seed <= 8; seed++)
        {
            using var host = new HostFolder();
            var device = new SimulatedDevice(64 * MiB) { Flash = FlashKind.Wraparound, RealCapacity = 32 * MiB };
            var options = Harness.Small with { MinimumFreeSpace = 0 };
            device.AddExistingFile("movie.mkv", device.FreeSpace - options.ReserveBytes - MiB / 2, seed: 7);

            var result = await FullTestRunner.RunAsync(device, Harness.Request(device, host) with { Seed = seed }, options);

            Assert.True(result.Evidence.VerifiedBytes < 0.01 * device.DiskSize);
            Assert.True(result.Verdict.Verdict == Verdict.DataErrors, $"seed {seed}: {result.Verdict.Verdict}");
        }
    }

    [Fact]
    public async Task Limbo_fake_whose_real_flash_is_filled_by_files_is_not_storing_data()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { Flash = FlashKind.Limbo, RealCapacity = 32 * MiB };
        device.AddExistingFile("movie.mkv", 63 * MiB / 2, seed: 7);

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.NotStoringData, result.Verdict.Verdict);
        Assert.Equal(CapacityResult.NotChecked, result.Verdict.Capacity);
    }

    // ---- Failing drives

    [Fact]
    public async Task Bit_flips_are_data_errors()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        device.BitFlips.Add(5 * MiB + 100);
        device.BitFlips.Add(30 * MiB + 7);
        for (int i = 0; i < 65; i++)
            device.BitFlips.Add(40 * MiB + i * 7); // 65 flipped bits in one record: GARBAGE rather than BIT_ERRORS

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.DataErrors, result.Verdict.Verdict);
        Assert.Equal(CapacityResult.NotChecked, result.Verdict.Capacity);
        Assert.Equal(2, result.Evidence.Counts.BitErrors);
        Assert.Equal(1, result.Evidence.Counts.Garbage);
        Assert.Equal(3, result.Evidence.Counts.NotOk);
        Assert.True(result.TestFilesKept);
    }

    [Fact]
    public async Task Unreadable_range_is_data_errors_with_the_read_error_recorded()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        device.UnreadableRanges.Add(new DiskRange(40 * MiB, 4096));

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.DataErrors, result.Verdict.Verdict);
        var error = Assert.Single(result.Evidence.Errors);
        Assert.Equal(23, error.NativeCode);
        Assert.True(result.Evidence.VerifiedBytes < result.Evidence.WrittenBytes); // stopped at the error, no retries
    }

    [Fact]
    public async Task Slow_drive_passes_and_its_speeds_are_measured()
    {
        using var host = new HostFolder();
        var clock = new ManualClock();
        var device = new SimulatedDevice(64 * MiB) { Clock = clock, WriteBytesPerSecond = 4e6, ReadBytesPerSecond = 20e6 };

        var result = await RunAsync(device, host, clock: clock);

        Assert.Equal(Verdict.PassedCapacityConfirmed, result.Verdict.Verdict);
        Assert.Equal(4e6, result.Speed.AverageWrite!.Value, tolerance: 4e3);
        Assert.Equal(4e6, result.Speed.WorstWrite!.Value, tolerance: 4e3);
        Assert.Equal(20e6, result.Speed.AverageRead!.Value, tolerance: 2e4);
        Assert.Equal(16, result.Speed.WriteSlices.Count); // 63 MiB in 4 MiB slices
        Assert.Equal(16, result.Speed.ReadSlices.Count);
    }

    // ---- Hangs and disconnects

    [Fact]
    public async Task Hang_that_honours_cancellation_ends_as_interrupted_when_stopped()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { HangAt = 20 * MiB, HangHonoursCancellation = true };
        using var cts = new CancellationTokenSource();

        var run = RunAsync(device, host, ct: cts.Token);
        await device.HangReached;
        Assert.False(run.IsCompleted);
        cts.Cancel();
        var result = await run;

        Assert.Equal(Verdict.Interrupted, result.Verdict.Verdict);
        Assert.Equal(InterruptReason.Cancelled, result.Verdict.InterruptReason);
        Assert.Equal(CapacityResult.NotChecked, result.Verdict.Capacity);
        Assert.True(result.TestFilesKept);
        Assert.Equal(JournalStatus.Finished, JournalStore.Load(host.JournalPath).Status);
    }

    [Fact]
    public async Task Hang_that_ignores_cancellation_leaves_an_unfinished_journal_that_counts_as_interrupted()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { HangAt = 20 * MiB };
        using var cts = new CancellationTokenSource();

        var run = RunAsync(device, host, ct: cts.Token);
        await device.HangReached;
        cts.Cancel();

        // The I/O can't be forced to finish, so the run can't end either: only killing the worker contains it (design §4).
        Assert.NotSame(run, await Task.WhenAny(run, Task.Delay(300)));

        // If the worker is killed now, the host journal shows an unfinished session with files 1 and 2 checkpointed.
        var journal = JournalStore.Load(host.JournalPath);
        Assert.Equal(JournalStatus.Running, journal.Status);
        Assert.Equal(2, journal.Checkpoints.Count);
        var recovered = FullTestRunner.ResultOf(journal);
        Assert.Equal(Verdict.Interrupted, recovered.Verdict.Verdict);
        Assert.Equal(InterruptReason.Unfinished, recovered.Verdict.InterruptReason);
        Assert.True(recovered.TestFilesKept);

        device.ReleaseHang();
        await run;
    }

    [Fact]
    public async Task Disconnect_mid_test_is_a_connection_problem_unless_the_user_unplugged_it()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { DisconnectAfterBytesWritten = 30 * MiB };

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.ConnectionProblemSuspected, result.Verdict.Verdict);
        Assert.True(result.Evidence.DeviceRemoved);
        Assert.Equal(0, device.IoAfterDisconnect); // no further I/O once the device is gone (design §5.4)
        Assert.True(result.TestFilesKept);

        var answered = VerdictEngine.Decide(result.Evidence, userSaysUnplugged: true);
        Assert.Equal(Verdict.Interrupted, answered.Verdict);
        Assert.Equal(InterruptReason.UserUnplugged, answered.InterruptReason);
    }

    // ---- Card swaps

    [Fact]
    public async Task Card_swapped_mid_test_is_interrupted()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { SwapCardAfterBytesWritten = 12 * MiB };

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.Interrupted, result.Verdict.Verdict);
        Assert.Equal(InterruptReason.DeviceChanged, result.Verdict.InterruptReason);
        Assert.Equal(2, JournalStore.Load(host.JournalPath).Files.Count); // seen before a third file was created
        Assert.Equal(16 * MiB, device.BytesWritten);
    }

    [Fact]
    public async Task Card_swapped_between_confirmation_and_writing_gets_no_writes()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        var request = Request(device, host); // the user confirms this card…
        device.SwapCard();                   // …and another one is in the reader when the test starts

        var result = await FullTestRunner.RunAsync(device, request, Small);

        Assert.Equal(Verdict.Interrupted, result.Verdict.Verdict);
        Assert.Equal(InterruptReason.DeviceChanged, result.Verdict.InterruptReason);
        Assert.Equal(0, device.BytesWritten);
        Assert.Empty(device.FileNames);
        Assert.Empty(JournalStore.Load(host.JournalPath).Files);
    }

    [Fact]
    public async Task Card_swap_inside_a_file_is_caught_by_the_30_second_recheck()
    {
        // At 256 KiB/s an 8 MiB file takes 32 s, so the timed re-check fires before the file is finished.
        using var host = new HostFolder();
        var clock = new ManualClock();
        var device = new SimulatedDevice(64 * MiB) { Clock = clock, WriteBytesPerSecond = 256 << 10, SwapCardAfterBytesWritten = 1 * MiB };

        var result = await RunAsync(device, host, clock: clock);

        Assert.Equal(InterruptReason.DeviceChanged, result.Verdict.InterruptReason);
        Assert.Single(JournalStore.Load(host.JournalPath).Files);
        Assert.True(device.BytesWritten < 8 * MiB);
    }

    // ---- Drives that lie about their size or alignment, or refuse writes

    [Fact]
    public async Task Volume_running_past_the_end_of_the_disk_cant_be_tested()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB, volumeSize: 128 * MiB);

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.CantTest, result.Verdict.Verdict);
        Assert.Equal(CantTestReason.VolumeLargerThanDisk, result.Verdict.CantTestReason);
        Assert.Equal(0, device.BytesWritten);
    }

    [Fact]
    public async Task Drive_that_under_reports_its_sector_size_still_passes()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { RequiredAlignment = 4096 }; // reports 512-byte sectors
        await Assert.ThrowsAsync<StorageIoException>(() => device.ReadAsync(512, new byte[512], CancellationToken.None).AsTask());

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.PassedCapacityConfirmed, result.Verdict.Verdict);
        Assert.Equal(0, result.Evidence.EarlyCheckBadSamples);
    }

    [Fact]
    public async Task Short_transfer_is_caught_as_data_errors()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { ShortTransferAt = 10 * MiB };

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.DataErrors, result.Verdict.Verdict);
        var error = Assert.Single(result.Evidence.Errors);
        Assert.Equal(TestPhase.Write, error.Phase);
        Assert.Equal(FillEnd.Stopped, result.Evidence.FillEnd);
    }

    [Fact]
    public async Task Write_protected_drive_is_write_protected()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { IsWriteProtected = true };

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.WriteProtected, result.Verdict.Verdict);
        Assert.Equal(0, device.BytesWritten);
    }

    [Fact]
    public async Task Less_than_256_MiB_free_cant_be_tested()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(200 * MiB);

        var result = await RunAsync(device, host, new FullTestOptions());

        Assert.Equal(Verdict.CantTest, result.Verdict.Verdict);
        Assert.Equal(CantTestReason.NotEnoughFreeSpace, result.Verdict.CantTestReason);
        Assert.Equal(0, device.BytesWritten);
    }

    // ---- The PC gets in the way

    [Fact]
    public async Task A_PC_that_refuses_the_test_folder_cant_test_the_drive()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { CreationDenied = true };

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.CantTest, result.Verdict.Verdict);
        Assert.Equal(CantTestReason.BlockedByPc, result.Verdict.CantTestReason);
        Assert.Equal(5, Assert.Single(result.Evidence.Errors).NativeCode);
        Assert.Equal(0, device.BytesWritten);
        Assert.False(result.TestFilesKept);
    }

    [Fact]
    public async Task A_program_that_holds_a_test_file_open_blocks_the_test_but_isnt_the_drives_fault()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        var observer = new Observer { OnProgress = (phase, _, _) => { if (phase == TestPhase.EarlyCheck) device.OpenErrors[FirstTestFile] = SimulatedDevice.InUse; } };

        var result = await FullTestRunner.RunAsync(device, Request(device, host), Small, observer: observer);

        Assert.Equal(CantTestReason.BlockedByPc, result.Verdict.CantTestReason);
        Assert.True(result.TestFilesKept);
    }

    [Fact]
    public async Task A_program_that_holds_a_test_file_open_at_the_end_only_keeps_it_from_being_deleted()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        var observer = new Observer { OnProgress = (phase, done, total) => { if (phase == TestPhase.Verify && done == total) device.OpenErrors[FirstTestFile] = SimulatedDevice.InUse; } };

        var result = await FullTestRunner.RunAsync(device, Request(device, host), Small, observer: observer);

        Assert.Equal(Verdict.PassedCapacityConfirmed, result.Verdict.Verdict);
        Assert.True(result.TestFilesKept);
    }

    static readonly string FirstTestFile = Path.Combine("FlashProof-test", "fill_0001.bin");

    /// <summary>
    /// Another program opens the journal at a moment of the test, so that it can't be replaced; it lets go once the test
    /// has ended, before the last save, or else keeps it open until disposed.
    /// </summary>
    sealed class JournalReader(string path, Func<TestPhase, long, long, bool> opensAt, bool closesAtTheEnd = false) : IFullTestObserver, IDisposable
    {
        FileStream? open;

        public void Progress(TestPhase phase, long done, long total)
        {
            if (open is null && opensAt(phase, done, total))
                open = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        public void Slice(TestPhase phase, SpeedSlice slice)
        {
        }

        public InterruptReason? StopReason
        {
            get
            {
                if (closesAtTheEnd)
                    Dispose();
                return null;
            }
        }

        public void Dispose() => open?.Dispose();
    }

    [Fact]
    public async Task A_finished_test_keeps_its_result_when_its_record_cant_be_saved()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        using var reader = new JournalReader(host.JournalPath, (phase, done, total) => phase == TestPhase.Verify && done == total);

        var result = await FullTestRunner.RunAsync(device, Request(device, host), Small, observer: reader);

        Assert.Equal(Verdict.PassedCapacityConfirmed, result.Verdict.Verdict);
        Assert.False(result.TestFilesKept);
        Assert.Empty(device.FileNames);
        Assert.Equal(JournalStatus.Running, JournalStore.Load(host.JournalPath).Status);
    }

    [Fact]
    public async Task A_record_that_cant_be_saved_mid_test_interrupts_it_and_lists_only_the_files_it_made()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        // The next save after an early check is the one that lists a new file before it's made.
        int early = 0;
        using var reader = new JournalReader(host.JournalPath, (phase, done, _) => phase == TestPhase.EarlyCheck && done == 0 && ++early == 2, closesAtTheEnd: true);

        var result = await FullTestRunner.RunAsync(device, Request(device, host), Small, observer: reader);

        Assert.Equal(Verdict.Interrupted, result.Verdict.Verdict);
        Assert.Equal(InterruptReason.RecordNotSaved, result.Verdict.InterruptReason);
        Assert.True(result.TestFilesKept);
        var journal = JournalStore.Load(host.JournalPath);
        Assert.Equal(JournalStatus.Finished, journal.Status);
        Assert.Equal(2, journal.Files.Count);
        Assert.Equal(device.FileNames.Order(), journal.Files.Select(f => f.Name));
    }

    [Fact]
    public async Task A_record_that_cant_be_saved_at_the_start_interrupts_the_test_before_anything_is_written()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        Directory.CreateDirectory(host.Path);
        string notAFolder = Path.Combine(host.Path, "file");
        File.WriteAllText(notAFolder, "");

        var result = await FullTestRunner.RunAsync(device, Request(device, host) with { JournalPath = Path.Combine(notAFolder, "journal.json") }, Small);

        Assert.Equal(InterruptReason.RecordNotSaved, result.Verdict.InterruptReason);
        Assert.Equal(64 * MiB, result.Evidence.DiskSize);
        Assert.False(result.TestFilesKept);
        Assert.Empty(device.FolderNames);
        Assert.Equal(0, device.BytesWritten);
    }

    // ---- The user's files, before and after

    [Fact]
    public async Task Genuine_drive_with_files_of_every_size_passes()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        foreach (int size in new[] { 0, 1, 4095, 4096, 4097, 8192, 100_000, 1_500_001 })
            device.AddExistingFile($"{size}.bin", size, seed: size);

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.PassedCapacityConfirmed, result.Verdict.Verdict);
        Assert.False(result.Evidence.ExistingFilesChanged);
    }

    /// <summary>Runs the test on a genuine drive with one 3 MiB file of the user's, to which something happens once reading back starts.</summary>
    static async Task<TestResult> WithAFileAsync(Action<SimulatedDevice> duringTheTest)
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        device.AddExistingFile("notes.docx", 3 * MiB, seed: 3);
        bool done = false;
        var observer = new Observer
        {
            OnProgress = (phase, _, _) =>
            {
                if (phase == TestPhase.Verify && !done)
                {
                    done = true;
                    duringTheTest(device);
                }
            },
        };
        var result = await FullTestRunner.RunAsync(device, Request(device, host), Small, observer: observer);
        Assert.True(done);
        return result;
    }

    [Fact]
    public async Task A_file_the_user_changes_deletes_or_opens_during_the_test_is_no_alarm()
    {
        var changed = await WithAFileAsync(device => device.EditFile("notes.docx", seed: 4));
        var deleted = await WithAFileAsync(device => device.DeleteFile("notes.docx"));
        var opened = await WithAFileAsync(device => device.OpenErrors["notes.docx"] = SimulatedDevice.InUse);

        Assert.Equal(Verdict.PassedCapacityNotChecked, changed.Verdict.Verdict);
        Assert.Equal(Verdict.PassedCapacityNotChecked, deleted.Verdict.Verdict);
        Assert.Equal(Verdict.PassedCapacityNotChecked, opened.Verdict.Verdict);
    }

    static readonly DiskRange UsersFile = new(512 << 10, 3 * MiB); // the first file is at the start of the data area

    [Fact]
    public async Task A_file_that_can_no_longer_be_read_after_the_test_is_data_errors()
    {
        var result = await WithAFileAsync(device => device.UnreadableRanges.Add(UsersFile));

        Assert.True(result.Evidence.ExistingFilesChanged);
        Assert.Equal(Verdict.DataErrors, result.Verdict.Verdict);
    }

    [Fact]
    public async Task A_file_that_cant_be_read_before_the_test_is_data_errors_and_nothing_is_written()
    {
        // The drive already loses what it holds. A pass would hide that, and hours of writing could make it worse.
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        device.AddExistingFile("damaged.docx", 3 * MiB);
        device.UnreadableRanges.Add(UsersFile);
        long before = device.BytesWritten;

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.DataErrors, result.Verdict.Verdict);
        var error = Assert.Single(result.Evidence.Errors);
        Assert.Equal((TestPhase.ExistingFiles, 23), (error.Phase, error.NativeCode));
        Assert.Equal(before, device.BytesWritten);
        Assert.Empty(device.FolderNames);
        Assert.False(result.TestFilesKept);
    }

    [Theory]
    [InlineData(IoErrorKind.AccessBlocked, 32)]       // another program is using it
    [InlineData(IoErrorKind.FileSystemCorrupt, 1392)] // its folder entry is damaged, as after pulling a drive out
    [InlineData(IoErrorKind.Other, 3)]                // it was moved just now
    public async Task A_file_that_cant_be_opened_before_the_test_is_left_out(IoErrorKind kind, int code)
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        device.AddExistingFile("notes.docx", 3 * MiB);
        device.OpenErrors["notes.docx"] = new StorageIoException(kind, code, "not opened");

        var result = await RunAsync(device, host);

        Assert.Equal(Verdict.PassedCapacityNotChecked, result.Verdict.Verdict);
        Assert.Empty(result.Evidence.Errors);
    }

    [Fact]
    public async Task A_drive_pulled_out_while_its_files_are_compared_didnt_change_them()
    {
        // Windows can answer for the file first ("path not found"), and only then for the drive.
        var result = await WithAFileAsync(device => device.Opening = path =>
        {
            if (path != "notes.docx")
                return;
            device.Unplug();
            throw new StorageIoException(IoErrorKind.Other, 3, "The system cannot find the path specified.");
        });

        Assert.False(result.Evidence.ExistingFilesChanged);
        Assert.Equal(Verdict.ConnectionProblemSuspected, result.Verdict.Verdict);
    }

    [Fact]
    public async Task A_drive_that_stops_answering_while_its_files_are_compared_is_a_connection_problem()
    {
        var result = await WithAFileAsync(device => device.OpenErrors["notes.docx"] =
            new StorageIoException(IoErrorKind.DeviceRemoved, 121, "The semaphore timeout period has expired."));

        Assert.Equal(Verdict.ConnectionProblemSuspected, result.Verdict.Verdict);
        Assert.Equal(result.Evidence.WrittenBytes, result.Evidence.VerifiedBytes);
        Assert.False(result.Evidence.ExistingFilesChanged);
    }

    [Fact]
    public async Task The_users_data_never_reaches_the_journal()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        var diary = device.AddExistingFile("diary.txt", 100 * 4096, seed: 3);

        await RunAsync(device, host);

        string journal = File.ReadAllText(host.JournalPath).Replace(@"\u002B", "+"); // JSON may escape Base64's '+'
        Assert.DoesNotContain("diary", journal);
        for (int block = 0; block < diary.Length; block += 4096)
            Assert.DoesNotContain(Convert.ToBase64String(diary, block, 30), journal);
    }

    [Fact]
    public async Task At_most_20_000_files_are_looked_at()
    {
        using var host = new HostFolder();
        int listed = 0;
        var device = new SimulatedDevice(64 * MiB) { Listing = () => listed++ };
        for (int i = 0; i < 20_100; i++)
            device.AddExistingFile($"{i}.txt", 0);

        var result = await RunAsync(device, host);

        Assert.Equal(20_000, listed);
        Assert.Equal(Verdict.PassedCapacityConfirmed, result.Verdict.Verdict);
    }

    [Theory]
    [InlineData(IoErrorKind.FileSystemCorrupt, 1392, Verdict.PassedCapacityNotChecked)]
    [InlineData(IoErrorKind.DeviceRemoved, 1167, Verdict.ConnectionProblemSuspected)]
    public async Task An_error_while_listing_files_ends_the_test_only_if_the_drive_is_gone(IoErrorKind kind, int code, Verdict verdict)
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB) { Listing = () => throw new StorageIoException(kind, code, "") };
        device.AddExistingFile("notes.docx", 4 * MiB);

        var result = await RunAsync(device, host);

        Assert.Equal(verdict, result.Verdict.Verdict);
    }

    [Fact]
    public async Task Stop_while_listing_files_ends_the_test_before_anything_is_written()
    {
        using var host = new HostFolder();
        using var cts = new CancellationTokenSource();
        var device = new SimulatedDevice(64 * MiB) { Listing = cts.Cancel };
        device.AddExistingFile("notes.docx", 4 * MiB);

        var result = await RunAsync(device, host, ct: cts.Token);

        Assert.Equal(InterruptReason.Cancelled, result.Verdict.InterruptReason);
        Assert.Empty(device.FolderNames);
    }

    [Fact]
    public async Task Card_swapped_while_its_files_are_listed_gets_no_writes()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        device.Listing = device.SwapCard;
        device.AddExistingFile("notes.docx", 4 * MiB);

        var result = await RunAsync(device, host);

        Assert.Equal(InterruptReason.DeviceChanged, result.Verdict.InterruptReason);
        Assert.Equal(0, device.BytesWritten);
        Assert.Empty(device.FolderNames);
    }

    // ---- Following a test (design §7)

    sealed class Observer : IFullTestObserver
    {
        public List<(TestPhase Phase, long Done, long Total)> Steps { get; } = [];
        public List<(TestPhase Phase, SpeedSlice Slice)> Slices { get; } = [];
        public InterruptReason? StopReason { get; set; }
        public Action<TestPhase, long, long>? OnProgress { get; init; }

        public void Progress(TestPhase phase, long done, long total)
        {
            Steps.Add((phase, done, total));
            OnProgress?.Invoke(phase, done, total);
        }

        public void Slice(TestPhase phase, SpeedSlice slice) => Slices.Add((phase, slice));
    }

    [Fact]
    public async Task The_observer_sees_every_phase_reach_its_total_and_every_slice()
    {
        using var host = new HostFolder();
        var device = new SimulatedDevice(64 * MiB);
        var observer = new Observer();

        var result = await FullTestRunner.RunAsync(device, Request(device, host), Small, observer: observer);

        long tested = result.Evidence.VerifiedBytes;
        Assert.Equal((TestPhase.Write, tested, tested), observer.Steps.Last(s => s.Phase == TestPhase.Write));
        Assert.Equal((TestPhase.Verify, tested, tested), observer.Steps.Last(s => s.Phase == TestPhase.Verify));
        Assert.Contains(observer.Steps, s => s.Phase == TestPhase.EarlyCheck && s.Total == Small.EarlyCheckSamples);
        Assert.Equal(result.Speed.WriteSlices, observer.Slices.Where(s => s.Phase == TestPhase.Write).Select(s => s.Slice));
        Assert.Equal(result.Speed.ReadSlices, observer.Slices.Where(s => s.Phase == TestPhase.Verify).Select(s => s.Slice));
    }

    [Fact]
    public async Task A_stop_reason_makes_the_result_interrupted_even_with_errors()
    {
        using var host = new HostFolder();
        // Unplugged during sleep: the errors around the resume aren't counted against the drive (design §5.4).
        var device = new SimulatedDevice(64 * MiB) { DisconnectAfterBytesWritten = 30 * MiB };
        var observer = new Observer { StopReason = InterruptReason.PcSlept };

        var result = await FullTestRunner.RunAsync(device, Request(device, host), Small, observer: observer);

        Assert.True(result.Evidence.DeviceRemoved);
        Assert.Equal(Verdict.Interrupted, result.Verdict.Verdict);
        Assert.Equal(InterruptReason.PcSlept, result.Verdict.InterruptReason);
        Assert.Equal(InterruptReason.PcSlept, JournalStore.Load(host.JournalPath).Result?.Verdict.InterruptReason);
    }
}
