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
        var application = new Application();
        var window = new MainWindow
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = 0,
            ShowInTaskbar = false, ShowActivated = false, Width = 1330, Height = 950
        };
        window.Loaded += async (_, _) =>
        {
            try
            {
                await Exercise(window);
                application.Shutdown(0);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                application.Shutdown(1);
            }
        };
        return application.Run(window);
    }

    private static async Task Exercise(MainWindow window)
    {
        var view = (WebView2)window.FindName("WebView");
        var output = Directory.CreateDirectory("docs/images");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        async Task WaitFor(string condition)
        {
            while (view.CoreWebView2 == null || await view.ExecuteScriptAsync(condition) != "true")
            {
                if (timeout.IsCancellationRequested)
                {
                    if (view.CoreWebView2 != null) Console.WriteLine(await view.ExecuteScriptAsync("document.body.innerText.slice(0,500)"));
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

            await Fill("form .field", sample);
            await Click("form button[type=submit]");
            await WaitFor("!!document.querySelector('.summary-strip') && !document.body.innerText.includes('Checking…')");
            await Capture("overview");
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
            await WaitFor("document.querySelectorAll('.candidate').length === 5");
            await Click(".plan button");
            await WaitFor("document.querySelectorAll('.candidate input:checked').length > 0");
            await Capture("cleanup");
            await Click(".review-bar .primary");
            await WaitFor("!!document.querySelector('[role=dialog]')");
            await Click("[aria-label='Close modal']");
            await WaitFor("!document.querySelector('[role=dialog]')");
            window.Width = 980;
            window.Height = 640;
            await Task.Delay(450);
            foreach (var i in new[] { 3, 2, 1, 4, 5, 6 })
            {
                await Click($"nav div:nth-child({i}) button");
                await Task.Delay(320);
                var fits = await view.ExecuteScriptAsync("document.querySelector('main').firstElementChild.scrollWidth <= document.querySelector('main').clientWidth + 1");
                if (fits != "true") throw new InvalidOperationException($"Page {i} overflows");
            }
            Console.WriteLine("Scan, chart, search, explorer, goal, confirmation and navigation passed.");
        }
        finally
        {
            staging.Delete(true);
        }
    }
}
