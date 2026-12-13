using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PCL;

public partial class FormMain
{
    const string PackFilter = "插件整合包 (*.dshpack.json)|*.dshpack.json";

    void OpenPack(Plugins plugins, Report r)
    {
        if (busy || changingPlugin) return;
        changingPlugin = true;
        PackEntry[]? selection;
        try { selection = ChoosePack(plugins, r.Running); }
        finally { changingPlugin = false; }
        if (selection != null) Pending = ImportPack(plugins, selection);
    }

    internal PackEntry[]? ChoosePack(Plugins plugins, bool running, PackEntry[]? preview = null)
    {
        PackEntry[]? result = null;
        var popup = new Window
        {
            Title = "插件整合包", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 530, Height = Math.Min(450, SystemParameters.WorkArea.Height),
            MinWidth = 450, MinHeight = 310, ShowInTaskbar = false, Background = Brushes.White
        };
        popup.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) popup.Close(); };
        var root = new DockPanel { Margin = new Thickness(20) };
        popup.Content = root;
        var title = Label("", null, 17);
        title.FontWeight = FontWeights.SemiBold;
        var status = Label("", Muted);
        var all = new MyCheckBox { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Width = 78 };
        all.LabText.Text = "全选";
        var rows = new StackPanel();
        var list = new MyScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 10, 0, 10) };
        var checks = new List<(MyCheckBox Box, PackEntry Entry)>();
        var submit = Button("", Submit);
        submit.ColorType = MyButton.ColorState.Highlight;
        MyButton switchMode = null!;
        switchMode = Button("", Switch);
        var footer = new DockPanel { Children = { submit, switchMode, all } };
        DockPanel.SetDock(submit, Dock.Right);
        DockPanel.SetDock(switchMode, Dock.Right);
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(status, Dock.Top);
        root.Children.Add(footer);
        root.Children.Add(title);
        root.Children.Add(status);
        root.Children.Add(list);
        all.Change += (_, user) =>
        {
            if (!user) return;
            var select = all.Checked;
            foreach (var (box, _) in checks.Where(c => c.Box.IsEnabled)) box.Checked = select;
            Count();
        };
        Draw();
        popup.ShowDialog();
        return result;

        void Count()
        {
            var count = checks.Count(i => i.Box.Checked);
            all.IsEnabled = checks.Any(c => c.Box.IsEnabled);
            all.Checked = all.IsEnabled && checks.All(c => !c.Box.IsEnabled || c.Box.Checked);
            title.Text = $"{(preview == null ? "导出" : "导入")}插件   {count} / {checks.Count}";
            title.ToolTip = title.Text;
            submit.IsEnabled = count is > 0 and <= 500 && (preview == null || !running);
        }

        void Draw()
        {
            checks.Clear();
            rows.Children.Clear();
            var exporting = preview == null;
            switchMode.Text = exporting ? "打开整合包" : "返回导出";
            submit.Text = exporting ? "导出所选" : "导入所选";
            status.Text = exporting ? "仅包含插件名、清单版本、启用状态与加载顺序。" :
                running ? "只读模式 · 请先完全退出 DSH。" : "保留本地版本，不卸载其他插件。仅导入可信来源的插件。";
            status.ToolTip = status.Text;
            foreach (var entry in preview ?? plugins.Items.Select(p => new PackEntry(p, null, "", true)).ToArray())
            {
                var item = entry.Plugin;
                var box = new MyCheckBox { IsEnabled = entry.Available, Checked = entry.Available,
                    Width = 28, VerticalAlignment = VerticalAlignment.Center };
                box.Change += (_, user) => { if (user) Count(); };
                checks.Add((box, entry));
                var name = HasChannel(item.Name) ? "受保护组件" : item.Name;
                var version = item.Version == "" ? "自定义版本" : item.Version;
                var detail = exporting ? version : $"{version}   ·   {entry.Detail}";
                var state = Label(item.Enabled ? "启用" : "停用", item.Enabled && entry.Available ? Good : Muted);
                state.Margin = new Thickness(10, 0, 4, 0);
                DockPanel.SetDock(state, Dock.Right);
                rows.Children.Add(new DockPanel { MinHeight = 56, Children =
                {
                    box, state, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children =
                    {
                        Label(name, null, 14), Label(detail, entry.Available ? Muted : Alert, 12)
                    }}
                }});
            }
            if (checks.Count == 0) rows.Children.Add(Label("暂无已安装的第三方插件", Muted));
            list.ScrollToTop();
            Count();
        }

        async void Switch()
        {
            if (preview != null) { preview = null; Draw(); return; }
            var dialog = new OpenFileDialog { Title = "打开插件整合包", Filter = PackFilter };
            if (dialog.ShowDialog(popup) != true) return;
            root.IsEnabled = false;
            try
            {
                var pack = PluginPack.Read(dialog.FileName);
                var catalog = await desktop.Market.Local();
                if (!popup.IsVisible) return;
                preview = plugins.Preview(pack, catalog);
                Draw();
            }
            catch
            {
                if (popup.IsVisible) MessageBox.Show(popup, "无法读取整合包，请检查文件格式和版本。", popup.Title);
            }
            finally { root.IsEnabled = true; }
        }

        void Submit()
        {
            var selected = checks.Where(c => c.Box.Checked && c.Box.IsEnabled).Select(c => c.Entry).ToArray();
            if (preview == null)
            {
                var save = new SaveFileDialog { Title = "导出插件整合包", Filter = PackFilter,
                    FileName = "我的插件.dshpack.json", DefaultExt = ".dshpack.json" };
                if (save.ShowDialog(popup) != true) return;
                try
                {
                    new PluginPack(1, selected.Select(e => e.Plugin).ToArray()).Save(save.FileName);
                    popup.Close();
                    Notice($"已导出 {selected.Length} 个插件的清单。");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                { MessageBox.Show(popup, "导出失败，请检查保存位置和 .dshpack.json 后缀。", popup.Title); }
                return;
            }
            if (running) return;
            var message = $"将应用 {selected.Length} 个插件的启用状态和顺序，其中需联网安装 {selected.Count(e => e.Install != null)} 个。"
                + "\n修改前会备份清单。安装失败时将停止，已安装的插件会保留。\n\n确定继续？";
            if (MessageBox.Show(popup, message, "导入整合包", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
            result = selected;
            popup.Close();
        }
    }

    async Task ImportPack(Plugins plugins, PackEntry[] selected)
    {
        busy = changingPlugin = true;
        PanMain.IsEnabled = false;
        Updated.Text = "正在导入整合包...";
        string? installing = null;
        string message;
        int total = selected.Count(e => e.Install != null), completed = 0;
        try
        {
            await Task.Run(() => plugins.Import(desktop, selected, name =>
            {
                installing = name;
                Dispatcher.Invoke(() => Updated.Text = $"正在安装插件   {++completed} / {total}");
            }));
            message = $"已导入 {selected.Length} 个插件，下次启动生效。";
        }
        catch
        {
            message = installing == null ? "导入未完成，请检查活动配置和运行状态。" :
                $"导入中止，请核对 {installing} 及已安装列表。";
        }
        finally { changingPlugin = false; }
        await RefreshAsync(null, message);
    }
}
