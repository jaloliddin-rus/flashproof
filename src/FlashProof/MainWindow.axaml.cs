using System.Text;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FlashProof.ViewModels;

namespace FlashProof;

public partial class MainWindow : Window, IUserFiles
{
    const uint DeviceChange = 0x219; // WM_DEVICECHANGE

    readonly DispatcherTimer devicesChanged = new() { Interval = TimeSpan.FromSeconds(1) };
    (TextBlock Block, string? Text)[] spoken = [];

    static MainWindow() => GotFocusEvent.AddClassHandler<TextBlock>((_, e) => e.Handled = true); // so the page doesn't scroll to a text that gets the focus

    public MainWindow()
    {
        InitializeComponent();
        LayoutUpdated += (_, _) => SpeakNews();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsActiveProperty)
                SpeakNews();
        };
        // Windows tells every window when a device comes or goes. One stick brings several of these messages, so the drive
        // list looks again when there was none for a second.
        Win32Properties.AddWndProcHookCallback(this, OnWindowMessage);
        devicesChanged.Tick += (_, _) =>
        {
            if (DataContext is not MainViewModel main || main.DevicesChanged())
                devicesChanged.Stop();
        };
    }

    nint OnWindowMessage(nint window, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == DeviceChange)
        {
            devicesChanged.Stop();
            devicesChanged.Start();
        }
        return 0;
    }

    /// <summary>
    /// Tells a screen reader what is new. It says the text that gets the keyboard focus, and Avalonia (12.1.4) has no other
    /// sure way to reach it. So the focus goes to the last heading or "spoken" text (App.axaml) that appeared or changed, or,
    /// when what had the focus is gone (a button that was pressed), to the last one there is. Nothing of it shows, and Enter
    /// and Space do nothing there.
    /// </summary>
    void SpeakNews()
    {
        // Avalonia (12.1.4) forgets where a control belongs once it was hidden: when it's shown again, a screen reader hears
        // nothing from it. Reading its parent's children puts it back.
        foreach (var control in this.GetVisualDescendants().OfType<Control>())
            ControlAutomationPeer.FromElement(control)?.GetChildren();
        if (!IsActive || FocusManager?.GetFocusedElement() is Button { IsPressed: true })
            return; // it's still new when the user comes back, or lets go of the button: without the focus, its click would be lost
        var texts = this.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Focusable && t.IsEffectivelyVisible).Select(t => (Block: t, t.Text)).ToArray();
        var next = texts.Except(spoken).LastOrDefault().Block ?? (FocusManager?.GetFocusedElement() is null ? texts.LastOrDefault().Block : null);
        spoken = texts;
        next?.Focus();
    }

    /// <summary>
    /// Before the window first shows: no larger than the screen has room for, or the buttons at its bottom open under the
    /// taskbar (a 1080p laptop at Windows' usual 150% has 1280 x 672 left). The title bar and the borders need about 40.
    /// </summary>
    public void FitTo(double width, double height)
    {
        (width, height) = (width - 40, height - 40);
        (MinWidth, MinHeight) = (Math.Min(MinWidth, width), Math.Min(MinHeight, height));
        (Width, Height) = (Math.Min(Width, width), Math.Min(Height, height));
    }

    /// <summary>Page Up and Page Down scroll the screen from anywhere: the buttons in the bar aren't inside the part that scrolls.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key is not (Key.PageUp or Key.PageDown) || this.FindDescendantOfType<ScrollViewer>() is not { } page)
            return;
        if (e.Key == Key.PageUp)
            page.PageUp();
        else
            page.PageDown();
        e.Handled = true;
    }

    /// <summary>During a test the window asks before closing. Windows shutting down isn't asked about: the test then ends as "app closed".</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (e.CloseReason != WindowCloseReason.OSShutdown && DataContext is MainViewModel main && !main.CanClose())
        {
            e.Cancel = true;
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        }
        base.OnClosing(e);
    }

    public async Task CopyAsync(string text)
    {
        if (Clipboard is not { } clipboard)
            return;
        await clipboard.SetTextAsync(text);
        try
        {
            await clipboard.FlushAsync(); // Windows keeps the text itself, so it can still be pasted after FlashProof closes
        }
        catch (Exception)
        {
            // the text was copied; it only won't outlive the app
        }
    }

    /// <summary>Saves where the user chooses, as UTF-8 text.</summary>
    public async Task<string?> SaveAsync(string suggestedName, string text)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = suggestedName,
            DefaultExtension = "txt",
            FileTypeChoices = [new FilePickerFileType("Text") { Patterns = ["*.txt"] }],
        });
        if (file is null)
            return null;
        await using var stream = await file.OpenWriteAsync();
        await using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true))
            await writer.WriteAsync(text);
        if (stream.CanSeek)
            stream.SetLength(stream.Position); // a shorter report over a longer file leaves nothing behind
        return file.Name;
    }
}
