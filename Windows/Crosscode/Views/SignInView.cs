namespace Crosscode;

/// <summary>Follows the user while they sign in to an agent in their browser.</summary>
public sealed class SignInView : View
{
    private readonly State<string> code = new("");

    private static AgentSignIn SignIn => App.Model.AgentSignIn;

    public SignInView()
    {
        // The phase is null right before the dialog closes.
        Child = Dynamic.Show(() => SignIn.Phase, phase => phase is null ? null : MakeSheet(phase));
    }

    private FrameworkElement MakeSheet(AgentSignInPhase phase)
    {
        List<UIElement?> bottomRow = [];
        if (phase is AgentSignInPhase.WaitingForBrowser waiting)
        {
            bool hasCode = SignIn.Harness.CodeToCompare(waiting.Page) is not null;
            string title = hasCode ? "Open the page" : "Open the page again";
            bottomRow.Add(Buttons.TextLink(title, () => WebPage.Open(waiting.Page), 13));
        }
        bottomRow.Add(Ui.Spacer());
        bottomRow.AddRange(MakeButtons(phase));
        return Pages.Sheet(TitleOf(phase), MakeContent(phase), [.. bottomRow]);
    }

    private static string TitleOf(AgentSignInPhase phase) => phase switch
    {
        AgentSignInPhase.Finished => "You are signed in",
        AgentSignInPhase.Failed => "Signing in did not work",
        _ => $"Sign in to {SignIn.Harness.Name()}"
    };

    // MARK: Content

    private UIElement MakeContent(AgentSignInPhase phase)
    {
        switch (phase)
        {
            case AgentSignInPhase.Starting when !SignIn.Harness.SaysLoginPage():
                return MakeProgress("Sign in on the page that opens in your browser.");
            case AgentSignInPhase.Starting:
                return MakeProgress($"Running {SignIn.Harness.LoginCommand()}");
            case AgentSignInPhase.WaitingForBrowser waiting:
                return MakeWaiting(waiting.Page);
            case AgentSignInPhase.Failed failed:
                return Ui.Paragraph(failed.Message).Selectable();
            default:
                return Ui.Paragraph(
                    $"{SignIn.Harness.Name()} is ready. If a message did not get an answer, send it again.");
        }
    }

    private Stack MakeWaiting(Uri page)
    {
        Stack content = Ui.Column(22);
        if (SignIn.Harness.CodeToCompare(page) is { } codeToCompare)
        {
            // These agents do not always open the page themselves.
            content.Children.Add(MakeProgress(
                "Sign in on the page in your browser. If it did not open, use the link below."));
            content.Children.Add(
                Ui.Paragraph($"Only continue if the page shows the code {codeToCompare}").Selectable());
        }
        else
        {
            content.Children.Add(MakeProgress("Sign in on the page that opened in your browser."));
        }
        if (SignIn.Harness.AcceptsLoginCode())
        {
            content.Children.Add(MakeCodeField());
        }
        return content;
    }

    private Stack MakeCodeField()
    {
        FrameworkElement field = Inputs.LabeledField("Code", "Only if the page shows you one", code.Bind());
        field.KeyDown += (_, key) =>
        {
            if (key.Key == Key.Return)
            {
                key.Handled = true;
                SendCode();
            }
        };
        TextBlock answer = Ui.Paragraph("", color: Theme.Soft).ShownWhen(() => SignIn.AnswerToCode.Length > 0);
        answer.Watch(text => text.Text = SignIn.AnswerToCode);
        return Ui.Column(9, field, answer);
    }

    private static Stack MakeProgress(string text)
    {
        return Ui.Row(10, Inputs.Spinner(), Ui.Paragraph(text, color: Theme.Soft).Grows());
    }

    // MARK: Buttons

    private List<Button> MakeButtons(AgentSignInPhase phase)
    {
        switch (phase)
        {
            case AgentSignInPhase.Starting:
                return [MakeCancelButton()];
            case AgentSignInPhase.WaitingForBrowser:
                List<Button> buttons = [MakeCancelButton()];
                if (SignIn.Harness.AcceptsLoginCode())
                {
                    buttons.Add(Buttons.Main("Use code", SendCode, isPrimary: true)
                        .EnabledWhen(() => TrimmedCode.Length > 0));
                }
                return buttons;
            case AgentSignInPhase.Failed:
                return
                [
                    Buttons.Main("Close", SignIn.Close).PressedByEscape(),
                    Buttons.Main("Try again", TryAgain, isPrimary: true)
                ];
            default:
                return [Buttons.Main("Done", SignIn.Close, isPrimary: true).PressedByReturn()];
        }
    }

    private static Button MakeCancelButton() => Buttons.Main("Cancel", SignIn.Close).PressedByEscape();

    private string TrimmedCode => code.Value.Trim();

    private void SendCode()
    {
        if (TrimmedCode.Length > 0)
        {
            SignIn.Send(TrimmedCode);
        }
    }

    private void TryAgain()
    {
        code.Value = "";
        SignIn.Restart();
    }
}
