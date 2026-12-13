using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PCL;

internal enum RecoveryAction { Backup, Restore, Reset, DisablePlugins }
internal record RestorePoint(string Id, DateTimeOffset Created, string Label, string Fingerprint);

internal sealed class Recovery
{
    static readonly string[] Files = ["package.json", "cordis.patch.yml", "desktop-next.features.json"];
    static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false };
    record Digest(string Sha256);
    record Snapshot(int Version, string Profile, DateTimeOffset Created, string Reason,
        bool Healthy, Dictionary<string, Digest?> Files);

    readonly Target target;
    readonly string profile, directory, root;
    readonly string[] original;
    public List<RestorePoint> Points { get; } = [];
    public int? EnabledPlugins { get; }
    public bool HasFiles => original.Any(hash => hash != "");

    public Recovery(Target target, string profile)
    {
        this.target = target;
        this.profile = profile;
        directory = Path.Combine(target.Home, "profiles", profile);
        root = Path.Combine(target.Home, "recovery");
        CheckProfile();
        original = Hashes(ReadFiles(directory));
        try { EnabledPlugins = new Plugins(target, profile).Items.Count(i => i.Enabled); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or OverflowException)
        { /* A damaged manifest must not prevent restoring the profile. */ }

        if (!Directory.Exists(root)) return;
        CheckDirectory(root);
        int healthy = 0, backups = 0;
        foreach (var entry in Directory.EnumerateDirectories(root).OrderDescending(StringComparer.Ordinal))
        {
            var id = Path.GetFileName(entry);
            if (!ValidId(id)) continue;
            try
            {
                var (point, info) = ReadMetadata(id);
                if (info.Healthy ? healthy >= 3 : backups >= 10) continue;
                _ = VerifyFiles(id, info);
                Points.Add(point);
                if (info.Healthy) healthy++;
                else backups++;
                if (healthy >= 3 && backups >= 10) break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { /* Ignore other profiles, incomplete writes and corrupt snapshots. */ }
        }
    }

    static void CheckDirectory(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("配置目录不可用或为链接。");
    }

    void CheckProfile()
    {
        if (target.LocationError || !Path.IsPathFullyQualified(target.Home) ||
            target.Home == Path.GetPathRoot(target.Home) || !Checks.ValidProfile(profile)) throw new IOException();
        CheckDirectory(target.Home);
        CheckDirectory(Path.GetDirectoryName(directory)!);
        CheckDirectory(directory);
        string? active;
        try { active = Checks.ReadObject(Path.Combine(target.Home, "desktop-next.json")).GetProperty("active").GetString(); }
        catch (FileNotFoundException) { active = "desktop"; }
        if (active != profile) throw new IOException("活动配置已改变，请重新检测。");
    }

    static byte[]? Read(string path, int limit = 2 * 1024 * 1024)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw new IOException();
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new IOException("配置文件过大。");
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    static byte[]?[] ReadFiles(string folder) => Files.Select(name => Read(Path.Combine(folder, name))).ToArray();
    static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));
    static string[] Hashes(byte[]?[] files) => files.Select(data => data == null ? "" : Hash(data)).ToArray();
    static bool ValidId(string id) => id.IndexOf('-') is > 0 and <= 16 &&
        Regex.IsMatch(id, @"\A[0-9]+-") && Guid.TryParseExact(id.AsSpan(id.IndexOf('-') + 1), "D", out _);

    (RestorePoint Point, Snapshot Info) ReadMetadata(string id)
    {
        if (!ValidId(id)) throw new IOException();
        CheckDirectory(root);
        var folder = Path.Combine(root, id);
        CheckDirectory(folder);
        var metadata = Read(Path.Combine(folder, "snapshot.json"), 16384) ?? throw new IOException();
        var info = JsonSerializer.Deserialize<Snapshot>(metadata, Format);
        if (info is not { Version: 1, Files.Count: 3 } || info.Profile != profile || info.Created == default)
            throw new IOException();
        var label = info.Healthy ? "成功启动" : info.Reason switch
        {
            "before-profile-repair" => "重建前",
            "before-rollback" => "回滚前",
            "before-plugin-disable" => "停用插件前",
            "console-manual" or "pcl-manual" => "手动备份",
            _ => throw new IOException()
        };
        return (new(id, info.Created, label, Hash(metadata)), info);
    }

    byte[]?[] VerifyFiles(string id, Snapshot info)
    {
        var contents = ReadFiles(Path.Combine(root, id));
        for (int i = 0; i < Files.Length; i++)
        {
            var data = contents[i];
            if (!info.Files.TryGetValue(Files[i], out var saved) || (data == null) != (saved == null))
                throw new IOException("恢复点不完整。");
            if (data == null || Hash(data) == saved!.Sha256) continue;
            // Older desktop snapshots may include the UTF-8 BOM only in the digest.
            if (Hash([.. Encoding.UTF8.Preamble, .. data]) != saved.Sha256)
                throw new IOException("恢复点校验失败。");
        }
        return contents;
    }

    static void WriteNew(string path, byte[] bytes)
    {
        using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write);
        output.Write(bytes);
        output.Flush(true);
    }

    void Backup(byte[]?[] current, string reason)
    {
        Directory.CreateDirectory(root);
        CheckDirectory(root);
        var now = DateTimeOffset.UtcNow;
        var id = $"{now.ToUnixTimeMilliseconds()}-{Guid.NewGuid():D}";
        var folder = Directory.CreateDirectory(Path.Combine(root, id)).FullName;
        CheckDirectory(folder);
        var snapshot = new Snapshot(1, profile, now, reason, false, new());
        for (int i = 0; i < Files.Length; i++)
        {
            var data = current[i];
            if (data != null) WriteNew(Path.Combine(folder, Files[i]), data);
            snapshot.Files.Add(Files[i], data == null ? null : new(Hash(data)));
        }
        WriteNew(Path.Combine(folder, "snapshot.json"), JsonSerializer.SerializeToUtf8Bytes(snapshot, Format));
        _ = VerifyFiles(id, ReadMetadata(id).Info);
    }

    public void Apply(Desktop desktop, RecoveryAction action, RestorePoint? point = null)
    {
        Repair.RequireStopped(desktop, target);
        CheckProfile();
        using var guard = new FileStream(Path.Combine(directory, "package.json.pcl.lock"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        var current = ReadFiles(directory);
        if (!original.SequenceEqual(Hashes(current))) throw new IOException("配置已更改，请重新检测。");
        byte[]?[] replacement;
        string reason;
        switch (action)
        {
            case RecoveryAction.Backup:
                Backup(current, "console-manual");
                return;
            case RecoveryAction.Restore when point != null && Points.Contains(point):
                var source = ReadMetadata(point.Id);
                if (source.Point != point) throw new IOException("恢复点已改变，请重新检测。");
                replacement = VerifyFiles(point.Id, source.Info);
                reason = "before-rollback";
                break;
            case RecoveryAction.Reset when HasFiles:
                // Missing files are initialized by the desktop on its next normal startup.
                replacement = new byte[Files.Length][];
                reason = "before-profile-repair";
                break;
            case RecoveryAction.DisablePlugins when EnabledPlugins > 0:
                var plugins = new Plugins(target, profile);
                if (plugins.Items.Count(i => i.Enabled) != EnabledPlugins) throw new IOException();
                replacement = [plugins.WithoutThirdParty(), current[1], current[2]];
                reason = "before-plugin-disable";
                break;
            default: throw new InvalidOperationException("此操作已不可用，请重新检测。");
        }
        Backup(current, reason);
        Repair.RequireStopped(desktop, target);
        CheckProfile();
        if (!original.SequenceEqual(Hashes(ReadFiles(directory)))) throw new IOException("配置已更改，请重新检测。");
        Stack<int> changed = new();
        try
        {
            for (int i = 0; i < Files.Length; i++)
            {
                if (ReferenceEquals(current[i], replacement[i])) continue;
                Replace(i, replacement[i]);
                changed.Push(i);
            }
        }
        catch
        {
            while (changed.TryPop(out int index)) Replace(index, current[index]);
            throw;
        }
    }

    void Replace(int index, byte[]? data)
    {
        var path = Path.Combine(directory, Files[index]);
        if (data == null) { File.Delete(path); return; }
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            WriteNew(temp, data);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
