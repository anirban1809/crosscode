using System.Globalization;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Threading;

namespace Crosscode;

/// <summary>
/// Draws what a plugin describes, with the same controls as the rest of the app.
///
/// The script describes everything again after each change, for example after each letter that the
/// user types. So a view stays as long as there is the same kind of block in its place, and only
/// changes what is different. Otherwise a field would lose the keyboard, and an open menu would close.
/// </summary>
public sealed class PluginBlockView : View
{
    private readonly Func<PluginBlock> block;
    private readonly PluginRun run;

    public PluginBlockView(Func<PluginBlock> block, PluginRun run)
    {
        this.block = block;
        this.run = run;
        Child = Dynamic.Show(() => block().GetType(), _ => MakeView());
    }

    internal PluginBlock Block => block();

    private UIElement MakeView()
    {
        switch (block())
        {
            case PluginBlock.Column:
                Func<PluginBlock.Column> column = Newest<PluginBlock.Column>();
                return MakeColumn(() => column().Children);
            case PluginBlock.Row:
                Func<PluginBlock.Row> row = Newest<PluginBlock.Row>();
                return MakeRow(() => row().Children);
            case PluginBlock.Card:
                Func<PluginBlock.Card> card = Newest<PluginBlock.Card>();
                return Ui.Box(MakeColumn(() => card().Children), 12)
                    .Bordered(Theme.Line).Padding(Layout.CardMargin, Layout.CardMargin);
            case PluginBlock.Section:
                return MakeSection(Newest<PluginBlock.Section>());
            case PluginBlock.Split:
                Func<PluginBlock.Split> split = Newest<PluginBlock.Split>();
                return new PluginSplitPanel(
                    new PluginBlockView(() => split().Left, run), new PluginBlockView(() => split().Right, run));
            case PluginBlock.Line:
                return Ui.HorizontalLine();

            case PluginBlock.Text:
                return PluginTexts.Text(Newest<PluginBlock.Text>());
            case PluginBlock.Markdown:
                Func<PluginBlock.Markdown> markdown = Newest<PluginBlock.Markdown>();
                return new MarkdownText(() => markdown().Content);
            case PluginBlock.Code:
                Func<PluginBlock.Code> code = Newest<PluginBlock.Code>();
                return new CodeBlock(() => code().Content);
            case PluginBlock.Diff:
                Func<PluginBlock.Diff> diff = Newest<PluginBlock.Diff>();
                return Dynamic.Show(() => diff().Content, text => PluginTexts.Diff(DiffParser.Parse(text)));
            case PluginBlock.Note:
                return PluginTexts.Note(Newest<PluginBlock.Note>());
            case PluginBlock.Progress:
                return PluginTexts.Progress(Newest<PluginBlock.Progress>());
            case PluginBlock.Loading:
                return PluginTexts.Loading(Newest<PluginBlock.Loading>());

            case PluginBlock.Field:
                return PluginInputs.Field(Newest<PluginBlock.Field>(), run);
            case PluginBlock.Choice:
                return PluginInputs.Choice(Newest<PluginBlock.Choice>(), run);
            case PluginBlock.Toggle:
                return PluginInputs.Toggle(Newest<PluginBlock.Toggle>(), run);
            case PluginBlock.Number:
                return PluginInputs.Number(Newest<PluginBlock.Number>(), run);
            case PluginBlock.Checkbox:
                return PluginInputs.Checkbox(Newest<PluginBlock.Checkbox>(), run);
            case PluginBlock.Button:
                return PluginActions.Button(Newest<PluginBlock.Button>(), run);
            case PluginBlock.Link:
                return PluginActions.Link(Newest<PluginBlock.Link>(), run);
            case PluginBlock.Menu:
                return PluginActions.Menu(Newest<PluginBlock.Menu>(), run);

            case PluginBlock.List:
                return PluginData.List(Newest<PluginBlock.List>(), run);
            case PluginBlock.Table:
                return PluginData.Table(Newest<PluginBlock.Table>(), run);
            default:
                throw new InvalidOperationException("There is no view for this kind of block.");
        }
    }

    /// <summary>
    /// Reads the newest version of the block. A last click or update can still arrive after the script
    /// has put another kind of block in this place. It then gets the last block of its own kind.
    /// </summary>
    private Func<TBlock> Newest<TBlock>() where TBlock : PluginBlock
    {
        var lastBlock = (TBlock)block();
        return () =>
        {
            if (block() is TBlock newestBlock)
            {
                lastBlock = newestBlock;
            }
            return lastBlock;
        };
    }

    // MARK: Layout

    private Stack MakeColumn(Func<ValueList<PluginBlock>> children)
    {
        return Ui.Column(18).ForEach(() => WithKeys(children()), child => child.Key, MakeChild);
    }

    private PluginRowPanel MakeRow(Func<ValueList<PluginBlock>> children)
    {
        return new PluginRowPanel().ForEach(() => WithKeys(children()), child => child.Key, MakeChild);
    }

    private UIElement MakeChild(State<KeyedBlock> child) => new PluginBlockView(() => child.Value.Block, run);

    private Stack MakeSection(Func<PluginBlock.Section> section)
    {
        TextBlock title = Ui.Paragraph("", 15).Weight(FontWeights.SemiBold);
        title.Watch(shown => shown.Text = section().Title);
        return Ui.Column(12, title, MakeColumn(() => section().Children));
    }

    private sealed record KeyedBlock(string Key, PluginBlock Block);

    /// <summary>
    /// Gives each block a name that stays the same when the script puts another block above it, such as
    /// a message above a field. Two blocks can be the same, so the name also has a number.
    /// </summary>
    private static List<KeyedBlock> WithKeys(ValueList<PluginBlock> blocks)
    {
        List<KeyedBlock> keyedBlocks = [];
        Dictionary<string, int> counts = [];
        foreach (PluginBlock block in blocks)
        {
            string name = $"{block.GetType().Name} {NameOf(block)}";
            int count = counts.GetValueOrDefault(name);
            counts[name] = count + 1;
            keyedBlocks.Add(new KeyedBlock($"{name} {count}", block));
        }
        return keyedBlocks;
    }

    /// <summary>The value or action that the block is about. Empty for a block that only shows something.</summary>
    private static string NameOf(PluginBlock block) => block switch
    {
        PluginBlock.Field field => field.Input.Name,
        PluginBlock.Choice choice => choice.Input.Name,
        PluginBlock.Toggle toggle => toggle.Input.Name,
        PluginBlock.Number number => number.Input.Name,
        PluginBlock.Checkbox checkbox => checkbox.Action.Name,
        PluginBlock.Button button => button.Action.Name,
        PluginBlock.Link link => link.Action.Name,
        PluginBlock.List list => list.Input.Name,
        PluginBlock.Table table => table.Input.Name,
        _ => ""
    };
}

/// <summary>
/// Puts blocks next to each other. Buttons go below each other when they don't fit, because in a
/// narrow panel their names would be cut off. Long texts share the space, and go on in the next line.
/// </summary>
internal sealed class PluginRowPanel : Panel
{
    private const double Spacing = 12;
    private const double SpacingBelowEachOther = 10;

    /// <summary>How much of the width a block takes.</summary>
    private enum WidthUse
    {
        /// <summary>As much as it needs.</summary>
        Fixed,
        /// <summary>As much as it needs, or less when there is not enough room.</summary>
        Shrinks,
        /// <summary>All that is left.</summary>
        Grows
    }

    private readonly Dictionary<UIElement, double> widths = [];
    private bool isBelowEachOther;

    protected override Size MeasureOverride(Size available)
    {
        List<PluginBlockView> views = InternalChildren.Cast<PluginBlockView>().ToList();
        widths.Clear();
        double spacing = Spacing * Math.Max(views.Count - 1, 0);
        double spaceLeft = Math.Max(available.Width - spacing, 0);
        int viewsLeft = views.Count;

        // The blocks that can give up the least space choose first. The others share what is left.
        foreach (PluginBlockView view in InOrderOfChoosing(views))
        {
            bool isFixed = WidthUseOf(view.Block) == WidthUse.Fixed;
            double largestWidth = isFixed ? double.PositiveInfinity : spaceLeft / viewsLeft;
            view.Measure(new Size(largestWidth, double.PositiveInfinity));
            bool takesAll = WidthUseOf(view.Block) == WidthUse.Grows && double.IsFinite(largestWidth);
            widths[view] = takesAll ? largestWidth : view.DesiredSize.Width;
            spaceLeft = Math.Max(spaceLeft - widths[view], 0);
            viewsLeft -= 1;
        }

        double width = widths.Values.Sum() + spacing;
        isBelowEachOther = width > available.Width && views.All(view => view.Block is PluginBlock.Button);
        if (isBelowEachOther)
        {
            return MeasureBelowEachOther(views, available.Width);
        }
        double rowHeight = views.Count == 0 ? 0 : views.Max(view => view.DesiredSize.Height);
        return new Size(width, rowHeight);
    }

    private Size MeasureBelowEachOther(List<PluginBlockView> views, double availableWidth)
    {
        double height = SpacingBelowEachOther * (views.Count - 1);
        foreach (PluginBlockView view in views)
        {
            view.Measure(new Size(availableWidth, double.PositiveInfinity));
            widths[view] = view.DesiredSize.Width;
            height += view.DesiredSize.Height;
        }
        return new Size(widths.Values.Max(), height);
    }

    private static List<PluginBlockView> InOrderOfChoosing(List<PluginBlockView> views)
    {
        foreach (PluginBlockView view in views)
        {
            if (WidthUseOf(view.Block) == WidthUse.Shrinks)
            {
                // Finds out how wide the text would be on one line.
                view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            }
        }
        return views
            .OrderBy(view => WidthUseOf(view.Block))
            .ThenBy(view => WidthUseOf(view.Block) == WidthUse.Shrinks ? view.DesiredSize.Width : 0)
            .ToList();
    }

    protected override Size ArrangeOverride(Size final)
    {
        // A button next to a field lines up with the field, not with the label above it.
        bool linesUpAtBottom = InternalChildren.Cast<PluginBlockView>().Any(view => HasLabelAbove(view.Block));
        double position = 0;
        foreach (UIElement view in InternalChildren)
        {
            Size size = new(widths.GetValueOrDefault(view), view.DesiredSize.Height);
            if (isBelowEachOther)
            {
                view.Arrange(new Rect(new Point(0, position), size));
                position += size.Height + SpacingBelowEachOther;
                continue;
            }
            double spaceAbove = final.Height - size.Height;
            double top = linesUpAtBottom ? spaceAbove : spaceAbove / 2;
            view.Arrange(new Rect(new Point(position, top), size));
            position += size.Width + Spacing;
        }
        return final;
    }

    private static bool HasLabelAbove(PluginBlock block) => block switch
    {
        PluginBlock.Field field => field.Input.Label.Length > 0,
        PluginBlock.Choice choice => choice.Input.Label.Length > 0,
        _ => false
    };

    private static WidthUse WidthUseOf(PluginBlock block)
    {
        switch (block)
        {
            case PluginBlock.Button or PluginBlock.Link:
                return WidthUse.Fixed;
            case PluginBlock.Choice choice when PluginInputs.FitsInBar(choice.Options):
                return WidthUse.Fixed;
            case PluginBlock.Text or PluginBlock.Loading or PluginBlock.Checkbox:
            case PluginBlock.Menu or PluginBlock.Choice:
                return WidthUse.Shrinks;
            default:
                return WidthUse.Grows;
        }
    }
}

/// <summary>Two blocks next to each other, or below each other when there is not enough room.</summary>
internal sealed class PluginSplitPanel : Panel
{
    private const double SmallestWidth = 640;
    private const double LeftWidth = 300;
    private const double Spacing = 28;
    private const double SpacingBelowEachOther = 24;

    private readonly UIElement left;
    private readonly UIElement right;

    public PluginSplitPanel(UIElement left, UIElement right)
    {
        this.left = left;
        this.right = right;
        Children.Add(left);
        Children.Add(right);
    }

    protected override Size MeasureOverride(Size available)
    {
        if (available.Width < SmallestWidth)
        {
            left.Measure(new Size(available.Width, double.PositiveInfinity));
            right.Measure(new Size(available.Width, double.PositiveInfinity));
            return new Size(
                Math.Max(left.DesiredSize.Width, right.DesiredSize.Width),
                left.DesiredSize.Height + SpacingBelowEachOther + right.DesiredSize.Height);
        }
        left.Measure(new Size(LeftWidth, double.PositiveInfinity));
        right.Measure(new Size(available.Width - LeftWidth - Spacing, double.PositiveInfinity));
        return new Size(
            LeftWidth + Spacing + right.DesiredSize.Width,
            Math.Max(left.DesiredSize.Height, right.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        double leftHeight = left.DesiredSize.Height;
        double rightHeight = right.DesiredSize.Height;
        if (final.Width < SmallestWidth)
        {
            left.Arrange(new Rect(0, 0, final.Width, leftHeight));
            right.Arrange(new Rect(0, leftHeight + SpacingBelowEachOther, final.Width, rightHeight));
            return final;
        }
        double rightStart = LeftWidth + Spacing;
        left.Arrange(new Rect(0, 0, LeftWidth, leftHeight));
        right.Arrange(new Rect(rightStart, 0, final.Width - rightStart, rightHeight));
        return final;
    }
}

/// <summary>The blocks that only show something.</summary>
internal static class PluginTexts
{
    public static Dynamic Text(Func<PluginBlock.Text> block)
    {
        return Dynamic.Show(() => block().Style, style =>
        {
            TextBlock text = style switch
            {
                PluginBlockTextStyle.Title => Ui.Paragraph("", 20).Weight(FontWeights.SemiBold),
                PluginBlockTextStyle.Heading => Ui.Paragraph("", 14.5).Weight(FontWeights.SemiBold),
                PluginBlockTextStyle.Code => Ui.Paragraph("", 12.5).UsingCodeFont(),
                PluginBlockTextStyle.Soft => Ui.Paragraph("", color: Theme.Soft),
                PluginBlockTextStyle.Good => Ui.Paragraph("", color: Theme.Good),
                PluginBlockTextStyle.Bad => Ui.Paragraph("", color: Theme.Bad),
                _ => Ui.Paragraph("")
            };
            return text.Watch(shown => shown.Text = block().Content).Selectable();
        });
    }

    public static Border Note(Func<PluginBlock.Note> block)
    {
        TextBlock text = Ui.Paragraph("").Watch(shown => shown.Text = block().Content).Selectable();
        return Ui.Box(text, 8).Background(Theme.Note).Padding(12, 12);
    }

    public static Stack Loading(Func<PluginBlock.Loading> block)
    {
        TextBlock text = Ui.Paragraph("", color: Theme.Soft).Watch(shown => shown.Text = block().Content);
        return Ui.Row(9, Inputs.Spinner(), text.Shrinks());
    }

    public static Grid Progress(Func<PluginBlock.Progress> block)
    {
        const double height = 6;
        var doneColumn = new ColumnDefinition();
        var openColumn = new ColumnDefinition();
        Border track = Ui.Box(null, height / 2).Background(Theme.Track);
        Border done = Ui.Box(null, height / 2).Background(Theme.Good);
        Grid.SetColumnSpan(track, 2);

        Grid bar = Ui.Layers(track, done).Sized(height: height);
        bar.ColumnDefinitions.Add(doneColumn);
        bar.ColumnDefinitions.Add(openColumn);
        return bar.Watch(shown =>
        {
            // From 0 to 1.
            double share = Math.Clamp(block().Value, 0, 1);
            doneColumn.Width = new GridLength(share, GridUnitType.Star);
            openColumn.Width = new GridLength(1 - share, GridUnitType.Star);
            shown.Named($"Progress, {(int)(share * 100)}%");
        });
    }

    // MARK: Changes in files

    public static UIElement Diff(ValueList<FileDiff> files)
    {
        const double cornerRadius = 10;
        if (files.IsEmpty)
        {
            return Ui.Text("No changes.", color: Theme.Soft);
        }
        List<Func<UIElement>> parts = [];
        foreach (FileDiff file in files)
        {
            parts.Add(() => new FileHeader(file));
            foreach (Hunk hunk in file.Hunks)
            {
                parts.Add(() => Ui.Column(0, new HunkView(file.Path, hunk), Ui.HorizontalLine()));
            }
        }
        Stack list = Ui.Column(0);
        WindowThread.Start(() => AddParts(list, parts));

        // The clip keeps the corners of the content round as well.
        list.SizeChanged += (_, change) =>
            list.Clip = new RectangleGeometry(new Rect(change.NewSize), cornerRadius, cornerRadius);
        Border border = Ui.Box(null, cornerRadius).Bordered(Theme.Line).IgnoringClicks();
        return Ui.Layers(list, border);
    }

    /// <summary>Adds a few parts at a time, because many of them at once would make the window freeze.</summary>
    private static async Task AddParts(Stack list, List<Func<UIElement>> parts)
    {
        const int partsAtOnce = 20;
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0 && i % partsAtOnce == 0)
            {
                // Lets the window draw, and react to the user, before it goes on.
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (!list.IsLoaded)
                {
                    return;
                }
            }
            list.Children.Add(parts[i]());
        }
    }

    /// <summary>For places with room for only one line.</summary>
    public static string OnOneLine(string text) => text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
}

/// <summary>The blocks that change a value of the plugin.</summary>
internal static class PluginInputs
{
    private enum ChoiceLook
    {
        Empty,
        Bar,
        Menu
    }

    public static Stack Field(Func<PluginBlock.Field> block, PluginRun run)
    {
        const int linesOfLongText = 12;
        Dynamic field = Dynamic.Show(() => block().IsLong, isLong => PluginField.Make(
            () => block().Input.Label, () => block().Example, TextOf(() => block().Input, run),
            isLong ? linesOfLongText : 1));
        return WithLabelAbove(() => block().Input.Label, field);
    }

    public static Stack Toggle(Func<PluginBlock.Toggle> block, PluginRun run)
    {
        var isOn = new Bound<bool>(
            () => run.ValueOf(block().Input) is PluginValue.YesOrNo { Value: true },
            newValue => run.Change(block().Input, new PluginValue.YesOrNo(newValue)));
        Button control = Inputs.Switch(block().Input.Label, isOn);
        // The label can change, for example when it has a count in it.
        control.Watch(shown => shown.Named($"{block().Input.Label}, {(isOn.Value ? "on" : "off")}"));
        return WithLabelBefore(() => block().Input.Label, control);
    }

    public static Stack Number(Func<PluginBlock.Number> block, PluginRun run)
    {
        var number = new Bound<double>(
            () => run.ValueOf(block().Input) is PluginValue.Number value ? value.Value : 0,
            newValue => run.Change(block().Input, new PluginValue.Number(newValue)));
        Dynamic control = Dynamic.Show(
            () => (block().Input.Label, block().Smallest, block().Largest, block().Step),
            shown => Inputs.SizeControl(shown.Label, number, shown.Smallest, shown.Largest, shown.Step));
        return WithLabelBefore(() => block().Input.Label, control);
    }

    public static Button Checkbox(Func<PluginBlock.Checkbox> block, PluginRun run)
    {
        TextBlock label = Ui.Paragraph("").Watch(shown => shown.Text = block().Label);
        Stack row = Ui.Row(10, Inputs.CheckMark(() => block().IsOn), label.Shrinks());
        return Buttons.Plain(row, () => run.Act(block().Action))
            .Align(HorizontalAlignment.Left)
            .Watch(shown => shown.Named($"{block().Label}, {(block().IsOn ? "on" : "off")}"));
    }

    // MARK: Choices

    public static Stack Choice(Func<PluginBlock.Choice> block, PluginRun run)
    {
        Bound<string> selection = TextOf(() => block().Input, run);
        Dynamic control = Dynamic.Show(() => LookOf(block().Options), look => look switch
        {
            ChoiceLook.Empty => Ui.Text("Nothing to choose from", color: Theme.Faint)
                .Align(vertical: VerticalAlignment.Center).Margin(0, 8),
            ChoiceLook.Bar => MakeBar(block, selection),
            _ => MakeMenu(block, selection)
        });
        return WithLabelAbove(() => block().Input.Label, control);
    }

    /// <summary>A few short options fit next to each other. More of them go in a menu.</summary>
    public static bool FitsInBar(ValueList<string> options)
    {
        const int maxChoicesInBar = 3;
        const int maxCharactersInBar = 36;
        bool hasDoubles = options.Distinct().Count() != options.Count;
        bool isShort = options.Sum(option => option.Length) <= maxCharactersInBar;
        return options.Count <= maxChoicesInBar && isShort && !hasDoubles;
    }

    private static ChoiceLook LookOf(ValueList<string> options)
    {
        if (options.IsEmpty)
        {
            return ChoiceLook.Empty;
        }
        return FitsInBar(options) ? ChoiceLook.Bar : ChoiceLook.Menu;
    }

    private static Dynamic MakeBar(Func<PluginBlock.Choice> block, Bound<string> selection)
    {
        return Dynamic.Show(() => block().Options, options =>
            Inputs.ChoiceBar("", options, selection, option => option)
                .Align(HorizontalAlignment.Left)
                .Watch(bar => bar.Named(block().Input.Label)));
    }

    private static Button MakeMenu(Func<PluginBlock.Choice> block, Bound<string> selection)
    {
        List<MenuItem> MakeItems()
        {
            List<MenuItem> items = [];
            foreach (string option in block().Options)
            {
                items.Add(new MenuItem(option, () => selection.Value = option)
                {
                    IsChosen = option == selection.Value
                });
            }
            return items;
        }
        Stack label = Menus.Label(() => null, () => PluginTexts.OnOneLine(selection.Value));
        return Menus.MenuButton(block().Input.Label, label, MakeItems, hasBorder: true, alignsRight: true)
            .Align(HorizontalAlignment.Left)
            .Watch(shown =>
            {
                shown.Named(block().Input.Label);
                AutomationProperties.SetItemStatus(shown, selection.Value);
            });
    }

    // MARK: Parts

    private static Stack WithLabelAbove(Func<string> label, FrameworkElement control)
    {
        TextBlock text = Ui.Paragraph("").Weight(FontWeights.Medium);
        text.Watch(shown => shown.Text = label());
        return Ui.Column(8, text.ShownWhen(() => label().Length > 0), control);
    }

    private static Stack WithLabelBefore(Func<string> label, FrameworkElement control)
    {
        const double smallestSpace = 36;
        TextBlock text = Ui.Paragraph("");
        text.Watch(shown => shown.Text = label());
        return Ui.Row(smallestSpace, text.Grows(), control);
    }

    private static Bound<string> TextOf(Func<PluginBlockInput> input, PluginRun run)
    {
        return new Bound<string>(
            () => Describe(run.ValueOf(input())),
            newText => run.Change(input(), new PluginValue.Text(newText)));
    }

    /// <summary>A field can also show a number that the script put in its state.</summary>
    private static string Describe(PluginValue value) => value switch
    {
        PluginValue.Text text => text.Value,
        PluginValue.Number number => number.Value.ToString("0.######", CultureInfo.CurrentCulture),
        _ => ""
    };
}

/// <summary>
/// The text field of the plugin pages. It looks like the other fields of the app, but its label and
/// example can change while the user types in it.
/// </summary>
internal static class PluginField
{
    public static Border Make(Func<string> label, Func<string> example, Bound<string> text, int maxLines = 1)
    {
        bool hasManyLines = maxLines > 1;
        TextBox field = Inputs.TextBox(WithPlainLineEnds(text), maxLines);
        field.AcceptsReturn = hasManyLines;
        field.Watch(shown => shown.Named(label()));

        TextBlock hint = Ui.Text("", color: Theme.Faint).IgnoringClicks()
            .Align(vertical: hasManyLines ? VerticalAlignment.Top : VerticalAlignment.Center)
            .Watch(shown => shown.Text = PluginTexts.OnOneLine(example()))
            .ShownWhen(() => text.Value.Length == 0);
        Border box = Ui.Box(Ui.Layers(hint, field), 8)
            .Background(Theme.Clear).Bordered().Padding(12, hasManyLines ? 10 : 0).MinHeight(38);
        box.Cursor = Cursors.IBeam;
        // A click next to the text also starts typing.
        box.MouseLeftButtonDown += (_, _) => field.Focus();
        box.GotKeyboardFocus += (_, _) => box.Bordered(Theme.Faint);
        box.LostKeyboardFocus += (_, _) => box.Bordered();
        return box;
    }

    /// <summary>
    /// A text box ends its lines with two characters, as Windows does. Plugins are shared with
    /// Macs, and their scripts only expect one.
    /// </summary>
    private static Bound<string> WithPlainLineEnds(Bound<string> text)
    {
        string newestTextInBox = "";
        string Read()
        {
            // As long as it says the same, the box keeps its own version. Otherwise the cursor would jump.
            string value = text.Value;
            return MakePlain(newestTextInBox) == value ? newestTextInBox : value;
        }
        void Write(string newText)
        {
            newestTextInBox = newText;
            text.Value = MakePlain(newText);
        }
        return new Bound<string>(Read, Write);
    }

    private static string MakePlain(string text) => text.Replace("\r\n", "\n");
}

/// <summary>The blocks that run an action of the script.</summary>
internal static class PluginActions
{
    public static Button Button(Func<PluginBlock.Button> block, PluginRun run)
    {
        var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        title.Watch(shown => shown.Text = block().Title);
        Dynamic spinner = Dynamic.When(() => run.IsBusy(block().Action), () => Inputs.Spinner(12));
        Button button = Buttons.Main(Ui.Row(8, spinner, title.Shrinks()), () => run.Act(block().Action))
            .Align(HorizontalAlignment.Left);
        button.Watch(shown =>
        {
            shown.SetResourceReference(
                FrameworkElement.StyleProperty, block().IsMain ? "PrimaryButton" : "MainButton");
            shown.Named(block().Title);
        });
        return EnabledAndKeepingKeyboard(button, () => block().IsEnabled && !run.IsBusy(block().Action));
    }

    public static Button Link(Func<PluginBlock.Link> block, PluginRun run)
    {
        var title = new Run();
        Button link = Buttons.TextLink("", () => run.Act(block().Action));
        link.Content = new TextBlock(new Underline(title))
        {
            FontWeight = FontWeights.Medium, FontSize = Ui.NormalTextSize
        };
        link.Watch(shown =>
        {
            title.Text = block().Title;
            shown.Named(block().Title);
        });
        return EnabledAndKeepingKeyboard(link, () => !run.IsBusy(block().Action));
    }

    public static Button Menu(Func<PluginBlock.Menu> block, PluginRun run)
    {
        List<MenuItem> MakeItems()
        {
            List<MenuItem> items = [];
            foreach (PluginBlockMenuChoice choice in block().Choices)
            {
                items.Add(new MenuItem(choice.Title, () => run.Act(choice.Action)));
            }
            return items;
        }
        Stack label = Menus.Label(() => null, () => block().Title);
        return Menus.MenuButton(block().Title, label, MakeItems, hasBorder: true)
            .Align(HorizontalAlignment.Left)
            .Watch(shown => shown.Named(block().Title));
    }

    /// <summary>
    /// A button is off while its action is busy, and WPF then takes the keyboard away from it.
    /// This gives it back, so that someone without a mouse can press the button again.
    /// </summary>
    private static Button EnabledAndKeepingKeyboard(Button button, Func<bool> isEnabled)
    {
        bool hadKeyboard = false;
        // The button itself also says that it is off while a dialog covers the page.
        bool wasEnabled = true;
        return button.Watch(shown =>
        {
            bool isEnabledNow = isEnabled();
            if (wasEnabled == isEnabledNow)
            {
                return;
            }
            wasEnabled = isEnabledNow;
            if (!isEnabledNow)
            {
                hadKeyboard = shown.IsKeyboardFocused;
                shown.IsEnabled = false;
                return;
            }
            shown.IsEnabled = true;
            // The user may have gone on to another part of the window in the meantime.
            bool isKeyboardFree = Keyboard.FocusedElement is null or Window;
            if (hadKeyboard && isKeyboardFree)
            {
                shown.Focus();
            }
            hadKeyboard = false;
        });
    }
}

/// <summary>The blocks with many rows.</summary>
internal static class PluginData
{
    /// <summary>Drawing thousands of rows would make the window freeze.</summary>
    private const int MaxShownRows = 300;
    private const double SmallTextSize = 12.5;

    private sealed record KeyedRow<TRow>(string Key, TRow Row);

    public static Stack List(Func<PluginBlock.List> block, PluginRun run)
    {
        UIElement MakeRow(State<KeyedRow<PluginBlockListItem>> row)
        {
            return MakeSelectable(
                () => block().Input, () => row.Value.Row.Id, run, () => ListRow(() => row.Value.Row));
        }
        Stack rows = Ui.Column(2).ForEach(
            () => WithKeys(block().Items, item => item.Id), row => row.Key, MakeRow);
        return Ui.Column(2, rows, MoreRowsNote(() => block().Items.Count));
    }

    public static Stack Table(Func<PluginBlock.Table> block, PluginRun run)
    {
        UIElement MakeRow(State<KeyedRow<PluginBlockTableRow>> row)
        {
            Dynamic cells = MakeSelectable(() => block().Input, () => row.Value.Row.Id, run, () => TableCells(
                () => block().Columns.Count, () => row.Value.Row.Cells, isHeader: false));
            return Ui.Column(0, cells, Ui.HorizontalLine());
        }
        Stack rows = Ui.Column(0).ForEach(
            () => WithKeys(block().Rows, row => row.Id), row => row.Key, MakeRow);
        return Ui.Column(0,
            TableCells(() => block().Columns.Count, () => block().Columns, isHeader: true),
            Ui.HorizontalLine(),
            rows,
            MoreRowsNote(() => block().Rows.Count));
    }

    /// <summary>
    /// A row keeps its view when the script adds another row above it. Two rows can have the
    /// same id by mistake, so a number tells them apart.
    /// </summary>
    private static List<KeyedRow<TRow>> WithKeys<TRow>(ValueList<TRow> rows, Func<TRow, string> idOf)
    {
        List<KeyedRow<TRow>> keyedRows = [];
        Dictionary<string, int> counts = [];
        foreach (TRow row in rows.Take(MaxShownRows))
        {
            string id = idOf(row);
            int count = counts.GetValueOrDefault(id);
            counts[id] = count + 1;
            keyedRows.Add(new KeyedRow<TRow>($"{count} {id}", row));
        }
        return keyedRows;
    }

    // MARK: Rows

    private static Border ListRow(Func<PluginBlockListItem> item)
    {
        const double dotSize = 8;
        // The dot and the note stand on the same line as the title.
        double titleBaseline = Theme.TextFont.Baseline * Ui.NormalTextSize;
        double noteBaseline = Theme.TextFont.Baseline * SmallTextSize;

        Border dot = Ui.Box(null, dotSize / 2).Sized(dotSize, dotSize)
            .Margin(0, titleBaseline - dotSize, 0, 0).Align(vertical: VerticalAlignment.Top);
        dot.Watch(shown =>
        {
            PluginBlockColor? color = item().Color;
            shown.Visibility = color is null ? Visibility.Collapsed : Visibility.Visible;
            shown.Background(PluginLook.ColorOf(color ?? PluginBlockColor.Gray));
        });
        TextBlock title = Ui.Text("").Watch(shown => shown.Text = PluginTexts.OnOneLine(item().Title));
        TextBlock details = OptionalText(() => item().Details, Theme.Soft);
        TextBlock note = OptionalText(() => item().Note, Theme.Faint)
            .Margin(20, titleBaseline - noteBaseline, 0, 0).Align(vertical: VerticalAlignment.Top);

        Stack row = Ui.Row(10, dot, Ui.Column(3, title, details).Grows(), note);
        // A long note leaves at least half of the row for the title.
        row.SizeChanged += (_, change) => note.MaxWidth = change.NewSize.Width / 2;
        return Ui.Box(row).Padding(10, 9);
    }

    private static TextBlock OptionalText(Func<string?> text, ThemeColor color)
    {
        return Ui.Text("", SmallTextSize, color).Watch(shown =>
        {
            string? newText = text();
            shown.Text = PluginTexts.OnOneLine(newText ?? "");
            shown.Visibility = newText is null ? Visibility.Collapsed : Visibility.Visible;
        });
    }

    /// <summary>All columns have the same width. A row can have fewer texts than there are columns.</summary>
    private static Border TableCells(Func<int> columnCount, Func<ValueList<string>> texts, bool isHeader)
    {
        const double height = 36;
        const double edge = 10;
        const double halfSpacing = 7;
        UIElement MakeCell(State<int> column)
        {
            int index = column.Value;
            string ReadText() => index < texts().Count ? PrepareCell(texts()[index]) : "";
            var cell = isHeader
                ? new MiddleTrimmedText(ReadText, SmallTextSize, Theme.Soft) : new MiddleTrimmedText(ReadText);
            cell.SetValue(TextElement.FontWeightProperty, isHeader ? FontWeights.Medium : FontWeights.Normal);
            return cell.Margin(halfSpacing, 0).Align(vertical: VerticalAlignment.Center);
        }
        UniformGrid cells = new UniformGrid { Rows = 1 }.ForEach(
            () => Enumerable.Range(0, columnCount()), column => column, MakeCell);
        return Ui.Box(cells).Padding(edge - halfSpacing, 0).Sized(height: height);
    }

    /// <summary>No column is wide enough for this many characters, and measuring a very long text is slow.</summary>
    private static string PrepareCell(string text)
    {
        const int mostCharacters = 600;
        string line = PluginTexts.OnOneLine(text);
        return line.Length <= mostCharacters ? line : line.First(mostCharacters / 2) + line.Last(mostCharacters / 2);
    }

    /// <summary>A row that the user can choose, when the plugin has a place for the choice.</summary>
    private static Dynamic MakeSelectable(
        Func<PluginBlockInput> input, Func<string> id, PluginRun run, Func<Border> makeContent)
    {
        return Dynamic.Show(() => input().Name.Length > 0, canBeChosen =>
        {
            if (!canBeChosen)
            {
                return makeContent();
            }
            var isHovered = new State<bool>(false);
            Border content = makeContent();
            content.CornerRadius = new CornerRadius(7);
            Button button = Buttons.Plain(content, () => run.Change(input(), new PluginValue.Text(id())));
            content.Watch(box =>
            {
                bool isSelected = run.ValueOf(input()).AsText == id();
                ThemeColor hoverColor = isHovered.Value ? Theme.Hover : Theme.Clear;
                box.Background(isSelected ? Theme.Selected : hoverColor);
                AutomationProperties.SetItemStatus(button, isSelected ? "Selected" : "");
            });
            return button.TrackHover(isHovered);
        });
    }

    private static Border MoreRowsNote(Func<int> count)
    {
        TextBlock text = Ui.Paragraph("", SmallTextSize, Theme.Soft);
        text.Watch(shown => shown.Text = string.Create(
            CultureInfo.CurrentCulture, $"These are the first {MaxShownRows} of {count():N0}."));
        return Ui.Box(text).Padding(10, 10).ShownWhen(() => count() > MaxShownRows);
    }
}
