using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;

namespace PCL;

public partial class FormMain
{
    readonly Desktop desktop;
    readonly DispatcherTimer hintTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly MyRadioButton[] tabs;
    Report? report;
    string? manualExe;
    bool busy, problemsOnly;
    int page;
    internal Task Pending { get; private set; } = Task.CompletedTask;

    internal FormMain(Desktop desktop)
    {
        this.desktop = desktop;
        InitializeComponent();
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(18), GlassFrameThickness = new Thickness(0)
        });
        BorderForm.SizeChanged += (_, e) => RectForm.Rect = new Rect(e.NewSize);
        PanTitle.MouseLeftButtonDown += (_, e) =>
        {
            if (e.Source != PanTitle || e.ButtonState != MouseButtonState.Pressed) return;
            if (e.ClickCount == 2)
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else DragMove();
        };
        BtnTitleClose.Click += (_, _) => Close();
        BtnTitleMin.Click += (_, _) => WindowState = WindowState.Minimized;
        tabs = [BtnTitleSelect0, BtnTitleSelect1, BtnTitleSelect2, BtnTitleSelect3, BtnTitleSelect4, BtnTitleSelect5];
        PanTitleSelect.Children.Remove(BtnTitleSelect5);
        PanTitleSelect.Children.Insert(3, BtnTitleSelect5);
        BtnTitleSelect5.Logo = BtnTitleSelect4.Logo;
        // The original settings glyph belongs on the last tab.
        BtnTitleSelect4.Logo = BtnTitleSelect3.Logo;
        BtnTitleSelect1.Logo = "M0 11H6L10 1L15 19L18 11H24V14H20L15 24L10 9L8 14H0Z";
        BtnTitleSelect2.Logo = "M14 2A7 7 0 0 0 7 11L0 18L5 23L12 16A7 7 0 0 0 21 7L16 12L11 7L16 2Z";
        BtnTitleSelect3.Logo = "M1 2H5V6H1ZM8 2H23V6H8ZM1 10H5V14H1ZM8 10H23V14H8ZM1 18H5V22H1ZM8 18H23V22H8Z";
        string[] names = ["启动", "诊断", "修复", "日志", "设置", "插件"];
        foreach (var tab in tabs)
        {
            var i = Array.IndexOf(tabs, tab);
            tab.Text = names[i];
            tab.Check += (_, _) => { page = i; RenderPage(); };
        }
        hintTimer.Tick += (_, _) => { Feedback.Text = ""; hintTimer.Stop(); };
        ProfilePicker.SelectionChanged += (_, _) => UpdateProfileAction();
        AddProfile.Click += (_, _) => ChangeProfile(create: true);
        SwitchProfile.Click += (_, _) => ChangeProfile(create: false);
        Refresh.Click += (_, _) => UpdateReport();
        Launch.Click += (_, _) =>
        {
            if (report?.Target.Installed == true) Start(LaunchMode.Normal);
            else tabs[4].Checked = true;
        };
        Loaded += (_, _) => UpdateReport();
        Closing += (_, e) =>
        {
            if (changingPlugin || repairing || changingProfile) { e.Cancel = true; Notice("正在处理，请稍后关闭。"); }
            else pluginLoad?.Cancel();
        };
        Activated += (_, _) =>
        {
            if (!changingPlugin && !repairing && !changingProfile && report != null && DateTime.Now - report.CheckedAt > TimeSpan.FromSeconds(4)) UpdateReport();
        };
    }

    void Notice(string message)
    {
        if (HasChannel(message)) message = "操作失败，请检查安装目录、访问权限和文件占用情况。";
        hintTimer.Stop();
        Feedback.Text = message;
        Feedback.ToolTip = message;
        hintTimer.Start();
    }

    void UpdateReport(Action? operation = null, string? success = null)
    {
        if (!busy) Pending = RefreshAsync(operation, success);
    }

    async Task RefreshAsync(Action? operation, string? success)
    {
        busy = true;
        PanMain.IsEnabled = false;
        Updated.Text = operation == null ? "正在检测..." : "正在处理...";
        try
        {
            var (result, names) = await Task.Run(() =>
            {
                operation?.Invoke();
                var target = desktop.Discover();
                if (manualExe != null) target = target with { Exe = manualExe };
                return (Checks.Run(target, desktop.Running()), Profiles.List(target));
            });
            var r = report = result;
            Status.Text = r.Running ? "桌面运行中" : r.Target.Installed ? "未运行" : "未找到程序";
            Indicator.Fill = r.Running ? Good : r.Target.Installed ? Muted : Alert;
            var version = Regex.Match(r.Version, @"^\d+(\.\d+){1,3}").Value;
            Version.Text = version == "" ? "桌面控制台" : $"桌面版   {version}";
            Profile.Text = "活动配置   " + (HasChannel(r.Profile) ? "自定义" : r.Profile);
            Profile.ToolTip = Profile.Text;
            ShowProfiles(r, names);
            Updated.Text = $"上次检测   {r.CheckedAt:HH:mm:ss}";
            Launch.Text = !r.Target.Installed ? "前往设置" : r.Running ? "DSH 已运行" : "启动 DSH";
            Launch.IsEnabled = !r.Target.Installed || !r.Running;
            RenderPage();
            if (success != null) Notice(success);
        }
        catch (Exception ex)
        {
            Updated.Text = "操作失败，请刷新状态";
            Notice(ex.Message);
        }
        finally { busy = false; PanMain.IsEnabled = true; }
    }

    bool changingProfile;

    void ShowProfiles(Report r, string[] names)
    {
        ProfilePicker.Items.Clear();
        var template = (DataTemplate)ProfilePicker.FindResource("ProfileLabel");
        int custom = 0;
        foreach (var name in names)
        {
            var label = HasChannel(name) ? $"自定义 {++custom}" : name;
            var item = new MyComboBoxItem { Content = label, ContentTemplate = template, ToolTip = label, Tag = name };
            ProfilePicker.Items.Add(item);
            if (name.Equals(r.Profile, StringComparison.OrdinalIgnoreCase)) ProfilePicker.SelectedItem = item;
        }
        if (ProfilePicker.SelectedItem == null)
        {
            var placeholder = r.Target.LocationError ? "数据目录异常" : !Checks.ValidProfile(r.Profile) ?
                "请先修复活动配置" : names.Length == 0 ? "暂无可用配置" : "请选择配置";
            ProfilePicker.Items.Insert(0, new MyComboBoxItem { Content = placeholder, IsEnabled = false });
            ProfilePicker.SelectedIndex = 0;
        }
        ProfilePicker.IsEnabled = names.Length > 0 && Checks.ValidProfile(r.Profile);
        var unavailable = r.Running ? "请先从托盘完全退出 DSH" :
            r.Target.LocationError || !Directory.Exists(r.Target.Home) ? "请先检查数据目录" :
            !Checks.ValidProfile(r.Profile) ? "请先修复活动配置" : null;
        AddProfile.ToolTip = unavailable;
        AddProfile.IsEnabled = unavailable == null;
        ProfileState.Text = r.Running ? "运行中只读" : $"{names.Length} 个可用";
        UpdateProfileAction();
    }

    void UpdateProfileAction()
    {
        var selected = ProfilePicker.SelectedItem as MyComboBoxItem;
        ProfilePicker.ToolTip = selected?.Content;
        var canSwitch = report is { Running: false } r && Checks.ValidProfile(r.Profile) &&
            selected?.Tag is string name && !name.Equals(r.Profile, StringComparison.OrdinalIgnoreCase);
        SwitchProfile.IsEnabled = canSwitch;
        SwitchProfile.ToolTip = report?.Running == true ? "请先从托盘完全退出 DSH" :
            canSwitch ? $"切换到 {selected?.Content}" : "请选择其他可用配置";
    }

    async void ChangeProfile(bool create)
    {
        if (busy || changingPlugin || repairing || changingProfile || report is not { Running: false } r) return;
        changingProfile = true;
        try
        {
            if (create)
            {
                if (!AddProfile.IsEnabled || NewProfileDialog(r) is not string created) return;
                Pending = RefreshAsync(null, "配置已创建，尚未切换。");
                await Pending;
                if (report?.Target.Home == r.Target.Home &&
                    ProfilePicker.Items.Cast<MyComboBoxItem>().FirstOrDefault(i => i.Tag as string == created) is { } item)
                    ProfilePicker.SelectedItem = item;
                return;
            }
            if (ProfilePicker.SelectedItem is not MyComboBoxItem { Tag: string name } || !SwitchProfile.IsEnabled) return;
            Pending = RefreshAsync(() => Profiles.Switch(desktop, r.Target, r.Profile, name), "已切换配置，下次启动生效。");
            await Pending;
        }
        finally { changingProfile = false; }
    }

    void Start(LaunchMode mode)
    {
        if (report is not { } r) return;
        UpdateReport(() => desktop.Launch(r.Target, mode), "已发送启动请求，后端状态请查看最新事件。");
    }

    void Change(Repair repair, bool restore)
    {
        var target = report!.Target;
        var effect = restore ? "还原原文件。若有新文件，将另存为 .before-restore 备份。" :
            repair.Effect + $"。原文件将移至同目录的 {Repair.BackupSuffix} 备份。";
        ConfirmRepair((restore ? "还原" : "重置") + repair.Title, effect,
            () => repair.Apply(desktop, target, restore), restore ? "已还原备份" : "已备份并重置，下次启动生效");
    }

    static bool HasChannel(string text) => text.Contains("next", StringComparison.OrdinalIgnoreCase);

    internal static string LocationLabel(string directory) =>
        HasChannel(directory) ? $"{Path.GetPathRoot(directory)}…（自定义目录）" : directory;

    void Pick()
    {
        var dialog = new OpenFolderDialog { Title = "选择 DSH 桌面安装目录" };
        if (dialog.ShowDialog(this) != true) return;
        var exe = Path.Combine(dialog.FolderName, Desktop.FileName);
        if (!Desktop.IsPackage(exe)) { Notice("此目录中未找到完整的 DSH 桌面安装"); return; }
        manualExe = exe;
        UpdateReport();
    }

    static readonly Brush Good = new SolidColorBrush(Color.FromRgb(19, 135, 99));
    static readonly Brush Alert = new SolidColorBrush(Color.FromRgb(189, 80, 34));
    static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(103, 116, 135));

    static TextBlock Label(string text, Brush? color = null, double size = 13)
    {
        var label = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap, ToolTip = text, Margin = new Thickness(0, 3, 0, 3) };
        if (color != null) label.Foreground = color;
        return label;
    }

    MyButton Button(string text, Action action, bool enabled = true)
    {
        var button = new MyButton { Text = text, Width = 106, Height = 32, IsEnabled = enabled,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        button.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception e) { Notice(e.Message); }
        };
        return button;
    }

    static DockPanel Row(string title, string detail, FrameworkElement? end = null)
    {
        var row = new DockPanel { MinHeight = 55, Margin = new Thickness(4, 2, 4, 2) };
        if (end != null) { DockPanel.SetDock(end, Dock.Right); row.Children.Add(end); }
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center,
            Children = { Label(title, null, 14), Label(detail, Muted) } });
        return row;
    }

    static MyCard Group(string title, params UIElement[] rows)
    {
        var body = new StackPanel { Margin = new Thickness(14, 35, 14, 13) };
        foreach (var row in rows) body.Children.Add(row);
        return new MyCard { Title = title, CanSwap = false, Margin = new Thickness(0, 0, 0, 15), Children = { body } };
    }

    void RenderPage()
    {
        if (report is not { } r) return;
        pluginLoad?.Cancel();
        var t = r.Target;
        var panel = new StackPanel { Margin = new Thickness(20, 20, 20, 5) };
        var canStart = t.Installed && !r.Running;
        var summary = $"{r.Items.Count(x => x.Passed == true)} 项通过    {r.Problems} 项需关注    {r.Items.Count(x => x.Passed == null)} 项无记录";
        switch (page)
        {
            case 0:
                panel.Children.Add(Group("运行概览",
                    Row("本地诊断", summary, Button("查看诊断", () => tabs[1].Checked = true)),
                    Row("数据目录 · " + t.Source, LocationLabel(t.Home), Button("路径设置", () => tabs[4].Checked = true)),
                    Row("最近启动事件", r.Events.FirstOrDefault(e => e.Event.StartsWith("后端") || e.Event == "桌面启动")?.ToString() ?? "暂无启动记录",
                        Button("查看日志", () => tabs[3].Checked = true))));
                panel.Children.Add(Group("启动选项",
                    Row("安全模式", r.Running ? "切换模式前请从托盘完全退出 DSH" : "使用临时环境，排查配置或插件问题", Button("安全启动", () => Start(LaunchMode.Safe), canStart)),
                    Row("配置恢复", "管理恢复点、重建配置或排查插件故障", Button("前往修复", () => tabs[2].Checked = true))));
                break;
            case 1:
                panel.Children.Add(Group("诊断结果", Row(summary, $"检测时间  {r.CheckedAt:yyyy-MM-dd HH:mm:ss}", Button("重新诊断", () => UpdateReport()))));
                var rows = r.Items.Select(i =>
                {
                    var line = new DockPanel { MinHeight = 38, Margin = new Thickness(4, 0, 4, 0) };
                    var state = Label(i.Passed == null ? "未检查" : i.Passed.Value ? "通过" : "关注",
                        i.Passed == null ? Muted : i.Passed.Value ? Good : Alert);
                    state.Width = 70;
                    var title = Label(i.Title);
                    title.Width = 106;
                    line.Children.Add(state);
                    line.Children.Add(title);
                    line.Children.Add(Label(i.Detail, Muted));
                    return line;
                });
                panel.Children.Add(Group("检查明细", rows.ToArray()));
                panel.Children.Add(Group("故障处理", Row("配置与启动问题", "保留原文件备份", Button("前往修复", () => tabs[2].Checked = true))));
                break;
            case 2:
                RecoveryPending = RecoveryPage(panel, r);
                var options = Repair.Options.Select(option =>
                {
                    var restore = !t.LocationError && File.Exists(option.Backup(t));
                    var available = restore || !t.LocationError && File.Exists(option.PathIn(t));
                    var detail = restore ? "已保留原始文件的备份" : available ? option.Effect : "无自定义文件";
                    return Row(option.Title, t.LocationError ? "请先检查数据目录" : detail, Button(restore ? "还原备份" : "备份并重置",
                        () => Change(option, restore), available && !r.Running && !t.LocationError));
                });
                panel.Children.Add(Group("本地修复", options.ToArray()));
                break;
            case 3:
                var lines = r.Events.Where(e => !problemsOnly || e.Level is "warn" or "error").ToArray();
                var text = string.Join(Environment.NewLine, lines.Select(e => e.ToString()));
                panel.Children.Add(Group("事件日志", Row(problemsOnly ? "警告与错误" : "近期事件", $"{lines.Length} 条 · 仅显示事件摘要",
                    new StackPanel { Orientation = Orientation.Horizontal, Children =
                    {
                        Button(problemsOnly ? "全部事件" : "仅看异常", () => { problemsOnly = !problemsOnly; RenderPage(); }),
                        Button("复制摘要", () => { Clipboard.SetText(text); Notice("摘要已复制"); }, lines.Length > 0)
                    }})));
                panel.Children.Add(Group("最新记录", lines.Length == 0 ? [Label("暂无匹配事件", Muted)] :
                    lines.Select(e => Label(e.ToString(), e.Level is "warn" or "error" ? Alert : null)).ToArray()));
                break;
            case 4:
                panel.Children.Add(Group("路径设置",
                    Row("安装目录 · " + (manualExe == null ? "自动检测" : "本次指定"), t.Exe == "" ? "未找到桌面程序" : LocationLabel(Path.GetDirectoryName(t.Exe)!), Button("选择目录", Pick)),
                    Row("数据目录 · " + t.Source, LocationLabel(t.Home), Button("自动检测", () => { manualExe = null; UpdateReport(); }))));
                break;
            case 5:
                PluginPage(panel, r);
                break;
        }
        PanMainRight.Child = new MyScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        if (SystemParameters.ClientAreaAnimation)
            PanMainRight.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(145)));
    }

    static void Visit(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
