using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SalsaNOWSettings.Helpers;

public sealed class SteamGame
{
    public string AppId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string RunUrl => SteamGames.RunUrl(AppId);
}

public static class SteamGames
{
    private static readonly HttpClient Client = CreateClient();

    public static string RunUrl(string appId) => "steam://run/" + appId.Trim();

    public static bool IsAppId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Length is 0 or > 10)
        {
            return false;
        }

        foreach (var character in trimmed)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    public static async Task<IReadOnlyList<SteamGame>> SearchAsync(string query, CancellationToken cancellation)
    {
        query = query.Trim();
        if (query.Length == 0 || (query.Length < 2 && !IsAppId(query)))
        {
            return [];
        }

        var lookup = IsAppId(query)
            ? LookupAsync(query, cancellation)
            : Task.FromResult<SteamGame?>(null);
        var find = query.Length >= 2
            ? FindAsync(query, cancellation)
            : Task.FromResult<IReadOnlyList<SteamGame>>([]);

        try
        {
            await Task.WhenAll(lookup, find).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
        }

        var direct = lookup.Status == TaskStatus.RanToCompletion ? lookup.Result : null;
        var matches = find.Status == TaskStatus.RanToCompletion ? find.Result : [];
        var results = new List<SteamGame>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (direct is not null && seen.Add(direct.AppId))
        {
            results.Add(direct);
        }

        foreach (var game in matches)
        {
            if (!string.IsNullOrWhiteSpace(game.AppId) &&
                !string.IsNullOrWhiteSpace(game.Name) &&
                seen.Add(game.AppId))
            {
                results.Add(game);
            }
        }

        if (results.Count == 0 && IsAppId(query) && find.Status == TaskStatus.RanToCompletion && lookup.Status != TaskStatus.Canceled)
        {
            results.Add(new SteamGame { AppId = query, Name = "App " + query });
        }

        if (results.Count == 0 && !cancellation.IsCancellationRequested && (find.IsFaulted || find.IsCanceled || lookup.IsCanceled))
        {
            throw find.IsFaulted
                ? find.Exception?.GetBaseException() ?? new HttpRequestException("Couldn't reach Steam.")
                : new TimeoutException("Couldn't reach Steam.");
        }

        return results;
    }

    private static async Task<IReadOnlyList<SteamGame>> FindAsync(string query, CancellationToken cancellation)
    {
        try
        {
            var community = await CommunitySearchAsync(query, cancellation).ConfigureAwait(false);
            if (community.Count > 0)
            {
                return community;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return await StoreSearchAsync(query, cancellation).ConfigureAwait(false);
        }

        return await StoreSearchAsync(query, cancellation).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<SteamGame>> CommunitySearchAsync(string query, CancellationToken cancellation)
    {
        var url = "https://steamcommunity.com/actions/SearchApps/" + Uri.EscapeDataString(query);
        using var document = await ReadJsonAsync(url, cancellation).ConfigureAwait(false);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var games = new List<SteamGame>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var id = ReadString(item, "appid");
            var name = ReadString(item, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            games.Add(new SteamGame { AppId = id, Name = name });
            if (games.Count == 20)
            {
                break;
            }
        }

        return games;
    }

    private static async Task<IReadOnlyList<SteamGame>> StoreSearchAsync(string query, CancellationToken cancellation)
    {
        var url = "https://store.steampowered.com/api/storesearch/?term=" +
                  Uri.EscapeDataString(query) +
                  "&l=english&cc=US";
        using var document = await ReadJsonAsync(url, cancellation).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var games = new List<SteamGame>();
        foreach (var item in items.EnumerateArray())
        {
            if (string.Equals(ReadString(item, "type"), "sub", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var id = ReadString(item, "id");
            var name = ReadString(item, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            games.Add(new SteamGame { AppId = id, Name = name });
        }

        return games;
    }

    private static async Task<SteamGame?> LookupAsync(string appId, CancellationToken cancellation)
    {
        try
        {
            using var document = await ReadJsonAsync(
                "https://store.steampowered.com/api/appdetails?appids=" + appId + "&filters=basic",
                cancellation).ConfigureAwait(false);
            if (!document.RootElement.TryGetProperty(appId, out var node) ||
                !node.TryGetProperty("success", out var success) ||
                success.ValueKind != JsonValueKind.True ||
                !node.TryGetProperty("data", out var data))
            {
                return null;
            }

            var name = ReadString(data, "name");
            return string.IsNullOrWhiteSpace(name) ? null : new SteamGame { AppId = appId, Name = name };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<JsonDocument> ReadJsonAsync(string url, CancellationToken cancellation)
    {
        using var response = await Client.GetAsync(url, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellation).ConfigureAwait(false);
    }

    private static string? ReadString(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SalsaNOWSettings");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }
}
