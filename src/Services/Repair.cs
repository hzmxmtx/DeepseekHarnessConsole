using System.IO;

namespace PCL;

internal enum Setting { Window, Preferences, Active, GlobalPatch }
internal record Repair(Setting Setting, string Title, string Effect)
{
    public static readonly Repair[] Options =
    [
        new(Setting.Window, "窗口布局", "重置窗口位置、大小和最大化状态"),
        new(Setting.Preferences, "桌面偏好", "恢复默认端口、网络访问、托盘和通知设置"),
        new(Setting.Active, "活动配置", "切回 desktop，保留所有配置目录"),
        new(Setting.GlobalPatch, "全局补丁", "停用所有配置共享的自定义补丁")
    ];

    public string Name => Setting switch
    {
        Setting.Window => "desktop-window-state.json",
        Setting.Preferences => "desktop-preferences.json",
        Setting.Active => "desktop-next.json",
        Setting.GlobalPatch => "cordis.patch.yml",
        _ => throw new ArgumentOutOfRangeException()
    };

    public string PathIn(Target t) => Path.Combine(t.Home, Name);
    public const string BackupSuffix = ".dsh-console.bak";
    public string Backup(Target t)
    {
        var path = PathIn(t);
        var backup = path + BackupSuffix;
        var legacy = path + ".pcl-dsh.bak";
        return !File.Exists(backup) && File.Exists(legacy) ? legacy : backup;
    }

    static void RequireRegular(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("不支持目录、符号链接或重解析点。");
    }

    internal static void RequireStopped(Desktop desktop, Target target)
    {
        var latest = desktop.Discover();
        if (target.LocationError || latest.LocationError || !Path.IsPathFullyQualified(target.Home) ||
            target.Home == Path.GetPathRoot(target.Home) || !Directory.Exists(target.Home) ||
            File.GetAttributes(target.Home).HasFlag(FileAttributes.ReparsePoint) ||
            !string.Equals(latest.Home, target.Home, StringComparison.OrdinalIgnoreCase))
            throw new IOException("数据目录异常或已改变，请重新诊断。");
        if (desktop.Running()) throw new InvalidOperationException("请先从托盘完全退出 DSH。");
    }

    public void Apply(Desktop desktop, Target target, bool restore)
    {
        RequireStopped(desktop, target);
        var current = PathIn(target);
        var backup = Backup(target);
        var source = restore ? backup : current;
        RequireRegular(source);
        if (desktop.Running()) throw new InvalidOperationException("请先从托盘完全退出 DSH。");
        if (!restore)
        {
            // Move never overwrites an outstanding backup. The app recreates defaults on demand.
            File.Move(current, backup);
        }
        else if (File.Exists(current))
        {
            RequireRegular(current);
            File.Replace(backup, current, current + $".{Guid.NewGuid():N}.before-restore");
        }
        else File.Move(backup, current);
    }
}
