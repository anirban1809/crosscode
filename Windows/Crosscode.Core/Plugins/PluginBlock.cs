using System.Text.Json;

namespace Crosscode.Core;

/// <summary>
/// One part of what a UI plugin shows. The script describes the blocks, and the app draws them.
/// PluginScriptLibrary.cs has the functions with which a script makes them.
/// </summary>
public abstract record PluginBlock
{
    // Layout
    public sealed record Column(ValueList<PluginBlock> Children) : PluginBlock;
    public sealed record Row(ValueList<PluginBlock> Children) : PluginBlock;
    public sealed record Card(ValueList<PluginBlock> Children) : PluginBlock;
    public sealed record Section(string Title, ValueList<PluginBlock> Children) : PluginBlock;
    public sealed record Split(PluginBlock Left, PluginBlock Right) : PluginBlock;
    public sealed record Line : PluginBlock;
    // Text
    public sealed record Text(string Content, PluginBlockTextStyle Style) : PluginBlock;
    public sealed record Markdown(string Content) : PluginBlock;
    public sealed record Code(string Content) : PluginBlock;
    public sealed record Diff(string Content) : PluginBlock;
    public sealed record Note(string Content) : PluginBlock;
    public sealed record Progress(double Value) : PluginBlock;
    public sealed record Loading(string Content) : PluginBlock;
    // Input
    public sealed record Field(PluginBlockInput Input, string Example, bool IsLong) : PluginBlock;
    public sealed record Choice(PluginBlockInput Input, ValueList<string> Options) : PluginBlock;
    public sealed record Toggle(PluginBlockInput Input) : PluginBlock;
    public sealed record Number(PluginBlockInput Input, double Smallest, double Largest, double Step) : PluginBlock;
    public sealed record Checkbox(string Label, bool IsOn, PluginBlockAction Action) : PluginBlock;
    // Actions
    public sealed record Button(string Title, PluginBlockAction Action, bool IsMain, bool IsEnabled) : PluginBlock;
    public sealed record Link(string Title, PluginBlockAction Action) : PluginBlock;
    public sealed record Menu(string Title, ValueList<PluginBlockMenuChoice> Choices) : PluginBlock;
    // Data
    public sealed record List(PluginBlockInput Input, ValueList<PluginBlockListItem> Items) : PluginBlock;
    public sealed record Table(
        PluginBlockInput Input, ValueList<string> Columns, ValueList<PluginBlockTableRow> Rows) : PluginBlock;

    /// <summary>Reads the JSON that a script makes. Throws a PluginJsonError for a value that can't be shown.</summary>
    internal static PluginBlock Read(string json)
    {
        try
        {
            return Read(PluginJsonObject.Read(json));
        }
        catch (JsonException)
        {
            // Half an emoji in a value can't be read.
            throw new PluginJsonError(PluginJsonProblem.NotJson, "");
        }
    }

    private static PluginBlock Read(PluginJsonObject values)
    {
        string kind = values.Text("block");
        switch (kind)
        {
            case "column":
                return new Column(ReadChildren(values));
            case "row":
                return new Row(ReadChildren(values));
            case "card":
                return new Card(ReadChildren(values));
            case "section":
                return new Section(values.Text("title"), ReadChildren(values));
            case "split":
                return new Split(Read(values.Object("left")), Read(values.Object("right")));
            case "line":
                return new Line();
            case "text":
                return new Text(values.Text("text"), values.Choice<PluginBlockTextStyle>("style"));
            case "markdown":
                return new Markdown(values.Text("text"));
            case "code":
                return new Code(values.Text("text"));
            case "diff":
                return new Diff(values.Text("text"));
            case "note":
                return new Note(values.Text("text"));
            case "loading":
                return new Loading(values.Text("text"));
            case "progress":
                return new Progress(values.Number("value"));
            case "field":
                return new Field(ReadInput(values), values.Text("example"), values.Flag("isLong"));
            case "choice":
                return new Choice(ReadInput(values), values.Texts("options"));
            case "toggle":
                return new Toggle(ReadInput(values));
            case "number":
                return new Number(
                    ReadInput(values), values.Number("smallest"), values.Number("largest"), values.Number("step"));
            case "checkbox":
                return new Checkbox(values.Text("label"), values.Flag("isOn"), ReadAction(values));
            case "button":
                return new Button(
                    values.Text("title"), ReadAction(values), values.Flag("isMain"), values.Flag("isEnabled"));
            case "link":
                return new Link(values.Text("title"), ReadAction(values));
            case "menu":
                return new Menu(values.Text("title"), ReadChoices(values));
            case "list":
                return new List(ReadInput(values), ReadListItems(values));
            case "table":
                return new Table(ReadInput(values), values.Texts("columns"), ReadTableRows(values));
            default:
                throw new CrosscodeError($"Crosscode has no block with the name \"{kind}\".");
        }
    }

    private static ValueList<PluginBlock> ReadChildren(PluginJsonObject values)
    {
        return values.Objects("children").Select(Read).ToValueList();
    }

    private static PluginBlockInput ReadInput(PluginJsonObject values)
    {
        return new PluginBlockInput(
            values.OptionalText("label") ?? "", values.OptionalText("name") ?? "", values.Value("value"),
            values.OptionalText("changeAction"));
    }

    private static PluginBlockAction ReadAction(PluginJsonObject values)
    {
        return new PluginBlockAction(values.Text("action"), values.Value("argument"));
    }

    private static ValueList<PluginBlockMenuChoice> ReadChoices(PluginJsonObject values)
    {
        List<PluginBlockMenuChoice> choices = [];
        foreach (PluginJsonObject choice in values.Objects("choices"))
        {
            choices.Add(new PluginBlockMenuChoice(choice.Text("title"), ReadAction(choice)));
        }
        return choices.ToValueList();
    }

    private static ValueList<PluginBlockListItem> ReadListItems(PluginJsonObject values)
    {
        List<PluginBlockListItem> items = [];
        foreach (PluginJsonObject item in values.Objects("items"))
        {
            items.Add(new PluginBlockListItem(
                item.Text("id"), item.Text("title"), item.OptionalText("details"), item.OptionalText("note"),
                item.OptionalChoice<PluginBlockColor>("color")));
        }
        return items.ToValueList();
    }

    private static ValueList<PluginBlockTableRow> ReadTableRows(PluginJsonObject values)
    {
        List<PluginBlockTableRow> rows = [];
        foreach (PluginJsonObject row in values.Objects("rows"))
        {
            rows.Add(new PluginBlockTableRow(row.Text("id"), row.Texts("cells")));
        }
        return rows.ToValueList();
    }
}

public enum PluginBlockTextStyle
{
    Normal,
    Title,
    Heading,
    Soft,
    Code,
    Good,
    Bad
}

public enum PluginBlockColor
{
    Green,
    Yellow,
    Orange,
    Red,
    Blue,
    Purple,
    Gray
}

/// <summary>Something that changes a value in the state of the script.</summary>
/// <param name="Name">The name in the state. Empty for a list or table in which nothing can be chosen.</param>
/// <param name="ChangeAction">The action to run after each change.</param>
public sealed record PluginBlockInput(string Label, string Name, PluginValue Value, string? ChangeAction = null);

public sealed record PluginBlockAction(string Name, PluginValue Argument);

public sealed record PluginBlockMenuChoice(string Title, PluginBlockAction Action);

public sealed record PluginBlockListItem(
    string Id, string Title, string? Details = null, string? Note = null, PluginBlockColor? Color = null);

public sealed record PluginBlockTableRow(string Id, ValueList<string> Cells);
