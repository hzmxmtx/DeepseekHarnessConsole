using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PCL;

internal static partial class Program
{
    static readonly string LongProfile = "workspace-" + new string('a', 54);

    static void ProfileTests(Desktop desktop, Target target)
    {
        var active = Path.Combine(target.Home, "desktop-next.json");
        const string manifest = """{"dsh":{"profile":{"bundles":["@deepseek-ai/dsh-base","@deepseek-ai/dsh-web-app","work-tool"]}}}""";
        void Add(string name, string json)
        {
            var dir = Directory.CreateDirectory(Path.Combine(target.Home, "profiles", name));
            File.WriteAllText(Path.Combine(dir.FullName, "package.json"), json);
        }
        Require(Profiles.List(target).SequenceEqual(["desktop"]), "initial profile");
        Add("work", manifest);
        Add("broken", "{");
        Add("cli", """{"dsh":{"profile":{"bundles":["@deepseek-ai/dsh-base"]}}}""");
        Add("node_modules", manifest);
        Require(Profiles.List(target).SequenceEqual(["desktop", "work"]) &&
            Profiles.List(target with { LocationError = true }).Length == 0, "desktop-compatible profiles");
        void Switch(Desktop host, string name = "work") => Profiles.Switch(host, target, "desktop", name);
        Reject<IOException>(() => Switch(desktop, "../work"));
        Reject<IOException>(() => Switch(desktop, "cli"));
        Reject<IOException>(() => Switch(desktop, "desktop"));
        Reject<IOException>(() => Switch(desktop with { Discover = () => target with { Home = target.Home + "-other" } }));
        var checks = 0;
        Reject<InvalidOperationException>(() => Switch(desktop with { Running = () => ++checks == 2 }));
        Require(Checks.Run(target, false).Profile == "desktop" && !Directory.EnumerateFiles(target.Home, "*.tmp").Any(),
            "refused mid-switch start");
        File.Delete(active);
        Switch(desktop);
        Require(Checks.ReadObject(active).GetProperty("version").GetInt32() == 1 &&
            Checks.Run(target, false).Profile == "work", "create selection");
        Reject<IOException>(() => Switch(desktop));
        const string selection = """{"active":"work","extra":{"keep":true},"version":1}""";
        File.WriteAllText(active, selection);
        Profiles.Switch(desktop, target, "work", "desktop");
        Require(Checks.ReadObject(active).GetProperty("extra").GetProperty("keep").GetBoolean() &&
            File.ReadAllText(Directory.GetFiles(target.Home, "desktop-next.json.*.dsh-console.bak").Single()) == selection,
            "selection metadata and backup");
        Add(LongProfile, manifest);
        Console.WriteLine("PASS profile selection, compatibility, concurrent start, stale state, backup and metadata");

        var root = Path.Combine(target.Home, "profiles");
        foreach (var invalid in new[] { "", "../bad", "con", "node_modules", LongProfile + "x", "broken", "WORK" })
            Reject<IOException>(() => Profiles.Create(desktop, target, invalid));
        Require(File.ReadAllText(Path.Combine(root, "broken", "package.json")) == "{", "preserve unlisted profile");
        Reject<IOException>(() => Profiles.Create(desktop with { Discover = () => target with { LocationError = true } }, target, "test"));
        checks = 0;
        Reject<InvalidOperationException>(() => Profiles.Create(desktop with { Running = () => ++checks == 2 }, target, "test"));
        Require(!Directory.Exists(Path.Combine(root, "test")) && !Directory.EnumerateDirectories(root, ".dsh-console-*").Any(),
            "cancelled profile creation removed staging");
        var fresh = target with { Home = Directory.CreateDirectory(Path.Combine(target.Home, "fresh")).FullName };
        var host = desktop with { Discover = () => fresh };
        Profiles.Create(host, fresh, "first");
        var created = Path.Combine(fresh.Home, "profiles", "first");
        var json = Checks.ReadObject(Path.Combine(created, "package.json"));
        Require(Profiles.List(fresh).SequenceEqual(["first"]) && !File.Exists(Path.Combine(fresh.Home, "desktop-next.json")) &&
            json.GetProperty("name").GetString() == "dsh-profile-first" && json.GetProperty("private").GetBoolean() &&
            !json.GetProperty("dependencies").EnumerateObject().Any() &&
            File.ReadAllText(Path.Combine(created, "cordis.patch.yml")).Trim() == "[]" &&
            File.ReadAllText(Path.Combine(created, "pnpm-workspace.yaml")).Contains("nodeLinker: hoisted"), "clean desktop template");
        Console.WriteLine("PASS profile creation, default files, conflict handling, concurrent start and cleanup");
    }

    static async Task ProfileUiTests(FormMain window)
    {
        void Pick(string name) => window.ProfilePicker.SelectedItem =
            window.ProfilePicker.Items.Cast<MyComboBoxItem>().Single(item => item.Tag as string == name);
        async Task SwitchToSelected(string expected)
        {
            Click(window.SwitchProfile);
            await window.Pending;
            await window.PluginPending;
            // ChangeProfile releases its guard in a dispatcher continuation after the refresh.
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            window.UpdateLayout();
            Require(window.Profile.Text.EndsWith(expected) && !window.SwitchProfile.IsEnabled,
                $"expected active profile {expected}, got {window.Profile.Text}");
        }
        Require(!window.SwitchProfile.IsEnabled, "same profile disabled");
        Pick(LongProfile);
        await Shot(window, "ProfileLong");
        Require(window.ProfilePicker.ToolTip as string == LongProfile && window.ProfilePicker.ActualWidth <= 197,
            "long profile name and tooltip");
        Pick("work");
        Require(window.Profile.Text.EndsWith("desktop") && window.SwitchProfile.IsEnabled, "selection is not applied yet");
        await Shot(window, "Profile");
        await SwitchToSelected("work");
        await Shot(window, "ProfileSwitched");
        Require(Elements<MyCheckBox>(window).Count() == 1 &&
            Elements<System.Windows.Controls.TextBlock>(window.PanMainRight).Any(b => b.Text == "work-tool"), "work plugin list");
        Pick("desktop");
        await SwitchToSelected("desktop");
        Require(Elements<MyCheckBox>(window).Count() == 3, "return to desktop");

        async Task Add(bool cancel)
        {
            // Let the previous profile change release its guard after the refresh completes.
            await window.PluginPending;
            await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ContextIdle);
            var check = window.Dispatcher.InvokeAsync(async () =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().SingleOrDefault(w => w.Title == "增加配置")
                    ?? throw new InvalidOperationException("Add profile dialog did not open");
                try
                {
                    var input = Elements<TextBox>(dialog).Single();
                    var submit = Elements<MyButton>(dialog).Single(b => b.Text == "创建");
                    foreach (var invalid in new[] { "", "DESKTOP", "nul", "x/y", "a b" })
                    {
                        input.Text = invalid;
                        Require(!submit.IsEnabled, "invalid or duplicate name");
                    }
                    input.Text = "studio";
                    Require(submit.IsEnabled, "valid profile name");
                    if (cancel) { Click(Elements<MyButton>(dialog).Single(b => b.Text == "取消")); return; }
                    await Shot(dialog, "AddProfile");
                    Click(submit);
                    for (var i = 0; i < 100 && dialog.IsVisible; ++i) await Task.Delay(30);
                    Require(!dialog.IsVisible, "creation completed");
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ContextIdle);
            Click(window.AddProfile);
            await check.Task.Unwrap();
            await window.Pending;
            await window.PluginPending;
            window.UpdateLayout();
        }
        await Add(true);
        Click(window.Refresh);
        await window.Pending;
        Require(!window.ProfilePicker.Items.Cast<MyComboBoxItem>().Any(i => i.Tag as string == "studio"), "cancel creation");
        await Add(false);
        await Shot(window, "ProfileCreated");
        Require(window.Profile.Text.EndsWith("desktop") && window.ProfilePicker.ToolTip as string == "studio" &&
            window.SwitchProfile.IsEnabled && Elements<MyCheckBox>(window).Count() == 3, "creation only preselects");
        await SwitchToSelected("studio");
        Require(!Elements<MyCheckBox>(window).Any(), "new profile has no plugins");
        Pick("desktop");
        await SwitchToSelected("desktop");
        Require(Elements<MyCheckBox>(window).Count() == 3, "desktop plugins after switching back from studio");
    }
}
