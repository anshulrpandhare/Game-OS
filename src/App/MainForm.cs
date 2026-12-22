using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using GameOS.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace GameOS.App
{
    public class MainForm : Form
    {
        private readonly PortablePaths _paths;
        private readonly LibraryDatabase _db;
        private readonly GameScannerEngine _scanner;
        private readonly IconAndMetadataService _meta;
        private readonly ProcessTracker _tracker;
        private readonly GameUninstaller _uninstaller;
        private readonly XInputControllerService _xinput;
        private readonly WebBridge _bridge;
        private readonly string _verifyOutDir;

        private WebView2 _webView;
        private bool _isFullscreen;
        private FormWindowState _prevWindowState = FormWindowState.Normal;
        private Rectangle _prevBounds;

        public bool IsFullscreen { get { return _isFullscreen; } }

        public MainForm(PortablePaths paths, string verifyOutDir = null)
        {
            _paths = paths;
            _verifyOutDir = verifyOutDir;
            _db = new LibraryDatabase(paths);
            _db.Load();

            _scanner = new GameScannerEngine(paths);
            _meta = new IconAndMetadataService(paths);
            _tracker = new ProcessTracker(_db);
            _uninstaller = new GameUninstaller(_db);
            _xinput = new XInputControllerService();
            _bridge = new WebBridge(this, _paths, _db, _scanner, _meta, _tracker, _uninstaller, _xinput);
            _xinput.Start();

            FormClosed += (s, e) => { try { _xinput.Dispose(); } catch { } };

            Text = "GameOS";
            Width = 1380;
            Height = 840;
            MinimumSize = new Size(1024, 660);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(7, 9, 14);
            FormBorderStyle = FormBorderStyle.Sizable;

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            _webView = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(7, 9, 14)
            };
            Controls.Add(_webView);

            _bridge.PushEventToUi += json =>
            {
                try
                {
                    if (_webView != null && _webView.CoreWebView2 != null && !IsDisposed)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            try { _webView.CoreWebView2.PostWebMessageAsString(json); } catch { }
                        }));
                    }
                }
                catch { }
            };

            Load += MainForm_Load;
            ApplyDarkTitleBar();
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private void ApplyDarkTitleBar()
        {
            try
            {
                int useDark = 1;
                DwmSetWindowAttribute(Handle, 20, ref useDark, sizeof(int));
            }
            catch { }
        }

        private async void MainForm_Load(object sender, EventArgs e)
        {
                if (_db.Config.StartFullscreen && string.IsNullOrEmpty(_verifyOutDir))
                {
                    SetFullscreen(true);
                }

            try
            {
                string userDataFolder = Path.Combine(_paths.CachePath, "webview2");
                Directory.CreateDirectory(userDataFolder);

                var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
                await _webView.EnsureCoreWebView2Async(env);

                var core = _webView.CoreWebView2;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsZoomControlEnabled = false;

                // Map Data\cache\ -> https://gameos.cache/
                core.SetVirtualHostNameToFolderMapping(
                    "gameos.cache",
                    _paths.CachePath,
                    CoreWebView2HostResourceAccessKind.Allow);

                // Serve embedded UI assets from https://gameos.local/
                core.AddWebResourceRequestedFilter("https://gameos.local/*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += Core_WebResourceRequested;

                core.WebMessageReceived += async (s, args) =>
                {
                    string raw = args.TryGetWebMessageAsString();
                    string resp = await _bridge.HandleMessageAsync(raw);
                    if (!IsDisposed && _webView.CoreWebView2 != null)
                    {
                        _webView.CoreWebView2.PostWebMessageAsString(resp);
                    }
                };

                core.NavigationCompleted += async (s, navArgs) =>
                {
                    if (!string.IsNullOrEmpty(_verifyOutDir))
                    {
                        await RunVisualAuditAsync(core);
                    }
                };

                core.Navigate("https://gameos.local/index.html");
            }
            catch (Exception ex)
            {
                AppLogger.Error("WebView2 initialization failed", ex);
                MessageBox.Show(
                    "Failed to initialize WebView2 Runtime:\n\n" + ex.Message,
                    "GameOS Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private async Task RunVisualAuditAsync(CoreWebView2 core)
        {
            try
            {
                Directory.CreateDirectory(_verifyOutDir);
                await Task.Delay(1400);

                string auditJs = @"(() => {
                    const cy = el => { const r = el.getBoundingClientRect(); return +(r.top + r.height / 2).toFixed(2); };
                    const rect = el => { const r = el.getBoundingClientRect(); return { x: +r.left.toFixed(1), y: +r.top.toFixed(1), w: +r.width.toFixed(1), h: +r.height.toFixed(1), cy: +(r.top + r.height/2).toFixed(2) }; };
                    const play = rect(document.getElementById('btnPlay'));
                    const more = rect(document.getElementById('btnMore'));
                    const hints = rect(document.getElementById('bottomHints'));
                    const tab0 = rect(document.querySelector('.top-tab'));
                    const clock = rect(document.getElementById('clock'));
                    const tile = rect(document.querySelector('.tile-wrap.focused .tile'));
                    const chips = Array.from(document.querySelectorAll('.hint-chip')).map(c => {
                        const svg = c.querySelector('.hint-svg');
                        const lbl = c.querySelector('span');
                        return { text: lbl ? lbl.textContent : '', svgCy: svg ? cy(svg) : 0, lblCy: lbl ? cy(lbl) : 0, delta: (svg && lbl) ? +Math.abs(cy(svg) - cy(lbl)).toFixed(2) : 0 };
                    });
                    return JSON.stringify({ play, more, hints, tab0, clock, tile, chips });
                })()";

                string kbdMetrics = await core.ExecuteScriptAsync(auditJs);
                File.WriteAllText(Path.Combine(_verifyOutDir, "metrics_kbd.json"), kbdMetrics);

                using (var fs = File.Create(Path.Combine(_verifyOutDir, "verify_home_kbd.png")))
                {
                    await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
                }

                // Switch to Controller mode via WebMessage and capture Controller UI + alignment
                core.PostWebMessageAsString(JsonHelper.Serialize(new
                {
                    type = "event",
                    name = "controllerStatus",
                    data = new { connected = true, index = 0, backend = "XInput" }
                }));
                await Task.Delay(500);
                string padMetrics = await core.ExecuteScriptAsync(auditJs);
                File.WriteAllText(Path.Combine(_verifyOutDir, "metrics_pad.json"), padMetrics);

                using (var fs = File.Create(Path.Combine(_verifyOutDir, "verify_home_pad.png")))
                {
                    await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
                }

                // Disconnect controller -> switch to Favorites -> verify badge hides & bottom bar Y stays identical!
                core.PostWebMessageAsString(JsonHelper.Serialize(new
                {
                    type = "event",
                    name = "controllerStatus",
                    data = new { connected = false, index = 0, backend = "XInput" }
                }));
                await core.ExecuteScriptAsync("document.querySelector('[data-tab=\"favorites\"]').click();");
                await Task.Delay(500);
                string favMetrics = await core.ExecuteScriptAsync(@"(() => {
                    const r = document.getElementById('bottomHints').getBoundingClientRect();
                    const padVis = document.getElementById('padStatusBadge').style.display;
                    return JSON.stringify({ hintsTop: +r.top.toFixed(1), hintsCy: +(r.top + r.height/2).toFixed(2), padDisplay: padVis });
                })()");
                File.WriteAllText(Path.Combine(_verifyOutDir, "metrics_fav.json"), favMetrics);

                using (var fs = File.Create(Path.Combine(_verifyOutDir, "verify_favorites.png")))
                {
                    await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Visual audit error", ex);
            }
            finally
            {
                Close();
            }
        }

        private void Core_WebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            try
            {
                var uri = new Uri(e.Request.Uri);
                string file = uri.AbsolutePath.TrimStart('/');
                if (string.IsNullOrEmpty(file)) file = "index.html";

                Stream stream = OpenUiResourceStream(file);
                if (stream == null)
                {
                    e.Response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                    return;
                }

                string mime = GetMimeType(file);
                e.Response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(
                    stream, 200, "OK", "Content-Type: " + mime + "; charset=utf-8");
            }
            catch (Exception ex)
            {
                AppLogger.Error("WebResource error", ex);
            }
        }

        private Stream OpenUiResourceStream(string file)
        {
            // 1. Check external UI override folder if present (for dev live-reload)
            string localUi = Path.Combine(_paths.ApplicationPath, "UI", file.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(localUi))
            {
                return File.OpenRead(localUi);
            }

            // 2. Embedded resource inside GameOS.exe
            var asm = Assembly.GetExecutingAssembly();
            string exact = "UI." + file.Replace('/', '.');
            Stream s = asm.GetManifestResourceStream(exact);
            if (s != null) return s;

            foreach (string name in asm.GetManifestResourceNames())
            {
                if (name.EndsWith(file.Replace('/', '.'), StringComparison.OrdinalIgnoreCase))
                {
                    return asm.GetManifestResourceStream(name);
                }
            }
            return null;
        }

        private static string GetMimeType(string file)
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".html") return "text/html";
            if (ext == ".css") return "text/css";
            if (ext == ".js") return "application/javascript";
            if (ext == ".svg") return "image/svg+xml";
            if (ext == ".ico") return "image/x-icon";
            if (ext == ".png") return "image/png";
            if (ext == ".jpg" || ext == ".jpeg") return "image/jpeg";
            if (ext == ".json") return "application/json";
            return "application/octet-stream";
        }

        public void ToggleFullscreen()
        {
            if (InvokeRequired)
            {
                Invoke((Action)ToggleFullscreen);
                return;
            }
            SetFullscreen(!_isFullscreen);
        }

        private void SetFullscreen(bool enable)
        {
            if (enable == _isFullscreen) return;
            _isFullscreen = enable;

            if (enable)
            {
                _prevWindowState = WindowState;
                _prevBounds = Bounds;
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Normal;
                Bounds = Screen.FromControl(this).Bounds;
            }
            else
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                Bounds = _prevBounds;
                WindowState = _prevWindowState;
            }
        }

        public void MinimizeWindow()
        {
            if (InvokeRequired) { Invoke((Action)MinimizeWindow); return; }
            WindowState = FormWindowState.Minimized;
        }

        public void ToggleMaximize()
        {
            if (InvokeRequired) { Invoke((Action)ToggleMaximize); return; }
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        public void CloseWindow()
        {
            if (InvokeRequired) { Invoke((Action)CloseWindow); return; }
            Close();
        }

        public string InvokeFolderDialog(string description)
        {
            string selected = null;
            Invoke((Action)(() =>
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.Description = description;
                    dlg.ShowNewFolderButton = false;
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        selected = dlg.SelectedPath;
                    }
                }
            }));
            return selected;
        }

        public string InvokeFileDialog(string initialDir, string filter)
        {
            string selected = null;
            Invoke((Action)(() =>
            {
                using (var dlg = new OpenFileDialog())
                {
                    if (!string.IsNullOrEmpty(initialDir) && Directory.Exists(initialDir))
                        dlg.InitialDirectory = initialDir;
                    dlg.Filter = filter;
                    dlg.Title = "Select Game Executable";
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        selected = dlg.FileName;
                    }
                }
            }));
            return selected;
        }
    }
}
