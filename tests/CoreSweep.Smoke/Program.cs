using System.IO;
using System.Text.Json;
using System.Windows;
using CoreSweep.App;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class Program
{
    [STAThread]
    static int Main()
    {
        // Keep the test separate from a running (possibly elevated) installation and its preferences.
        var profile = Directory.CreateTempSubdirectory("CoreSweep-WebTest-");
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", profile.FullName);
        var application = new Application();
        var window = new MainWindow(scheduleUpdates: false, testProfile: profile.FullName)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = 0,
            ShowInTaskbar = false, ShowActivated = false, Width = 1330, Height = 950
        };
        window.Loaded += async (_, _) =>
        {
            try
            {
                await Exercise(window);
                // Follow the same graceful shutdown route as the packaged installer.
                using var request = EventWaitHandle.OpenExisting($@"Local\CoreSweep.DesktopStop.{Environment.ProcessId}");
                var closed = new TaskCompletionSource();
                window.Closed += (_, _) =>
                {
                    Console.WriteLine("Setup shutdown request closed the live WebView2 desktop.");
                    closed.SetResult();
                };
                request.Set();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                application.Shutdown(1);
            }
        };
        int exitCode = application.Run(window);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try { profile.Delete(true); break; }
            catch (IOException) { Thread.Sleep(150); }
            catch (UnauthorizedAccessException) { Thread.Sleep(150); }
        }
        return exitCode;
    }

    private static async Task Exercise(MainWindow window)
    {
        var view = (WebView2)window.FindName("WebView");
        var output = Directory.CreateDirectory("docs/images");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(110));
        async Task WaitFor(string condition)
        {
            while (view.CoreWebView2 == null || await view.ExecuteScriptAsync(condition) != "true")
            {
                if (timeout.IsCancellationRequested)
                {
                    if (view.CoreWebView2 != null && await view.ExecuteScriptAsync("!!document.querySelector('.apps-page')") != "true") Console.WriteLine(await view.ExecuteScriptAsync("document.body.innerText.slice(0,500)"));
                    throw new TimeoutException(condition);
                }
                await Task.Delay(100);
            }
        }
        async Task Capture(string name)
        {
            await Task.Delay(1100);
            using var file = File.Create(Path.Combine(output.FullName, name + ".png"));
            await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
            Console.WriteLine("Captured " + name);
        }
        Task Click(string selector) => view.ExecuteScriptAsync($"document.querySelector({JsonSerializer.Serialize(selector)}).click()");
        Task Fill(string selector, string value) => view.ExecuteScriptAsync($$"""
            (() => { const input = document.querySelector({{JsonSerializer.Serialize(selector)}});
              Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(input, {{JsonSerializer.Serialize(value)}});
              input.dispatchEvent(new Event('input', {bubbles:true})); })()
            """);

        await WaitFor("!!document.querySelector('form .field')");
        await Click("[data-view=cleaner]");
        await WaitFor("!!document.querySelector('.quick-scan')");
        await Click(".cache-shortcut");
        await WaitFor("!!document.querySelector('.cache-page[aria-busy=false] .friendly-hero')");
        await Click("[data-view=drives]");
        await view.ExecuteScriptAsync("""
            window.sendSettingsFixture = window.chrome.webview.postMessage;
            window.chrome.webview.postMessage = request => {
              if (request.method === 'getStartupOptions') window.startupFixture = request.id;
              else window.sendSettingsFixture.call(window.chrome.webview, request);
            };
            """);
        await Click("[data-view=settings]");
        await WaitFor("!!window.startupFixture && !!document.querySelector('.settings-page [role=switch]')");
        var startupFixture = JsonSerializer.Deserialize<string>(await view.ExecuteScriptAsync("window.startupFixture"));
        view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new {
            type = "response", ok = true, id = startupFixture,
            data = new { startWithWindows = true, keepInTray = true, trayAvailable = true }
        }));
        await WaitFor("document.querySelector('.setting-choice input')?.checked && document.body.innerText.includes('Check now')");
        await Capture("settings");
        await view.ExecuteScriptAsync("window.chrome.webview.postMessage = window.sendSettingsFixture");
        await Click("[data-view=drives]");
        var staging = Directory.CreateTempSubdirectory("CoreSweep-Sample-");
        try
        {
            string sample = Path.Combine(staging.FullName, "Studio");
            void Add(string path, int megabytes, int age)
            {
                string full = Path.Combine(sample, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                using (var file = File.Create(full)) file.SetLength(megabytes * 1048576L + 1089);
                File.SetLastWriteTimeUtc(full, DateTime.UtcNow.AddDays(-age));
            }
            Add("Footage/River walk.mov", 368, 8);
            Add("Footage/River walk (1).mov", 368, 9);
            Add("Footage/Shoreline.mp4", 287, 24);
            Add("Archives/Source material.zip", 426, 280);
            Add("Archives/Winter collection.7z", 180, 460);
            Add("Transfers/Textures.crdownload", 64, 47);
            Add("Transfers/Tools.msi", 192, 44);
            Add("Design/Style guide.pdf", 66, 3);
            Add("Design/Portrait.psd", 139, 2);
            Add("Projects/Gallery/package.json", 0, 20);
            Add("Projects/Gallery/node_modules/library.js", 541, 58);
            Add("Projects/Gallery/dist/bundle.js", 112, 52);
            Add("Projects/Editor/Editor.csproj", 0, 6);
            Add("Projects/Editor/bin/Editor.exe", 193, 4);
            Add("Projects/Editor/obj/cache.dat", 91, 4);
            Add("Projects/Tools/Cargo.toml", 0, 12);
            Add("Projects/Tools/target/debug.pdb", 244, 103);
            for (int i = 0; i < 210; i++) Add($"Design/Notes/Shot-{i}.txt", 0, i + 1);

            await WaitFor("document.querySelector('.save-scans').checked");
            await Fill("form .field", sample);
            await Click("form button[type=submit]");
            await WaitFor("!!document.querySelector('.summary-strip') && !document.body.innerText.includes('Checking…')");
            await WaitFor("!!document.querySelector('.map-key button')");
            await Capture("overview");
            await Click(".map-toggle");
            await WaitFor("!!document.querySelector('.tile')");
            await Capture("treemap");
            await Click(".map-key button");
            await WaitFor("!!document.querySelector('.space-map .icon-btn:enabled')");
            await Click(".space-map .icon-btn");
            await Click(".signal .text-link");
            await WaitFor("document.body.innerText.includes('byte for byte')");
            await Click(".legend button");
            await WaitFor("!!document.querySelector('.cs-row-hover')");
            await Fill("input[type=search]", "Shoreline");
            await WaitFor("document.querySelectorAll('.cs-row-hover').length === 1 && document.body.innerText.includes('Shoreline.mp4')");
            await Fill("input[type=search]", "");
            await Click(".segments button");
            await WaitFor("document.querySelectorAll('.cs-row-hover').length === 5");
            await Capture("explorer");
            await Click("nav div:nth-child(3) button");
            await WaitFor("!!document.querySelector('.choice-group')");
            await Click(".choice-group > input");
            await WaitFor("!!document.querySelector('.simple-review:enabled')");
            await Capture("cleanup");
            await Click(".simple-review");
            await WaitFor("!!document.querySelector('[role=dialog]')");
            await Click("[aria-label='Close modal']");
            await WaitFor("!document.querySelector('[role=dialog]')");
            await Click(".advanced");
            await WaitFor("document.querySelectorAll('.candidate').length === 5");
            await Click(".plan button");
            await WaitFor("!!document.querySelector('.simulation')");
            await WaitFor("document.querySelectorAll('.candidate input:checked').length > 0");
            await Click(".review-bar .primary");
            await WaitFor("!!document.querySelector('[role=dialog]')");
            await Click("[aria-label='Close modal']");
            await WaitFor("!document.querySelector('[role=dialog]')");
            await Click("nav div:nth-child(1) button");
            await WaitFor("!!document.querySelector('.refresh-scan:enabled')");
            Add("Footage/Final cut.mov", 740, 2);
            await Click(".refresh-scan");
            await WaitFor("document.body.innerText.includes('Incremental refresh') && !!document.querySelector('.refresh-scan:enabled')");
            await Click(".open-snapshots");
            await WaitFor("!!document.querySelector('.history-chart') && document.body.innerText.includes('Footage')");
            // The fixture lives in a random profile path. Use a stable demonstration label in public screenshots.
            await view.ExecuteScriptAsync("""
                document.querySelector('.history-location option').textContent = 'D:\\Projects\\Studio · Parallel folders';
                const subtitle = document.querySelector('.index-search p');
                subtitle.textContent = 'D:\\Projects\\Studio · ' + subtitle.textContent.split(' · ').slice(1).join(' · ');
                """);
            await Capture("snapshots");
            await Fill(".index-search input", "Final cut");
            await Click(".index-search button");
            await WaitFor("document.querySelectorAll('.saved-match').length === 1");
            await view.ExecuteScriptAsync("""
                {
                  const send = window.chrome.webview.postMessage;
                  window.chrome.webview.postMessage = request => {
                    if (request.method === 'executeRemediation') window.revealFixture = request;
                    else send.call(window.chrome.webview, request);
                  };
                }
                """);
            await Click(".saved-match button");
            await WaitFor("window.revealFixture?.payload.actionKind === 'OpenContainingFolder' && window.revealFixture.payload.target.endsWith('Final cut.mov')");
            var revealId = JsonSerializer.Deserialize<string>(await view.ExecuteScriptAsync("window.revealFixture.id"));
            view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new {
                type = "response", ok = true, data = new { ok = false, message = "The containing folder is unavailable." }, id = revealId
            }));
            await WaitFor("document.querySelector('.folder-message[role=alert]')?.textContent.includes('unavailable')");
            await Click(".snapshots .index-bar .text-link");
            await Click(".snapshots .action.danger");
            await WaitFor("document.body.innerText.includes('Start a storage history')");
            Console.WriteLine("Incremental refresh, snapshot history, offline search and clearing passed.");
            await Click("[data-view=drives]");
            await WaitFor("!!document.querySelector('.refresh-scan:enabled')");
            await Click(".page-head .primary");
            await WaitFor("!!document.querySelector('form .field')");
            await Fill("form .field", sample);
            await Click("form button[type=submit]");
            await WaitFor("!!document.querySelector('.summary-strip') && !!document.querySelector('.refresh-scan:enabled') && !document.querySelector('.scan-panel')");
            Console.WriteLine("A second scan exits the scan screen and restores Overview.");
            window.Width = 980;
            window.Height = 640;
            await Task.Delay(450);
            foreach (var i in new[] { 3, 2, 1, 4, 5, 6, 7, 8, 9, 10, 11, 12 })
            {
                await Click($"nav div:nth-child({i}) button");
                await Task.Delay(320);
                if (i == 10)
                {
                    await WaitFor("!!document.querySelector('.find-copies')");
                    await Click(".find-copies");
                    await WaitFor("!!document.querySelector('.copy-result')");
                    await WaitFor("!!document.querySelector('.copy-grid')");
                    await Click(".copy-grid article:nth-child(2) .action:last-child");
                    await WaitFor("document.body.innerText.includes('Confirm move')");
                    await Click(".copy-grid article:nth-child(2) .action:last-child");
                    await WaitFor("!!document.querySelector('.page .actions .action svg') && document.body.innerText.includes('Restore')");
                    await Click(".page article .actions .action");
                    await WaitFor("document.body.innerText.includes('No files set aside')");
                    if (!File.Exists(Path.Combine(sample, "Footage", "River walk (1).mov")))
                        throw new IOException("Restore failed.");
                    Console.WriteLine("Duplicate verification, recovery and restore passed.");
                    string images = Directory.CreateDirectory(Path.Combine(sample, "Images")).FullName;
                    var pixels = new byte[1024*1024*3];
                    new Random(3).NextBytes(pixels);
                    for (int k = 0; k < 2; ++k)
                    {
                        pixels[0] = (byte)k;
                        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(1024,1024,96,96,
                            System.Windows.Media.PixelFormats.Bgr24,null,pixels,1024*3);
                        var encoder = new System.Windows.Media.Imaging.BmpBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                        using var image = File.Create(Path.Combine(images, $"Shot-{k}.bmp"));
                        encoder.Save(image);
                    }
                    await Click("nav div:first-child button");
                    await WaitFor("!!document.querySelector('form .field')");
                    await Fill("form .field", images);
                    await Click("form button[type=submit]");
                    await WaitFor("!!document.querySelector('.summary-strip')");
                    await Click("[data-view=copies]");
                    await WaitFor("!!document.querySelector('.find-copies')");
                    await Click(".page .panel .actions button:nth-child(3)");
                    await Click(".find-copies");
                    await WaitFor("document.querySelectorAll('.preview img').length === 2 && !document.body.innerText.includes('Move to recovery')");
                    Console.WriteLine("Visual comparison and thumbnail previews passed.");
                }
                if (i == 6)
                {
                    await WaitFor("document.querySelectorAll('.protection-options [role=switch]').length === 4 && !!document.querySelector('.protected-folders .primary')");
                    await Click(".rail .prefs");
                    await WaitFor("document.querySelector('.settings-page')?.textContent.includes('Use larger text')");
                    await Click(".settings-grid section:nth-child(3) label.setting-choice input");
                    await WaitFor("document.documentElement.dataset.largeText === 'true'");
                    await Click(".settings-grid section:nth-child(3) label.setting-choice input");
                    await Click("[data-view=exclusions]");
                }
                if (i == 12) await WaitFor("!!document.querySelector('.save-monitor')");
                if (i == 4)
                {
                    await WaitFor("!!document.querySelector('.cache-page[aria-busy=false] .friendly-hero')");
                    await Task.Delay(1000);
                    Console.WriteLine("Local cache logos and apps shown: " +
                        await view.ExecuteScriptAsync("['.cache-item .product-logo','.cache-item'].map(s=>document.querySelectorAll(s).length)"));
                }
                if (i == 5)
                {
                    await WaitFor("!!document.querySelector('.apps-page[aria-busy=false]')");
                    await WaitFor("!document.querySelector('.apps-page [role=alert]')");
                    await Task.Delay(1200);
                    Console.WriteLine("Local app logos rendered on first page: " +
                        await view.ExecuteScriptAsync("document.querySelectorAll('.app-item .product-logo').length"));
                    Console.WriteLine("App logo pixel sizes on first page: " +
                        await view.ExecuteScriptAsync("[...new Set(Array.from(document.querySelectorAll('.app-item .product-logo'), img => img.naturalWidth))]"));
                    var counts = await view.ExecuteScriptAsync("Array.from(document.querySelectorAll('.app-filters b'), b => Number(b.textContent))");
                    Console.WriteLine("Desktop inventory totals (all, suggested, recent, unknown, other) " + counts);
                }
                var fits = await view.ExecuteScriptAsync("document.querySelector('main').firstElementChild.scrollWidth <= document.querySelector('main').clientWidth + 1");
                if (fits != "true") throw new InvalidOperationException($"Page {i} overflows");
            }
            // Test the destructive flow only with synthetic IPC replies. No uninstall reaches the host.
            window.Width = 1330;
            window.Height = 950;
            await view.ExecuteScriptAsync("""
                const native = window.chrome.webview.postMessage.bind(window.chrome.webview);
                window.chrome.webview.postMessage = request => {
                    if (['getStatus', 'getAuditLog', 'getMonitor', 'appLogos'].includes(request.method)) native(request);
                    else window.pendingSample = request;
                }
                """);
            async Task Respond(string method, object data)
            {
                await WaitFor($"window.pendingSample?.method === '{method}'");
                var id = JsonSerializer.Deserialize<string>(await view.ExecuteScriptAsync("window.pendingSample.id"));
                await view.ExecuteScriptAsync("window.pendingSample = null");
                view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "response", ok = true, data, id }));
            }
            // Match only the fixed demo labels to locally registered icons. Sizes and usage are synthetic.
            var catalog = new CoreSweep.Core.Apps.AppManager(new CoreSweep.Core.Cleaning.CleanupEngine()).Inventory().Apps;
            string ExampleId(string name) => catalog.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                a.Name.StartsWith(name + " (", StringComparison.OrdinalIgnoreCase))?.Id ?? name;
            object Sample(string name, string publisher, int mb, int? days, bool shared = false) =>
                new { id = ExampleId(name), name, publisher, version = "2.5", scope = "You", shared, running = false,
                    uninstaller = $@"C:\Programs\{name}\uninstall.exe", bytes = mb * 1048576L,
                    lastLaunch = days.HasValue ? DateTimeOffset.Now.AddDays(-days.Value).ToUnixTimeMilliseconds() : (long?)null };
            var first = Sample("Studio Mix", "North Coast", 2136, 176);
            var others = new[] {
                Sample("Pixel Press", "Printworks", 821, 116), Sample("Google Chrome", "Google LLC", 102, 4),
                Sample("Microsoft Edge", "Microsoft Corporation", 68, null), Sample("Render Runtime", "North Coast", 94, 300, true),
                Sample("Paper View", "Printworks", 54, 35), Sample("Microsoft Visual Studio Code", "Microsoft Corporation", 241, 1)
            };
            object Cache(string name, string category, int mb, string? blocked = null) =>
                new { name, category, blocked, folders = new[] { new { id = ExampleId(name), path = @"C:\Demo\" + name + @"\Cache",
                    bytes = mb * 1048576L, files = mb * 5, source = "Cache" } } };
            await Click("[data-view=exclusions]");
            await WaitFor("!!document.querySelector('.protection-summary')");
            await view.ExecuteScriptAsync("document.querySelectorAll('.kept-file').forEach(item => item.replaceChildren(document.createTextNode('D:\\\\Projects\\\\Family photos')))");
            await Capture("protection");
            await Click("[data-view=cache]");
            await Respond("scanAppCaches", new { skipped = 0, apps = new[] {
                Cache("Microsoft Visual Studio Code","Development",828), Cache("Discord","Messaging",421),
                Cache("Microsoft Edge","Browser",305,"Close this app and refresh."), Cache("Google Chrome","Browser",125) } });
            await WaitFor("document.querySelectorAll('.cache-item').length === 4 && !!document.querySelector('.cache-row input:disabled')");
            await Click(".cache-tools button");
            await WaitFor("document.querySelectorAll('.cache-row input:checked').length === 3");
            await Capture("cache");
            await Click(".cache-review");
            await WaitFor("!!document.querySelector('.cache-dialog[open] .primary')");
            await Click(".cache-dialog .primary");
            await WaitFor("window.pendingSample?.method === 'cleanAppCaches' && window.pendingSample.payload.ids.length === 3 && !window.pendingSample.payload.permanent");
            await Respond("cleanAppCaches",new { succeededItemCount = 3, permanentDelete = false, outcomes = Array.Empty<object>() });
            await Respond("scanAppCaches",new { skipped = 0, apps = Array.Empty<object>() });
            await WaitFor("!!document.querySelector('.cache-receipt') && !document.querySelector('.cache-dialog[open]')");
            await Click("[data-view=apps]");
            await Respond("getApps", new { apps = others.Prepend(first), review = (object?)null });
            await WaitFor("document.querySelectorAll('.app-item').length === 7 && document.body.innerText.includes('2 suggested')");
            await Capture("apps");
            await Click(".app-filters button:nth-child(2)");
            await WaitFor("document.querySelectorAll('.app-item').length === 2");
            await Click(".app-uninstall");
            await WaitFor("!!document.querySelector('.app-confirm[open]')");
            await Click(".app-confirm button:first-child");
            await WaitFor("!document.querySelector('.app-confirm')");
            await Click(".app-uninstall");
            await WaitFor("!!document.querySelector('.app-confirm[open]')");
            await Click(".app-confirm .primary");
            await Respond("startUninstall", new { app = first, folders = (object?)null });
            await WaitFor("!!document.querySelector('.app-follow .primary:enabled')");
            await Click(".app-follow .primary");
            var folder = new { id = "fixture", path = @"C:\Test\Studio Mix", bytes = 42, files = 1, source = "Exact product name" };
            await Respond("scanLeftovers", new { apps = others, review = new { app = first, folders = new[] { folder } } });
            await WaitFor("!!document.querySelector('.app-follow .primary:disabled')");
            await Click(".app-folder input");
            await Click(".app-follow .primary");
            await WaitFor("document.querySelector('.app-confirm[open]')?.innerText.includes('Studio Mix')");
            await Click(".app-confirm .primary");
            await WaitFor("window.pendingSample?.payload.ids.join() === 'fixture'");
            await Respond("recycleLeftovers", new { succeededItemCount = 1, outcomes = Array.Empty<object>() });
            await Respond("scanLeftovers", new { apps = others, review = new { app = first, folders = Array.Empty<object>() } });
            await WaitFor("document.body.innerText.includes('Moved 1 of 1') && document.body.innerText.includes('No eligible')");
            Console.WriteLine("Scan, charts, explorer, navigation and simulated app removal and recycling passed.");
        }
        finally
        {
            staging.Delete(true);
        }
    }
}
