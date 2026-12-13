using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using PCL;

internal static partial class Program
{
    static IEnumerable<T> Elements<T>(DependencyObject parent)
    {
        if (parent is T element) yield return element;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in Elements<T>(VisualTreeHelper.GetChild(parent, i))) yield return child;
    }

    sealed class SampleCatalog : HttpMessageHandler
    {
        public int Loads;
        public TaskCompletionSource? Pause;
        public bool BadSource, Offline;
        public byte[] Preview = [];
        string DirectoryJson()
        {
            Loads++;
            if (Offline) throw new HttpRequestException();
            var plugins = JsonNode.Parse("""
                [
                  {"name":"项目记忆","category":"tools","description":{"zh":"为不同工作区保存独立的项目笔记和任务上下文。"},"url":"https://github.com/demo/project-memory","npm":"@demo/memory","version":"1.2.0","stars":385,"downloads":23544,"capabilities":["fs-read"]},
                  {"name":"会话笔记","category":"docs","description":{"zh":"按时间整理对话摘要，导出为 Markdown 文档。"},"url":"https://github.com/demo/session-notes","npm":"session-notes","version":"2.0.0","stars":612,"downloads":10920},
                  {"name":"Git 工作区","category":"tools","description":{"zh":"在侧边栏查看当前分支、最近提交和待处理的文件。"},"url":"https://github.com/examples/git-panel/tree/main/packages/ui","npm":"git-panel","version":"1.0.0","stars":123,"downloads":6345},
                  {"name":"文档预览","category":"docs","description":{"zh":"在工作区内预览本地文档。"},"url":"https://github.com/examples/viewer","npm":"--config=bad","version":"1.0.0","stars":92},
                  {"name":"unsafe","url":"https://invalid.example/unsafe"},
                  {"name":"远程面板","url":"https://github.com/examples/remote","npm":"remote","version":"1.0.0","capabilityRedLines":["flag"]}
                ]
                """)!.AsArray();
            const string raw = "https://raw.githubusercontent.com/demo/project-memory/main/";
            plugins[0]!["icon"] = raw + "icon.png";
            plugins[0]!["screenshots"] = new JsonArray(raw + "preview.png?v=abc", raw + "broken.png",
                raw + "offline.jpg", "file:///invalid.png", "https://invalid.example/image.png", raw + "../../other/file.png");
            plugins[1]!["screenshots"] = new JsonArray("https://raw.githubusercontent.com/demo/session-notes/main/preview.png");
            for (int i = 1; i <= 92; i++)
                plugins.Add(new JsonObject { ["name"] = $"sample-{i}", ["url"] = $"https://github.com/demo/sample-{i}" });
            return JsonSerializer.Serialize(new { name = "awesome-dsh-plugin", updated = "2026-12-11", count = plugins.Count,
                categories = new { tools = new { zh = "工具与能力" }, docs = new { zh = "文档与渲染" } }, plugins });
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "raw.githubusercontent.com")
            {
                var bytes = Path.GetFileName(request.RequestUri.AbsolutePath) switch
                {
                    "icon.png" => ApplicationIcon,
                    "preview.png" => Preview,
                    "broken.png" => new byte[] { 1, 2, 3 },
                    _ => throw new HttpRequestException()
                };
                return new HttpResponseMessage { Content = new ByteArrayContent(bytes) };
            }
            if (request.RequestUri.Host == "cdn.jsdelivr.net" && Pause != null) await Pause.Task.WaitAsync(token);
            var content = request.RequestUri!.Host switch
            {
                "cdn.jsdelivr.net" when request.RequestUri.PathAndQuery == "/npm/dsh-plugin-catalog/plugins.json" => DirectoryJson(),
                "registry.npmjs.org" => JsonSerializer.Serialize(new
                {
                    name = "@demo/memory", version = "1.2.0", dsh = new { bundle = new { } },
                    repository = new { url = BadSource ? "https://invalid.example" : "git+https://github.com/demo/project-memory.git" }
                }),
                _ => throw new Exception("Unexpected host")
            };
            return new HttpResponseMessage { Content = new StringContent(content) };
        }
        public byte[] ApplicationIcon = [];
    }

    static void PluginTests(Desktop desktop, Target target, SampleCatalog catalog)
    {
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            name = "shell", dependencies = new { runtime = "1" }, dsh = new { optionalBundles = new[] { "protected" } }
        });
        var header = JsonSerializer.SerializeToUtf8Bytes(new { files = new Dictionary<string, object>
        {
            ["package.json"] = new { offset = "0", size = manifest.Length },
            ["lib"] = new { files = new Dictionary<string, object> { ["plugin-cli.js"] = new { } } }
        } });
        using (var writer = new BinaryWriter(File.Create(target.Archive)))
        {
            int padded = (header.Length + 3) & ~3;
            writer.Write(4);
            writer.Write(padded + 8);
            writer.Write(padded + 4);
            writer.Write(header.Length);
            writer.Write(header);
            writer.Write(new byte[padded - header.Length]);
            writer.Write(manifest);
        }
        var dir = Path.Combine(target.Home, "profiles", "desktop");
        var path = Path.Combine(dir, "package.json");
        var active = Path.Combine(target.Home, "desktop-next.json");
        const string sample = """
            {"dsh":{"profile":{"bundles":["@deepseek-ai/dsh-base","@deepseek-ai/dsh-web-app","runtime","protected","git-panel","session-notes"]}},
             "dependencies":{"session-notes":"1.0.0","git-panel":"1.0.0","task-list":"0.5.0"},"other":17}
            """;
        File.WriteAllText(path, sample);
        Plugins Read() => new(target, "desktop");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var bundled = desktop.Market.Local().GetAwaiter().GetResult();
        Require(bundled.Bundled && bundled.Items.Count > 10000 && desktop.Market.NeedsRefresh && catalog.Loads == 0, "cold start");
        Console.WriteLine($"PASS offline snapshot {bundled.Items.Count} entries in {timer.ElapsedMilliseconds} ms");
        var page = desktop.Market.Refresh().GetAwaiter().GetResult();
        var listing = page.Items[0];
        Require(listing.Icon != null && listing.Screenshots.Length == 3, "only accept matching repository images");
        foreach (var broken in listing.Screenshots.Skip(1))
            Require(desktop.Market.Images.Load(broken, MarketImage.Preview, default).GetAwaiter().GetResult() == null, "image fallback");
        Require(page.Items.Count == 97 && page.Items[3].Package == "" && page.Items[2].Repository == "examples/git-panel" &&
            listing.Matches("DEMO") && listing.Matches("工作区") && listing.Capabilities == "fs-read", "market metadata");
        Require(!Read().Can(PluginAction.Install, "remote", page.Items[4]), "flagged plugin");
        Reject<InvalidDataException>(() => desktop.Market.Verify(page.Items[4]).GetAwaiter().GetResult());
        desktop.Market.Toggle(listing);
        var reopened = new PluginMarket(new(catalog), Path.Combine(target.Home, "test-market"));
        Require(reopened.Local().GetAwaiter().GetResult().Cached && !reopened.NeedsRefresh && reopened.Favorite(listing) && catalog.Loads == 1, "persistent favorites");
        desktop.Market.Toggle(listing);
        var marketDir = Path.Combine(target.Home, "test-market");
        var legacy = Directory.CreateDirectory(Path.Combine(target.Home, "PCL-DSH", "Market")).FullName;
        File.Copy(Path.Combine(marketDir, "catalog.json"), Path.Combine(legacy, "catalog.json"));
        File.WriteAllText(Path.Combine(legacy, "favorites.json"), JsonSerializer.Serialize(new[] { listing.Key }));
        var upgraded = PluginMarket.ForUser(new(catalog), target.Home);
        Require(upgraded.Local().Result.Cached && upgraded.Favorite(listing), "legacy cache and favorites");
        upgraded.Toggle(listing);
        var current = PluginMarket.ForUser(new(catalog), target.Home);
        Require(current.Local().Result.Cached && !current.Favorite(listing)
            && File.Exists(Path.Combine(target.Home, "DSH-Console", "Market", "favorites.json")), "new favorites take precedence");
        File.SetLastWriteTimeUtc(Path.Combine(marketDir, "catalog.json"), DateTime.UtcNow.AddHours(-7));
        var stale = new PluginMarket(new(catalog), marketDir);
        Require(stale.Local().GetAwaiter().GetResult().Cached && stale.NeedsRefresh && catalog.Loads == 1, "stale cache before network");
        catalog.Offline = true;
        Reject<HttpRequestException>(() => stale.Refresh().GetAwaiter().GetResult());
        Require(stale.Local().Result.Cached, "offline fallback");
        catalog.Offline = false;
        var first = Read();
        Require(first.Items.Count == 3 && !first.Can(PluginAction.Earlier, "git-panel") &&
            !first.Can(PluginAction.Disable, "protected") && !first.Can(PluginAction.Remove, "@deepseek-ai/dsh-web-app") &&
            first.Can(PluginAction.Update, "session-notes", page.Items[1]), "protected bundles");
        Reject<InvalidOperationException>(() => first.Apply(desktop with { Running = () => true }, PluginAction.Disable, "git-panel"));
        File.WriteAllText(active, """{"active":"changed"}""");
        Reject<IOException>(() => first.Apply(desktop, PluginAction.Disable, "git-panel"));
        File.WriteAllText(active, """{"active":"desktop"}""");
        first.Apply(desktop, PluginAction.Disable, "git-panel");
        Require(File.ReadAllText(Directory.GetFiles(dir, "*.dsh-console.bak").Single()) == sample &&
            !Read().Items.Single(i => i.Name == "git-panel").Enabled, "backup and disable");
        Reject<InvalidOperationException>(() => first.Apply(desktop, PluginAction.Disable, "git-panel"));
        Read().Apply(desktop, PluginAction.Enable, "git-panel");
        Read().Apply(desktop, PluginAction.Earlier, "git-panel");
        Require(Read().Items[0].Name == "git-panel" && Checks.ReadObject(path).GetProperty("other").GetInt32() == 17, "order and preserve");
        catalog.BadSource = true;
        Reject<InvalidDataException>(() => Read().Apply(desktop, PluginAction.Install, listing.Package, listing));
        catalog.BadSource = false;
        var calls = 0;
        var fake = desktop with { RunPlugin = info =>
        {
            var add = calls++ < 2;
            Require(info.FileName == target.Exe && !info.UseShellExecute && info.WorkingDirectory == dir &&
                info.Environment["DSH_HOME"] == target.Home && info.Environment["ELECTRON_RUN_AS_NODE"] == "1" &&
                info.ArgumentList[1] == Path.Combine(target.Archive, "lib", "plugin-cli.js") && info.ArgumentList[2] == "desktop" &&
                info.ArgumentList[3] == (add ? "add" : "remove") && info.ArgumentList[4] == (add ? "@demo/memory@1.2.0" : "@demo/memory")
                && info.ArgumentList.Contains("--ignore-scripts"), "plugin CLI");
            var node = JsonNode.Parse(File.ReadAllText(path))!;
            var deps = node["dependencies"]!.AsObject();
            var order = node["dsh"]!["profile"]!["bundles"]!.AsArray();
            if (add)
            {
                if (!deps.ContainsKey(listing.Package)) order.Add(listing.Package);
                deps[listing.Package] = listing.Version;
            }
            else { deps.Remove(listing.Package); order.RemoveAt(order.Count - 1); }
            File.WriteAllText(path, node.ToJsonString());
            return 0;
        }};
        Read().Apply(fake, PluginAction.Install, listing.Package, listing);
        File.WriteAllText(path, File.ReadAllText(path).Replace("1.2.0", "1.1.0"));
        Read().Apply(fake, PluginAction.Update, listing.Package, listing);
        Read().Apply(fake, PluginAction.Remove, listing.Package);
        Require(calls == 3 && Read().Items.Count == 3, "install update remove");
        Console.WriteLine("PASS isolated plugin catalog, protection, toggles, ordering, backup and package operations");
        var before = File.ReadAllBytes(path);
        var installed = Read();
        var file = Path.Combine(target.Home, "test.dshpack.json");
        new PluginPack(1, installed.Items.ToArray()).Save(file);
        Require(PluginPack.Read(file).Plugins.SequenceEqual(installed.Items) && !File.ReadAllText(file).Contains("runtime"),
            "pack round trip and protected exclusion");
        File.WriteAllText(file, """{"format":1,"plugins":[{"name":"../test","version":"","enabled":true}]}""");
        Reject<InvalidDataException>(() => PluginPack.Read(file));
        File.WriteAllText(file, """{"format":1,"plugins":[{"name":"test","version":"","enabled":true,"url":"invalid"}]}""");
        Reject<JsonException>(() => PluginPack.Read(file));
        var plan = installed.Preview(new(1, [
            new("session-notes", "1.1.0", true), new("git-panel", "1.0.0", true), new("@demo/memory", "1.2.0", false),
            new("runtime", "1.0.0", true), new("remote", "1.0.0", true), new("missing", "1.0.0", true)
        ]), page);
        Require(plan.Count(p => p.Available) == 3 && plan[2].Install == listing, "preview filters");
        Reject<InvalidOperationException>(() => installed.Import(fake, plan, _ => { }));
        Reject<InvalidOperationException>(() => installed.Import(fake with { Running = () => true }, plan[..3], _ => { }));
        Require(calls == 3 && File.ReadAllBytes(path).SequenceEqual(before), "reject before changing");
        calls = 0;
        installed.Import(fake, plan[..3], name => Require(name == listing.Package, "missing plugin"));
        var imported = Read();
        Require(calls == 1 && imported.Items[0] == new Plugin("session-notes", "1.0.0", true) &&
            imported.Items[1].Name == "git-panel" && imported.Items.Count(i => !i.Enabled) == 2 &&
            Checks.ReadObject(path).GetProperty("other").GetInt32() == 17, "install and merge pack");
        var packageDir = Directory.CreateDirectory(Path.Combine(dir, "node_modules", "@demo", "memory")).FullName;
        var requests = new List<System.Diagnostics.ProcessStartInfo>();
        var explorer = fake with { Start = requests.Add };
        imported.Reveal(explorer, listing.Package);
        Require(requests.Single().Arguments == $"/select,\"{packageDir}\"" &&
            Path.GetFileName(requests.Single().FileName) == "explorer.exe", "scoped plugin folder");
        Reject<IOException>(() => imported.Reveal(explorer, "../test"));
        Reject<DirectoryNotFoundException>(() => imported.Reveal(explorer, "git-panel"));
        Require(requests.Count == 1, "missing folders do not launch");
        Directory.CreateDirectory(Path.Combine(dir, "node_modules", "git-panel"));
        File.WriteAllText(path, sample.Replace("\"protected\",\"git-panel\"", "\"git-panel\",\"protected\""));
        var limited = Read();
        Require(limited.PackOrder([limited.Items[1], limited.Items[0]]).SequenceEqual(
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app", "runtime", "git-panel", "protected", "session-notes"]), "protected ordering boundary");
        File.WriteAllBytes(path, before);
        Console.WriteLine("PASS pack export, preview, install, merge, read-only protection and folder selection");
    }
}
