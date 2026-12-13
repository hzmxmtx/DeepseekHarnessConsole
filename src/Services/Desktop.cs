using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace PCL;

internal enum LaunchMode { Normal, Safe }
internal record Target(string Exe, string Home, string Source, bool LocationError = false)
{
    public string Archive => Path.Combine(Path.GetDirectoryName(Exe)!, "resources", "app.asar");
    public bool Installed => Desktop.IsPackage(Exe);
}

internal sealed record Desktop(Func<Target> Discover, Func<bool> Running, Action<ProcessStartInfo> Start,
    PluginMarket Market, Func<ProcessStartInfo, int> RunPlugin)
{
    // The vendor's on-disk identifiers are independent of console branding.
    private const string Channel = "NEXT";
    internal static readonly string PackageId = string.Join(' ', "DSH", Channel);
    public static readonly string FileName = PackageId + ".exe";
    public static Desktop Windows() => new(DiscoverWindows, IsRunning, info =>
    {
        using var child = Process.Start(info) ?? throw new IOException("系统未创建 DSH 进程。");
    }, PluginMarket.Online(), RunPluginProcess);

    static int RunPluginProcess(ProcessStartInfo info)
    {
        using var child = Process.Start(info) ?? throw new IOException();
        child.StandardInput.Close();
        if (child.WaitForExit(180_000)) return child.ExitCode;
        if (!child.HasExited) child.Kill(entireProcessTree: true);
        throw new TimeoutException();
    }

    private static bool IsRunning()
    {
        var processes = Process.GetProcessesByName(PackageId);
        foreach (var process in processes) process.Dispose();
        return processes.Length != 0;
    }

    public static bool IsPackage(string path) =>
        Path.IsPathFullyQualified(path) &&
        FileName.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) &&
        File.Exists(path) && File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "resources", "app.asar"));

    private static Target DiscoverWindows()
    {
        string? exe = null;
        var processes = Process.GetProcessesByName(PackageId);
        foreach (var process in processes)
        {
            using (process)
            {
                try { if (exe == null && process.MainModule?.FileName is string path && IsPackage(path)) exe = path; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
        exe ??= Candidates().FirstOrDefault(IsPackage) ?? "";
        return Resolve(exe, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable($"DSH_DESKTOP_{Channel}_HOME"));
    }

    internal static Target Resolve(string exe, string roaming, string user, string? variable)
    {
        var location = Path.Combine(roaming, PackageId, "home", "desktop-next-location.json");
        var fallback = new Target(exe, Path.Combine(user, ".dsh"), "默认目录");
        try
        {
            if (File.Exists(location))
            {
                var json = Checks.ReadObject(location);
                if (!json.TryGetProperty("home", out var home) || home.ValueKind != JsonValueKind.String ||
                    !Path.IsPathFullyQualified(home.GetString()!)) throw new JsonException();
                return new(exe, Path.GetFullPath(home.GetString()!), "桌面设置");
            }
            if (string.IsNullOrEmpty(variable)) return fallback;
            if (!Path.IsPathFullyQualified(variable)) throw new ArgumentException();
            return new(exe, Path.GetFullPath(variable), "环境变量");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return fallback with { LocationError = true, Source = "目录记录异常" };
        }
    }

    private static IEnumerable<string> Candidates()
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        foreach (var key in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                                     @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var apps = hive.OpenSubKey(key);
            if (apps == null) continue;
            foreach (var name in apps.GetSubKeyNames())
            {
                using var app = apps.OpenSubKey(name);
                if (app?.GetValue("DisplayName") is not string display ||
                    !display.StartsWith(PackageId, StringComparison.OrdinalIgnoreCase)) continue;
                if (app.GetValue("InstallLocation") is string dir && dir.Length > 0)
                    yield return Path.Combine(dir.Trim('"'), FileName);
                if (app.GetValue("DisplayIcon") is string icon &&
                    Path.GetDirectoryName(icon.Split(',')[0].Trim('"')) is string folder)
                    yield return Path.Combine(folder, FileName);
            }
        }
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", PackageId, FileName);
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), PackageId, FileName);
    }

    public void Launch(Target target, LaunchMode mode)
    {
        if (!target.Installed) throw new IOException("请在设置中指定完整的 DSH 桌面安装目录。");
        if (Running()) throw new InvalidOperationException("DSH 已在运行。切换模式前请先从托盘完全退出。");
        var info = new ProcessStartInfo(target.Exe)
        {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target.Exe)!
        };
        info.Environment.Remove("ELECTRON_RUN_AS_NODE");
        if (mode == LaunchMode.Safe) info.ArgumentList.Add("--next-safe-mode");
        Start(info);
    }
}
