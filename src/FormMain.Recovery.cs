using System.Windows;
using System.Windows.Controls;

namespace PCL;

public partial class FormMain
{
    bool repairing;
    internal Task RecoveryPending { get; private set; } = Task.CompletedTask;

    void ConfirmRepair(string title, string effect, Action operation, string success)
    {
        if (busy || repairing || changingPlugin || report is not { Running: false } r) return;
        repairing = true;
        Pending = Confirm();
        async Task Confirm()
        {
            try
            {
                var message = $"{effect}\n\n数据目录：{LocationLabel(r.Target.Home)}\n\n确定继续？";
                if (MessageBox.Show(this, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) == MessageBoxResult.Yes)
                    await RefreshAsync(operation, success);
            }
            finally { repairing = false; }
        }
    }

    async Task RecoveryPage(StackPanel panel, Report r)
    {
        var body = new StackPanel();
        panel.Children.Add(body);
        if (r.Running) body.Children.Add(Label("DSH 正在运行，完全退出后才能修改配置。", Alert));
        if (r.Target.LocationError || !Checks.ValidProfile(r.Profile))
        {
            body.Children.Add(Group("配置恢复", Label(r.Target.LocationError ?
                "无法定位数据目录，请检查路径设置。" : "活动配置异常，请先重置下方的活动配置。", Alert)));
            return;
        }
        var loading = Label("正在校验恢复点...", Muted);
        body.Children.Add(loading);
        Recovery recovery;
        try { recovery = await Task.Run(() => new Recovery(r.Target, r.Profile)); }
        catch
        {
            body.Children.Remove(loading);
            body.Children.Add(Group("配置恢复", Label("无法读取配置或恢复目录，请检查目录与访问权限。", Alert)));
            return;
        }
        body.Children.Remove(loading);
        var profile = HasChannel(r.Profile) ? "自定义" : r.Profile;
        var editable = !r.Running;
        void Run(RecoveryAction action, string title, string effect, RestorePoint? point = null)
        {
            var note = action == RecoveryAction.Backup ? "" : "\n操作前会自动保存当前配置。";
            ConfirmRepair(title, $"活动配置：{profile}\n{effect}{note}",
                () => recovery.Apply(desktop, action, point), title + "完成");
        }

        var points = recovery.Points;
        var picker = new MyComboBox { ToolTip = "恢复点", Height = 32, VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = points.Count > 0 };
        foreach (var point in points)
            picker.Items.Add(new MyComboBoxItem { Content = $"{point.Created.LocalDateTime:yyyy-MM-dd HH:mm:ss}   {point.Label}" });
        if (points.Count == 0) picker.Items.Add(new MyComboBoxItem { Content = "暂无可用恢复点" });
        picker.SelectedIndex = Math.Max(0, points.FindIndex(p => p.Label == "成功启动"));
        var restore = Button("还原配置", () =>
        {
            var point = points[picker.SelectedIndex];
            Run(RecoveryAction.Restore, "还原配置",
                $"恢复点：{point.Created.LocalDateTime:yyyy-MM-dd HH:mm:ss}（{point.Label}）\n将还原清单、局部补丁和功能设置，包括文件缺失状态。请确认来源可信。", point);
        }, editable && points.Count > 0);
        DockPanel.SetDock(restore, Dock.Right);
        var line = new DockPanel { Margin = new Thickness(4, 5, 4, 9), Children = { restore, picker } };
        body.Children.Add(Group("配置恢复",
            Row("活动配置 · " + profile, $"可用恢复点 {points.Count} 个", Button("创建恢复点", () =>
                Run(RecoveryAction.Backup, "创建恢复点", "保存当前配置清单、局部补丁和功能设置。"), editable && recovery.HasFiles)),
            line,
            Row("重建配置", "保留会话与插件文件，下次启动生成默认配置", Button("备份并重建", () =>
                Run(RecoveryAction.Reset, "重置配置", "清除当前清单、局部补丁和功能设置。下次启动将重新初始化配置，插件可能需要重新启用或安装。"),
                editable && recovery.HasFiles))));

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Children =
        {
            Button("管理插件", () => { section = Section.Installed; filter = ""; tabs[5].Checked = true; }),
            Button("全部停用", () => Run(RecoveryAction.DisablePlugins, "停用第三方插件",
                $"将停用 {recovery.EnabledPlugins} 个第三方插件，不卸载依赖。"), editable && recovery.EnabledPlugins > 0)
        }};
        body.Children.Add(Group("插件排查", Row("第三方插件", recovery.EnabledPlugins is int count ?
            $"已启用 {count} 个" : "无法读取插件清单或安装包", tools)));
    }
}
