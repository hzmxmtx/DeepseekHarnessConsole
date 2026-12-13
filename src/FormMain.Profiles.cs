using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PCL;

public partial class FormMain
{
    string? NewProfileDialog(Report r)
    {
        var dialog = new Window
        {
            Title = "增加配置", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 420, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Background = Brushes.White
        };
        var input = new TextBox
        {
            Height = 34, Padding = new Thickness(8, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center,
            BorderBrush = (Brush)FindResource("ColorBrush6"), Margin = new Thickness(0, 6, 0, 4)
        };
        System.Windows.Automation.AutomationProperties.SetName(input, "配置名称");
        const string rules = "1 至 64 位英文字母、数字、下划线或连字符，以字母或数字开头。";
        var status = Label(rules, Muted);
        status.MinHeight = 40;
        status.ToolTip = null;
        var cancel = Button("取消", dialog.Close);
        var submit = new MyButton { Text = "创建", Width = 106, Height = 32, Margin = new Thickness(12, 0, 0, 0),
            ColorType = MyButton.ColorState.Highlight, IsEnabled = false };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0), Children = { cancel, submit }
        };
        var panel = new StackPanel
        {
            Margin = new Thickness(22, 16, 22, 20), Children = { Label("配置名称", null, 15), input, status, actions }
        };
        dialog.Content = panel;
        submit.Click += (_, _) => Create();
        dialog.Loaded += (_, _) => input.Focus();
        dialog.Closing += (_, e) => e.Cancel = !panel.IsEnabled;
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) dialog.Close();
            if (e.Key == Key.Enter && input.IsKeyboardFocused) { e.Handled = true; Create(); }
        };
        input.TextChanged += (_, _) =>
        {
            var name = input.Text;
            var duplicate = ProfilePicker.Items.Cast<MyComboBoxItem>()
                .Any(item => string.Equals(item.Tag as string, name, StringComparison.OrdinalIgnoreCase));
            var valid = Checks.ValidProfile(name) && !duplicate;
            submit.IsEnabled = valid;
            status.Foreground = valid || name.Length == 0 ? Muted : Alert;
            status.Text = duplicate ? "此名称已被占用，请换一个名称。" :
                valid ? "默认桌面配置，不含第三方插件。" : name.Length == 0 ? rules :
                Checks.ReservedProfile(name) ? "此名称为系统保留名称。" : rules;
        };
        return dialog.ShowDialog() == true ? input.Text : null;

        async void Create()
        {
            if (!submit.IsEnabled) return;
            var name = input.Text;
            panel.IsEnabled = false;
            status.Text = "正在创建配置...";
            try
            {
                await Task.Run(() => Profiles.Create(desktop, r.Target, name));
                panel.IsEnabled = true;
                dialog.DialogResult = true;
            }
            catch (Exception ex)
            {
                panel.IsEnabled = true;
                status.Foreground = Alert;
                status.Text = ex is IOException or InvalidOperationException && !HasChannel(ex.Message)
                    ? ex.Message : "无法创建配置，请检查数据目录和写入权限。";
                input.Focus();
                input.SelectAll();
            }
        }
    }
}
