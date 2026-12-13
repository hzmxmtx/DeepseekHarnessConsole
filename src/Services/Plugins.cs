using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PCL;

internal enum PluginAction { Install, Update, Remove, Enable, Disable, Earlier, Later }
internal record Plugin(string Name, string Version, bool Enabled);

internal sealed partial class Plugins
{
    readonly Target target;
    readonly string profile, path, original;
    readonly HashSet<string> shipped;
    readonly List<string> bundles;
    readonly Dictionary<string, string> deps;
    public List<Plugin> Items { get; }

    public bool Protected(string name) => !PluginMarket.PackageName(name) || name.StartsWith("@deepseek-ai/") ||
        name.Contains("next", StringComparison.OrdinalIgnoreCase) || shipped.Contains(name);

    // Read the packaged app's own metadata without starting Electron or loading user code.
    static HashSet<string> Shipped(Target target)
    {
        if (!target.Installed) throw new IOException();
        using var stream = File.OpenRead(target.Archive);
        using var reader = new BinaryReader(stream);
        if (reader.ReadInt32() != 4) throw new InvalidDataException();
        int header = reader.ReadInt32(), payload = reader.ReadInt32(), length = reader.ReadInt32();
        if (header is < 8 or > 67108864 || payload != header - 4 || length < 2 || length > header - 8)
            throw new InvalidDataException();
        using var index = JsonDocument.Parse(reader.ReadBytes(length));
        var files = index.RootElement.GetProperty("files");
        _ = files.GetProperty("lib").GetProperty("files").GetProperty("plugin-cli.js");
        var entry = files.GetProperty("package.json");
        if (!long.TryParse(entry.GetProperty("offset").GetString(), out var offset) || offset < 0 ||
            entry.GetProperty("size").GetInt32() is not (> 0 and <= 2097152)) throw new InvalidDataException();
        stream.Position = checked(8 + header + offset);
        var manifest = JsonSerializer.Deserialize<JsonElement>(reader.ReadBytes(entry.GetProperty("size").GetInt32()));
        var names = manifest.GetProperty("dependencies").EnumerateObject()
            .Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        names.Add(manifest.GetProperty("name").GetString()!);
        foreach (var n in manifest.GetProperty("dsh").GetProperty("optionalBundles").EnumerateArray())
            names.Add(n.GetString()!);
        return names;
    }

    public Plugins(Target target, string profile)
    {
        this.target = target;
        this.profile = profile;
        if (target.LocationError || !Checks.ValidProfile(profile) || !Path.IsPathFullyQualified(target.Home) ||
            target.Home == Path.GetPathRoot(target.Home)) throw new IOException();
        var profiles = Path.Combine(target.Home, "profiles");
        var dir = Path.Combine(profiles, profile);
        foreach (var directory in new[] { target.Home, profiles, dir })
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        var active = Path.Combine(target.Home, "desktop-next.json");
        string? selected;
        try { selected = Checks.ReadObject(active).GetProperty("active").GetString(); }
        catch (FileNotFoundException) { selected = "desktop"; }
        if (selected != profile) throw new IOException();
        path = Path.Combine(dir, "package.json");
        original = Checks.ReadObject(path).GetRawText();
        var json = JsonSerializer.Deserialize<JsonElement>(original, new JsonSerializerOptions { AllowDuplicateProperties = false });
        bundles = json.GetProperty("dsh").GetProperty("profile").GetProperty("bundles")
            .EnumerateArray().Select(b => b.GetString() ?? throw new JsonException()).ToList();
        deps = json.TryGetProperty("dependencies", out var dependencies)
            ? dependencies.EnumerateObject().ToDictionary(d => d.Name, d => d.Value.GetString() ?? throw new JsonException()) : [];
        shipped = Shipped(target);
        Items = bundles.Union(deps.Keys).Where(n => !Protected(n)).Select(name =>
        {
            var spec = deps.GetValueOrDefault(name, "").TrimStart('^', '~');
            return new Plugin(name, PluginMarket.Stable(spec) ? spec : "", bundles.Contains(name));
        }).ToList();
    }

    public bool Can(PluginAction action, string name, Listing? listing = null)
    {
        if (Protected(name) || listing?.Flagged == true) return false;
        var item = Items.Find(p => p.Name == name);
        var i = bundles.IndexOf(name);
        return action switch
        {
            PluginAction.Install => item == null && listing?.Package == name && PluginMarket.Stable(listing.Version),
            PluginAction.Update => item is { Version.Length: > 0 } && listing?.Package == name &&
                PluginMarket.Stable(listing.Version) && Version.Parse(listing.Version) > Version.Parse(item.Version),
            PluginAction.Enable => item?.Enabled == false,
            PluginAction.Disable => item?.Enabled == true,
            PluginAction.Earlier => i > 0 && !Protected(bundles[i - 1]),
            PluginAction.Later => i >= 0 && i + 1 < bundles.Count && !Protected(bundles[i + 1]),
            PluginAction.Remove => item != null && deps.ContainsKey(name),
            _ => false
        };
    }

    public void Reveal(Desktop desktop, string name)
    {
        var latest = desktop.Discover();
        if (latest.LocationError || latest.Home != target.Home || !Items.Any(p => p.Name == name) ||
            !new Plugins(target, profile).Items.Any(p => p.Name == name)) throw new IOException();
        var folder = Path.Combine(Path.GetDirectoryName(path)!, "node_modules");
        foreach (var part in name.Split('/'))
        {
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
            folder = Path.Combine(folder, part);
        }
        // Select the package entry itself, including package-manager junctions.
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();
        desktop.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = false, Arguments = $"/select,\"{folder}\""
        });
    }

    FileStream LockManifest() => new(path + ".pcl.lock", FileMode.CreateNew, FileAccess.Write,
        FileShare.None, 1, FileOptions.DeleteOnClose);

    string BackupPath() => path + $".{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}" + Repair.BackupSuffix;

    public void Apply(Desktop desktop, PluginAction action, string name, Listing? listing = null)
    {
        if (!Can(action, name, listing) || desktop.Running()) throw new InvalidOperationException();
        var add = action is PluginAction.Install or PluginAction.Update;
        if (add) desktop.Market.Verify(listing!).GetAwaiter().GetResult();
        var latest = desktop.Discover();
        if (latest.LocationError || latest.Home != target.Home) throw new IOException();
        var fresh = new Plugins(target, profile);
        using var guard = LockManifest();
        if (original != fresh.original || !fresh.Can(action, name, listing) || desktop.Running())
            throw new InvalidOperationException();
        if (Checks.ReadObject(path).GetRawText() != original) throw new IOException();
        if (add || action == PluginAction.Remove)
        {
            var info = new ProcessStartInfo(target.Exe)
            {
                WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardInput = true
            };
            info.Environment["ELECTRON_RUN_AS_NODE"] = "1";
            info.Environment["DSH_HOME"] = target.Home;
            info.Environment.Remove("NODE_OPTIONS");
            info.Environment.Remove("NODE_PATH");
            info.Environment.Remove("ELECTRON_NO_ASAR");
            info.ArgumentList.Add("--expose-internals");
            info.ArgumentList.Add(Path.Combine(target.Archive, "lib", "plugin-cli.js"));
            info.ArgumentList.Add(profile);
            info.ArgumentList.Add(add ? "add" : "remove");
            info.ArgumentList.Add(add ? $"{name}@{listing!.Version}" : name);
            if (add) info.ArgumentList.Add("--save-exact");
            info.ArgumentList.Add("--ignore-scripts");
            File.Copy(path, BackupPath());
            if (desktop.RunPlugin(info) != 0) throw new IOException();
            var after = new Plugins(target, profile).Items.Find(p => p.Name == name);
            if (add ? after?.Version != listing!.Version || action == PluginAction.Install && !after.Enabled
                    : after != null) throw new IOException();
            return;
        }

        var order = bundles.ToList();
        if (action == PluginAction.Enable) order.Add(name);
        else if (action == PluginAction.Disable) order.RemoveAll(n => n == name);
        else
        {
            var i = order.IndexOf(name);
            var j = action == PluginAction.Earlier ? i - 1 : i + 1;
            (order[i], order[j]) = (order[j], order[i]);
        }
        WriteOrder(desktop, order);
    }

    void WriteOrder(Desktop desktop, List<string> order)
    {
        if (bundles.SequenceEqual(order)) return;
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write))
                file.Write(WithOrder(order));
            if (Checks.ReadObject(path).GetRawText() != original || desktop.Running()) throw new IOException();
            File.Replace(temp, path, BackupPath());
        }
        finally { File.Delete(temp); }
    }

    internal byte[] WithoutThirdParty() => WithOrder(bundles.Where(Protected));

    byte[] WithOrder(IEnumerable<string> order)
    {
        var json = JsonNode.Parse(original)!;
        json["dsh"]!["profile"]!["bundles"] = JsonSerializer.SerializeToNode(order);
        return JsonSerializer.SerializeToUtf8Bytes(json, new JsonSerializerOptions { WriteIndented = true });
    }
}
