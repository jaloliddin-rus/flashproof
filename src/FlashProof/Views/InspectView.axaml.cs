using Avalonia.Controls;
using Avalonia.Threading;

namespace FlashProof.Views;

public partial class InspectView : UserControl
{
    public InspectView()
    {
        InitializeComponent();
        // A read's progress is in the bar, but its result is in the page, which may be scrolled elsewhere.
        ReadResult.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && ReadResult.IsVisible)
                Dispatcher.UIThread.Post(() => ReadResult.BringIntoView(), DispatcherPriority.Background);
        };
    }
}
