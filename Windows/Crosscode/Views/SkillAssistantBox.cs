using System.Windows.Automation;

namespace Crosscode;

/// <summary>Where the user says what they want, and an agent fills in the rest of the form.</summary>
public sealed class SkillAssistantBox : View
{
    private readonly SkillAssistant assistant;
    private readonly bool canChangeName;

    public SkillAssistantBox(SkillAssistant assistant, bool canChangeName)
    {
        this.assistant = assistant;
        this.canChangeName = canChangeName;
        Dynamic result = Dynamic.Show(
            () => (assistant.Problem, HasNewText: assistant.TextBefore is not null),
            shown => MakeResult(shown.Problem, shown.HasNewText));
        Child = Ui.Box(Ui.Column(10, MakeRequestBox(), result)).Padding(Layout.SidePanelMargin, 16);
    }

    private static SkillBrowser Browser => App.Model.SkillBrowser;

    /// <summary>Says how the last request went. Null when there is nothing to say.</summary>
    private static UIElement? MakeResult(string? problem, bool hasNewText)
    {
        if (problem is not null)
        {
            return MakeNote(problem);
        }
        if (!hasNewText)
        {
            return null;
        }
        string nextAction = Browser.IsShowingNewSkill ? "create" : "save";
        return Ui.Row(10,
            MakeNote($"Check the text below before you {nextAction} it.").Grows(),
            Buttons.Quiet("Undo", Browser.UndoWriting));
    }

    private static TextBlock MakeNote(string text) => Ui.Paragraph(text, 12.5, Theme.Soft);

    private Border MakeRequestBox()
    {
        Dynamic buttons = Dynamic.Show(
            () => assistant.IsWorking, isWorking => isWorking ? MakeProgress() : MakeButtons());
        return Ui.Box(Ui.Column(8, MakeRequestField(), buttons), 8).Bordered();
    }

    private Grid MakeRequestField()
    {
        var request = new Bound<string>(() => assistant.Request, newText => assistant.Request = newText);
        TextBox field = Inputs.TextBox(request, maxLines: 4)
            .Named("Request to the agent")
            .EnabledWhen(() => !assistant.IsWorking)
            .Watch(shown => AutomationProperties.SetHelpText(shown, Example()));
        // For Shift+Return. Return alone starts the agent.
        field.AcceptsReturn = true;
        field.PreviewKeyDown += (_, key) =>
        {
            if (key.Key == Key.Return && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                key.Handled = true;
                Start();
            }
        };
        if (Browser.IsShowingNewSkill)
        {
            // An empty form starts here. Otherwise the user most likely wants to edit the text.
            field.FocusedAtStart();
        }
        TextBlock hint = Ui.Text("", color: Theme.Faint)
            .Align(vertical: VerticalAlignment.Top).IgnoringClicks()
            .ShownWhen(() => assistant.Request.Length == 0)
            .Watch(shown => shown.Text = Example());
        return Ui.Layers(hint, field).Margin(12, 11, 12, 0);
    }

    private Stack MakeProgress()
    {
        var activity = new MiddleTrimmedText(() => assistant.Activity ?? "", color: Theme.Soft);
        return Ui.Row(8, Inputs.Spinner(), activity.Grows(), Buttons.Main("Stop", assistant.Stop))
            .Margin(12, 0, 6, 6);
    }

    private Stack MakeButtons()
    {
        var modelButton = new ModelButton(() => App.Model.SkillWritingAgent, choice => Browser.WritingAgent = choice);
        Button writeButton = Buttons.Main("Write", Start)
            .EnabledWhen(() => assistant.CanStart && App.Model.SkillWritingAgent is not null);
        return Ui.Row(8, modelButton.Shrinks(), Ui.Spacer(), writeButton).Margin(4, 0, 6, 6);
    }

    private static string Example()
    {
        bool isEmpty = Browser.IsShowingNewSkill && Browser.NewSkill?.Text == new SkillText();
        return isEmpty ? "Describe the skill, and an agent writes it" : "Ask an agent to change the skill";
    }

    private void Start() => App.Model.WriteSkill(canChangeName);
}
