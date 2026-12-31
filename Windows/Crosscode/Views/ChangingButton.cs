namespace Crosscode;

/// <summary>A main button whose title can change, such as "Select all" and "Select none".</summary>
internal static class ChangingButton
{
    public static Button Make(Func<string> title, Action action, bool isPrimary = false)
    {
        TextBlock label = new TextBlock().Watch(text => text.Text = title());
        return Buttons.Main(label, action, isPrimary).Watch(button => button.Named(title()));
    }
}
