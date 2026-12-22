using FlashProof.Core;

namespace FlashProof.Windows.Tests;

// Design §5.1: which disks may be full-tested, and the verdict for those that can't.
public class EligibilityTests
{
    const long GB = 1_000_000_000;

    internal static readonly SystemFacts Pc = new(@"\Device\HarddiskVolume1", new HashSet<string>(["C:"], StringComparer.OrdinalIgnoreCase), WritePolicy.None);

    internal static VolumeInfo Ventoy(string fileSystem = "exFAT", bool readOnly = false, long free = 60 * GB, int extents = 1, long length = 61 * GB, bool bitLocker = false) =>
        new(@"\\?\Volume{0f0e0d0c-0000-4000-8000-000000000001}\", @"\Device\HarddiskVolume7", ["E:"], extents, 1 << 20, length,
            fileSystem, "Ventoy", 0x4E210000, readOnly, free, fileSystem == "" ? 1005 : 0, bitLocker);

    internal static readonly VolumeInfo Efi = new(@"\\?\Volume{1a2b3c4d-0000-0000-0000-20510e000000}\", @"\Device\HarddiskVolume8", [], 1, 61 * GB + (1 << 20), 32 << 20,
        "FAT", "VTOYEFI", 0x1B438741, false, 1 << 20, 0, false);

    internal static DiskInfo SanDisk(int bus = DeviceDescriptor.BusTypeUsb, bool removable = true, bool media = true, bool writeProtected = false, params VolumeInfo[] volumes) =>
        new(new DiskCandidate(@"USBSTOR\DISK&VEN_USB&PROD_SANDISK_3.2GEN1\0001", @"\\?\usbstor#disk#0001#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}", "USB SanDisk 3.2Gen1 USB Device"),
            2, new DeviceDescriptor("USB", "SanDisk 3.2Gen1", "1.00", "0001", bus, removable), null, media, 61_524_148_224, 512, writeProtected, "MBR:1A2B3C4D",
            volumes.Length > 0 ? volumes : [Ventoy(), Efi]);

    static void AssertCantTest(CantTestReason reason, VerdictResult? result)
    {
        Assert.Equal(Verdict.CantTest, result?.Verdict);
        Assert.Equal(reason, result?.CantTestReason);
    }

    [Fact]
    public void A_removable_USB_drive_with_an_exFAT_volume_is_ready()
    {
        Assert.Null(Eligibility.Check(SanDisk(), Pc));
        Assert.Equal("Ventoy", Eligibility.TestVolume(SanDisk())?.Label);
    }

    [Fact]
    public void The_test_volume_is_the_largest_with_a_supported_file_system()
    {
        var small = Ventoy(length: 1 * GB) with { Label = "small" };
        var raw = Ventoy("", length: 100 * GB) with { Label = "raw" };

        Assert.Equal("small", Eligibility.TestVolume(SanDisk(volumes: [Efi, raw, small]))?.Label);
    }

    [Theory]
    [InlineData(DeviceDescriptor.BusTypeUsb, CantTestReason.ExternalSsdOrHardDrive)]
    [InlineData(DeviceDescriptor.BusTypeSd, CantTestReason.EmbeddedStorage)]
    [InlineData(DeviceDescriptor.BusTypeMmc, CantTestReason.EmbeddedStorage)]
    public void Fixed_media_is_not_supported(int bus, CantTestReason reason)
    {
        AssertCantTest(reason, Eligibility.Check(SanDisk(bus, removable: false), Pc));
    }

    [Fact]
    public void Other_bus_types_are_not_supported()
    {
        AssertCantTest(CantTestReason.UnsupportedDevice, Eligibility.Check(SanDisk(bus: 17 /* NVMe */), Pc));
    }

    [Fact]
    public void A_disk_holding_the_system_partition_or_a_protected_letter_is_refused()
    {
        var system = Pc with { SystemPartitionDevice = Efi.DeviceName };
        var windows = Pc with { ProtectedLetters = new HashSet<string>(["C:", "E:"]) };

        AssertCantTest(CantTestReason.HoldsSystemFiles, Eligibility.Check(SanDisk(), system));
        AssertCantTest(CantTestReason.HoldsSystemFiles, Eligibility.Check(SanDisk(), windows));
    }

    [Fact]
    public void A_reader_without_a_card_says_so()
    {
        Assert.Equal(Verdict.NoCardInReader, Eligibility.Check(SanDisk(media: false, volumes: []) with { Volumes = [] }, Pc)?.Verdict);
    }

    [Fact]
    public void A_policy_is_blamed_before_the_device()
    {
        var denied = Pc with { Policy = WritePolicy.None with { RemovableDisksDenyWrite = true } };
        var protectedByRegistry = Pc with { Policy = WritePolicy.None with { StorageWriteProtect = true } };

        Assert.Equal(Verdict.WritingBlockedByWindows, Eligibility.Check(SanDisk(writeProtected: true), denied)?.Verdict);
        Assert.Equal(Verdict.WritingBlockedByWindows, Eligibility.Check(SanDisk(writeProtected: true), protectedByRegistry)?.Verdict);
    }

    [Fact]
    public void BitLocker_policy_blocks_only_the_volumes_it_made_read_only()
    {
        var bitLocker = Pc with { Policy = WritePolicy.None with { BitLockerDenyWrite = true } };

        Assert.Equal(Verdict.WritingBlockedByWindows, Eligibility.Check(SanDisk(volumes: [Ventoy(readOnly: true)]), bitLocker)?.Verdict);
        Assert.Null(Eligibility.Check(SanDisk(), bitLocker));
    }

    [Fact]
    public void A_device_or_volume_that_refuses_writes_is_write_protected()
    {
        Assert.Equal(Verdict.WriteProtected, Eligibility.Check(SanDisk(writeProtected: true), Pc)?.Verdict);
        Assert.Equal(Verdict.WriteProtected, Eligibility.Check(SanDisk(volumes: [Ventoy(readOnly: true)]), Pc)?.Verdict);
    }

    [Fact]
    public void Volume_must_be_one_range_inside_the_disk()
    {
        AssertCantTest(CantTestReason.VolumeSpansDisks, Eligibility.Check(SanDisk(volumes: [Ventoy(extents: 2)]), Pc));
        AssertCantTest(CantTestReason.VolumeLargerThanDisk, Eligibility.Check(SanDisk(volumes: [Ventoy(length: 128 * GB)]), Pc));
    }

    [Theory]
    [InlineData("")]
    [InlineData("FAT")]
    [InlineData("ReFS")]
    public void Unsupported_or_missing_file_systems_cant_be_tested(string fileSystem)
    {
        AssertCantTest(CantTestReason.NoFileSystem, Eligibility.Check(SanDisk(volumes: [Ventoy(fileSystem)]), Pc));
    }

    [Theory]
    [InlineData(5)]    // ERROR_ACCESS_DENIED
    [InlineData(21)]   // ERROR_NOT_READY
    [InlineData(32)]   // ERROR_SHARING_VIOLATION
    [InlineData(1110)] // ERROR_MEDIA_CHANGED
    [InlineData(1117)] // ERROR_IO_DEVICE
    [InlineData(1393)] // ERROR_DISK_CORRUPT
    public void A_volume_Windows_failed_to_read_is_never_called_unformatted(int error)
    {
        AssertCantTest(CantTestReason.CouldNotRead, Eligibility.Check(SanDisk(volumes: [Ventoy("") with { Error = error }]), Pc));
    }

    [Fact]
    public void A_failed_free_space_call_is_not_a_full_drive()
    {
        AssertCantTest(CantTestReason.CouldNotRead, Eligibility.Check(SanDisk(volumes: [Ventoy(free: 0) with { Error = 21 }]), Pc));
    }

    [Fact]
    public void A_disk_with_no_volume_has_no_file_system()
    {
        AssertCantTest(CantTestReason.NoFileSystem, Eligibility.Check(SanDisk() with { Volumes = [] }, Pc));
    }

    [Fact]
    public void A_locked_BitLocker_volume_says_so()
    {
        AssertCantTest(CantTestReason.BitLockerLocked, Eligibility.Check(SanDisk(volumes: [Ventoy("", bitLocker: true)]), Pc));
        // Windows' own answer (FVE_E_LOCKED_VOLUME) is enough when the signature can't be read.
        AssertCantTest(CantTestReason.BitLockerLocked, Eligibility.Check(SanDisk(volumes: [Ventoy("") with { Error = unchecked((int)0x8031_0000) }]), Pc));
    }

    [Fact]
    public void Less_than_256_MiB_free_cant_be_tested()
    {
        AssertCantTest(CantTestReason.NotEnoughFreeSpace, Eligibility.Check(SanDisk(volumes: [Ventoy(free: (256L << 20) - 1)]), Pc));
        Assert.Null(Eligibility.Check(SanDisk(volumes: [Ventoy(free: 256L << 20)]), Pc));
    }
}

public class DeviceScanTests
{
    [Theory]
    [InlineData(true, @"USBSTOR\DISK&VEN_USB&PROD_SANDISK_3.2GEN1&REV_1.00\0401&0", @"USB\VID_0781&PID_5581\0401")]
    [InlineData(true, @"SD\VID_03&OID_5344&PID_SL64G&REV_8.0\5&1A2B&0&0", @"PCI\VEN_8086&DEV_9DC4")]
    [InlineData(true, @"SCSI\DISK&VEN_SAMSUNG&PROD_PORTABLE_SSD\8&1234&0&000000", @"USB\VID_04E8&PID_4001\S5X")]
    [InlineData(false, @"SCSI\DISK&VEN_NVME&PROD_SAMSUNG_SSD_980\5&2DEF&0&000000", @"PCI\VEN_144D&DEV_A809", @"ACPI\PNP0A08\0")]
    [InlineData(false, @"SCSI\DISK&VEN_MSFT&PROD_VIRTUAL_DISK\2&1F4ADFFE&0&000001", @"ROOT\VHDMP\0000")]
    [InlineData(false, @"SCSI\DISK&VEN_NVME&PROD_SSD\7&AB&0&000000", @"USB4\ROUTER\0", @"PCI\VEN_8086&DEV_9A1B")]
    public void Only_disks_on_USB_or_an_SD_host_are_candidates(bool candidate, params string[] selfAndAncestors)
    {
        Assert.Equal(candidate, DeviceScan.IsCandidate(selfAndAncestors));
    }

    [Fact]
    public void SD_must_be_the_disk_itself_not_an_ancestor()
    {
        Assert.False(DeviceScan.IsCandidate([@"SCSI\DISK&VEN_X\1", @"SD\SOMETHING\2"]));
    }

    static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    static UsbDevice Usb(string id, string? service, string deviceId, int problem = 0, bool hasChild = false, double? pluggedInFor = 3600) =>
        new(id, service, [deviceId], problem, hasChild, pluggedInFor is { } seconds ? Now.AddSeconds(-seconds) : null);

    [Theory]
    [InlineData(@"USB\VID_05DC&PID_A838\0110111045700006", "USBSTOR", @"USB\Class_08&SubClass_06&Prot_50", 43)]
    [InlineData(@"USB\VID_0781&PID_5588\0401", "UASPStor", @"USB\Class_08&SubClass_06&Prot_62", 10)]
    [InlineData(@"USB\VID_0781&PID_5588\0401", null, @"USB\Class_08&SubClass_06&Prot_50", 28)] // no driver
    [InlineData(@"USBSTOR\DISK&VEN_USB&PROD_SANDISK_3.2GEN1\0401&0", "disk", "GenDisk", 22)]
    public void USB_storage_with_a_problem_code_is_listed(string id, string? service, string deviceId, int problem)
    {
        Assert.True(DeviceScan.IsProblem(Usb(id, service, deviceId, problem), Now));
    }

    // The dead Lexar gave "Set Address Failed" (code 43) on one port: Windows can't tell what such a device is.
    [Theory]
    [InlineData(@"USB\VID_0000&PID_0004\5&1A2B&0&3", @"USB\SET_ADDRESS_FAILURE")]
    [InlineData(@"USB\VID_0000&PID_0002\5&1A2B&0&3", @"USB\DEVICE_DESCRIPTOR_FAILURE")]
    [InlineData(@"USB\VID_0000&PID_0000\5&1A2B&0&3", "")]
    [InlineData(@"USB\VID_05DC&PID_A838\5&1A2B&0&3", @"USB\CONFIG_DESCRIPTOR_FAILURE")]
    [InlineData(@"USB\VID_05DC&PID_A838\5&1A2B&0&3", @"USB\UNKNOWN")]
    public void A_USB_device_Windows_couldnt_identify_is_listed(string id, string deviceId)
    {
        Assert.True(DeviceScan.IsProblem(Usb(id, null, deviceId, problem: 43), Now));
    }

    [Theory]
    [InlineData(@"USB\VID_046D&PID_0825&MI_00\6&1&0", "usbvideo", @"USB\Class_0E&SubClass_03&Prot_00", 10)] // a webcam
    [InlineData(@"USB\VID_04A9&PID_1823\1", null, @"USB\Class_07&SubClass_01&Prot_02", 28)]                // a printer
    [InlineData(@"USB\VID_27C6&PID_538C\1", null, @"USB\Class_FF&SubClass_00&Prot_00", 22)]                // a fingerprint reader
    public void Other_USB_devices_with_a_problem_code_are_not_listed(string id, string? service, string deviceId, int problem)
    {
        Assert.False(DeviceScan.IsProblem(Usb(id, service, deviceId, problem), Now));
    }

    [Theory]
    [InlineData(false, 0.0)]
    [InlineData(false, 9.9)]
    [InlineData(true, 10.0)]
    [InlineData(true, -18000.0)] // the PC's clock was wrong when it was plugged in
    [InlineData(true, null)]
    public void USB_storage_without_a_disk_is_listed_only_once_it_has_had_time_to_start(bool listed, double? pluggedInFor)
    {
        const string Id = @"USB\VID_05DC&PID_A838\0110111045700006", Storage = @"USB\Class_08&SubClass_06&Prot_50";

        Assert.Equal(listed, DeviceScan.IsProblem(Usb(Id, "USBSTOR", Storage, pluggedInFor: pluggedInFor), Now));
        Assert.False(DeviceScan.IsProblem(Usb(Id, "USBSTOR", Storage, hasChild: true, pluggedInFor: pluggedInFor), Now));
        Assert.Equal(!listed, DeviceScan.IsStarting(Usb(Id, "USBSTOR", Storage, pluggedInFor: pluggedInFor), Now)); // the scan waits for it
        Assert.False(DeviceScan.IsStarting(Usb(Id, "USBSTOR", Storage, hasChild: true, pluggedInFor: pluggedInFor), Now));
        Assert.False(DeviceScan.IsStarting(Usb(Id, "USBSTOR", Storage, problem: 43, pluggedInFor: pluggedInFor), Now));
    }

    [Fact]
    public void Healthy_devices_that_arent_run_by_the_USB_storage_driver_are_not_listed()
    {
        Assert.False(DeviceScan.IsProblem(Usb(@"USBSTOR\DISK&VEN_USB&PROD_SANDISK_3.2GEN1\0401&0", "disk", "GenDisk"), Now));
        Assert.False(DeviceScan.IsProblem(Usb(@"USB\VID_0BDA&PID_0129\1", "WinUSB", @"USB\Class_08&SubClass_06&Prot_50"), Now));
    }

    [Fact]
    public void A_drive_that_fails_to_read_gets_one_more_try()
    {
        int reads = 0;
        int Read(int failures) => ++reads <= failures ? throw new StorageIoException(IoErrorKind.DeviceRemoved, 1110, "media changed") : reads;

        Assert.Equal(2, WindowsDevices.ReadTwice(() => Read(failures: 1), TimeSpan.Zero));
        reads = 0;
        Assert.Throws<StorageIoException>(() => WindowsDevices.ReadTwice(() => Read(failures: 2), TimeSpan.Zero));
        Assert.Equal(2, reads);
    }

    [Fact]
    public void Folders_of_earlier_tests_are_found_at_the_root_only()
    {
        string root = Path.Combine(Path.GetTempPath(), "FlashProofTests", Guid.NewGuid().ToString("N"));
        Assert.Empty(DeviceScan.FindTestFolders(root) ?? []); // a drive that can't be read isn't an error
        Directory.CreateDirectory(Path.Combine(root, "FlashProof-20261112-140512-9f3a"));
        Directory.CreateDirectory(Path.Combine(root, "FlashProof-20261113-205336-d3c2"));
        Directory.CreateDirectory(Path.Combine(root, "Photos", "FlashProof-copy"));
        Directory.CreateDirectory(Path.Combine(root, "FlashProof-main")); // the user's own: a copy of the source code
        File.WriteAllText(Path.Combine(root, "FlashProof-win-x64.exe"), "");
        try
        {
            Assert.Equal(["FlashProof-20261112-140512-9f3a", "FlashProof-20261113-205336-d3c2"], (DeviceScan.FindTestFolders(root) ?? []).Order());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_changed_volume_serial_counts_even_if_the_free_space_couldnt_be_read()
    {
        var disk = EligibilityTests.SanDisk();
        var confirmed = new VolumeIdentity(disk.Device.InstanceId, "USB SanDisk 3.2Gen1", "0001", disk.Size, 512, 512, Now, 1, disk.PartitionTableId,
            disk.Volumes[0].GuidPath, disk.Volumes[0].Serial);
        DiskInfo With(VolumeInfo volume) => disk with { Volumes = [volume] };
        var volume = disk.Volumes[0];

        Assert.False(DeviceScan.LayoutChanged(disk, confirmed));
        Assert.True(DeviceScan.LayoutChanged(disk with { PartitionTableId = "MBR:00000000" }, confirmed));
        Assert.True(DeviceScan.LayoutChanged(With(volume with { Serial = 1 }), confirmed));
        Assert.True(DeviceScan.LayoutChanged(With(volume with { Serial = 1, FreeBytes = 0, Error = 21 }), confirmed));
        Assert.False(DeviceScan.LayoutChanged(With(volume with { Serial = 0, FileSystem = "", Error = 21 }), confirmed)); // no serial was read
    }

    [Fact]
    public void Drive_letters_are_taken_from_paths_and_page_files()
    {
        var letters = SystemFacts.LettersOf([@"C:", @"C:\Windows", @"\??\D:\pagefile.sys", @"\\?\e:\x", @"\\server\share\app", null]);

        Assert.Equal(["C:", "D:", "E:"], letters.Order());
    }

    [Fact]
    public void Multi_strings_are_split_at_nulls()
    {
        Assert.Equal(["a", "bc"], Pnp.SplitMultiString("a\0bc\0\0"));
        Assert.Empty(Pnp.SplitMultiString("\0"));
    }
}
