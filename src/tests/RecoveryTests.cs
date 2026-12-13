using PCL;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

internal static partial class Program
{
    static void RecoveryTests(Desktop desktop, Target target)
    {
        var home = target.Home;
        var dir = Path.Combine(home, "profiles", "desktop");
        var active = Path.Combine(home, "desktop-next.json");
        var package = Path.Combine(dir, "package.json");
        var patch = Path.Combine(dir, "cordis.patch.yml");
        var flags = Path.Combine(dir, "desktop-next.features.json");
        var original = File.ReadAllBytes(package);
        var store = Path.Combine(home, "recovery");
        Recovery Read() => new(target, "desktop");
        var initial = Read();
        Require(initial.EnabledPlugins == 2 && initial.Points.Count == 0, "recovery discovery");
        Reject<InvalidOperationException>(() => initial.Apply(desktop with { Running = () => true }, RecoveryAction.Reset));
        Reject<IOException>(() => initial.Apply(desktop with { Discover = () => target with { LocationError = true } }, RecoveryAction.Reset));
        File.WriteAllText(active, """{"active":"different"}""");
        Reject<IOException>(() => initial.Apply(desktop, RecoveryAction.Reset));
        File.WriteAllText(active, """{"active":"desktop"}""");
        File.WriteAllText(patch, "local patch");
        Reject<IOException>(() => initial.Apply(desktop, RecoveryAction.Reset));
        Require(!Directory.Exists(store), "stale repair refused");
        Read().Apply(desktop, RecoveryAction.Backup);
        var saved = Read();
        var manual = saved.Points.Single();
        var backupPatch = Path.Combine(store, manual.Id, "cordis.patch.yml");
        File.WriteAllText(backupPatch, "tampered");
        Reject<IOException>(() => saved.Apply(desktop, RecoveryAction.Restore, manual));
        Require(Read().Points.Count == 0 && File.ReadAllText(patch) == "local patch", "tampering rejected");
        File.WriteAllText(backupPatch, "local patch");
        saved.Apply(desktop, RecoveryAction.DisablePlugins);
        var disabled = Read();
        var json = Checks.ReadObject(package);
        var bundles = json.GetProperty("dsh").GetProperty("profile").GetProperty("bundles");
        Require(disabled.EnabledPlugins == 0 && new Plugins(target, "desktop").Items.Count == 3 &&
            bundles.EnumerateArray().Select(i => i.GetString()).SequenceEqual(["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app", "runtime", "protected"]) &&
            json.GetProperty("other").GetInt32() == 17, "only third-party selections removed");
        File.WriteAllText(flags, "{}");
        File.WriteAllText(package, "{");
        var broken = Read();
        Require(broken.EnabledPlugins == null, "broken manifest recovery");
        using (File.Open(patch, FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => broken.Apply(desktop, RecoveryAction.Reset));
        Require(File.ReadAllText(package) == "{" && File.Exists(flags), "partial reset reversed");
        broken.Apply(desktop, RecoveryAction.Reset);
        Require(!File.Exists(package) && !File.Exists(patch) && !File.Exists(flags), "reset configuration only");
        var reset = Read();
        reset.Apply(desktop, RecoveryAction.Restore, reset.Points.First(p => p.Label == "重建前"));
        Require(File.ReadAllText(package) == "{" && File.Exists(flags), "undo rebuild");
        Read().Apply(desktop, RecoveryAction.Restore, manual);
        Require(File.ReadAllBytes(package).SequenceEqual(original) && File.ReadAllText(patch) == "local patch" &&
            !File.Exists(flags), "exact profile restore");

        var checkpoint = Directory.CreateDirectory(Path.Combine(store, $"1234567890123-{Guid.NewGuid():D}")).FullName;
        File.WriteAllBytes(Path.Combine(checkpoint, "package.json"), original);
        var files = new Dictionary<string, object?>
        {
            ["package.json"] = new { sha256 = Convert.ToHexStringLower(SHA256.HashData(original)) },
            ["cordis.patch.yml"] = null, ["desktop-next.features.json"] = null
        };
        File.WriteAllText(Path.Combine(checkpoint, "snapshot.json"), JsonSerializer.Serialize(new
        {
            version = 1, profile = "desktop", created = DateTime.UtcNow, reason = "successful-start", healthy = true, files
        }));
        var ready = Read();
        ready.Apply(desktop, RecoveryAction.Restore, ready.Points.Single(p => p.Label == "成功启动"));
        Require(!File.Exists(patch) && File.ReadAllBytes(package).SequenceEqual(original), "desktop checkpoint");
        Console.WriteLine("PASS embedded recovery, protected plugins, checksums, stale state and multi-file rollback");
    }
}
