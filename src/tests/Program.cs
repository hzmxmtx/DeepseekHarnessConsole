using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCL;

internal static partial class Program
{
    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--snapshot", var sourceFile, var output])
        {
            var catalog = PluginMarket.Parse(File.ReadAllBytes(sourceFile), default);
            using var compressed = new BrotliStream(File.Create(output), CompressionLevel.Optimal);
            JsonSerializer.Serialize(compressed, catalog, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            Console.WriteLine($"Snapshot {catalog.Updated}: {catalog.Items.Count} entries");
            return 0;
        }
        if (args is [var input])
        {
            var sample = PluginMarket.Parse(File.ReadAllBytes(input), default);
            Console.WriteLine($"PASS public catalog {sample.Updated}: {sample.Items.Count} entries, {sample.Items.Count(i => i.Icon != null)} icons, {sample.Items.Count(i => i.Screenshots.Length > 0)} galleries");
        }
        var root = Directory.CreateTempSubdirectory("dsh-console-test-").FullName;
        var home = Directory.CreateDirectory(Path.Combine(root, "sample")).FullName;
        var exe = Path.Combine(root, Desktop.FileName);
        var target = new Target(exe, home, "隔离测试");
        var running = false;
        List<ProcessStartInfo> starts = [];
        var handler = new SampleCatalog();
        var fake = new Desktop(() => target, () => running, starts.Add,
            new PluginMarket(new(handler), Path.Combine(home, "test-market")), _ => throw new Exception("Unexpected process"));
        Require(Checks.Run(target, false).Problems == 1, "missing installation");
        Reject<IOException>(() => fake.Launch(target, LaunchMode.Normal));
        File.WriteAllText(exe, "inert placeholder");
        Directory.CreateDirectory(Path.GetDirectoryName(target.Archive)!);
        File.WriteAllText(target.Archive, "sample");
        Require(Desktop.Resolve(exe, root, root, home).Home == home, "environment");
        var folder = Directory.CreateDirectory(Path.Combine(root, Desktop.PackageId, "home"));
        Require(!FormMain.LocationLabel(folder.FullName).Contains(Desktop.PackageId, StringComparison.OrdinalIgnoreCase), "directory label");
        var location = Path.Combine(folder.FullName, "desktop-next-location.json");
        File.WriteAllText(location, JsonSerializer.Serialize(new { home }));
        Require(Desktop.Resolve(exe, root, root, root).Home == home, "location precedence");
        File.WriteAllText(location, "{}");
        Require(Desktop.Resolve(exe, root, root, root).LocationError, "invalid location");
        foreach (var mode in Enum.GetValues<LaunchMode>()) fake.Launch(target, mode);
        Require(starts.All(s => !s.UseShellExecute && s.FileName == exe && s.WorkingDirectory == root) &&
            starts.Count == 2 && starts[0].ArgumentList.Count == 0 &&
            starts[1].ArgumentList.Single() == "--next-safe-mode", "launch arguments");
        running = true;
        Reject<InvalidOperationException>(() => fake.Launch(target, LaunchMode.Normal));
        foreach (var change in Repair.Options)
        {
            var path = change.PathIn(target);
            File.WriteAllText(path, "broken");
            running = true;
            Reject<InvalidOperationException>(() => change.Apply(fake, target, false));
            running = false;
            Reject<IOException>(() => change.Apply(fake, target with { LocationError = true }, false));
            Reject<IOException>(() => change.Apply(fake with { Discover = () => target with { Home = root } }, target, false));
            Reject<IOException>(() => change.Apply(fake with { Discover = () => target with { LocationError = true } }, target, false));
            change.Apply(fake, target, false);
            Require(!File.Exists(path) && File.ReadAllText(path + ".dsh-console.bak") == "broken", "backup");
            File.Move(change.Backup(target), path + ".pcl-dsh.bak");
            change.Apply(fake, target, true);
            Require(File.ReadAllText(path) == "broken", "restore legacy backup when no replacement exists");
            change.Apply(fake, target, false);
            File.WriteAllText(path, "new");
            Reject<IOException>(() => change.Apply(fake, target, false));
            change.Apply(fake, target, true);
            Require(File.ReadAllText(path) == "broken" &&
                File.ReadAllText(Directory.GetFiles(home, change.Name + ".*.before-restore").Single()) == "new", "restore");
        }
        Require(Checks.Run(target, false).Problems == 3, "malformed config");
        File.WriteAllText(Path.Combine(home, "desktop-next.json"), """{"active":"../../escape"}""");
        Require(Checks.Run(target, false).Profile == "未知", "profile traversal");
        File.WriteAllText(Path.Combine(home, "desktop-next.json"), """{"active":"desktop"}""");
        File.WriteAllText(Path.Combine(home, "desktop-preferences.json"), """{"port":99999}""");
        var profile = Directory.CreateDirectory(Path.Combine(home, "profiles", "desktop"));
        File.WriteAllText(Path.Combine(profile.FullName, "package.json"), """{"dsh":{"profile":{"bundles":[]}}}""");
        var logs = Directory.CreateDirectory(Path.Combine(home, "logs"));
        File.WriteAllText(Path.Combine(logs.FullName, "active-run.json"), """{"clean":true}""");
        File.WriteAllLines(Path.Combine(logs.FullName, "desktop-next-2026-01-01.0.jsonl"),
        [
            """{"time":"2026-01-01T10:00:00Z","level":"info","event":"run.start"}""",
            """{"time":"2026-01-01T10:00:01Z","level":"error","event":"host.start.failed","message":"PRIVATE"}""",
            """{"time":"2026-01-01T10:01:00Z","level":"warn","event":"PRIVATE"}""",
            "{"
        ]);
        var report = Checks.Run(target, false);
        Require(report.Problems == 3 && report.Events.Count == 3 && report.Events.All(e => !e.ToString().Contains("PRIVATE")), "diagnostics");
        Console.WriteLine("PASS isolated discovery, launch requests, diagnosis, repair, restore and event privacy");
        PluginTests(fake, target, handler);
        RecoveryTests(fake, target);
        ProfileTests(fake, target);
        handler.Pause = new();
        fake = fake with { Market = new PluginMarket(new(handler), Path.Combine(home, "first-open")) };
        System.Reflection.Assembly.SetEntryAssembly(typeof(FormMain).Assembly);
        var app = new App(fake);
        app.InitializeComponent();
        app.DispatcherUnhandledException += (_, e) =>
        {
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
            app.Shutdown(1);
        };
        app.Startup += async (_, _) =>
        {
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var window = (FormMain)app.MainWindow;
            await window.Pending;
            Require(window.Title == "DHC" && Elements<TextBlock>(window.PanTitleMain).Any(b => b.Text == window.Title)
                && typeof(FormMain).Assembly.GetName().Name == "DHC", "console name and title bar");
            Require(window.Status.Text == "未运行", "initial scan");
            await Shot(window, "Home");
            handler.Preview = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "screenshots", "Home.png"));
            var icon = new PngBitmapEncoder();
            icon.Frames.Add(BitmapFrame.Create((BitmapSource)System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                System.Drawing.SystemIcons.Information.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions())));
            using var png = new MemoryStream();
            icon.Save(png);
            handler.ApplicationIcon = png.ToArray();
            Click(window.Launch);
            await window.Pending;
            Require(starts.Count == 3, "launch button");
            Click(window.BtnTitleSelect5);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            for (int i = 0; i < 100 && !Elements<MyButton>(window).Any(b => b.ToolTip as string == "第 2 页"); i++)
                await Task.Delay(50);
            MyIconButton Tool(string tip) => Elements<MyIconButton>(window).First(b => b.ToolTip as string == tip);
            async Task Select(string name)
            {
                Click(Elements<MyRadioButton>(window).Single(b => b.Text == name));
                await window.PluginPending;
                window.UpdateLayout();
            }
            MyButton Page(int number) => Elements<MyButton>(window).First(b => b.ToolTip as string == $"第 {number} 页");
            TextBox Jump() => Elements<TextBox>(window).First(t => (t.ToolTip as string)?.StartsWith("页码") == true);
            Require(!window.PluginPending.IsCompleted && !fake.Market.Refresh().IsCompleted, "usable before download");
            Jump().Text = "1100";
            Jump().RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            await Shot(window, "MarketLargeIndex");
            Require(Page(1100).ColorType == MyButton.ColorState.Highlight, "four-digit Enter jump");
            Click(Page(1));
            handler.Pause.SetResult();
            await window.PluginPending;
            window.Width = 980;
            window.Height = 636;
            window.UpdateLayout();
            handler.Pause = new();
            Click(Tool("刷新市场"));
            Click(Page(3));
            window.UpdateLayout();
            Require(!window.PluginPending.IsCompleted && Jump().Text == "3", "paging while refresh pending");
            handler.Pause.SetResult();
            await window.PluginPending;
            window.UpdateLayout();
            Require(Jump().Text == "3", "refresh retained page");
            Click(Page(1));
            await Shot(window, "Market");
            Require(Elements<MyButton>(window).Any(b => b.Text == "安装" && b.IsEnabled), "install button");
            Require(Elements<Image>(window.PanMainRight).Any(i => i.Source is BitmapSource { PixelWidth: <= 96 }), "market icon");
            Require(Elements<Image>(window.PanMainRight).Count(i => i.Source is BitmapSource { PixelWidth: 512 }) == 2, "inline previews");
            async Task CheckViewer(Window owner)
            {
                var preview = Elements<Grid>(owner).First(g => g.ToolTip as string == "放大截图");
                var check = owner.Dispatcher.InvokeAsync(async () =>
                {
                    var viewer = owner.OwnedWindows.Cast<Window>().Single();
                    try
                    {
                        Require(viewer.Title == "项目记忆 · 插件截图", "image opens directly");
                        if (owner == window) await Shot(viewer, "MarketZoom");
                        var image = Elements<Image>(viewer).Single(i => i.Source is BitmapSource { PixelWidth: > 512 });
                        Require(image.ActualHeight > preview.ActualHeight, "larger preview");
                        MyIconButton Control(string tip) => Elements<MyIconButton>(viewer).Single(i => i.ToolTip as string == tip);
                        Click(Control("放大"));
                        Require(image.RenderTransform.Value.M11 > 1, "zoom in");
                        Click(Control("适应窗口"));
                        Require(image.RenderTransform.Value.IsIdentity, "reset zoom");
                        Click(Control("放大"));
                        Click(Control("下一张"));
                        Require(image.RenderTransform.Value.IsIdentity, "switch resets zoom");
                        viewer.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(viewer),
                            Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                        Require(!viewer.IsVisible, "Escape closes viewer");
                    }
                    finally { if (viewer.IsVisible) viewer.Close(); }
                }, DispatcherPriority.ContextIdle);
                Click(preview);
                await check.Task.Unwrap();
            }
            await CheckViewer(window);
            await window.Pending;
            await window.PluginPending;
            window.UpdateLayout();
            var checkPopup = window.Dispatcher.InvokeAsync(async () =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().Single();
                try
                {
                    Require(dialog.Title == "插件详情" && Elements<TextBlock>(dialog).Any(b => b.Text.Contains("@demo/memory@1.2.0")),
                        "market detail");
                    await Shot(dialog, "MarketDetail");
                    Require(Elements<Image>(dialog).Any(i => i.Source is BitmapSource { PixelWidth: > 200 }), "preview image");
                    await CheckViewer(dialog);
                    var forward = Elements<MyIconButton>(dialog).Single(i => i.ToolTip as string == "下一张");
                    Click(forward);
                    Click(forward);
                    Click(forward);
                    await Task.Delay(250);
                    Require(Elements<Image>(dialog).Any(i => i.Source is BitmapSource { PixelWidth: > 200 }), "rapid preview change");
                }
                finally { dialog.Close(); }
            }, DispatcherPriority.ContextIdle);
            Click(Tool("查看详情"));
            await checkPopup.Task.Unwrap();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            await window.Pending;
            await window.PluginPending;
            window.UpdateLayout();
            Click(Page(9));
            window.UpdateLayout();
            Require(!Tool("下一页").IsEnabled && Tool("上一页").IsEnabled, "paging");
            Click(Tool("上一页"));
            window.UpdateLayout();
            Require(Jump().Text == "8", "previous page");
            Jump().Text = "10";
            Click(Tool("跳转到指定页"));
            Require(Page(8).ColorType == MyButton.ColorState.Highlight, "reject invalid page");
            Jump().Text = "5";
            Click(Tool("跳转到指定页"));
            window.UpdateLayout();
            Require(Jump().Text == "5", "jump");
            Click(Tool("下一页"));
            window.UpdateLayout();
            Require(Jump().Text == "6", "next page");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Click(Page(1));
            await Shot(window, "MarketSmall");
            var category = Elements<MyComboBox>(window).Single(c => c.ToolTip as string == "分类");
            category.SelectedItem = category.Items.Cast<MyComboBoxItem>().Single(b => b.Content as string == "文档与渲染");
            var source = Elements<MyComboBox>(window).Single(c => c.ToolTip as string == "来源与预览");
            source.SelectedIndex = 2;
            window.UpdateLayout();
            Require(Elements<MyButton>(window.PanMainRight).Single().Text == "仅源码", "category and source");
            category.SelectedIndex = 0;
            source.SelectedIndex = 3;
            window.UpdateLayout();
            Require(Elements<MyButton>(window.PanMainRight).Count() == 2, "gallery filter");
            source.SelectedIndex = 0;
            var sort = Elements<MyComboBox>(window).Single(c => c.ToolTip as string == "排序");
            sort.SelectedItem = sort.Items.Cast<MyComboBoxItem>().Single(i => i.Content as string == "随机排序");
            await Shot(window, "MarketShuffle");
            string[] Titles() => Elements<MyCard>(window.PanMainRight)
                .Select(System.Windows.Automation.AutomationProperties.GetName)
                .Where(name => !string.IsNullOrEmpty(name))
                .ToArray();
            var firstPage = Titles();
            Click(Page(2));
            window.UpdateLayout();
            Require(firstPage.Length == 12 && !Titles().Intersect(firstPage).Any(), "shuffle pages do not overlap");
            Click(Page(1));
            window.UpdateLayout();
            Click(Tool("添加收藏"));
            window.UpdateLayout();
            Require(firstPage.SequenceEqual(Titles()), "shuffle stable after paging and favorite");
            Click(Tool("取消收藏"));
            window.UpdateLayout();
            Click(Tool("重新随机排序"));
            window.UpdateLayout();
            Require(!firstPage.SequenceEqual(Titles()), "reshuffle");
            sort.SelectedIndex = 1;
            window.UpdateLayout();
            Require(Elements<MyButton>(window.PanMainRight).First(b => b.ToolTip == null).Text == "更新", "sort by stars");
            Elements<MySearchBox>(window).Single().Text = "DEMO 笔记";
            window.UpdateLayout();
            Require(Elements<MyButton>(window.PanMainRight).Count() == 2 && handler.Loads == 4, "local query");
            Click(Tool("添加收藏"));
            await Select("收藏");
            Require(Elements<MyButton>(window.PanMainRight).Single().Text == "更新", "favorites");
            Click(Tool("取消收藏"));
            window.UpdateLayout();
            Require(!Elements<MyButton>(window.PanMainRight).Any(), "unfavorite");
            await Select("可更新");
            Require(Elements<MyButton>(window.PanMainRight).Single().Text == "更新", "updates");
            await Select("已安装");
            await Shot(window, "Installed");
            Require(Elements<MyCheckBox>(window).Count() == 3, "local entries");
            Click(Tool("在文件夹中显示"));
            Require(starts.Count == 4 && starts[^1].Arguments.EndsWith("node_modules\\git-panel\""), "show installed plugin");
            async Task CheckPack(bool importing)
            {
                var check = window.Dispatcher.InvokeAsync(async () =>
                {
                    var dialog = window.OwnedWindows.Cast<Window>().Single();
                    try
                    {
                        Require(dialog.Title == "插件整合包", "plugin pack dialog");
                        await Shot(dialog, importing ? "PackImport" : "PackExport");
                        var selectAll = Elements<MyCheckBox>(dialog).Single(c => c.LabText.Text == "全选");
                        var apply = Elements<MyButton>(dialog).Single(b => b.Text == (importing ? "导入所选" : "导出所选"));
                        Require(apply.IsEnabled && selectAll.Checked, "pack initial selection");
                        selectAll.SetChecked(false, true);
                        Require(!apply.IsEnabled, "no selection");
                        selectAll.SetChecked(true, true);
                        Require(apply.IsEnabled && Elements<MyCheckBox>(dialog).All(c => c.IsEnabled == c.Checked), "select valid only");
                    }
                    finally { dialog.Close(); }
                }, DispatcherPriority.ContextIdle);
                if (importing)
                {
                    var plugins = new Plugins(target, "desktop");
                    var pack = new PluginPack(1, [new("git-panel", "1.0.0", true), new("@demo/memory", "1.2.0", true),
                        new("task-list", "0.5.0", false), new("missing", "1.0.0", true)]);
                    window.ChoosePack(plugins, false, plugins.Preview(pack, await fake.Market.Local()));
                }
                else Click(Elements<MyButton>(window).Single(b => b.Text == "插件整合包"));
                await check.Task.Unwrap();
                await window.Pending;
                await window.PluginPending;
                window.UpdateLayout();
            }
            await CheckPack(false);
            await CheckPack(true);
            await ProfileUiTests(window);
            Elements<MySearchBox>(window).Single().Text = "note";
            window.UpdateLayout();
            Require(Elements<MyCheckBox>(window).Count() == 1, "local search");
            running = true;
            Click(window.Refresh);
            await window.Pending;
            await window.PluginPending;
            window.UpdateLayout();
            Require(!Elements<MyCheckBox>(window).Single().IsEnabled, "read-only plugin view");
            window.ProfilePicker.SelectedIndex = 1;
            Require(window.ProfilePicker.IsEnabled && !window.SwitchProfile.IsEnabled && !window.AddProfile.IsEnabled,
                "read-only profile selector");
            running = false;
            window.Width = 980;
            window.Height = 636;
            Click(window.Refresh);
            await window.Pending;
            foreach (var i in new[] { 1, 2, 3, 4, 0 })
            {
                var tab = (MyRadioButton)window.FindName("BtnTitleSelect" + i);
                Click(tab);
                Require(tab.Checked, "navigation");
                if (i == 2) await window.RecoveryPending;
                if (i == 0) { window.Width = window.MinWidth; window.Height = window.MinHeight; }
                await Shot(window, new[] { "Small", "Check", "Repair", "Events", "Settings" }[i]);
                if (i == 4)
                    Require(Elements<MyCard>(window.PanMainRight).Select(c => c.Title).SequenceEqual(["路径设置"]), "settings only shows paths");
            }
            MyButton RepairButton(string name) => Elements<MyButton>(window.PanMainRight).Single(b => b.Text == name);
            Click(RepairButton("前往修复"));
            await window.RecoveryPending;
            await Shot(window, "RepairSmall");
            var picker = Elements<MyComboBox>(window.PanMainRight).Single(c => c.ToolTip as string == "恢复点");
            Require(((MyComboBoxItem)picker.SelectedItem).Content.ToString()!.Contains("成功启动"), "prefer healthy snapshot");
            picker.SelectedIndex = 0;
            Require(window.BtnTitleSelect2.Checked && starts.Count == 4 && RepairButton("全部停用").IsEnabled &&
                RepairButton("还原配置").IsEnabled, "embedded recovery without launching");
            Click(RepairButton("管理插件"));
            await window.PluginPending;
            window.UpdateLayout();
            Require(window.BtnTitleSelect5.Checked && Elements<MyCheckBox>(window).Count() == 3, "repair to installed");
            Click(window.BtnTitleSelect2);
            running = true;
            Click(window.Refresh);
            await window.Pending;
            await window.RecoveryPending;
            window.UpdateLayout();
            Require(!RepairButton("全部停用").IsEnabled && !RepairButton("还原配置").IsEnabled &&
                !RepairButton("备份并重建").IsEnabled && !RepairButton("创建恢复点").IsEnabled, "read-only recovery");
            Require(!window.Launch.IsEnabled && window.Status.Text == "桌面运行中", "running state");
            app.Shutdown();
        };
        return app.Run();
    }

    static void Click(UIElement target)
    {
        Require(target.IsVisible && target.IsEnabled && target.IsHitTestVisible, $"Unavailable: {target}");
        foreach (var e in new[] { UIElement.MouseLeftButtonDownEvent, UIElement.MouseLeftButtonUpEvent })
            target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = e });
    }

    static async Task Shot(Window window, string name)
    {
        await Task.Delay(400);
        window.UpdateLayout();
        CheckText(window);
        if (window is FormMain main)
            Require(main.PanMainRight.Child is MyScrollViewer { ActualWidth: > 300 }, "missing content");
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var pixels = new int[bitmap.PixelWidth * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        Require(pixels.Count(p => p != 0) > pixels.Length / 2 && pixels.Distinct().Take(64).Count() == 64, name + " blank");
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "screenshots"));
        using var file = File.Create(Path.Combine(folder.FullName, name + ".png"));
        png.Save(file);
        Console.WriteLine($"PASS {name}");
    }

    static void CheckText(DependencyObject element)
    {
        if (element is TextBlock block)
            Require(!block.Text.Contains(Desktop.PackageId, StringComparison.OrdinalIgnoreCase), "unexpected product label");
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            CheckText(VisualTreeHelper.GetChild(element, i));
    }
}
