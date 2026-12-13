using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PCL;

internal record Listing(string Title, string Summary, string Url, string Package, string Version,
    string Category, int? Stars, int? Downloads, string Added, string Capabilities, bool Flagged,
    Uri? Icon, Uri[] Screenshots)
{
    [JsonIgnore] public string Repository { get; } = Url["https://github.com/".Length..].Split("/tree/")[0];
    [JsonIgnore] public string Author => Repository.Split('/')[0];
    [JsonIgnore] public string Key => Url + "#" + Title;
    public bool Matches(string word) => Title.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        Repository.Contains(word, StringComparison.OrdinalIgnoreCase) || Package.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        Summary.Contains(word, StringComparison.OrdinalIgnoreCase) || Category.Contains(word, StringComparison.OrdinalIgnoreCase);
}

internal record Catalog(List<Listing> Items, string Updated, bool Cached = false, bool Bundled = false);

internal sealed class PluginMarket(HttpClient http, string directory, string? legacyDirectory = null)
{
    const string Endpoint = "https://cdn.jsdelivr.net/npm/dsh-plugin-catalog/plugins.json";
    const int Limit = 48 * 1024 * 1024;
    readonly string cache = Path.Combine(directory, "catalog.json");
    readonly string favorites = Path.Combine(directory, "favorites.json");
    HashSet<string>? saved;
    Task<Catalog>? local;
    Task<Catalog>? download;
    DateTime refreshAt;
    public bool NeedsRefresh => DateTime.UtcNow >= refreshAt;
    public MarketImages Images { get; } = new(http);

    public static PluginMarket Online() => ForUser(new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.All
    }) { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = Limit },
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal static PluginMarket ForUser(HttpClient client, string root) => new(client,
        Path.Combine(root, "DSH-Console", "Market"), Path.Combine(root, "PCL-DSH", "Market"));

    string ReadPath(string path) => legacyDirectory == null || File.Exists(path)
        ? path : Path.Combine(legacyDirectory, Path.GetFileName(path));

    internal static bool PackageName(string name) => name.Length <= 214 &&
        Regex.IsMatch(name, @"\A(?:@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*\z") &&
        !Regex.IsMatch(name, @"(?:\A|/)(?:node_modules|con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|\z)") &&
        !name.EndsWith('.');

    internal static bool Stable(string value) =>
        Regex.IsMatch(value, @"\A(?:0|[1-9][0-9]{0,8})(?:\.(?:0|[1-9][0-9]{0,8})){2}\z");

    static string Text(JsonElement item, string key, int limit = 256)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(key, out var field) ||
            field.ValueKind != JsonValueKind.String) return "";
        var value = field.GetString()!.Trim();
        return value.Length > limit || Regex.IsMatch(value, @"[\p{Cc}\p{Cf}]|dsh[\s_-]*next", RegexOptions.IgnoreCase)
            ? "" : value;
    }

    static int? Number(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var n) && n >= 0 ? n : null;

    static string Date(JsonElement item, string key)
    {
        var value = Text(item, key, 10);
        return DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _) ? value : "";
    }

    internal static Catalog Parse(byte[] bytes, CancellationToken cancel)
    {
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var json = doc.RootElement;
        if (Text(json, "name") != "awesome-dsh-plugin" || !json.TryGetProperty("plugins", out var items) ||
            items.ValueKind != JsonValueKind.Array || items.GetArrayLength() is 0 or > 50000 ||
            Number(json, "count") != items.GetArrayLength() ||
            !json.TryGetProperty("categories", out var categories) || categories.ValueKind != JsonValueKind.Object)
            throw new JsonException();
        List<Listing> result = [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            var url = Text(item, "url", 512);
            var title = Text(item, "name", 150);
            if (title == "" || !Regex.IsMatch(url,
                @"\Ahttps://github\.com/[a-zA-Z0-9][a-zA-Z0-9-]{0,99}/[a-zA-Z0-9_-][a-zA-Z0-9._-]{0,99}(?:/tree(?:/[a-zA-Z0-9_-][a-zA-Z0-9._-]*)+)?\z")
                || !seen.Add(url + "#" + title)) continue;
            var category = categories.TryGetProperty(Text(item, "category"), out var cat) ? Text(cat, "zh", 40) : "";
            item.TryGetProperty("description", out var desc);
            var summary = Text(desc, "zh", 2000);
            var name = Text(item, "npm");
            var version = Text(item, "version");
            var flags = item.TryGetProperty("capabilityRedLines", out var lines) && lines.ValueKind == JsonValueKind.Array &&
                lines.GetArrayLength() > 0;
            var capabilities = item.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Array
                ? string.Join("、", caps.EnumerateArray().Take(24).Where(c => c.ValueKind == JsonValueKind.String)
                    .Select(c => c.GetString()!).Where(c => Regex.IsMatch(c, @"\A[a-z-]{1,32}\z"))) : "";
            var repository = url["https://github.com/".Length..].Split("/tree/")[0];
            var screenshots = item.TryGetProperty("screenshots", out var shots) && shots.ValueKind == JsonValueKind.Array
                ? shots.EnumerateArray().Take(12).Where(s => s.ValueKind == JsonValueKind.String)
                    .Select(s => MarketImages.Source(s.GetString()!, repository)).OfType<Uri>().Distinct().ToArray() : [];
            result.Add(new(title, summary == "" ? Text(desc, "en", 2000) : summary, url,
                PackageName(name) && Stable(version) ? name : "", Stable(version) ? version : "",
                category == "" ? "其他" : category, Number(item, "stars"), Number(item, "downloads"),
                Date(item, "added"), capabilities, flags, MarketImages.Source(Text(item, "icon", 1024), repository), screenshots));
        }
        if (result.Count == 0) throw new JsonException();
        return new(result, Date(json, "updated"));
    }

    void Save(string path, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    public bool Favorite(Listing entry) => saved?.Contains(entry.Key) == true;

    public void Toggle(Listing entry)
    {
        if (saved == null) throw new IOException();
        var next = new HashSet<string>(saved, StringComparer.OrdinalIgnoreCase);
        if (!next.Remove(entry.Key)) next.Add(entry.Key);
        Save(favorites, JsonSerializer.SerializeToUtf8Bytes(next));
        saved = next;
    }

    public Task<Catalog> Local() => local ??= Task.Run(ReadLocal);

    Catalog ReadLocal()
    {
        if (saved == null)
        {
            try
            {
                var path = ReadPath(favorites);
                var keys = File.Exists(path) ? JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(path)) : [];
                saved = new(keys ?? [], StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        try
        {
            var file = new FileInfo(ReadPath(cache));
            if (file.Exists && file.Length <= Limit)
            {
                var cached = Parse(File.ReadAllBytes(file.FullName), default);
                refreshAt = file.LastWriteTimeUtc.AddHours(6);
                return cached with { Cached = true };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        using var stream = typeof(PluginMarket).Assembly.GetManifestResourceStream("catalog.br")!;
        using var unpack = new BrotliStream(stream, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Catalog>(unpack)! with { Bundled = true };
    }

    // Views share the download. Navigating away cancels only the view's wait.
    public Task<Catalog> Refresh()
    {
        if (download is { IsCompleted: false }) return download;
        return download = Download();
    }

    async Task<Catalog> Download()
    {
        var data = await Task.Run(async () =>
        {
            var bytes = await http.GetByteArrayAsync(Endpoint).ConfigureAwait(false);
            var parsed = Parse(bytes, default);
            try { Save(cache, bytes); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return parsed;
        });
        local = Task.FromResult(data);
        refreshAt = DateTime.UtcNow.AddHours(6);
        return data;
    }

    public async Task Verify(Listing listing)
    {
        if (listing.Flagged || !PackageName(listing.Package) || !Stable(listing.Version)) throw new InvalidDataException();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var response = await http.GetAsync($"https://registry.npmjs.org/{Uri.EscapeDataString(listing.Package)}/{listing.Version}",
            HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
        var manifest = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false),
            new JsonSerializerOptions { AllowDuplicateProperties = false });
        if (Text(manifest, "name") != listing.Package || Text(manifest, "version") != listing.Version ||
            !manifest.TryGetProperty("dsh", out var dsh) || dsh.ValueKind != JsonValueKind.Object ||
            !dsh.TryGetProperty("bundle", out var bundle) || bundle.ValueKind != JsonValueKind.Object ||
            !manifest.TryGetProperty("repository", out var repository)) throw new InvalidDataException();
        var url = repository.ValueKind == JsonValueKind.String ? repository.GetString()! : Text(repository, "url");
        var normalized = Regex.Replace(url, @"^git\+|(?:\.git)?/?$", "");
        if (!normalized.Equals("https://github.com/" + listing.Repository, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
    }
}
