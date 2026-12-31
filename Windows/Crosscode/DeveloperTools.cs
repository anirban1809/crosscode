namespace Crosscode;

/// <summary>Knows whether git and the programming languages are on this computer.</summary>
public sealed class DeveloperTools : Observable
{
    /// <summary>Several places can ask at the same time. Only the newest search counts.</summary>
    private int searchCount;

    /// <summary>By the name of the tool. Null until Crosscode has looked for them.</summary>
    public ValueMap<string, InstalledTool>? Installed { get => Get(field); private set => Set(ref field, value); }

    public bool IsLooking { get => Get(field); private set => Set(ref field, value); }

    /// <summary>The languages of the project that a new session would be about.</summary>
    private ValueList<DeveloperTool> ProjectLanguages { get => Get(field); set => Set(ref field, value); } = [];

    public async Task Look()
    {
        searchCount++;
        int number = searchCount;
        IsLooking = true;
        ValueMap<string, InstalledTool> found = await Task.Run(() => DeveloperTool.FindInstalled());
        if (number == searchCount)
        {
            Installed = found;
            IsLooking = false;
        }
    }

    /// <summary>Also finds what the user installed outside Crosscode since the app opened.</summary>
    public async Task LookAgain()
    {
        IsLooking = true;
        await Task.Run(ToolFinder.Shared.Refresh);
        await Look();
    }

    /// <summary>Null when the tool is not here, and also while Crosscode does not know it yet.</summary>
    public InstalledTool? Find(DeveloperTool tool)
    {
        InstalledTool? found = null;
        Installed?.TryGetValue(tool.Name, out found);
        return found;
    }

    /// <summary>False while Crosscode does not know it yet.</summary>
    public bool IsMissing(DeveloperTool tool) => Installed is not null && Find(tool) is null;

    /// <summary>Null when there is no project.</summary>
    public async Task ReadProject(string? folder)
    {
        ProjectLanguages = folder is null ? [] : await Task.Run(() => DeveloperTool.LanguagesOfProject(folder));
    }

    /// <summary>The first tool that a new session can't do without. Null when nothing is missing.</summary>
    public DeveloperTool? OfferedTool
    {
        get
        {
            // Crosscode itself needs git, to keep track of what agents change.
            if (IsMissing(DeveloperTool.Git))
            {
                return DeveloperTool.Git;
            }
            return ProjectLanguages.FirstOrDefault(
                tool => IsMissing(tool) && !AppSettings.HiddenToolOffers.Contains(tool.Name));
        }
    }

    /// <summary>The Settings page still has the offer.</summary>
    public void HideOfferOf(DeveloperTool tool)
    {
        AppSettings.HiddenToolOffers = AppSettings.HiddenToolOffers.Adding(tool.Name);
    }

    /// <summary>Shows these in screenshots, without looking for them.</summary>
    internal void ShowSamples(ValueMap<string, InstalledTool> tools, ValueList<DeveloperTool> projectLanguages)
    {
        Installed = tools;
        ProjectLanguages = projectLanguages;
    }
}
