using System.Text;

namespace Crosscode;

/// <summary>Small parts that the pages about plugins share.</summary>
public static class PluginLook
{
    public static ThemeColor ColorOf(PluginBlockColor color) => color switch
    {
        PluginBlockColor.Green => Theme.GreenIcon,
        PluginBlockColor.Yellow => Theme.YellowIcon,
        PluginBlockColor.Orange => Theme.OrangeIcon,
        PluginBlockColor.Red => Theme.RedIcon,
        PluginBlockColor.Blue => Theme.BlueIcon,
        PluginBlockColor.Purple => Theme.PurpleIcon,
        _ => Theme.Faint
    };

    /// <summary>The same plugin always gets the same color.</summary>
    public static ThemeColor ColorOfPlugin(string pluginId)
    {
        PluginBlockColor[] colors =
        [
            PluginBlockColor.Green, PluginBlockColor.Purple, PluginBlockColor.Orange,
            PluginBlockColor.Blue, PluginBlockColor.Red, PluginBlockColor.Yellow
        ];
        int sum = 0;
        foreach (Rune character in pluginId.EnumerateRunes())
        {
            sum += character.Value;
        }
        return ColorOf(colors[sum % colors.Length]);
    }
}

/// <summary>The picture of a plugin, on a square in the plugin's own color.</summary>
public sealed class PluginIcon : View
{
    private const string StandardPicture = "puzzlepiece.extension";
    /// <summary>Apple has these versions of many pictures. The plain picture means the same.</summary>
    private static readonly string[] VersionEndings = [".fill", ".circle", ".square", ".rectangle"];

    /// <summary>The manifest is null for a draft that has no plugin.json yet.</summary>
    public PluginIcon(PluginManifest? manifest, double size = 38)
    {
        ThemeColor color = manifest is null ? Theme.Faint : PluginLook.ColorOfPlugin(manifest.Id);
        Icon picture = Ui.Icon(FindPicture(manifest?.Icon), size * 0.48, 1.7)
            .Foreground(color).Align(HorizontalAlignment.Center);
        Child = Ui.Box(picture, size * 0.24).Background(color.WithOpacity(0.15)).Sized(size, size);
        this.Align(HorizontalAlignment.Left, VerticalAlignment.Center);
    }

    /// <summary>Agents sometimes make up a name for a picture, and this app has fewer pictures than a Mac.</summary>
    private static string FindPicture(string? wantedName)
    {
        string? name = wantedName;
        while (name is not null)
        {
            if (Icons.IsKnown(name))
            {
                return name;
            }
            string? ending = VersionEndings.FirstOrDefault(
                version => name.EndsWith(version, StringComparison.Ordinal));
            name = ending is null ? null : name[..^ending.Length];
        }
        return StandardPicture;
    }
}

/// <summary>A word on a small round background, such as "Chat".</summary>
public sealed class PluginTag : View
{
    public PluginTag(string text)
    {
        const double height = 20;
        TextBlock label = Ui.Text(text, 12, Theme.Soft).Align(vertical: VerticalAlignment.Center);
        Child = Ui.Box(label, height / 2).Background(Theme.Bubble).Padding(8, 0).Sized(height: height);
    }
}

/// <summary>Chooses the project that a plugin works with.</summary>
public sealed class PluginProjectMenu : View
{
    private static AppModel Model => App.Model;

    public PluginProjectMenu(Func<Guid?> projectId, Action<Guid> onChoose)
    {
        List<MenuItem> MakeItems()
        {
            List<MenuItem> items = [];
            foreach (Project project in Model.Library.Projects)
            {
                items.Add(new MenuItem(project.Name, () => onChoose(project.Id))
                {
                    IsChosen = project.Id == projectId()
                });
            }
            return items;
        }

        Stack label = Menus.Label(() => "folder", () => Model.Project(projectId())?.Name ?? "Choose a project");
        Child = Menus.MenuButton("Project", label, MakeItems, width: 260, alignsRight: true)
            .EnabledWhen(() => !Model.Library.Projects.IsEmpty);
    }
}

/// <summary>Shows a running plugin, with anything that needs the user's attention above it.</summary>
public sealed class PluginRunView : View
{
    /// <summary>"fixTitle" and "onFix" are for the button below a problem.</summary>
    public PluginRunView(
        PluginRun run, string fixTitle, Action<PluginProblem> onFix, Func<bool>? isFixEnabled = null)
    {
        Dynamic access = Dynamic.Show(
            () => run.RequestedAccess,
            requested => requested is null ? null : new AccessCard(requested, answer => run.Answer(requested, answer)));
        Dynamic previewedText = Dynamic.Show(
            () => run.PreviewedText, previewed => previewed is null ? null : MakePreviewedText(previewed));
        Dynamic problem = Dynamic.Show(
            () => (run.Problem, HasView: run.View is not null),
            shown => shown.Problem is null ? null : new PluginProblemView(
                shown.HasView ? "Something went wrong" : "The plugin can't be shown",
                shown.Problem, fixTitle, () => onFix(shown.Problem), isFixEnabled));
        Dynamic blocks = Dynamic.When(() => run.View is not null, () => MakeBlocks(run));
        Dynamic spinner = Dynamic.When(
            () => run.View is null && run.Problem is null,
            () => Inputs.Spinner().Align(HorizontalAlignment.Center).Margin(0, 40, 0, 0));
        Child = Ui.Column(18, access, previewedText, problem, blocks, spinner);
    }

    private static PluginBlockView MakeBlocks(PluginRun run)
    {
        const double opacityWhenEnded = 0.5;
        return new PluginBlockView(() => run.View!, run).Watch(view =>
        {
            view.IsEnabled = !run.HasEnded;
            view.Opacity = run.HasEnded ? opacityWhenEnded : 1;
        });
    }

    private static Stack MakePreviewedText(PluginRunPreviewedText previewedText)
    {
        return Ui.Column(10,
            Ui.Paragraph(previewedText.Explanation, color: Theme.Soft),
            new CodeBlock(() => previewedText.Text));
    }

    /// <summary>Asks whether a plugin that is not installed yet may do something.</summary>
    private sealed class AccessCard : View
    {
        public AccessCard(PluginAccess access, Action<bool> onAnswer)
        {
            UIElement details = Ui.Paragraph(DetailsOf(access), color: Theme.Soft);
            if (access is PluginAccess.Command command)
            {
                TextBlock line = Ui.Paragraph(command.Line, 12.5).UsingCodeFont().Selectable();
                details = Ui.Box(line, 8).Background(Theme.CodeBlock).Padding(12, 12);
            }
            Stack buttons = Ui.Row(10,
                Ui.Spacer(),
                Buttons.Main("Don't allow", () => onAnswer(false)),
                Buttons.Main("Allow", () => onAnswer(true), isPrimary: true));
            Child = Ui.Box(
                Ui.Column(12, Ui.Paragraph(TitleOf(access)).Weight(FontWeights.SemiBold), details, buttons), 12)
                .Background(Theme.Raised).Bordered().Padding(16, 16).Named("The preview asks for permission");
        }

        private static string TitleOf(PluginAccess access) => access switch
        {
            PluginAccess.Files => "Let the preview read this project's files?",
            PluginAccess.Agent => "Let the preview ask your agent?",
            _ => "Let the preview run this command?"
        };

        private static string DetailsOf(PluginAccess access) => access switch
        {
            PluginAccess.Files => "Files that git ignores are left out.",
            PluginAccess.Agent => "This counts toward your agent's usage.",
            _ => ""
        };
    }
}

/// <summary>Says what went wrong in a plugin, with a button that does something about it.</summary>
public sealed class PluginProblemView : View
{
    public PluginProblemView(
        string title, PluginProblem problem, string fixTitle, Action onFix, Func<bool>? isFixEnabled = null)
    {
        TextBlock? place = null;
        if (problem.Line is { } line)
        {
            place = Ui.CodeText($"main.js, line {line}", 12, Theme.Soft);
        }
        Stack heading = Ui.Row(9,
            Ui.Icon("exclamationmark.triangle", 15).Foreground(Theme.Bad),
            Ui.Text(title).Weight(FontWeights.SemiBold).Shrinks(),
            place);
        Button fixButton = Buttons.Main(fixTitle, onFix).Align(HorizontalAlignment.Left);
        if (isFixEnabled is not null)
        {
            fixButton.EnabledWhen(isFixEnabled);
        }
        TextBlock message = Ui.Paragraph(problem.Message, color: Theme.Soft).Selectable();
        Child = Ui.Box(Ui.Column(12, heading, message, fixButton), 12).Bordered().Padding(16, 16);
    }
}

/// <summary>Says what a plugin may do. The install dialog and the builder show the same list.</summary>
public sealed class PluginPermissionList : View
{
    public PluginPermissionList(PluginPackage package)
    {
        Stack list = Ui.Column(18, Ui.Text("This plugin can").Weight(FontWeights.Medium));
        bool isChat = package.Manifest.Kind == PluginManifestKind.Chat;
        foreach (UIElement line in isChat ? ChatLines(package) : AbilityLines(package.Manifest.Allowed))
        {
            list.Children.Add(line);
        }
        list.Children.Add(Ui.HorizontalLine());
        list.Children.Add(Line("lock", LimitsOf(package.Manifest)));
        Child = list;
    }

    private static List<UIElement> AbilityLines(PluginPermissions permissions)
    {
        List<UIElement> lines = [];
        ValueList<string> commands = permissions.CommandLines;
        if (!commands.IsEmpty)
        {
            lines.Add(Line("terminal", "Run these commands in your project", code: string.Join("\n", commands)));
            if (commands.Any(command => command.Contains('{')))
            {
                lines.Add(Line("curlybraces", "Fill in the parts between braces"));
            }
        }
        if (permissions.CanReadFiles)
        {
            lines.Add(Line("doc.text", "Read the files of your project", "Files that git ignores are left out."));
        }
        if (permissions.CanAskAgent)
        {
            lines.Add(Line("bubble.left", "Ask your agent", "This counts toward your agent's usage."));
        }
        lines.Add(Line("text.cursor", "Put text in your message box", "You decide if it gets sent."));
        return lines;
    }

    private static List<UIElement> ChatLines(PluginPackage package)
    {
        List<UIElement> lines =
        [
            Line("bubble.left", "Start a conversation with your agent, with these instructions",
                code: package.Instructions)
        ];
        if (package.Manifest.CanEditFiles == true)
        {
            lines.Add(Line("pencil", "Have your agent change files", "Your usual permission settings count."));
        }
        return lines;
    }

    private static string LimitsOf(PluginManifest manifest)
    {
        if (manifest.Kind == PluginManifestKind.Chat)
        {
            return "Your agent asks for permission as in any other session.";
        }
        if (manifest.Allowed.CommandLines.IsEmpty)
        {
            return "It can't change files or use the internet.";
        }
        return "Apart from these commands, it can't change files or use the internet.";
    }

    private static Stack Line(string icon, string title, string details = "", string code = "")
    {
        const double iconSize = 16;
        const double iconWidth = 20;
        // In the middle of the first line of text.
        FrameworkElement picture = Ui.Icon(icon, iconSize).Foreground(Theme.Soft)
            .Margin((iconWidth - iconSize) / 2, 2).Align(vertical: VerticalAlignment.Top);
        Stack texts = Ui.Column(6,
            Ui.Paragraph(title),
            details.Length > 0 ? Ui.Paragraph(details, color: Theme.Soft) : null,
            code.Length > 0 ? new CodeBlock(() => code) : null);
        return Ui.Row(12, picture, texts.Grows());
    }
}
