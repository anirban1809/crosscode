namespace Crosscode;

/// <summary>The part of Settings where the user adds or removes their OpenRouter key.</summary>
public sealed class OpenRouterSettings : View
{
    private readonly Func<HarnessInfo> harness;
    private readonly State<string> typedKey = new("");
    private readonly State<bool> isChecking = new(false);
    private readonly State<string> problem = new("");

    private static AppModel Model => App.Model;

    /// <summary>The details say how many models there are, or why there are none.</summary>
    public OpenRouterSettings(Func<HarnessInfo> harness, Func<string> modelDetails)
    {
        this.harness = harness;
        Dynamic keyControl = Dynamic.Show(IsKeySaved, isSaved => isSaved ? MakeSavedKey() : MakeKeyField());
        Dynamic modelsControl = Dynamic.Show(
            () => (IsMissing: harness().Status is HarnessInfoStatus.NotInstalled, IsKeySaved: IsKeySaved()),
            shown => MakeModelsControl(shown.IsMissing, shown.IsKeySaved));
        Child = new SettingsSection("OpenRouter",
            new SettingsRow("API key", keyControl, KeyDetails),
            new SettingsRow("Models", modelsControl, modelDetails));
    }

    private bool IsKeySaved() => harness().Status is HarnessInfoStatus.Ready or HarnessInfoStatus.Unavailable;

    private string KeyDetails()
    {
        if (problem.Value.Length > 0)
        {
            return problem.Value;
        }
        return "Kept in Windows Credential Manager. OpenRouter charges you for what you use.";
    }

    // MARK: Parts

    private Stack MakeSavedKey()
    {
        return Ui.Row(20,
            Ui.Text("Saved", color: Theme.Soft),
            Buttons.Main("Remove", RemoveKey).Named("Remove the OpenRouter key"));
    }

    private Stack MakeKeyField()
    {
        FrameworkElement field = Inputs.Field(
            "OpenRouter API key", "sk-or-...", typedKey.Bind(), usesCodeFont: true, isSecret: true).Sized(width: 240);
        field.KeyDown += (_, key) =>
        {
            if (key.Key == Key.Return)
            {
                key.Handled = true;
                SaveKey();
            }
        };
        Button saveButton = Buttons.Main("Save", SaveKey, isPrimary: true).Named("Save the OpenRouter key")
            .EnabledWhen(() => TrimmedKey.Length > 0 && !isChecking.Value);
        return Ui.Row(10, field, Inputs.Spinner().ShownWhen(() => isChecking.Value), saveButton);
    }

    private static Button MakeModelsControl(bool isMissing, bool isKeySaved)
    {
        if (isMissing)
        {
            return Buttons.Main("Install Claude Code", () => Model.OfferInstallation(HarnessKind.OpenRouter));
        }
        return Buttons.TextLink(
            isKeySaved ? "Manage keys" : "Get a key", () => WebPage.Open(OpenRouterModels.KeysPage));
    }

    // MARK: Actions

    private string TrimmedKey => typedKey.Value.Trim();

    private void SaveKey()
    {
        if (TrimmedKey.Length == 0 || isChecking.Value)
        {
            return;
        }
        problem.Value = "";
        isChecking.Value = true;
        WindowThread.Start(async () =>
        {
            try
            {
                await Model.SaveOpenRouterKey(TrimmedKey);
                typedKey.Value = "";
            }
            catch (CrosscodeError error)
            {
                problem.Value = error.Message;
            }
            isChecking.Value = false;
        });
    }

    private void RemoveKey()
    {
        problem.Value = "";
        try
        {
            Model.RemoveOpenRouterKey();
        }
        catch (CrosscodeError error)
        {
            problem.Value = error.Message;
        }
    }
}
