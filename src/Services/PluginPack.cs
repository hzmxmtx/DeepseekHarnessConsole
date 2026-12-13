using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PCL;

internal record PluginPack(int Format, Plugin[] Plugins)
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    void Validate()
    {
        if (Format != 1 || Plugins.Length is 0 or > 500 ||
            Plugins.Any(p => p == null || !PluginMarket.PackageName(p.Name) ||
                p.Version != "" && !PluginMarket.Stable(p.Version)) ||
            Plugins.DistinctBy(p => p.Name).Count() != Plugins.Length)
            throw new InvalidDataException("整合包格式或插件信息无效。");
    }

    public static PluginPack Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 512 * 1024) throw new InvalidDataException();
        var pack = JsonSerializer.Deserialize<PluginPack>(stream, Json) ?? throw new InvalidDataException();
        pack.Validate();
        return pack;
    }

    public void Save(string path)
    {
        Validate();
        if (!path.EndsWith(".dshpack.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("文件名应以 .dshpack.json 结尾。");
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(file, this, Json);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

internal record PackEntry(Plugin Plugin, Listing? Install, string Detail, bool Available);

internal sealed partial class Plugins
{
    public PackEntry[] Preview(PluginPack pack, Catalog catalog)
    {
        var packages = catalog.Items.ToLookup(i => i.Package);
        return pack.Plugins.Select(Entry).ToArray();

        PackEntry Entry(Plugin plugin)
        {
            var name = plugin.Name;
            var matches = packages[name];
            if (Protected(name) || matches.Any(i => i.Flagged))
                return new(plugin, null, "受保护或有风险标记", false);
            var local = Items.Find(p => p.Name == name);
            if (local != null)
            {
                if (!plugin.Enabled && !deps.ContainsKey(name))
                    return new(plugin, null, "缺少依赖声明，不能停用", false);
                var version = local.Version == "" ? "自定义版本" : local.Version;
                return new(plugin, null, $"保留本地 {version}", true);
            }
            var listing = matches.FirstOrDefault(i => i.Version == plugin.Version);
            if (listing == null || !Can(PluginAction.Install, name, listing))
                return new(plugin, null, "市场无对应版本", false);
            return new(plugin, listing, $"安装 · {listing.Repository}", true);
        }
    }

    public void Import(Desktop desktop, PackEntry[] entries, Action<string> progress)
    {
        if (entries.Length == 0 || entries.Any(e => !e.Available || Protected(e.Plugin.Name)))
            throw new InvalidOperationException();
        Repair.RequireStopped(desktop, target);
        var current = this;
        foreach (var entry in entries.Where(e => e.Install != null))
        {
            var plugin = entry.Plugin;
            progress(plugin.Name);
            current.Apply(desktop, PluginAction.Install, plugin.Name, entry.Install);
            current = new Plugins(target, profile);
            if (!plugin.Enabled)
            {
                current.Apply(desktop, PluginAction.Disable, plugin.Name);
                current = new Plugins(target, profile);
            }
        }
        Repair.RequireStopped(desktop, target);
        using var guard = LockManifest();
        var fresh = new Plugins(target, profile);
        if (fresh.original != current.original || entries.Any(e => fresh.Protected(e.Plugin.Name) ||
            !fresh.Items.Any(p => p.Name == e.Plugin.Name))) throw new IOException();

        fresh.WriteOrder(desktop, fresh.PackOrder(entries.Select(e => e.Plugin).ToArray()));
    }

    internal List<string> PackOrder(Plugin[] selected)
    {
        var rank = selected.Select((p, i) => (p.Name, Index: p.Enabled ? i : -1)).ToDictionary(p => p.Name, p => p.Index);
        var order = bundles.Where(n => !rank.TryGetValue(n, out var i) || i >= 0).ToList();
        order.AddRange(selected.Where(p => p.Enabled && !bundles.Contains(p.Name)).Select(p => p.Name));

        // Match the single-plugin move controls: never reorder across a protected component.
        var slots = new List<int>();
        for (int i = 0; i <= order.Count; i++)
        {
            if (i < order.Count && !Protected(order[i]))
            {
                if (rank.ContainsKey(order[i])) slots.Add(i);
                continue;
            }
            var names = slots.Select(index => order[index]).OrderBy(n => rank[n]).ToArray();
            for (int j = 0; j < slots.Count; j++) order[slots[j]] = names[j];
            slots.Clear();
        }
        return order;
    }
}
