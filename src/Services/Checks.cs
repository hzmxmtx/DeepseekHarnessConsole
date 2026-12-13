using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PCL;

internal record Check(string Title, string Detail, bool? Passed);
internal record LogEntry(DateTimeOffset Time, string Level, string Event)
{
    public override string ToString() => $"{Time.LocalDateTime:MM-dd HH:mm:ss}    {Level,-6}   {Event}";
}
internal record Report(Target Target, bool Running, string Version, string Profile,
    List<Check> Items, List<LogEntry> Events, DateTime CheckedAt)
{
    public int Problems => Items.Count(i => i.Passed == false);
}

internal static class Checks
{
    internal static JsonElement ReadObject(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > 2 * 1024 * 1024) throw new IOException();
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        var json = JsonSerializer.Deserialize<JsonElement>(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)
            ? bytes.AsSpan(3) : bytes.AsSpan());
        return json.ValueKind == JsonValueKind.Object ? json : throw new JsonException();
    }

    internal static bool ReservedProfile(string value) =>
        Regex.IsMatch(value, @"\A(node_modules|con|prn|aux|nul|com[1-9]|lpt[1-9])\z", RegexOptions.IgnoreCase);

    internal static bool ValidProfile(string value) =>
        Regex.IsMatch(value, @"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}\z") && !ReservedProfile(value);

    internal static bool ValidManifest(JsonElement json) =>
        json.TryGetProperty("dsh", out var d) && d.ValueKind == JsonValueKind.Object &&
        d.TryGetProperty("profile", out var p) && p.ValueKind == JsonValueKind.Object &&
        p.TryGetProperty("bundles", out var b) && b.ValueKind == JsonValueKind.Array &&
        b.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String);

    static bool ValidPreferences(JsonElement json)
    {
        foreach (var key in new[] { "port", "lanPort" })
            if (json.TryGetProperty(key, out var p) && (p.ValueKind != JsonValueKind.Number ||
                !p.TryGetInt32(out var n) || n is < 0 or > 65535)) return false;
        foreach (var key in new[] { "closeToTray", "browserAccess", "developerLogging", "notifications" })
            if (json.TryGetProperty(key, out var b) && b.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        return !json.TryGetProperty("networkExposure", out var e) ||
            e.ValueKind == JsonValueKind.String && e.GetString() is "loopback" or "lan";
    }

    static bool ValidWindow(JsonElement json) =>
        json.TryGetProperty("version", out var v) && v.GetRawText() == "1" &&
        json.TryGetProperty("maximized", out var m) && m.ValueKind is JsonValueKind.True or JsonValueKind.False &&
        json.TryGetProperty("bounds", out var b) && b.ValueKind == JsonValueKind.Object &&
        new[] { "x", "y", "width", "height" }.All(k =>
            b.TryGetProperty(k, out var p) && p.ValueKind == JsonValueKind.Number &&
            p.TryGetInt32(out var n) && (k is "x" or "y" || n > 0));

    public static Report Run(Target target, bool running)
    {
        var items = new List<Check>();
        var events = new List<LogEntry>();
        var version = "";
        if (target.Installed)
        {
            try { version = FileVersionInfo.GetVersionInfo(target.Exe).ProductVersion ?? ""; }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
        }
        items.Add(new("桌面程序", target.Installed ? "主程序与 app.asar 均存在" : "未找到完整安装，请在设置中指定目录", target.Installed));
        var home = target.Home;
        var exists = Directory.Exists(home);
        items.Add(new("数据目录", target.LocationError ? "路径记录异常，暂停读取与修复" :
            exists ? target.Source + " · 目录存在" : "未创建或不可访问", target.LocationError ? false : exists ? true : null));
        var profile = "desktop";
        Report Finish() => new(target, running, version, profile, items, events, DateTime.Now);
        if (target.LocationError || !exists) return Finish();

        void Probe(string title, string relative, Func<JsonElement, bool> valid, string invalid, string success = "格式正常")
        {
            var path = Path.Combine(home, relative);
            try
            {
                if (!File.Exists(path)) { items.Add(new(title, "未生成", null)); return; }
                var ok = valid(ReadObject(path));
                items.Add(new(title, ok ? success : invalid, ok));
            }
            catch (JsonException) { items.Add(new(title, invalid, false)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { items.Add(new(title, "文件不可读、过大或为链接", false)); }
        }
        Probe("活动配置", "desktop-next.json", j =>
        {
            if (!j.TryGetProperty("active", out var p) || p.ValueKind != JsonValueKind.String || !ValidProfile(p.GetString()!)) return false;
            profile = p.GetString()!;
            return true;
        }, "配置名称异常，请在修复页重置活动配置");
        if (items[^1].Passed == false) profile = "未知";
        else Probe("配置清单", Path.Combine("profiles", profile, "package.json"), ValidManifest,
            "清单异常，请在修复页回滚或重建配置");
        Probe("桌面偏好", "desktop-preferences.json", ValidPreferences, "格式或端口异常，可重置桌面偏好");
        Probe("窗口布局", "desktop-window-state.json", ValidWindow, "窗口状态异常，可重置窗口布局");
        Probe("运行记录", Path.Combine("logs", "active-run.json"), j =>
            j.TryGetProperty("clean", out var c) && (c.ValueKind == JsonValueKind.True ||
                running && c.ValueKind == JsonValueKind.False), "记录异常或上次未正常退出", running ? "已检测到桌面进程" : "上次正常退出");
        try
        {
            events = ReadEvents(Path.Combine(home, "logs"));
            var count = events.Count(e => e.Level == "error");
            items.Add(new("近期日志", events.Count == 0 ? "无可用事件" : $"最近 {events.Count} 条中有 {count} 条错误",
                events.Count == 0 ? null : count == 0));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { items.Add(new("近期日志", "日志暂不可读", null)); }
        return Finish();
    }

    // Only project lifecycle metadata. Never forward messages, errors, fields or raw lines.
    private static List<LogEntry> ReadEvents(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var latest = Directory.EnumerateFiles(folder, "desktop-next-*.jsonl")
            .Where(p => Regex.IsMatch(Path.GetFileName(p), @"^desktop-next-\d{4}-\d{2}-\d{2}\.\d+\.jsonl$"))
            .MaxBy(File.GetLastWriteTimeUtc);
        if (latest == null || File.GetAttributes(latest).HasFlag(FileAttributes.ReparsePoint)) return [];
        using var stream = File.Open(latest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[Math.Min(stream.Length, 512 * 1024)];
        stream.Position = stream.Length - bytes.Length;
        stream.ReadExactly(bytes);
        List<LogEntry> result = [];
        foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n').Reverse())
        {
            if (result.Count == 100) break;
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var j = doc.RootElement;
                if (j.ValueKind != JsonValueKind.Object || !j.TryGetProperty("time", out var t) ||
                    t.ValueKind != JsonValueKind.String || !t.TryGetDateTimeOffset(out var time) ||
                    !j.TryGetProperty("level", out var l) || l.ValueKind != JsonValueKind.String ||
                    l.GetString() is not ("debug" or "info" or "warn" or "error")) continue;
                var code = j.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : "";
                var label = code switch
                {
                    "host.start.start" => "正在启动后端",
                    "host.start.complete" => "后端启动完成",
                    "host.start.failed" => "后端启动失败",
                    "run.start" => "桌面启动",
                    "run.end" => "正常退出",
                    "run.previous-unclean" => "上次未正常退出",
                    "run.forced-exit" => "强制退出",
                    "run.marker-failed" => "写入运行记录失败",
                    _ => "其他事件"
                };
                result.Add(new(time, l.GetString()!, label));
            }
            catch (JsonException) { /* A partial line is normal during a write. */ }
        }
        return result;
    }
}
