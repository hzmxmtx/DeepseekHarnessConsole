using System.IO;
using System.Text.Json;

namespace PCL;

internal static class Profiles
{
    const string Selection = "desktop-next.json";
    static readonly string[] WebBundles = ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app"];

    static bool RealDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    static bool Selectable(string root, string name)
    {
        if (!Checks.ValidProfile(name)) return false;
        try
        {
            var directory = Path.Combine(root, name);
            if (!RealDirectory(directory)) return false;
            var manifest = Checks.ReadObject(Path.Combine(directory, "package.json"));
            if (!Checks.ValidManifest(manifest)) return false;
            var dsh = manifest.GetProperty("dsh");
            var bundles = dsh.GetProperty("profile").GetProperty("bundles").EnumerateArray()
                .Select(b => b.GetString()).ToHashSet(StringComparer.Ordinal);
            if (!WebBundles.All(bundles.Contains)) return false;

            // Only unmigrated profiles read feature switches from a separate file.
            if (!bundles.Contains("dsh-desktop-next") ||
                dsh.TryGetProperty("desktopNextPlugins", out var v) && v.GetRawText() == "1") return true;
            JsonElement flags;
            try { flags = Checks.ReadObject(Path.Combine(directory, "desktop-next.features.json")); }
            catch (FileNotFoundException) { return true; }
            return flags.TryGetProperty("remoteControl", out _) && flags.TryGetProperty("market", out _) &&
                flags.EnumerateObject().All(p => p.Name is ("remoteControl" or "market" or "dshMarket" or "officialMarket")
                    && p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    public static string[] List(Target target)
    {
        if (target.LocationError || !Path.IsPathFullyQualified(target.Home) ||
            target.Home == Path.GetPathRoot(target.Home)) return [];
        var root = Path.Combine(target.Home, "profiles");
        try
        {
            if (!RealDirectory(target.Home) || !RealDirectory(root)) return [];
            return Directory.EnumerateDirectories(root).Select(path => Path.GetFileName(path))
                .Where(name => Selectable(root, name)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static void Create(Desktop desktop, Target target, string name)
    {
        if (!Checks.ValidProfile(name)) throw new IOException("配置名称无效或为系统保留名称。");
        Repair.RequireStopped(desktop, target);
        var root = Path.Combine(target.Home, "profiles");
        Directory.CreateDirectory(root);
        if (!RealDirectory(root)) throw new IOException("配置目录异常，请检查数据目录。");
        var destination = Path.Combine(root, name);
        const string conflict = "此名称已被占用，请换一个名称。";
        if (Path.Exists(destination)) throw new IOException(conflict);

        // Publish the complete template in one rename, without merging into an existing folder.
        var staging = Directory.CreateDirectory(Path.Combine(root, $".dsh-console-{Guid.NewGuid():N}")).FullName;
        var manifest = new
        {
            name = $"dsh-profile-{name}", @private = true, dependencies = new { },
            dsh = new { profile = new { bundles = WebBundles }, desktopNextPlugins = 1, desktopNextScheduleBundle = 2 }
        };
        try
        {
            File.WriteAllText(Path.Combine(staging, "package.json"),
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }) + "\n");
            File.WriteAllText(Path.Combine(staging, "cordis.patch.yml"), "[]\n");
            File.WriteAllText(Path.Combine(staging, "pnpm-workspace.yaml"),
                "packages:\n  - .\n\nnodeLinker: hoisted\nautoInstallPeers: false\n");
            Repair.RequireStopped(desktop, target);
            if (!RealDirectory(root) || !RealDirectory(staging)) throw new IOException("配置目录已改变，请刷新状态。");
            try { Directory.Move(staging, destination); }
            catch (IOException) when (Path.Exists(destination)) { throw new IOException(conflict); }
        }
        catch
        {
            if (RealDirectory(target.Home) && RealDirectory(root) && RealDirectory(staging))
            {
                foreach (var file in new[] { "package.json", "cordis.patch.yml", "pnpm-workspace.yaml" })
                    File.Delete(Path.Combine(staging, file));
                Directory.Delete(staging);
            }
            throw;
        }
    }

    static string? ReadSelection(string path)
    {
        try { return Checks.ReadObject(path).GetRawText(); }
        catch (FileNotFoundException) { return null; }
    }

    public static void Switch(Desktop desktop, Target target, string current, string name)
    {
        Repair.RequireStopped(desktop, target);
        if (!Checks.ValidProfile(current) || !Checks.ValidProfile(name) || name.Equals(current, StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择其他可用配置。");
        var path = Path.Combine(target.Home, Selection);
        var original = ReadSelection(path);
        var settings = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(original ?? """{"active":"desktop"}""",
            new JsonSerializerOptions { AllowDuplicateProperties = false })!;
        if (!settings.TryGetValue("active", out var active) || active.ValueKind != JsonValueKind.String ||
            active.GetString() != current) throw new IOException("活动配置已改变，请刷新状态。");
        settings.TryAdd("version", JsonSerializer.SerializeToElement(1));
        settings["active"] = JsonSerializer.SerializeToElement(name);

        var prefix = path + $".{Guid.NewGuid():N}";
        var temp = prefix + ".tmp";
        var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) JsonSerializer.Serialize(stream, settings);
            _ = Checks.ReadObject(temp);
            Repair.RequireStopped(desktop, target);
            var root = Path.Combine(target.Home, "profiles");
            if (!RealDirectory(root) || !Selectable(root, name))
                throw new IOException("目标配置不可用，请刷新状态。");
            if (ReadSelection(path) != original) throw new IOException("活动配置已改变，请刷新状态。");
            if (original == null) File.Move(temp, path);
            else File.Replace(temp, path, prefix + Repair.BackupSuffix);
        }
        finally { File.Delete(temp); }
    }
}
