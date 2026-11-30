using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;
using Playnite.SDK;
using PlayGif.Common;

namespace PlayGif.Services
{
    public class DescriptionRendererService
    {
        private static readonly ILogger Logger = LogManager.GetLogger();

        private readonly PlayGifSettings _settings;
        private readonly Func<string> _cacheBasePathProvider;
        private WebView2 _webView;
        private CoreWebView2Environment _environment;
        private bool _isInitialized;
        private bool _isInitializing;
        private bool _shellReady;
        private string _pendingContent;
        private TaskCompletionSource<bool> _initTcs;

        public WebView2 WebViewControl => _webView;
        public bool IsInitialized => _isInitialized;

        // Shared with the description editor. Creating a second environment with
        // different GPU options leaves the shared compositor in a bad state when
        // one of them is torn down, which blanks everything WPF draws.
        public CoreWebView2Environment Environment => _environment;

        public DescriptionRendererService(PlayGifSettings settings, Func<string> cacheBasePathProvider)
        {
            _settings = settings;
            _cacheBasePathProvider = cacheBasePathProvider;
        }

        // Create the environment early (can be done before visual tree attachment)
        public async Task PrepareEnvironmentAsync()
        {
            try
            {
                var userDataFolder = Path.Combine(_cacheBasePathProvider(), "WebView2Data");
                Directory.CreateDirectory(userDataFolder);
                var options = new CoreWebView2EnvironmentOptions(
                    "--disable-threaded-scrolling " +
                    "--enable-gpu-rasterization " +
                    "--enable-accelerated-video-decode " +
                    "--ignore-gpu-blocklist");
                _environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
                Logger.Info("WebView2 environment created.");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to create WebView2 environment.");
            }
        }

        // HwndHost asks for the size its window was created at, which for WebView2
        // is nothing. Themes that size the description's container to its content
        // (Aniki ReMake: HorizontalAlignment="Left") then lay it out 0px wide and
        // it renders blank. Ask for the full width, as wrapping text would.
        private sealed class FullWidthWebView2 : WebView2
        {
            protected override Size MeasureOverride(Size constraint)
            {
                var size = base.MeasureOverride(constraint);
                if (!double.IsInfinity(constraint.Width)) size.Width = constraint.Width;
                return size;
            }
        }

        // Create the WebView2 control (call on UI thread)
        public WebView2 CreateWebViewControl()
        {
            if (_webView != null) return _webView;

            _webView = new FullWidthWebView2();
            _webView.DefaultBackgroundColor = System.Drawing.Color.Transparent;
            _webView.Visibility = Visibility.Collapsed;
            _webView.Focusable = false;

            return _webView;
        }

        // Initialize after the control is in the visual tree
        public async Task InitializeAsync()
        {
            if (_isInitialized) return;
            // A second caller (a selection while parked) waits for the first
            if (_isInitializing)
            {
                await _initTcs.Task;
                return;
            }
            if (_environment == null)
            {
                Logger.Error("Cannot initialize — environment not prepared.");
                return;
            }
            if (_webView == null)
            {
                Logger.Error("Cannot initialize — WebView2 control not created.");
                return;
            }

            _isInitializing = true;
            _initTcs = new TaskCompletionSource<bool>();

            try
            {
                Logger.Info("Starting WebView2 core initialization...");
                _webView.CoreWebView2InitializationCompleted += OnCoreWebView2Ready;
                await _webView.EnsureCoreWebView2Async(_environment);

                // Wait for OnCoreWebView2Ready to complete setup
                await _initTcs.Task;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to initialize WebView2.");
                _isInitialized = false;
                _isInitializing = false;
                _initTcs.TrySetResult(false);
            }
        }

        private void OnCoreWebView2Ready(object sender, CoreWebView2InitializationCompletedEventArgs e)
        {
            if (!e.IsSuccess)
            {
                Logger.Error(e.InitializationException, "WebView2 CoreWebView2 initialization failed.");
                _initTcs?.TrySetResult(false);
                return;
            }

            var core = _webView.CoreWebView2;

            // Lockdown
            var s = core.Settings;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsStatusBarEnabled = false;
            s.AreDefaultContextMenusEnabled = false;
            s.IsZoomControlEnabled = false;
            s.AreDevToolsEnabled = _settings.EnableDebugMode;
            s.IsWebMessageEnabled = true;

            // Map local cache folder to virtual host
            var cachePath = Path.Combine(_cacheBasePathProvider(), Constants.GamesCacheFolder);
            Directory.CreateDirectory(cachePath);
            core.SetVirtualHostNameToFolderMapping(
                Constants.VirtualHostName, cachePath, CoreWebView2HostResourceAccessKind.Allow);

            core.NavigationStarting += OnNavigationStarting;
            core.NewWindowRequested += OnNewWindowRequested;
            core.WebMessageReceived += OnWebMessageReceived;
            core.NavigationCompleted += OnShellNavigationCompleted;
            core.ProcessFailed += OnProcessFailed;

            // Load shell page
            var shellHtml = LoadEmbeddedShellHtml();
            Logger.Info($"Loading shell page ({shellHtml.Length} chars)...");
            core.NavigateToString(shellHtml);

            _isInitialized = true;
            _isInitializing = false;
            Logger.Info("WebView2 core initialized. Waiting for shell page navigation...");
        }

        private void OnShellNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            _webView.CoreWebView2.NavigationCompleted -= OnShellNavigationCompleted;

            if (e.IsSuccess)
            {
                _shellReady = true;
                Logger.Info("Shell page loaded. Ready to render content.");

                _initTcs?.TrySetResult(true);

                // Render queued content
                if (_pendingContent != null)
                {
                    var content = _pendingContent;
                    _pendingContent = null;
                    _ = SetDescriptionAsync(content);
                }
            }
            else
            {
                Logger.Error($"Shell page navigation failed: {e.WebErrorStatus}");
                _initTcs?.TrySetResult(false);
            }
        }

        // Raised when the page is gone for good: the browser process died (crash,
        // OOM, runtime update, killed) and the control is closed, or the page's
        // render process died and it shows an error page. Either way the control
        // has to be recreated (issue #9). GPU, utility and sandbox processes
        // restart on their own.
        public event Action RendererLost;

        private void OnProcessFailed(object sender, CoreWebView2ProcessFailedEventArgs e)
        {
            var kind = e.ProcessFailedKind;
            // Raised every few seconds while the page is busy, and recovers by itself
            if (kind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) return;

            Logger.Error($"WebView2 {kind} (reason {e.Reason}, exit code {e.ExitCode}).");
            if (kind != CoreWebView2ProcessFailedKind.BrowserProcessExited &&
                kind != CoreWebView2ProcessFailedKind.RenderProcessExited) return;

            _isInitialized = false;
            _shellReady = false;
            RendererLost?.Invoke();
        }

        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            // Allow the initial shell page load. Nothing navigates after that:
            // a data: or about: link would replace the shell and every later
            // render would silently fail.
            if (!_shellReady) return;

            e.Cancel = true;
            // Only a click opens the browser — script in a description must not
            if (e.IsUserInitiated) OpenInBrowser(e.Uri);
        }

        // target="_blank" links (Steam's link filter uses them) would otherwise
        // open an unrestricted WebView2 popup instead of the user's browser
        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
            if (e.IsUserInitiated) OpenInBrowser(e.Uri);
        }

        private static void OpenInBrowser(string uri)
        {
            if (!uri.StartsWith("http")) return;
            try { System.Diagnostics.Process.Start(uri)?.Dispose(); }
            catch { }
        }

        public event Action<double> HeightReported;
        public event Action<double> ScrollOverflow;

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                var raw = e.TryGetWebMessageAsString();
                if (string.IsNullOrEmpty(raw)) return;

                // Fast path for scroll overflow (S{delta})
                if (raw[0] == 'S')
                {
                    if (double.TryParse(raw.Substring(1),
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var delta))
                        ScrollOverflow?.Invoke(delta);
                    return;
                }

                var msg = Newtonsoft.Json.Linq.JObject.Parse(raw);
                var type = msg["type"]?.ToString();
                if (type == "height")
                {
                    var height = msg["value"]?.ToObject<double>() ?? 0;
                    if (height > 0)
                        HeightReported?.Invoke(height);
                }
            }
            catch { }
        }

        public async Task SetDescriptionAsync(string html)
        {
            if (!_isInitialized || !_shellReady)
            {
                Logger.Info($"Queuing content (initialized={_isInitialized}, shellReady={_shellReady})");
                _pendingContent = html;
                return;
            }

            if (string.IsNullOrEmpty(html))
            {
                _webView.Visibility = Visibility.Collapsed;
                return;
            }

            var escaped = JsonConvert.SerializeObject(StripScripts(html));
            try { await _webView.CoreWebView2.ExecuteScriptAsync($"setContent({escaped})"); }
            catch (InvalidOperationException) { return; } // browser process gone, see Run
            _webView.Visibility = Visibility.Visible;
        }

        // Descriptions come from stores, other extensions and the web, and are set
        // through innerHTML, which still runs inline handlers and javascript: URLs.
        // Shared with the editor, whose page can post messages back to the plugin.
        // A first pass only: HtmlAgilityPack does not parse exactly as the browser
        // does. The pages' Content-Security-Policy is what guarantees nothing runs.
        public static string StripScripts(string html)
        {
            if (string.IsNullOrEmpty(html)) return html;
            try
            {
                var doc = new HtmlAgilityPack.HtmlDocument();
                doc.LoadHtml(html);

                foreach (var node in doc.DocumentNode.Descendants().ToList())
                {
                    if (node.Name == "script" || node.Name == "object" || node.Name == "embed" ||
                        node.Name == "base" || node.Name == "meta")
                    {
                        node.Remove();
                        continue;
                    }

                    foreach (var attr in node.Attributes.ToList())
                    {
                        // The browser decodes entities, then ignores whitespace and
                        // control characters in a URL scheme ("java&#9;script:")
                        var value = new string(HtmlAgilityPack.HtmlEntity.DeEntitize(attr.Value)
                            .Where(c => c > ' ').ToArray());
                        if (attr.Name.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                            attr.Name.Equals("srcdoc", StringComparison.OrdinalIgnoreCase) ||
                            value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
                            value.StartsWith("vbscript:", StringComparison.OrdinalIgnoreCase))
                            attr.Remove();
                    }
                }

                return doc.DocumentNode.OuterHtml;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Could not sanitize description HTML");
                return "";
            }
        }

        // Every call into the page goes through here. From the moment the browser
        // process dies until ProcessFailed reaches us, the control throws on any
        // CoreWebView2 access, and window focus changes would raise it each time.
        private void Run(Action<CoreWebView2> action)
        {
            if (!_isInitialized) return;
            try { action(_webView.CoreWebView2); }
            catch (InvalidOperationException) { }
        }

        public void ExecuteScript(string script) => Run(core => _ = core.ExecuteScriptAsync(script));

        public void UpdateTheme(Color textColor, Color linkColor, double fontSize, string fontFamily)
        {
            var textHex = $"#{textColor.R:X2}{textColor.G:X2}{textColor.B:X2}";
            var linkHex = $"#{linkColor.R:X2}{linkColor.G:X2}{linkColor.B:X2}";
            ExecuteScript(
                $"setTheme('{textHex}', '{linkHex}', " +
                $"'{fontSize.ToString(System.Globalization.CultureInfo.InvariantCulture)}px', " +
                $"{JsonConvert.SerializeObject(fontFamily)}, 'transparent')");
        }

        public void SetViewport(double top, double bottom)
        {
            if (!_shellReady) return;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            ExecuteScript($"setViewport({top.ToString(inv)}, {bottom.ToString(inv)})");
        }

        public void PauseAll() => ExecuteScript("pauseAll()");

        public void ResumeAll() => ExecuteScript("resumeAll()");

        public void SetMemoryLevel(bool low) => Run(core => core.MemoryUsageTargetLevel = low
            ? CoreWebView2MemoryUsageTargetLevel.Low
            : CoreWebView2MemoryUsageTargetLevel.Normal);

        private string LoadEmbeddedShellHtml()
        {
            var assembly = Assembly.GetExecutingAssembly();
            using (var stream = assembly.GetManifestResourceStream(Constants.ShellPageResource))
            using (var reader = new StreamReader(stream))
            {
                return WithFreshNonce(reader.ReadToEnd());
            }
        }

        // The pages' CSP only runs script carrying this nonce. A fixed value is
        // public in the source, and a srcdoc iframe parses its script normally
        // rather than through innerHTML, so it could carry the nonce and run.
        // Shared with the editor page.
        public static string WithFreshNonce(string pageHtml)
        {
            var bytes = new byte[16];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            return pageHtml.Replace("{{nonce}}", Convert.ToBase64String(bytes));
        }

        // A control whose browser process died can't be brought back. The
        // environment can: a new control created from it starts a new browser process.
        public void RecreateControl()
        {
            Dispose();
            CreateWebViewControl();
        }

        // The core's handlers go with the control. Unsubscribing them first would
        // read CoreWebView2, which throws once the browser process is gone.
        public void Dispose()
        {
            if (_webView != null)
            {
                _webView.CoreWebView2InitializationCompleted -= OnCoreWebView2Ready;
                try { _webView.Dispose(); }
                catch (Exception ex) { Logger.Error(ex, "Could not dispose the WebView2 control."); }
                _webView = null;
            }
            _isInitialized = false;
            _isInitializing = false;
            _shellReady = false;
            _initTcs?.TrySetResult(false);
        }
    }
}
