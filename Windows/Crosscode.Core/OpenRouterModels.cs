using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>The OpenRouter service did not accept the user's key.</summary>
public sealed class WrongKeyError() : CrosscodeError(
    "OpenRouter does not accept this key. Check that you copied all of it, and that it still exists.");

/// <summary>Asks OpenRouter which models it has. This is free.</summary>
public sealed class OpenRouterModels
{
    /// <summary>Where OpenRouter is. Tests use another address.</summary>
    public static readonly Uri Address = new("https://openrouter.ai/api");
    /// <summary>The page where the user can make a key.</summary>
    public static readonly Uri KeysPage = new("https://openrouter.ai/settings/keys");

    /// <summary>The instructions and tools of Claude Code already fill about half of this.</summary>
    internal const int MinContextTokens = 32_000;
    private static readonly TimeSpan TimeToWait = TimeSpan.FromSeconds(20);
    /// <summary>OpenRouter sends no more than this at once, and has about half as many models.</summary>
    private const int MaxModels = 1_000;
    /// <summary>Lets OpenRouter choose a model for each message.</summary>
    private const string DefaultModelId = "openrouter/auto";
    private const string RouterCompanyId = "openrouter";

    /// <summary>One for the whole app, because each one keeps its own connections open.</summary>
    private static readonly HttpClient Http = new() { Timeout = TimeToWait };

    private readonly Uri address;

    public OpenRouterModels(Uri? address = null)
    {
        this.address = address ?? Address;
    }

    public async Task<ValueList<AgentModel>> Load(string key, CancellationToken cancellationToken = default)
    {
        await CheckKey(key, cancellationToken);
        ValueList<AgentModel> models = Read(await Get($"v1/models?limit={MaxModels}", key, cancellationToken));
        if (models.IsEmpty)
        {
            throw new CrosscodeError("OpenRouter did not list its models. Try again later.");
        }
        return models;
    }

    /// <summary>Anyone can read the list of models, so that alone does not say whether the key works.</summary>
    public async Task CheckKey(string key, CancellationToken cancellationToken = default)
    {
        await Get("v1/key", key, cancellationToken);
    }

    private async Task<string> Get(string path, string key, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{address.OriginalString}/{path}");
        if (!AuthenticationHeaderValue.TryParse($"Bearer {key}", out AuthenticationHeaderValue? authorization))
        {
            // A key with a line break, for example, can't be sent at all.
            throw new WrongKeyError();
        }
        request.Headers.Authorization = authorization;
        try
        {
            using HttpResponseMessage response = await Http.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new WrongKeyError();
            }
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new CrosscodeError(
                    $"OpenRouter answered with error {(int)response.StatusCode}. Try again later.");
            }
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (HttpRequestException error)
        {
            throw new CrosscodeError($"Crosscode could not reach OpenRouter. {error.Message}");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CrosscodeError("OpenRouter took too long to answer. Try again later.");
        }
    }

    // Reading the list

    /// <summary>Leaves out models that can't work as an agent.</summary>
    internal static ValueList<AgentModel> Read(string text)
    {
        List<JsonObject> entries = Json.ReadObject(text).Objects("data");
        Dictionary<string, string> companyNames = ReadCompanyNames(entries);

        List<AgentModel> models = [];
        foreach (JsonObject entry in entries)
        {
            string? id = entry.Text("id");
            string? fullName = entry.Text("name");
            if (!CanWorkAsAgent(entry) || id is null || fullName is null)
            {
                continue;
            }
            ModelCompany company = FindCompany(id, companyNames);
            string name = SplitName(fullName).Model;
            int? contextTokens = entry.Whole("context_length");
            models.Add(new AgentModel(
                id, name, ShortName: name, Describe(entry, company), IsDefault: id == DefaultModelId, IsOlder: false)
            {
                EffortLevels = ReadEffortLevels(entry),
                Company = company,
                ContextTokens = contextTokens,
                MaxAnswerTokens = entry.Object("top_provider").Whole("max_completion_tokens")
            });
        }
        return GroupByCompany(models);
    }

    /// <summary>
    /// An agent has to use tools, and Claude Code can only talk to models at the "messages" address.
    /// Models that only do work in the background, for example, do not have that address.
    /// </summary>
    private static bool CanWorkAsAgent(JsonObject entry)
    {
        bool canUseTools = entry.Texts("supported_parameters").Contains("tools");
        bool hasAddress = entry.Texts("endpoints").Contains("/api/v1/messages");
        int contextTokens = entry.Whole("context_length") ?? 0;
        return canUseTools && hasAddress && contextTokens >= MinContextTokens;
    }

    private static ModelCompany FindCompany(string modelId, Dictionary<string, string> companyNames)
    {
        string companyId = CompanyIdOf(modelId);
        string? name = companyNames.GetValueOrDefault(companyId);
        return new ModelCompany(companyId, name ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(companyId));
    }

    /// <summary>
    /// Example: "moonshotai/kimi-k3.2" is from "moonshotai". An id such as "~openai/gpt-latest"
    /// always means the newest model of its kind, and the mark at its start is not part of the name.
    /// </summary>
    private static string CompanyIdOf(string modelId) => modelId.Split('/')[0].Replace("~", "");

    /// <summary>
    /// Most names start with the company: "MoonshotAI: Kimi K3.2". The company is null when it is left out.
    /// </summary>
    private static (string? Company, string Model) SplitName(string fullName)
    {
        const string separator = ": ";
        int position = fullName.IndexOf(separator, StringComparison.Ordinal);
        if (position < 0)
        {
            return (null, fullName);
        }
        return (fullName[..position], fullName[(position + separator.Length)..]);
    }

    /// <summary>
    /// Some models leave out the company in their name, but others of the same company have it.
    /// </summary>
    private static Dictionary<string, string> ReadCompanyNames(List<JsonObject> entries)
    {
        var names = new Dictionary<string, string> { [RouterCompanyId] = "OpenRouter" };
        foreach (JsonObject entry in entries)
        {
            string? id = entry.Text("id");
            string? companyName = SplitName(entry.Text("name") ?? "").Company;
            if (id is not null && companyName is not null)
            {
                // The first name that was found stays.
                names.TryAdd(CompanyIdOf(id), companyName);
            }
        }
        return names;
    }

    /// <summary>
    /// OpenRouter lists the levels from high to low, and Crosscode from low to high.
    /// Levels that Claude Code does not know, such as "minimal", are left out.
    /// </summary>
    private static ValueList<EffortLevel> ReadEffortLevels(JsonObject entry)
    {
        List<string> names = entry.Object("reasoning").Texts("supported_efforts");
        return EffortLevel.ClaudeCodeLevels.Where(level => names.Contains(level.Id)).ToValueList();
    }

    private static string Describe(JsonObject entry, ModelCompany company)
    {
        string[] details = [company.Name, DescribeContext(entry.Whole("context_length")), DescribePrice(entry)];
        return string.Join(" \u00B7 ", details.Where(detail => detail.Length > 0));
    }

    private static string DescribeContext(int? tokens)
    {
        if (tokens is null)
        {
            return "";
        }
        const double thousand = 1_000;
        // Many models have a size such as 262144. The exact number is of no use in a list.
        double roundedTokens = Math.Round(tokens.Value / thousand, MidpointRounding.AwayFromZero) * thousand;
        return ContextUsage.ShortNumber((int)roundedTokens) + " context";
    }

    /// <summary>
    /// Example: "$0.30 in, $1.20 out". This is for a million tokens, which the list says once at its top.
    /// </summary>
    private static string DescribePrice(JsonObject entry)
    {
        JsonObject? pricing = entry.Object("pricing");
        double? inputPrice = ReadPrice(pricing.Text("prompt"));
        double? outputPrice = ReadPrice(pricing.Text("completion"));
        if (inputPrice is null || outputPrice is null)
        {
            return "";
        }
        if (inputPrice < 0 || outputPrice < 0)
        {
            // This is how OpenRouter marks a model that passes the message on to another one.
            return "price varies";
        }
        if (inputPrice == 0 && outputPrice == 0)
        {
            return "free";
        }
        return $"{DescribeMillion(inputPrice.Value)} in, {DescribeMillion(outputPrice.Value)} out";
    }

    private static double? ReadPrice(string? text)
    {
        bool isNumber = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double price);
        return isNumber ? price : null;
    }

    private static string DescribeMillion(double pricePerToken)
    {
        const double million = 1_000_000;
        const double smallestPriceToShow = 0.01;
        double price = pricePerToken * million;
        if (price > 0 && price < smallestPriceToShow)
        {
            return "under $0.01";
        }
        return "$" + price.ToString("0.00", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Companies with the most models come first. Within a company, the order stays the same,
    /// which is from new to old. OpenRouter's own entries choose a model by themselves, so they are at the top.
    /// </summary>
    private static ValueList<AgentModel> GroupByCompany(List<AgentModel> models)
    {
        // Meta has two ids with the same name, and its models belong together.
        List<IGrouping<string, AgentModel>> groups = models.GroupBy(model => model.Company?.Name ?? "").ToList();
        groups.Sort(CompareGroups);
        return groups.SelectMany(group => group).ToValueList();
    }

    private static int CompareGroups(IGrouping<string, AgentModel> first, IGrouping<string, AgentModel> second)
    {
        bool isFirstRouter = first.First().Company?.Id == RouterCompanyId;
        bool isSecondRouter = second.First().Company?.Id == RouterCompanyId;
        if (isFirstRouter != isSecondRouter)
        {
            return isFirstRouter ? -1 : 1;
        }
        int byCount = second.Count().CompareTo(first.Count());
        return byCount != 0 ? byCount : string.CompareOrdinal(first.Key, second.Key);
    }
}

/// <summary>Remembers how much text each model can handle, for when an agent starts.</summary>
internal sealed class OpenRouterModelLimits
{
    public static readonly OpenRouterModelLimits Shared = new();

    private readonly Lock changeLock = new();
    private readonly Dictionary<string, AgentModel> models = [];

    public void Remember(IEnumerable<AgentModel> newModels)
    {
        lock (changeLock)
        {
            foreach (AgentModel model in newModels)
            {
                models[model.Id] = model;
            }
        }
    }

    /// <summary>Null when OpenRouter has not listed this model yet.</summary>
    public AgentModel? ModelWithId(string id)
    {
        lock (changeLock)
        {
            return models.GetValueOrDefault(id);
        }
    }
}
