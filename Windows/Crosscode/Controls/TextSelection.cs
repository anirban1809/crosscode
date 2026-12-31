using System.Reflection;

namespace Crosscode;

/// <summary>
/// Lets the user select and copy the text of a TextBlock. WPF has everything for this, but only
/// offers it for text boxes. Those are slower and wrap lines in another way, so this turns
/// on the same editor for a TextBlock. It is reached by name because it is not public.
/// </summary>
internal static class TextSelection
{
    private static readonly Assembly Framework = typeof(FrameworkElement).Assembly;
    private static readonly Type? EditorType = Framework.GetType("System.Windows.Documents.TextEditor");
    private static readonly Type? ContainerType = Framework.GetType("System.Windows.Documents.ITextContainer");

    private static readonly PropertyInfo? ContainerOfBlock =
        typeof(TextBlock).GetProperty("TextContainer", BindingFlags.Instance | BindingFlags.NonPublic);

    private static bool isPrepared;

    public static void Enable(TextBlock text)
    {
        object? container = ContainerOfBlock?.GetValue(text);
        PropertyInfo? viewOfContainer = ContainerType?.GetProperty("TextView");
        PropertyInfo? viewOfEditor = EditorType?.GetProperty("TextView", BindingFlags.Instance | BindingFlags.NonPublic);
        PropertyInfo? isReadOnly = EditorType?.GetProperty("IsReadOnly", BindingFlags.Instance | BindingFlags.NonPublic);
        if (container is null || viewOfContainer is null || viewOfEditor is null || isReadOnly is null)
        {
            // A later version of WPF works in another way. The text is still readable.
            return;
        }
        Prepare();
        text.Focusable = true;
        text.FocusVisualStyle = null;
        const BindingFlags anyConstructor = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        object editor = Activator.CreateInstance(
            EditorType!, anyConstructor, null, [container, text, false], null)!;
        isReadOnly.SetValue(editor, true);
        viewOfEditor.SetValue(editor, viewOfContainer.GetValue(container));
    }

    /// <summary>Tells WPF once that a TextBlock can react to the mouse and to Ctrl+C.</summary>
    private static void Prepare()
    {
        if (isPrepared)
        {
            return;
        }
        isPrepared = true;
        MethodInfo? register = EditorType?.GetMethod(
            "RegisterCommandHandlers", BindingFlags.Static | BindingFlags.NonPublic, null,
            [typeof(Type), typeof(bool), typeof(bool), typeof(bool)], null);
        register?.Invoke(null, [typeof(TextBlock), true, true, true]);
    }
}
