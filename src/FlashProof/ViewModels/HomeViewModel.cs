using System.Text.RegularExpressions;
using FlashProof.Coordination;
using FlashProof.Windows;

namespace FlashProof.ViewModels;

/// <summary>The drive list (design §5.1): every USB, SD and MMC disk, and USB devices that failed, each with its status.</summary>
public sealed class HomeViewModel : Screen
{
    readonly MainViewModel main;
    bool lookingAgain;

    public HomeViewModel(MainViewModel main)
    {
        this.main = main;
        RefreshCommand = new Command(main.ShowHome);
        Cards = BuildCards();
    }

    public Command RefreshCommand { get; }

    public IReadOnlyList<DeviceCard> Cards { get; private set; }

    /// <summary>A scan the user asked for. While the list only looks again, it stays as it is.</summary>
    public bool IsScanning => main.Coordinator.State == CoordinatorState.Scanning && !lookingAgain;

    public bool CanRefresh => !IsScanning;

    public bool ShowNoDrives => !IsScanning && main.Coordinator.Devices is not null && Cards.Count == 0;

    public string? Error => main.Coordinator.Error is { } e && !IsScanning ? e.Text : null;

    public void LookAgain()
    {
        lookingAgain = true;
        main.Coordinator.Scan();
    }

    public override void Update()
    {
        var cards = BuildCards();
        if (!cards.Select(c => c.Look).SequenceEqual(Cards.Select(c => c.Look))) // the same cards stay, so a button keeps the keyboard focus
            Cards = cards;
        base.Update();
    }

    List<DeviceCard> BuildCards()
    {
        if (IsScanning || main.Coordinator.Devices is not { } found)
            return [];
        return
        [
            .. found.Devices.Select(d => new DeviceCard(d, () => main.ShowInspect(Latest(d)), () => main.ShowConfirm(Latest(d), main.ShowHome), () => main.ShowDelete(Latest(d)))),
            .. found.ProblemDevices.Select(p => new DeviceCard(p)),
        ];
    }

    /// <summary>The drive as the last scan found it: a card can stay while its drive was unplugged and plugged back in.</summary>
    ScannedDevice Latest(ScannedDevice device) =>
        main.Coordinator.Devices?.Devices.FirstOrDefault(d => d.Device.InstanceId == device.Device.InstanceId) ?? device;
}

/// <summary>One drive on the home screen.</summary>
public sealed partial class DeviceCard
{
    readonly string id;

    public DeviceCard(ScannedDevice device, Action inspect, Action test, Action delete)
    {
        id = device.Device.InstanceId;
        Name = DisplayName(device);
        (Status, Advice) = Text.DeviceStatus(device);
        if (device.Failure is { } failure)
            Advice = $"{Advice} ({failure})";
        if (device.Report?.Disk is { MediaPresent: true } disk)
            Summary = Text.CardSummary(disk.Size, Eligibility.TestVolume(disk));
        IsReady = device.Status is null && device.Identity is not null;
        CanInspect = device.Report is not null;
        CanDelete = device.DeletableFolders?.Count > 0;
        InspectCommand = new Command(inspect);
        TestCommand = new Command(test);
        DeleteCommand = new Command(delete);
    }

    public DeviceCard(ProblemDevice device)
    {
        id = device.InstanceId;
        Name = Clean(device.Name);
        (Status, Advice) = Text.ProblemDeviceStatus(device.ProblemCode);
    }

    public string Name { get; }
    public string Summary { get; } = "";
    public string Status { get; }
    public string Advice { get; }
    public bool IsReady { get; }
    public bool IsNotWorking => Status == Text.StatusNotWorking;
    public bool CanInspect { get; }

    /// <summary>An earlier test's files are on it, and FlashProof can delete them.</summary>
    public bool CanDelete { get; }

    public Command? InspectCommand { get; }
    public Command? TestCommand { get; }
    public Command? DeleteCommand { get; }

    /// <summary>The device, and everything the card shows.</summary>
    public object Look => (id, Name, Summary, Status, Advice, IsReady, CanInspect, CanDelete);

    // For a screen reader: the buttons read the same on every drive.
    public string InspectName => Text.ButtonFor(Text.Inspect, Name, Summary);
    public string TestName => Text.ButtonFor(Text.FullTest, Name, Summary);
    public string DeleteName => Text.ButtonFor(Text.DeleteTestFiles, Name, Summary);

    /// <summary>
    /// "SanDisk 3.2Gen1" rather than Windows' " USB  SanDisk 3.2Gen1 USB Device": the drive's own vendor and product,
    /// leaving out placeholder vendors; Windows' name, tidied, when the drive gave none.
    /// </summary>
    public static string DisplayName(ScannedDevice device)
    {
        var d = device.Report?.Disk.Descriptor;
        string product = d?.Product.Trim() ?? "";
        if (product.Length == 0)
            return Clean(device.Device.Name);
        string vendor = d!.Vendor.Trim();
        bool placeholder = vendor.Length == 0 || PlaceholderVendors.Contains(vendor) || product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase);
        return placeholder ? product : $"{vendor} {product}";
    }

    static readonly HashSet<string> PlaceholderVendors = new(["USB", "Generic", "Generic-", "Mass", "Mass Storage"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Windows' friendly name without its extra spaces and the " USB Device" ending.</summary>
    static string Clean(string name)
    {
        string tidy = Spaces().Replace(name.Trim(), " ");
        return tidy.EndsWith(" USB Device", StringComparison.OrdinalIgnoreCase) ? tidy[..^" USB Device".Length] : tidy;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
