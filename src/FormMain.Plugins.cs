using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PCL;

public partial class FormMain
{
    enum Section { Discover, Saved, Updates, Installed }
    Section section;
    bool changingPlugin;
    string query = "", filter = "", category = "全部分类", sort = "下载最多", source = "全部来源";
    int marketPage;
    int shuffleSeed;
    const string Star = "M12 1L15.4 8L23 9L17.5 14.5L19 22L12 18.4L5 22L6.5 14.5L1 9L8.6 8Z";
    const string Update = "M19 5V1L24 7L19 12V8A8 8 0 1 0 20 15H23A11 11 0 1 1 19 5Z";
    CancellationTokenSource? pluginLoad;
    internal Task PluginPending { get; private set; } = Task.CompletedTask;

    static MyIconButton Tool(string title, string logo, Action click, bool enabled = true)
    {
        var button = new MyIconButton { ToolTip = title, Logo = logo, Width = 32, Height = 32,
            Margin = new Thickness(3, 0, 3, 0), LogoScale = 0.7, IsEnabled = enabled, Opacity = enabled ? 1 : 0.3 };
        button.Click += (_, _) =>
        {
            try { click(); }
            catch { MessageBox.Show("操作失败，请刷新后重试。"); }
        };
        return button;
    }

    void PluginPage(StackPanel panel, Report r)
    {
        var local = section == Section.Installed;
        var market = desktop.Market;
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var switcher = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (id, text, icon) in new[] {
            (Section.Discover, "插件市场", BtnTitleSelect5.Logo), (Section.Saved, "收藏", Star),
            (Section.Updates, "可更新", Update), (Section.Installed, "已安装", BtnTitleSelect3.Logo) })
        {
            var tab = new MyRadioButton { Text = text,
                ColorType = MyRadioButton.ColorState.Highlight, Logo = icon,
                Margin = new Thickness(0, 0, 6, 0) };
            switcher.Children.Add(tab);
            if (section == id) tab.Checked = true;
            tab.Check += (_, _) =>
            {
                if (section == id) return;
                section = id;
                marketPage = 0;
                query = "";
                category = "全部分类";
                source = "全部来源";
                RenderPage();
            };
        }
        var search = new MySearchBox { HintText = local ? "筛选已安装插件" : "搜索插件或作者", Text = local ? filter : query };
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var body = new StackPanel();
        Plugins? plugins = null;
        Catalog? catalog = null;
        var shuffle = Tool("重新随机排序",
            "M2 5H6L18 17H19V14L24 18L19 22V19H17L5 7H2Z M2 17H5L9 13L10.5 14.5L6 19H2Z M13 9L17 5H19V2L24 6L19 10V7H18L14.5 10.5Z",
            () => { shuffleSeed = Random.Shared.Next(); ResetPage(); });
        shuffle.Visibility = sort == "随机排序" ? Visibility.Visible : Visibility.Collapsed;
        MyIconButton refresh = null!;
        refresh = Tool("刷新市场", Update, () =>
        {
            if (PluginPending.IsCompleted) Load(true);
        });
        if (!local)
        {
            DockPanel.SetDock(refresh, Dock.Right);
            DockPanel.SetDock(shuffle, Dock.Right);
            header.Children.Add(refresh);
            header.Children.Add(shuffle);
        }
        header.Children.Add(switcher);
        void Load(bool force)
        {
            pluginLoad?.Cancel();
            pluginLoad = new CancellationTokenSource();
            PluginPending = Read(force, pluginLoad.Token);
        }
        void ResetPage()
        {
            marketPage = 0;
            Draw();
        }
        search.TextChanged += (_, _) =>
        {
            if (local) filter = search.Text;
            else query = search.Text;
            ResetPage();
        };
        panel.Children.Add(header);
        panel.Children.Add(toolbar);
        panel.Children.Add(body);
        Load(false);

        async Task Read(bool force, CancellationToken token)
        {
            if (catalog == null)
            {
                body.Children.Clear();
                body.Children.Add(Label(local ? "正在读取活动配置..." : "正在加载插件市场...", Muted));
                var directory = local ? null : market.Local();
                try { plugins = await Task.Run(() => new Plugins(r.Target, r.Profile), token); }
                catch { plugins = null; }
                if (token.IsCancellationRequested) return;
                if (directory != null) catalog = await directory;
                if (token.IsCancellationRequested) return;
                Show();
            }
            if (local || (!force && !market.NeedsRefresh)) return;
            refresh.IsEnabled = false;
            refresh.Opacity = 0.4;
            try
            {
                Catalog result;
                try { result = await market.Refresh().WaitAsync(token); }
                catch
                {
                    if (!token.IsCancellationRequested) Notice("刷新失败，已保留当前目录。");
                    return;
                }
                if (token.IsCancellationRequested) return;
                catalog = result;
                Show();
                if (force) Notice("插件目录已更新。");
            }
            finally
            {
                refresh.IsEnabled = true;
                refresh.Opacity = 1;
            }
        }

        void Show()
        {
            // Keep the search box attached and focused across a background refresh.
            if (toolbar.Children.Count == 0) toolbar.Children.Add(search);
            else toolbar.Children.RemoveRange(0, toolbar.Children.Count - 1);
            if (!local)
            {
                var categories = catalog!.Items.Select(i => i.Category).Distinct().Order().Prepend("全部分类").ToList();
                if (!categories.Contains(category)) category = "全部分类";
                void Choose(string tip, int width, IEnumerable<string> options, string selected, Action<string> change)
                {
                    var box = new MyComboBox { Width = width, Height = 32, ToolTip = tip, Margin = new Thickness(8, 0, 0, 0) };
                    foreach (var option in options)
                    {
                        var item = new MyComboBoxItem { Content = option, ToolTip = option };
                        box.Items.Add(item);
                        if (option == selected) box.SelectedItem = item;
                    }
                    box.SelectionChanged += (_, _) =>
                    {
                        if (box.SelectedItem is not MyComboBoxItem choice) return;
                        change((string)choice.Content);
                        ResetPage();
                    };
                    DockPanel.SetDock(box, Dock.Right);
                    toolbar.Children.Insert(toolbar.Children.Count - 1, box);
                }
                Choose("排序", 94, ["下载最多", "星标最多", "最新收录", "名称排序", "随机排序"], sort, s =>
                {
                    sort = s;
                    shuffle.Visibility = sort == "随机排序" ? Visibility.Visible : Visibility.Collapsed;
                    if (sort == "随机排序") shuffleSeed = Random.Shared.Next();
                });
                Choose("来源与预览", 94, ["全部来源", "稳定版本", "仅源码", "有截图"], source, s => source = s);
                Choose("分类", 168, categories, category, s => category = s);
            }
            else if (plugins != null)
            {
                var pack = Button("插件整合包", () => OpenPack(plugins, r));
                DockPanel.SetDock(pack, Dock.Right);
                toolbar.Children.Insert(0, pack);
            }
            Draw();
        }

        void Draw()
        {
            body.Children.Clear();
            if (plugins == null)
                body.Children.Add(Group("本地管理不可用", Row("未找到兼容的插件管理器或活动配置", "请检查桌面安装与配置清单",
                    Button("查看诊断", () => tabs[1].Checked = true))));
            else if (r.Running) body.Children.Add(Label("只读模式 · 修改插件前请从托盘完全退出 DSH", Alert));
            if (local)
            {
                if (plugins == null) return;
                var items = plugins.Items.Where(p => p.Name.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                var title = $"第三方插件   {plugins.Items.Count(p => p.Enabled)} 已启用 / {plugins.Items.Count} 已安装";
                body.Children.Add(Group(title, items.Count == 0 ? [Label("暂无匹配的插件", Muted)]
                    : items.Select(item => InstalledRow(plugins, item, !r.Running)).ToArray()));
                return;
            }
            if (section == Section.Updates && plugins == null) return;
            var data = catalog!;
            IEnumerable<Listing> entries = data.Items;
            if (section == Section.Saved) entries = entries.Where(market.Favorite);
            if (section == Section.Updates)
            {
                var installed = plugins!.Items.Select(p => p.Name).ToHashSet();
                entries = entries.Where(i => installed.Contains(i.Package) && plugins.Can(PluginAction.Update, i.Package, i));
            }
            if (category != "全部分类") entries = entries.Where(i => i.Category == category);
            if (source == "有截图") entries = entries.Where(i => i.Screenshots.Length > 0);
            else if (source != "全部来源") entries = entries.Where(i => (i.Package != "") == (source == "稳定版本"));
            foreach (var word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                entries = entries.Where(i => i.Matches(word));
            var results = (sort switch
            {
                "星标最多" => entries.OrderByDescending(i => i.Stars),
                "最新收录" => entries.OrderByDescending(i => i.Added, StringComparer.Ordinal),
                "名称排序" => entries.OrderBy(i => i.Title),
                "随机排序" => entries.OrderBy(i => HashCode.Combine(shuffleSeed, i.Url, i.Title)),
                _ => entries.OrderByDescending(i => i.Downloads)
            }).ToList();
            const int size = 12;
            var pages = Math.Max(1, (results.Count + size - 1) / size);
            marketPage = Math.Min(marketPage, pages - 1);
            void Move(int page)
            {
                marketPage = page;
                RenderResults();
                (PanMainRight.Child as MyScrollViewer)?.ScrollToTop();
            }
            var start = body.Children.Count;
            RenderResults();
            void RenderResults()
            {
                body.Children.RemoveRange(start, body.Children.Count - start);
                var origin = data.Bundled ? "内置目录" : data.Cached ? "本地缓存" : "社区目录";
                var info = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Children =
                {
                    Label($"{results.Count:N0} 个插件    ", Muted, 12),
                    Label($"{origin}  {data.Updated}", Muted, 12)
                } };
                var bar = new DockPanel { Margin = new Thickness(2, 0, 0, 8) };
                if (pages > 1)
                {
                    var pager = Pager(pages, Move);
                    DockPanel.SetDock(pager, Dock.Right);
                    bar.Children.Add(pager);
                }
                bar.Children.Add(info);
                body.Children.Add(bar);
                if (results.Count == 0)
                {
                    body.Children.Add(Label(query.Trim() != "" || source != "全部来源" || category != "全部分类"
                        ? "没有符合筛选条件的插件" : section == Section.Saved ? "暂无收藏" : "暂无可用更新", Muted));
                    return;
                }
                var grid = new WrapPanel { Margin = new Thickness(-6, 0, -6, 0) };
                grid.SizeChanged += (_, e) =>
                {
                    var width = e.NewSize.Width;
                    grid.ItemWidth = width / Math.Clamp((int)(width / 306), 1, 4);
                };
                foreach (var listing in results.Skip(marketPage * size).Take(size))
                    grid.Children.Add(MarketRow(plugins, listing, !r.Running, Draw));
                body.Children.Add(grid);
                if (pages > 1) body.Children.Add(Pager(pages, Move));
            }
        }
    }

    FrameworkElement Pager(int pages, Action<int> move)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var current = marketPage;
        bar.Children.Add(Tool("上一页", "M14 2L4 12L14 22L16 20L8 12L16 4Z", () => move(current - 1), current > 0));
        var first = Math.Clamp(current - 1, 1, Math.Max(1, pages - 4));
        var last = -1;
        foreach (var index in Enumerable.Range(first, 3).Where(i => i < pages - 1).Prepend(0).Append(pages - 1))
        {
            if (index > last + 1) bar.Children.Add(Label(" … ", Muted));
            var page = Button((index + 1).ToString(), () => move(index));
            page.ToolTip = $"第 {index + 1} 页";
            page.Width = index >= 999 ? 40 : 31;
            page.Height = 28;
            page.Margin = new Thickness(2, 0, 2, 0);
            if (index == current) page.ColorType = MyButton.ColorState.Highlight;
            bar.Children.Add(page);
            last = index;
        }
        bar.Children.Add(Tool("下一页", "M6 2L16 12L6 22L4 20L12 12L4 4Z", () => move(current + 1), current + 1 < pages));
        var input = new TextBox { Width = 46, Height = 28, MaxLength = 4, Text = (current + 1).ToString(),
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            BorderBrush = (Brush)FindResource("ColorBrush6"), ToolTip = $"页码 (1 - {pages})" };
        void Jump()
        {
            if (int.TryParse(input.Text, out int number) && number >= 1 && number <= pages) move(number - 1);
            else
            {
                Notice($"请输入 1 到 {pages} 之间的页码。");
                input.Focus();
                input.SelectAll();
            }
        }
        input.GotKeyboardFocus += (_, _) => input.SelectAll();
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Jump(); } };
        bar.Children.Add(input);
        bar.Children.Add(Tool("跳转到指定页", "M2 11H14L8 5L10 3L19 12L10 21L8 19L14 13H2Z M21 3H23V21H21Z", Jump));
        return bar;
    }

    FrameworkElement PluginIcon(Listing item)
    {
        var (glyph, color) = item.Category switch
        {
            "文档与渲染" => ("\uE8A5", Color.FromRgb(8, 134, 113)),
            "Git 与代码评审" or "开发与运行时" => ("\uE943", Color.FromRgb(208, 92, 42)),
            "记忆" or "会话与消息" => ("\uE8BD", Color.FromRgb(116, 88, 191)),
            "主题与外观" or "UI 增强" => ("\uE790", Color.FromRgb(184, 68, 120)),
            "工具与能力" or "工作流与自动化" => ("\uE90F", Color.FromRgb(34, 112, 199)),
            _ => ("\uECAA", Color.FromRgb(60, 111, 146))
        };
        var box = new Border
        {
            Width = 42, Height = 42, Margin = new Thickness(0, 0, 10, 0), CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(28, color.R, color.G, color.B)),
            Child = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 22,
                Foreground = new SolidColorBrush(color), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center }
        };
        if (item.Icon is { } uri)
        {
            CancellationTokenSource? request = null;
            box.Loaded += async (_, _) =>
            {
                if (box.Child is Image) return;
                using var loading = new CancellationTokenSource();
                request = loading;
                var image = await desktop.Market.Images.Load(uri, MarketImage.Icon, loading.Token);
                if (request != loading) return;
                request = null;
                if (image == null) return;
                box.Background = Brushes.Transparent;
                box.Child = new Image { Source = image, Stretch = Stretch.Uniform,
                    Clip = new RectangleGeometry(new Rect(0, 0, 42, 42), 8, 8) };
            };
            box.Unloaded += (_, _) => { request?.Cancel(); request = null; };
        }
        return box;
    }

    FrameworkElement Preview(Listing item)
    {
        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var status = Label("暂无截图", Muted, 12);
        status.ToolTip = null;
        status.HorizontalAlignment = HorizontalAlignment.Center;
        var box = new Grid { MinHeight = 30, Margin = new Thickness(0, 4, 0, 5),
            Background = (Brush)FindResource("ColorBrush8"), Children = { image, status } };
        if (item.Screenshots.FirstOrDefault() is not { } uri) return box;
        box.Height = 142;
        box.ToolTip = "放大截图";
        box.Cursor = Cursors.Hand;
        box.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Enlarge(this, item, 0, image.Source, false);
        };
        CancellationTokenSource? request = null;
        box.Loaded += async (_, _) =>
        {
            if (image.Source != null) return;
            using var loading = new CancellationTokenSource();
            request = loading;
            status.Text = "正在加载截图...";
            var source = await desktop.Market.Images.Load(uri, MarketImage.Preview, loading.Token);
            if (request != loading) return;
            request = null;
            image.Source = source;
            status.Text = source == null ? "截图加载失败" : "";
        };
        box.Unloaded += (_, _) => { request?.Cancel(); request = null; };
        return box;
    }

    FrameworkElement MarketRow(Plugins? plugins, Listing item, bool editable, Action draw)
    {
        var current = plugins?.Items.Find(p => p.Name == item.Package);
        var action = current == null ? PluginAction.Install : PluginAction.Update;
        var can = plugins?.Can(action, item.Package, item) == true;
        var text = item.Flagged ? "风险提示" : item.Package == "" ? "仅源码" : plugins == null ? "不可安装" : plugins.Protected(item.Package) ? "受保护" :
            current == null ? "安装" : can ? "更新" : current.Enabled ? "已启用" : "已停用";
        var apply = Button(text, () => ChangePlugin(plugins!, action, item.Package, item), editable && can);
        apply.Width = 76;
        apply.Margin = new Thickness(4, 0, 0, 0);
        if (apply.IsEnabled) apply.ColorType = MyButton.ColorState.Highlight;
        var saved = desktop.Market.Favorite(item);
        var save = Tool(saved ? "取消收藏" : "添加收藏", saved ? Star : Star + " M12 6L14 10L18.5 10.6L15.2 13.8L16 18L12 16L8 18L8.8 13.8L5.5 10.6L10 10Z",
            () =>
            {
                try { desktop.Market.Toggle(item); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Notice("无法保存收藏，请检查市场目录。"); return; }
                draw();
            });
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Children =
        {
            save, Tool("查看 GitHub 源码", "M13 1H23V11H20V6L10 16L8 14L18 4H13ZM1 4H10V7H4V20H17V13H20V23H1Z",
                () => Visit(item.Url))
        }};
        DockPanel.SetDock(tools, Dock.Right);
        DockPanel.SetDock(apply, Dock.Right);
        var title = Line(item.Title, null, 15);
        title.FontWeight = FontWeights.SemiBold;
        var version = item.Version == "" ? "" : "  ·  v" + item.Version;
        var summary = Label(item.Summary == "" ? "暂无简介" : item.Summary);
        summary.TextTrimming = TextTrimming.CharacterEllipsis;
        summary.LineHeight = 20;
        summary.Height = 40;
        var detail = Tool("查看详情", item.Screenshots.Length > 0
            ? "M1 3H23V21H1Z M3 5H21V19H3Z M4 18L9 11L12 15L16 9L20 18Z M7 6A2 2 0 1 1 6.99 6Z"
            : "M12 1A11 11 0 1 1 11.99 1Z M12 3A9 9 0 1 1 11.99 3Z M11 6H13V8H11Z M11 10H13V18H11Z",
            () => MarketDetail(item, current));
        DockPanel.SetDock(detail, Dock.Right);
        var stats = item.Flagged ? "目录标记了风险" : $"下载 {Count(item.Downloads)}   ·   星标 {Count(item.Stars)}";
        var footer = new DockPanel { Margin = new Thickness(0, 5, 0, 0), Children =
            { apply, detail, Line(stats, item.Flagged ? Alert : Muted, 12) } };
        var heading = new DockPanel { Margin = new Thickness(0, 2, 0, 4), Children =
        {
            PluginIcon(item), new StackPanel { Children =
            {
                new DockPanel { Children = { tools, title } },
                Line($"{item.Category}   ·   {item.Author}{version}", (Brush)FindResource("ColorBrush2"), 12)
            } }
        }};
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(summary, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        var content = new DockPanel { Margin = new Thickness(14, 10, 12, 12), Children =
            { heading, summary, footer, Preview(item) } };
        var card = new MyCard { CanSwap = false, Margin = new Thickness(6, 0, 6, 12), Children = { content } };
        System.Windows.Automation.AutomationProperties.SetName(card, item.Title);
        return card;

        static string Count(int? value) => value switch
        {
            null => "-", >= 10000 => $"{value / 10000.0:0.#}万", _ => value.Value.ToString("N0")
        };
        static TextBlock Line(string value, Brush? color, double size)
        {
            var line = Label(value, color, size);
            line.TextWrapping = TextWrapping.NoWrap;
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            return line;
        }
    }

    void MarketDetail(Listing item, Plugin? current)
    {
        var details = new StackPanel { Margin = new Thickness(22) };
        var popup = new Window { Title = "插件详情", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 490, SizeToContent = SizeToContent.Height, MaxHeight = Math.Min(540, SystemParameters.WorkArea.Height),
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Background = Brushes.White,
            Content = new MyScrollViewer { Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        var title = Label(item.Title, null, 18);
        title.FontWeight = FontWeights.SemiBold;
        details.Children.Add(new DockPanel { Children = { PluginIcon(item), new StackPanel { Children =
            { title, Label($"{item.Category}   ·   {item.Repository}", Muted) } } } });
        if (item.Screenshots.Length > 0) details.Children.Add(Gallery(item, popup));
        details.Children.Add(Label(item.Summary == "" ? "暂无简介" : item.Summary));
        details.Children.Add(Label(item.Package == "" ? "无稳定版 npm 包" : $"npm   {item.Package}@{item.Version}"));
        if (current != null) details.Children.Add(Label("本地清单   " + current.Version, Good));
        details.Children.Add(Label($"收录   {item.Added}     下载   {item.Downloads:N0}     星标   {item.Stars:N0}", Muted));
        details.Children.Add(Label("目录标注的能力   " + (item.Capabilities == "" ? "暂无数据" : item.Capabilities)));
        details.Children.Add(Label(item.Flagged ? "目录标记了风险，已禁止安装和更新。" : "目录信息不代表安全审核。", Alert));
        details.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0), Children =
            { Button("GitHub 源码", () => Visit(item.Url)), Button("关闭", popup.Close) } });
        popup.ShowDialog();
    }

    void Enlarge(Window owner, Listing item, int index, ImageSource? initial, bool full)
    {
        var area = SystemParameters.WorkArea;
        var viewer = new Window
        {
            Owner = owner, Title = item.Title + " · 插件截图", ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(1180, area.Width * 0.9), Height = Math.Min(820, area.Height * 0.9),
            MinWidth = 360, MinHeight = 260, Background = Brushes.White
        };
        viewer.Content = Gallery(item, viewer, true, index, initial, full);
        viewer.ShowDialog();
    }

    FrameworkElement Gallery(Listing item, Window owner, bool enlarged = false, int index = 0,
        ImageSource? initial = null, bool full = false)
    {
        var shots = item.Screenshots;
        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var status = Label("", Muted);
        status.HorizontalAlignment = HorizontalAlignment.Center;
        status.IsHitTestVisible = false;
        var number = Label("", Muted);
        CancellationTokenSource? request = null;
        Action? resetZoom = null;
        var back = Tool("上一张", "M14 2L4 12L14 22L16 20L8 12L16 4Z", () => Move(-1));
        var forward = Tool("下一张", "M6 2L16 12L6 22L4 20L12 12L4 4Z", () => Move(1));
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { back, number, forward }, Visibility = shots.Length > 1 || enlarged ? Visibility.Visible : Visibility.Collapsed };
        var frame = new Grid { Background = (Brush)FindResource("ColorBrush8"), ClipToBounds = true, Children = { image, status } };
        DockPanel.SetDock(bar, Dock.Bottom);
        var gallery = new DockPanel { Children = { bar, frame } };
        if (!enlarged)
        {
            gallery.Margin = new Thickness(0, 10, 0, 6);
            frame.Height = 212;
            frame.ToolTip = "放大截图";
            frame.Cursor = Cursors.Hand;
            frame.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Enlarge(owner, item, index, image.Source, true);
            };
        }
        else
        {
            bar.Margin = new Thickness(0, 5, 0, 5);
            if (shots.Length == 1) bar.Children.Clear();
            resetZoom = EnableZoom(frame, image, bar);
            owner.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) owner.Close();
                else if (shots.Length > 1 && e.Key is Key.Left or Key.Right) Move(e.Key == Key.Left ? -1 : 1);
                else return;
                e.Handled = true;
            };
        }
        gallery.Loaded += (_, _) => Move(0);
        gallery.Unloaded += (_, _) => { request?.Cancel(); request = null; };
        return gallery;

        async void Move(int step)
        {
            request?.Cancel();
            resetZoom?.Invoke();
            index = (index + step + shots.Length) % shots.Length;
            number.Text = $"{index + 1} / {shots.Length}";
            image.Source = initial;
            initial = null;
            status.Text = image.Source == null ? "正在加载截图..." : "";
            if (full && image.Source != null) return;
            using var loading = new CancellationTokenSource();
            request = loading;
            var source = await desktop.Market.Images.Load(shots[index], MarketImage.Full, loading.Token);
            if (request != loading) return;
            request = null;
            image.Source = source ?? image.Source;
            status.Text = image.Source == null ? "截图加载失败" : "";
        }
    }

    static Action EnableZoom(Grid frame, Image image, StackPanel bar)
    {
        double scale = 1;
        Vector offset = default;
        Point last = default;
        var percent = Label("100%", Muted);
        percent.Width = 48;
        percent.TextAlignment = TextAlignment.Center;
        image.RenderTransformOrigin = new Point(0.5, 0.5);
        void Apply()
        {
            var x = Math.Max(0, (image.ActualWidth * scale - frame.ActualWidth) / 2);
            var y = Math.Max(0, (image.ActualHeight * scale - frame.ActualHeight) / 2);
            offset = new Vector(Math.Clamp(offset.X, -x, x), Math.Clamp(offset.Y, -y, y));
            image.RenderTransform = new MatrixTransform(scale, 0, 0, scale, offset.X, offset.Y);
            frame.Cursor = scale > 1 ? Cursors.SizeAll : Cursors.Hand;
            percent.Text = $"{scale * 100:0}%";
        }
        void Zoom(double value, Point? anchor = null)
        {
            var next = Math.Clamp(value, 1, 6);
            var center = new Point(frame.ActualWidth / 2, frame.ActualHeight / 2);
            var delta = (anchor ?? center) - center;
            offset = delta + (offset - delta) * (next / scale);
            scale = next;
            Apply();
        }
        bar.Children.Add(Tool("缩小", "M2 11H22V13H2Z", () => Zoom(scale / 1.25)));
        bar.Children.Add(percent);
        bar.Children.Add(Tool("放大", "M2 11H11V2H13V11H22V13H13V22H11V13H2Z", () => Zoom(scale * 1.25)));
        bar.Children.Add(Tool("适应窗口", "M1 9V1H9V3H3V9Z M15 1H23V9H21V3H15Z M1 15H3V21H9V23H1Z M21 15H23V23H15V21H21Z", () => Zoom(1)));
        frame.MouseWheel += (_, e) => { Zoom(scale * Math.Pow(1.25, e.Delta / 120.0), e.GetPosition(frame)); e.Handled = true; };
        frame.MouseLeftButtonDown += (_, e) =>
        {
            last = e.GetPosition(frame);
            if (e.ClickCount == 2) Zoom(scale > 1 ? 1 : 2, last);
            else if (scale > 1) frame.CaptureMouse();
        };
        frame.MouseMove += (_, e) =>
        {
            if (!frame.IsMouseCaptured) return;
            var point = e.GetPosition(frame);
            offset += point - last;
            last = point;
            Apply();
        };
        frame.MouseLeftButtonUp += (_, _) => frame.ReleaseMouseCapture();
        image.SizeChanged += (_, _) => Apply();
        frame.SizeChanged += (_, _) => Apply();
        return () => Zoom(1);
    }

    FrameworkElement InstalledRow(Plugins plugins, Plugin item, bool editable)
    {
        var name = item.Name;
        var toggle = new MyCheckBox { Checked = item.Enabled, IsEnabled = editable,
            VerticalAlignment = VerticalAlignment.Center, Width = 82 };
        toggle.LabText.Text = item.Enabled ? "已启用" : "已停用";
        toggle.LabText.Foreground = item.Enabled ? Good : Muted;
        toggle.Change += (_, user) =>
        {
            if (!user) return;
            toggle.Checked = item.Enabled;
            ChangePlugin(plugins, item.Enabled ? PluginAction.Disable : PluginAction.Enable, name);
        };
        MyIconButton Move(string tip, string icon, PluginAction action) =>
            Tool(tip, icon, () => ChangePlugin(plugins, action, name), editable && plugins.Can(action, name));
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Children =
        {
            toggle,
            Tool("在文件夹中显示", "M1 5Q1 3 3 3H9L12 6H21Q23 6 23 8V19Q23 21 21 21H3Q1 21 1 19Z M3 5V9H21V8H11L8 5Z M3 11V19H21V11Z", () =>
            {
                try { plugins.Reveal(desktop, name); }
                catch (DirectoryNotFoundException) { Notice("未找到插件文件夹，请检查插件是否完整安装。"); }
                catch { Notice("无法定位插件，请刷新状态并检查目录权限。"); }
            }),
            Move("提前加载", "M2 13L12 3L22 13L20 15L13 8V22H11V8L4 15Z", PluginAction.Earlier),
            Move("延后加载", "M2 11L12 21L22 11L20 9L13 16V2H11V16L4 9Z", PluginAction.Later),
            Move("卸载插件", "M3 4H9V2H15V4H21V6H3ZM5 8H19L18 22H6ZM8 10V20H10V10ZM14 10V20H16V10Z", PluginAction.Remove)
        }};
        return Row(name, item.Version == "" ? "自定义依赖" : "清单版本   " + item.Version, tools);
    }

    void ChangePlugin(Plugins plugins, PluginAction action, string name, Listing? listing = null)
    {
        if (busy || changingPlugin || report is not { Running: false } r) return;
        var verb = action switch
        {
            PluginAction.Install => "安装", PluginAction.Update => "更新", PluginAction.Remove => "卸载",
            PluginAction.Enable => "启用", PluginAction.Disable => "停用", PluginAction.Earlier => "提前加载", _ => "延后加载"
        };
        var source = listing == null ? "" : $"@{listing.Version}\n来源：{listing.Url}\n目录标注的能力：{(listing.Capabilities == "" ? "暂无数据" : listing.Capabilities)}\n第三方插件将在 DSH 中运行，请确认信任来源。";
        var profile = HasChannel(r.Profile) ? "自定义" : r.Profile;
        changingPlugin = true;
        if (MessageBox.Show(this, $"配置：{profile}\n{verb}：{name}{source}\n\n将备份配置清单，下次启动生效。确定继续？",
            verb + "插件", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        { changingPlugin = false; return; }
        Pending = Apply();
        async Task Apply()
        {
            busy = true;
            PanMain.IsEnabled = false;
            Updated.Text = $"正在{verb}插件...";
            string message;
            try
            {
                await Task.Run(() => plugins.Apply(desktop, action, name, listing));
                message = $"已{verb}插件，下次启动生效。";
            }
            catch (InvalidDataException) { message = "包版本、仓库或插件声明未通过校验。"; }
            catch (System.Net.Http.HttpRequestException) { message = "无法验证 npm 包，请检查网络和版本。"; }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException) { message = "插件操作超时，请核对当前状态。"; }
            catch { message = $"{verb}未完成，请核对配置、运行状态与依赖。"; }
            finally { changingPlugin = false; }
            await RefreshAsync(null, message);
        }
    }
}
