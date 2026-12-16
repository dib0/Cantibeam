using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cantibeam.Core;
using Cantibeam.Core.Songs;
using Cantibeam.Import.Songs.Formats;

namespace Cantibeam.Import.Songs;

/// <summary>A plan (one service) in Planning Center Services.</summary>
public sealed record PlanSummary(string ServiceTypeId, string PlanId, string ServiceType, string Title, string Dates, DateTimeOffset? SortDate)
{
    /// <summary>"Sunday service – 15 December 2026 – Advent 3", as the list shows it.</summary>
    public override string ToString() => string.Join(" – ", new[] { ServiceType, Dates, Title }.Where(p => !string.IsNullOrWhiteSpace(p)));
}

/// <summary>What one item of a plan is.</summary>
public enum PlanEntryKind
{
    /// <summary>A song, with its arrangement's lyrics when Planning Center has them.</summary>
    Song,

    /// <summary>A section heading in the plan, such as "Worship" or "Sermon".</summary>
    Header,

    /// <summary>Anything else: a welcome, the offering, a reading, a video.</summary>
    Item,
}

/// <summary>One item of a plan, in order.</summary>
public sealed record PlanEntry(PlanEntryKind Kind, string Title, string Description, Song? Song);

/// <summary>One item of a schedule to send to a plan: its title, and for an announcement its text.</summary>
public sealed record PlanItemToSend(string Title, string Description);

/// <summary>What sending a schedule to a plan did.</summary>
public sealed record PlanSendResult(IReadOnlyList<string> Added, IReadOnlyList<string> AlreadyThere);

/// <summary>
/// Reads upcoming plans and their items from Planning Center Services with a personal access token, the same
/// way as the song import (<see cref="PlanningCenterFormat"/>), and adds a schedule's items to a plan. Sending only
/// adds: items already in the plan are found by title and left as they are, and nothing is moved or deleted.
/// </summary>
public sealed class PlanningCenterPlans(Func<HttpMessageHandler>? handlerFactory = null)
{
    private const int MaxServiceTypes = 50;
    private const int PlansPerType = 10;

    /// <summary>The next plans of every service type, soonest first.</summary>
    public async Task<IReadOnlyList<PlanSummary>> GetUpcomingAsync(string applicationId, string secret, CancellationToken cancellationToken = default)
    {
        Check(applicationId, secret);
        using var http = PlanningCenterFormat.CreateClient(handlerFactory, applicationId, secret);
        using var types = await PlanningCenterFormat.GetJsonAsync(http, $"service_types?per_page={MaxServiceTypes}", cancellationToken).ConfigureAwait(false);
        var plans = new List<PlanSummary>();
        foreach (var type in PlanningCenterFormat.Data(types.RootElement))
        {
            if (Id(type) is not { } typeId)
            {
                continue;
            }

            var typeName = type.TryGetProperty("attributes", out var ta) ? PlanningCenterFormat.Text(ta, "name") : string.Empty;
            using var page = await PlanningCenterFormat.GetJsonAsync(http, $"service_types/{Uri.EscapeDataString(typeId)}/plans?filter=future&order=sort_date&per_page={PlansPerType}", cancellationToken).ConfigureAwait(false);
            foreach (var plan in PlanningCenterFormat.Data(page.RootElement))
            {
                if (Id(plan) is not { } planId || !plan.TryGetProperty("attributes", out var attributes))
                {
                    continue;
                }

                var sort = PlanningCenterFormat.Text(attributes, "sort_date");
                plans.Add(new PlanSummary(
                    typeId, planId, typeName, PlanningCenterFormat.Text(attributes, "title"), PlanningCenterFormat.Text(attributes, "dates"),
                    DateTimeOffset.TryParse(sort, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null));
            }
        }

        return [.. plans.OrderBy(p => p.SortDate ?? DateTimeOffset.MaxValue).ThenBy(p => p.ServiceType, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The items of a plan in their order, songs with their lyrics from the arrangement chosen in the plan.</summary>
    public async Task<IReadOnlyList<PlanEntry>> GetItemsAsync(string applicationId, string secret, PlanSummary plan, CancellationToken cancellationToken = default)
    {
        Check(applicationId, secret);
        ArgumentNullException.ThrowIfNull(plan);
        using var http = PlanningCenterFormat.CreateClient(handlerFactory, applicationId, secret);
        using var page = await PlanningCenterFormat.GetJsonAsync(
            http,
            $"service_types/{Uri.EscapeDataString(plan.ServiceTypeId)}/plans/{Uri.EscapeDataString(plan.PlanId)}/items?include=song,arrangement&per_page=100",
            cancellationToken).ConfigureAwait(false);

        // Songs and arrangements come once, in "included", and items point to them.
        var included = new Dictionary<(string Type, string Id), JsonElement>();
        if (page.RootElement.TryGetProperty("included", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var resource in list.EnumerateArray())
            {
                if (Id(resource) is { } id && resource.TryGetProperty("type", out var type) && type.GetString() is { } typeName && resource.TryGetProperty("attributes", out var attributes))
                {
                    included[(typeName, id)] = attributes;
                }
            }
        }

        var entries = new List<PlanEntry>();
        foreach (var item in PlanningCenterFormat.Data(page.RootElement).OrderBy(Sequence))
        {
            if (!item.TryGetProperty("attributes", out var attributes))
            {
                continue;
            }

            var title = PlanningCenterFormat.Text(attributes, "title");
            var description = PlanningCenterFormat.Text(attributes, "description");
            switch (PlanningCenterFormat.Text(attributes, "item_type"))
            {
                case "header":
                    entries.Add(new PlanEntry(PlanEntryKind.Header, title, description, null));
                    break;
                case "song":
                    var song = Related(item, "song") is { } songId && included.TryGetValue(("Song", songId), out var songAttributes)
                        ? PlanningCenterFormat.SongFrom(songAttributes, Related(item, "arrangement") is { } arrangementId && included.TryGetValue(("Arrangement", arrangementId), out var arrangement) ? arrangement : default)
                        : null;
                    if (song is not null && song.Title.Length == 0)
                    {
                        song.Title = title;
                    }

                    entries.Add(new PlanEntry(PlanEntryKind.Song, title.Length > 0 ? title : song?.Title ?? string.Empty, description, song));
                    break;
                default:
                    entries.Add(new PlanEntry(PlanEntryKind.Item, title, description, null));
                    break;
            }
        }

        return entries;
    }

    /// <summary>
    /// Adds the items that the plan does not have yet (by title, ignoring case) at the end of the plan, in the
    /// schedule's order. Planning Center's headings, songs and times are left alone.
    /// </summary>
    public async Task<PlanSendResult> SendAsync(string applicationId, string secret, PlanSummary plan, IReadOnlyList<PlanItemToSend> items, CancellationToken cancellationToken = default)
    {
        Check(applicationId, secret);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(items);
        using var http = PlanningCenterFormat.CreateClient(handlerFactory, applicationId, secret);
        var path = $"service_types/{Uri.EscapeDataString(plan.ServiceTypeId)}/plans/{Uri.EscapeDataString(plan.PlanId)}/items";
        using var page = await PlanningCenterFormat.GetJsonAsync(http, path + "?per_page=100", cancellationToken).ConfigureAwait(false);
        var existing = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var last = 0;
        foreach (var item in PlanningCenterFormat.Data(page.RootElement))
        {
            if (item.TryGetProperty("attributes", out var attributes))
            {
                existing.Add(PlanningCenterFormat.Text(attributes, "title"));
                last = Math.Max(last, Sequence(item) == int.MaxValue ? 0 : Sequence(item));
            }
        }

        var added = new List<string>();
        var there = new List<string>();
        foreach (var item in items)
        {
            var title = item.Title.Trim();
            if (title.Length == 0)
            {
                continue;
            }

            if (!existing.Add(title))
            {
                there.Add(title);
                continue;
            }

            var body = new JsonObject
            {
                ["data"] = new JsonObject
                {
                    ["type"] = "Item",
                    ["attributes"] = new JsonObject
                    {
                        ["title"] = title,
                        ["item_type"] = "item",
                        ["description"] = Shorten(item.Description),
                        ["sequence"] = ++last,
                    },
                },
            }.ToJsonString();
            using var answer = await PlanningCenterFormat.SendJsonAsync(http, HttpMethod.Post, path, body, cancellationToken).ConfigureAwait(false);
            added.Add(title);
        }

        return new PlanSendResult(added, there);
    }

    // Planning Center keeps descriptions short; the first lines of an announcement are enough to know what it is.
    private static string Shorten(string text)
    {
        text = text.Trim();
        return text.Length <= 250 ? text : text[..249].TrimEnd() + "…";
    }

    private static void Check(string applicationId, string secret)
    {
        if (string.IsNullOrWhiteSpace(applicationId) || string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidDataException(CoreText.T("Enter the application ID and the secret of a Planning Center personal access token."));
        }
    }

    private static int Sequence(JsonElement item) =>
        item.TryGetProperty("attributes", out var a) && a.TryGetProperty("sequence", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var n) ? n : int.MaxValue;

    private static string? Id(JsonElement resource) =>
        resource.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } text ? text : null;

    private static string? Related(JsonElement item, string name) =>
        item.TryGetProperty("relationships", out var relationships) && relationships.TryGetProperty(name, out var relation)
        && relation.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            ? Id(data)
            : null;
}
