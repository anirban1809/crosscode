using System.Windows.Automation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Crosscode;

/// <summary>The open files, above the code. Clicking one shows it.</summary>
public sealed class FileTabBar : View
{
    /// <summary>What Windows reports when the mouse wheel turns one step.</summary>
    private const double WheelStep = 120;
    private const double DistancePerStep = 60;

    public FileTabBar()
    {
        Stack tabs = Ui.Row(4);
        tabs.ForEach(() => App.Model.Code.Tabs.Paths, path => path, path => new FileTab(path.Value));
        var scroller = new ScrollViewer
        {
            Content = tabs, Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        scroller.PreviewMouseWheel += (_, wheel) =>
        {
            double steps = wheel.Delta / WheelStep;
            scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - steps * DistancePerStep);
            wheel.Handled = true;
        };
        Child = scroller;
    }
}

internal sealed class FileTab : View
{
    private const double TabHeight = 32;
    private const double CloseButtonWidth = 20;
    /// <summary>A very long file name must not push all other tabs out of sight.</summary>
    private const double LargestTextWidth = 220;

    private readonly string path;
    private readonly State<bool> isHovered = new(false);

    private static CodeBrowser Code => App.Model.Code;

    private bool IsSelected => path == Code.OpenPath;
    private bool HasUnsavedEdits => IsSelected && Code.HasUnsavedEdits;

    public FileTab(string path)
    {
        this.path = path;
        Button button = Buttons.Plain(MakeLabel(), () => Code.Open(path)).Named(path);
        button.Watch(shown => AutomationProperties.SetItemStatus(shown, SpokenStatus()));
        Border tab = Ui.Box(Ui.Layers(button, MakeCloseButton()), 7).TrackHover(isHovered);
        tab.Watch(box =>
        {
            ThemeColor normalColor = isHovered.Value ? Theme.Hover : Theme.Clear;
            box.Background(IsSelected ? Theme.Selected : normalColor);
        });
        Child = tab.Tip(() => HasUnsavedEdits ? $"{path}\nNot saved yet. Press Ctrl+S to save." : path)
            .RightClickMenu(MakeMenu);
        this.OnChange(() => IsSelected, _ => ScrollToSelected());
        Loaded += (_, _) => ScrollToSelected();
    }

    private void ScrollToSelected()
    {
        if (IsSelected)
        {
            // A new tab has no place yet at this moment.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => BringIntoView());
        }
    }

    private string SpokenStatus()
    {
        if (HasUnsavedEdits)
        {
            return "Selected, not saved yet";
        }
        return IsSelected ? "Selected" : "";
    }

    private Border MakeLabel()
    {
        TextBlock name = Ui.Text(FileTree.NameOf(path), 13);
        name.Watch(text =>
        {
            text.Weight(IsSelected ? FontWeights.Medium : FontWeights.Normal);
            text.Foreground(IsSelected ? Theme.Ink : Theme.Soft);
        });
        Dynamic folder = Dynamic.When(
            () => Code.Tabs.SharesItsName(path),
            () => new StartTrimmedText(FileTree.FolderPathOf(path), 12, Theme.Faint));
        Stack texts = Ui.Row(6, name.Shrinks(), folder.Shrinks()).MaxWidth(LargestTextWidth);
        // The close button lies on top of the space at the right.
        return Ui.Box(Ui.Row(5, new FileIcon(path), texts)).Background(Theme.Clear)
            .Padding(7, 0, CloseButtonWidth + 8, 0).Sized(height: TabHeight);
    }

    private Button MakeCloseButton()
    {
        const double dotSize = 7;
        Dynamic mark = Dynamic.Show<bool>(
            () => HasUnsavedEdits && !isHovered.Value,
            isDot => isDot
                ? new Ellipse { Width = dotSize, Height = dotSize }.Fill(Theme.Soft)
                : Ui.Icon("xmark", 9, 1.8).Foreground(Theme.Soft));
        mark.Align(HorizontalAlignment.Center, VerticalAlignment.Center);
        Border area = Ui.Box(mark).Background(Theme.Clear).Sized(CloseButtonWidth, CloseButtonWidth);
        return Buttons.Plain(area, () => Code.Close(path)).Named($"Close {FileTree.NameOf(path)}")
            .Margin(0, 0, 5, 0).Align(HorizontalAlignment.Right, VerticalAlignment.Center)
            .Watch(button => button.Opacity = IsSelected || isHovered.Value ? 1 : 0);
    }

    private List<MenuItem> MakeMenu()
    {
        List<MenuItem> items = [new MenuItem("Close", () => Code.Close(path))];
        if (Code.Tabs.Paths.Count > 1)
        {
            items.Add(new MenuItem("Close other files", () => Code.CloseOthers(path)));
        }
        items.Add(MenuItem.Line());
        items.Add(new MenuItem("Copy file path", () => TextClipboard.Copy(path)));
        return items;
    }
}
