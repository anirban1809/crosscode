namespace Crosscode;

/// <summary>
/// The small picture in front of a file name. Programming languages get a tile with
/// one or two letters. Other files get a picture of what is in them.
/// </summary>
public sealed class FileIcon : View
{
    /// <summary>All icons are equally wide, so that the names line up.</summary>
    internal const double WidthOfIcons = 18;
    /// <summary>The pictures have some empty space around them, so they look as large as the tiles.</summary>
    internal const double PictureSize = 15;
    private const double TileSize = 16;

    public FileIcon(string path)
    {
        FileLook look = FileLook.Of(FileTree.NameOf(path));
        Width = WidthOfIcons;
        IsHitTestVisible = false;
        Child = look.Letters is { } letters
            ? MakeTile(letters, look.Color)
            : Ui.Icon(look.Symbol, PictureSize, 1.3).Foreground(look.Color).Align(HorizontalAlignment.Center);
    }

    private static Border MakeTile(string letters, ThemeColor color)
    {
        double textSize = letters.Length == 1 ? 10 : 8.5;
        TextBlock text = Ui.Text(letters, textSize, color).Weight(FontWeights.Bold)
            .Align(HorizontalAlignment.Center, VerticalAlignment.Center);
        text.TextTrimming = TextTrimming.None;
        return Ui.Box(text, 4).Background(color.WithOpacity(0.17))
            .Sized(TileSize, TileSize).Align(HorizontalAlignment.Center, VerticalAlignment.Center);
    }
}

public sealed class FolderIcon : View
{
    public FolderIcon()
    {
        Width = FileIcon.WidthOfIcons;
        IsHitTestVisible = false;
        Child = Ui.Icon("folder.fill", FileIcon.PictureSize, 1.3)
            .Foreground(Theme.FolderIcon).Align(HorizontalAlignment.Center);
    }
}

/// <summary>
/// Which icon belongs to a file. It has either letters or the name of one of the pictures in Icons.cs.
/// </summary>
internal sealed record FileLook(ThemeColor Color)
{
    /// <summary>Null for a file with a picture.</summary>
    public string? Letters { get; private init; }
    public string Symbol { get; private init; } = "doc";

    public static FileLook Of(string fileName)
    {
        string name = fileName.ToLowerInvariant();
        if (LooksByName.TryGetValue(name, out FileLook? look))
        {
            return look;
        }
        // Examples: ".env.local" and "Dockerfile.dev"
        if (name.StartsWith(".env", StringComparison.Ordinal))
        {
            return Settings;
        }
        if (name.StartsWith("dockerfile", StringComparison.Ordinal))
        {
            return Container;
        }
        string ending = Path.GetExtension(name).TrimStart('.');
        return LooksByEnding.GetValueOrDefault(ending) ?? WithSymbol("doc", Theme.Faint);
    }

    private static FileLook WithLetters(string letters, ThemeColor color) => new(color) { Letters = letters };
    private static FileLook WithSymbol(string name, ThemeColor color) => new(color) { Symbol = name };

    private static readonly FileLook Settings = WithSymbol("gearshape", Theme.Soft);
    private static readonly FileLook Container = WithSymbol("shippingbox", Theme.BlueIcon);
    private static readonly FileLook Git = WithSymbol("arrow.triangle.branch", Theme.OrangeIcon);
    private static readonly FileLook Lock = WithSymbol("lock", Theme.Faint);
    private static readonly FileLook License = WithSymbol("checkmark.seal", Theme.YellowIcon);
    private static readonly FileLook Commands = WithSymbol("terminal", Theme.GreenIcon);
    private static readonly FileLook Image = WithSymbol("photo", Theme.PurpleIcon);
    private static readonly FileLook Video = WithSymbol("film", Theme.PinkIcon);
    private static readonly FileLook Sound = WithSymbol("waveform", Theme.PinkIcon);
    private static readonly FileLook Font = WithSymbol("textformat", Theme.RedIcon);
    private static readonly FileLook Archive = WithSymbol("archivebox", Theme.YellowIcon);
    private static readonly FileLook Table = WithSymbol("tablecells", Theme.GreenIcon);
    private static readonly FileLook Database = WithSymbol("cylinder.split.1x2", Theme.PinkIcon);
    private static readonly FileLook Text = WithSymbol("doc.text", Theme.Soft);
    private static readonly FileLook Markdown = WithSymbol("text.alignleft", Theme.BlueIcon);
    private static readonly FileLook JsonData = WithSymbol("curlybraces", Theme.YellowIcon);
    private static readonly FileLook Markup =
        WithSymbol("chevron.left.forwardslash.chevron.right", Theme.OrangeIcon);
    private static readonly FileLook Styles = WithSymbol("paintbrush", Theme.BlueIcon);

    /// <summary>Files that are known by their whole name. All in lowercase.</summary>
    private static readonly Dictionary<string, FileLook> LooksByName = new()
    {
        ["makefile"] = Commands, ["justfile"] = Commands,
        ["docker-compose.yml"] = Container, ["docker-compose.yaml"] = Container, ["compose.yml"] = Container,
        ["compose.yaml"] = Container, [".dockerignore"] = Container,
        [".gitignore"] = Git, [".gitattributes"] = Git, [".gitmodules"] = Git,
        ["license"] = License, ["license.md"] = License, ["license.txt"] = License,
        ["go.mod"] = WithSymbol("shippingbox", Theme.TealIcon), ["go.sum"] = Lock,
        ["package.json"] = WithSymbol("shippingbox", Theme.RedIcon),
        ["package-lock.json"] = Lock, ["yarn.lock"] = Lock, ["pnpm-lock.yaml"] = Lock,
        [".editorconfig"] = Settings, [".npmrc"] = Settings, [".nvmrc"] = Settings, [".prettierrc"] = Settings,
        [".eslintrc"] = Settings
    };

    /// <summary>Files that are known by the end of their name.</summary>
    private static readonly Dictionary<string, FileLook> LooksByEnding = new()
    {
        ["go"] = WithLetters("Go", Theme.TealIcon),
        ["swift"] = WithSymbol("swift", Theme.OrangeIcon),
        ["js"] = WithLetters("JS", Theme.YellowIcon), ["mjs"] = WithLetters("JS", Theme.YellowIcon),
        ["cjs"] = WithLetters("JS", Theme.YellowIcon),
        ["ts"] = WithLetters("TS", Theme.BlueIcon), ["mts"] = WithLetters("TS", Theme.BlueIcon),
        ["cts"] = WithLetters("TS", Theme.BlueIcon),
        ["jsx"] = WithSymbol("atom", Theme.YellowIcon), ["tsx"] = WithSymbol("atom", Theme.BlueIcon),
        ["vue"] = WithLetters("V", Theme.GreenIcon), ["svelte"] = WithLetters("S", Theme.RedIcon),
        ["astro"] = WithLetters("A", Theme.PurpleIcon),
        ["py"] = WithLetters("Py", Theme.BlueIcon), ["ipynb"] = WithLetters("Py", Theme.OrangeIcon),
        ["rb"] = WithLetters("Rb", Theme.RedIcon), ["rs"] = WithLetters("Rs", Theme.OrangeIcon),
        ["php"] = WithLetters("P", Theme.PurpleIcon),
        ["java"] = WithLetters("J", Theme.RedIcon), ["kt"] = WithLetters("K", Theme.PurpleIcon),
        ["kts"] = WithLetters("K", Theme.PurpleIcon),
        ["scala"] = WithLetters("Sc", Theme.RedIcon), ["dart"] = WithLetters("D", Theme.TealIcon),
        ["lua"] = WithLetters("L", Theme.BlueIcon),
        ["ex"] = WithLetters("Ex", Theme.PurpleIcon), ["exs"] = WithLetters("Ex", Theme.PurpleIcon),
        ["zig"] = WithLetters("Z", Theme.YellowIcon),
        ["c"] = WithLetters("C", Theme.BlueIcon), ["h"] = WithLetters("H", Theme.PurpleIcon),
        ["hpp"] = WithLetters("H", Theme.PurpleIcon),
        ["cpp"] = WithLetters("C+", Theme.BlueIcon), ["cc"] = WithLetters("C+", Theme.BlueIcon),
        ["cs"] = WithLetters("C#", Theme.GreenIcon),
        ["m"] = WithLetters("M", Theme.BlueIcon), ["mm"] = WithLetters("M", Theme.BlueIcon),
        ["r"] = WithLetters("R", Theme.BlueIcon),
        ["tf"] = WithLetters("Tf", Theme.PurpleIcon), ["proto"] = WithLetters("Pb", Theme.GreenIcon),
        ["graphql"] = WithLetters("G", Theme.PinkIcon),
        ["html"] = Markup, ["htm"] = Markup, ["xml"] = Markup, ["plist"] = Markup,
        ["css"] = Styles, ["scss"] = WithSymbol("paintbrush", Theme.PinkIcon),
        ["sass"] = WithSymbol("paintbrush", Theme.PinkIcon), ["less"] = WithSymbol("paintbrush", Theme.PurpleIcon),
        ["json"] = JsonData, ["jsonc"] = JsonData, ["jsonl"] = JsonData,
        ["yaml"] = WithLetters("Y", Theme.RedIcon), ["yml"] = WithLetters("Y", Theme.RedIcon),
        ["toml"] = WithLetters("T", Theme.OrangeIcon),
        ["ini"] = Settings, ["conf"] = Settings, ["cfg"] = Settings, ["xcconfig"] = Settings,
        ["properties"] = Settings,
        ["md"] = Markdown, ["mdx"] = Markdown, ["txt"] = Text, ["log"] = Text, ["rst"] = Text,
        ["pdf"] = WithSymbol("doc.richtext", Theme.RedIcon),
        ["sh"] = Commands, ["bash"] = Commands, ["zsh"] = Commands, ["fish"] = Commands, ["ps1"] = Commands,
        ["bat"] = Commands,
        ["sql"] = Database, ["db"] = Database, ["sqlite"] = Database, ["prisma"] = Database,
        ["csv"] = Table, ["tsv"] = Table, ["xlsx"] = Table,
        ["png"] = Image, ["jpg"] = Image, ["jpeg"] = Image, ["gif"] = Image, ["webp"] = Image, ["heic"] = Image,
        ["ico"] = Image,
        ["svg"] = WithSymbol("scribble", Theme.OrangeIcon),
        ["mp4"] = Video, ["mov"] = Video, ["webm"] = Video, ["mp3"] = Sound, ["wav"] = Sound, ["m4a"] = Sound,
        ["ttf"] = Font, ["otf"] = Font, ["woff"] = Font, ["woff2"] = Font,
        ["zip"] = Archive, ["gz"] = Archive, ["tar"] = Archive, ["tgz"] = Archive,
        ["lock"] = Lock, ["pem"] = WithSymbol("key", Theme.YellowIcon), ["key"] = WithSymbol("key", Theme.YellowIcon)
    };
}
