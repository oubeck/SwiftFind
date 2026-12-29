using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace SwiftFind
{
    public sealed class MainForm : Form
    {
        private const int WM_HOTKEY = 0x0312;
        private const int WM_NCCALCSIZE = 0x0083;
        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int HT_CAPTION = 0x02;
        private const int HTLEFT = 10;
        private const int HTRIGHT = 11;
        private const int HTTOP = 12;
        private const int HTTOPLEFT = 13;
        private const int HTTOPRIGHT = 14;
        private const int HTBOTTOM = 15;
        private const int HTBOTTOMLEFT = 16;
        private const int HTBOTTOMRIGHT = 17;

        private const int HOTKEY_ID = 0x5346;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_NOREPEAT = 0x4000;
        private const uint VK_SPACE = 0x20;

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NCCALCSIZE_PARAMS
        {
            public RECT rgrc0;
            public RECT rgrc1;
            public RECT rgrc2;
            public IntPtr lppos;
        }

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpszProgressTitle;
        }

        private const uint FO_DELETE = 0x0003;
        private const ushort FOF_SILENT = 0x0004;
        private const ushort FOF_NOCONFIRMATION = 0x0010;
        private const ushort FOF_ALLOWUNDO = 0x0040;
        private const ushort FOF_NOERRORUI = 0x0400;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT FileOp);

        private WebView2 _webView;
        private NotifyIcon _trayIcon;
        private readonly EverythingIpcClient _everything = new EverythingIpcClient();
        private readonly FilePreviewer _previewer = new FilePreviewer();
        private readonly JavaScriptSerializer _json;

        private int _latestSearchSeq = 0;
        private int _latestPreviewSeq = 0;
        private bool _forceExit = false;
        private bool _webReady = false;
        private bool _hotkeyRegistered = false;
        private bool _autoHideOnBlur = false;
        private bool _previewOpen = true;
        private bool _isDraggingFile = false;
        private bool _isDialogOpen = false;
        private bool _revealed = false;
        private bool _engineAutoLaunchTried = false;
        private int _dbWaitLoopActive = 0;
        private System.Windows.Forms.Timer _revealTimer;
        private AppSettings _settings;
        private readonly string _settingsPath;

        private const int COMPACT_WIDTH = 780;
        private const int DEFAULT_WIDTH = 1080;
        private const int DEFAULT_HEIGHT = 620;

        public class QuickSlot
        {
            public string name = "";
            public string path = "";
        }

        public class AppSettings
        {
            public int width = DEFAULT_WIDTH;
            public int height = DEFAULT_HEIGHT;
            public int left = -99999;
            public int top = -99999;
            public bool maximized = false;
            public bool pinned = true;
            public bool previewOpen = true;
            public int previewWidth = 368;
            public bool dark = false;
            public bool cleanNoise = true;
            public bool matchCase = false;
            public bool regex = false;
            public string sort = "date_desc";
            public string scope = "";
            public List<string> recentScopes = new List<string>();
            public List<QuickSlot> quickSlots = new List<QuickSlot>();
            public List<string> categoryOrder = new List<string>();
        }

        private static readonly Dictionary<string, string> CategoryFilters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "all", "" },
            { "folder", "folder:" },
            { "excel", "ext:xlsx;xls;xlsm;xlsb;csv" },
            { "word", "ext:docx;doc;docm;rtf;wps" },
            { "ppt", "ext:pptx;ppt;pptm;ppsx" },
            { "pdf", "ext:pdf" },
            { "image", "ext:png;jpg;jpeg;webp;gif;bmp;svg;ico;psd;heic" },
            { "video", "ext:mp4;mkv;avi;mov;wmv;flv;webm;m4v" },
            { "audio", "ext:mp3;wav;flac;aac;ogg;m4a;wma" },
            { "archive", "ext:zip;rar;7z;tar;gz;bz2;xz;iso" },
            { "text", "ext:txt;md;markdown;json;xml;yaml;yml;ini;cfg;log;py;js;ts;tsx;jsx;cs;cpp;c;h;java;go;rs;html;css;sql;ps1;sh;abap" },
            { "app", "ext:exe;msi;lnk;bat;cmd" }
        };

        private const string CleanNoiseFilter = "!C:\\Windows\\Prefetch\\ !C:\\Windows\\WinSxS\\ !C:\\Windows\\System32\\LogFiles\\ !C:\\ProgramData\\Microsoft\\ !\\$Recycle.Bin\\ !ext:pf;etl;tmp;db-wal;db-shm";

        public MainForm()
        {
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = int.MaxValue;

            string appDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SwiftFind");
            try { Directory.CreateDirectory(appDir); } catch { }
            _settingsPath = Path.Combine(appDir, "settings.json");
            _settings = LoadSettings();
            _autoHideOnBlur = !_settings.pinned;
            _previewOpen = _settings.previewOpen;

            Text = "瞬搜 SwiftFind";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.Sizable;
            BackColor = _settings.dark ? Color.FromArgb(19, 20, 24) : Color.White;
            MinimumSize = new Size(700, 440);
            ShowInTaskbar = true;
            TopMost = true;
            Opacity = 0; // Avoid white flash before WebView2 paints first frame
            Icon = CreateAppIcon();

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int w = Math.Max(700, Math.Min(_settings.width > 0 ? _settings.width : DEFAULT_WIDTH, wa.Width - 20));
            int h = Math.Max(440, Math.Min(_settings.height > 0 ? _settings.height : DEFAULT_HEIGHT, wa.Height - 20));
            Width = w;
            Height = h;
            StartPosition = FormStartPosition.Manual;

            if (_settings.left > -50000 && _settings.top > -50000)
            {
                Rectangle candidate = new Rectangle(_settings.left, _settings.top, w, h);
                Rectangle swa = Screen.FromRectangle(candidate).WorkingArea;
                int nx = Math.Max(swa.Left - w + 120, Math.Min(_settings.left, swa.Right - 120));
                int ny = Math.Max(swa.Top, Math.Min(_settings.top, swa.Bottom - 80));
                Left = nx;
                Top = ny;
            }
            else
            {
                Left = wa.Left + (wa.Width - w) / 2;
                Top = wa.Top + Math.Max(20, (wa.Height - h) / 3);
            }

            if (_settings.maximized)
            {
                WindowState = FormWindowState.Maximized;
            }

            Deactivate += delegate
            {
                if (_autoHideOnBlur && Visible && !_isDraggingFile && !_isDialogOpen)
                {
                    Hide();
                }
            };

            ResizeEnd += delegate
            {
                if (_revealed)
                {
                    CaptureWindowBounds();
                    SaveSettings();
                }
            };

            _revealTimer = new System.Windows.Forms.Timer();
            _revealTimer.Interval = 2200;
            _revealTimer.Tick += delegate
            {
                _revealTimer.Stop();
                RevealWindow();
            };
            _revealTimer.Start();

            InitTrayIcon();
            InitWebView();
        }

        private void RevealWindow()
        {
            if (_revealed || IsDisposed) return;
            _revealed = true;
            if (_revealTimer != null) _revealTimer.Stop();
            ApplyDwmEffects(_settings.dark);
            Opacity = 1;
            Activate();
            SetForegroundWindow(Handle);
        }

        private AppSettings LoadSettings()
        {
            try
            {
                if (File.Exists(_settingsPath))
                {
                    string raw = File.ReadAllText(_settingsPath, Encoding.UTF8);
                    AppSettings loaded = _json.Deserialize<AppSettings>(raw);
                    if (loaded != null)
                    {
                        if (loaded.recentScopes == null) loaded.recentScopes = new List<string>();
                        if (loaded.quickSlots == null) loaded.quickSlots = new List<QuickSlot>();
                        if (loaded.categoryOrder == null) loaded.categoryOrder = new List<string>();
                        if (string.IsNullOrEmpty(loaded.sort)) loaded.sort = "date_desc";
                        if (loaded.previewWidth < 240 || loaded.previewWidth > 620) loaded.previewWidth = 368;
                        return loaded;
                    }
                }
            }
            catch { }
            return new AppSettings();
        }

        private void CaptureWindowBounds()
        {
            if (_settings == null) return;
            _settings.maximized = (WindowState == FormWindowState.Maximized);
            if (WindowState == FormWindowState.Normal)
            {
                _settings.width = Width;
                _settings.height = Height;
                _settings.left = Left;
                _settings.top = Top;
            }
        }

        private void SaveSettings()
        {
            try
            {
                if (_settings == null || string.IsNullOrEmpty(_settingsPath)) return;
                string json = _json.Serialize(_settings);
                File.WriteAllText(_settingsPath, json, Encoding.UTF8);
            }
            catch { }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= 0x00040000; // WS_THICKFRAME
                cp.Style |= 0x00020000; // WS_MINIMIZEBOX
                cp.Style |= 0x00010000; // WS_MAXIMIZEBOX
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDwmEffects(false);
            _hotkeyRegistered = RegisterHotKey(Handle, HOTKEY_ID, MOD_ALT | MOD_NOREPEAT, VK_SPACE);
        }

        private void ApplyDwmEffects(bool dark)
        {
            try
            {
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

                int darkVal = dark ? 1 : 0;
                DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkVal, sizeof(int));

                MARGINS m = new MARGINS();
                m.cxLeftWidth = 1;
                m.cxRightWidth = 1;
                m.cyTopHeight = 1;
                m.cyBottomHeight = 1;
                DwmExtendFrameIntoClientArea(Handle, ref m);
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                if (WindowState == FormWindowState.Maximized)
                {
                    NCCALCSIZE_PARAMS nc = (NCCALCSIZE_PARAMS)Marshal.PtrToStructure(m.LParam, typeof(NCCALCSIZE_PARAMS));
                    int pad = 8;
                    nc.rgrc0.Left += pad;
                    nc.rgrc0.Top += pad;
                    nc.rgrc0.Right -= pad;
                    nc.rgrc0.Bottom -= pad;
                    Marshal.StructureToPtr(nc, m.LParam, false);
                }
                m.Result = IntPtr.Zero;
                return;
            }

            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                ToggleVisibility();
                return;
            }

            if ((uint)m.Msg == Program.ShowMessageId)
            {
                ShowAndFocus();
                return;
            }

            base.WndProc(ref m);
        }

        private void InitTrayIcon()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem showItem = new ToolStripMenuItem("呼出瞬搜 (Alt + Space)");
            showItem.Click += delegate { ShowAndFocus(); };

            ToolStripMenuItem autoHideItem = new ToolStripMenuItem("失焦自动隐藏 (uTools 模式)");
            autoHideItem.CheckOnClick = true;
            autoHideItem.Checked = _autoHideOnBlur;
            autoHideItem.Click += delegate
            {
                _autoHideOnBlur = autoHideItem.Checked;
                NotifyWindowState();
            };

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出瞬搜");
            exitItem.Click += delegate
            {
                _forceExit = true;
                Close();
            };

            menu.Items.Add(showItem);
            menu.Items.Add(autoHideItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = Icon;
            _trayIcon.Text = "瞬搜 SwiftFind (Alt + Space)";
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { ShowAndFocus(); };
        }

        private async void InitWebView()
        {
            _webView = new WebView2();
            _webView.Dock = DockStyle.Fill;
            _webView.DefaultBackgroundColor = BackColor;
            Controls.Add(_webView);

            try
            {
                string userData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SwiftFind",
                    "WebView2Data");
                Directory.CreateDirectory(userData);

                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, userData);
                await _webView.EnsureCoreWebView2Async(env);

                CoreWebView2 core = _webView.CoreWebView2;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = true;
                core.Settings.IsZoomControlEnabled = false;

                string baseDir = Environment.CurrentDirectory;
                string uiDir = Path.Combine(baseDir, "ui");
                core.SetVirtualHostNameToFolderMapping(
                    "swiftfind.local",
                    uiDir,
                    CoreWebView2HostResourceAccessKind.Allow);

                core.WebMessageReceived += OnWebMessageReceived;
                core.NavigationCompleted += delegate
                {
                    _webReady = true;
                    SendInitState();
                };

                core.Navigate("https://swiftfind.local/index.html");
            }
            catch (Exception ex)
            {
                MessageBox.Show("初始化 WebView2 失败: " + ex.Message, "瞬搜 SwiftFind", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private List<Dictionary<string, string>> GetDrivesList()
        {
            List<Dictionary<string, string>> list = new List<Dictionary<string, string>>();
            try
            {
                foreach (DriveInfo di in DriveInfo.GetDrives())
                {
                    if (!di.IsReady) continue;
                    Dictionary<string, string> item = new Dictionary<string, string>();
                    item["path"] = di.RootDirectory.FullName;
                    string vol = "";
                    try { vol = di.VolumeLabel; } catch { }
                    item["label"] = string.IsNullOrEmpty(vol) ? di.Name.TrimEnd('\\') : (di.Name.TrimEnd('\\') + " (" + vol + ")");
                    list.Add(item);
                }
            }
            catch { }
            return list;
        }

        private List<Dictionary<string, string>> GetQuickFolders()
        {
            List<Dictionary<string, string>> list = new List<Dictionary<string, string>>();
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (Directory.Exists(desktop)) list.Add(new Dictionary<string, string> { { "label", "桌面" }, { "path", desktop } });
            if (Directory.Exists(downloads)) list.Add(new Dictionary<string, string> { { "label", "下载" }, { "path", downloads } });
            if (Directory.Exists(docs)) list.Add(new Dictionary<string, string> { { "label", "文档" }, { "path", docs } });
            return list;
        }

        private void SendInitState()
        {
            bool running = _everything.IsEverythingRunning();
            if (!running && !_engineAutoLaunchTried)
            {
                _engineAutoLaunchTried = true;
                LaunchEverythingExe();
            }
            else if (running && !_everything.IsDbLoaded())
            {
                EnsureDbReadyWatcher();
            }
            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["type"] = "init";
            payload["everythingRunning"] = running;
            payload["hotkeyRegistered"] = _hotkeyRegistered;
            payload["pinned"] = !_autoHideOnBlur;
            payload["previewOpen"] = _previewOpen;
            payload["mediaBase"] = _previewer.MediaBaseUrl;
            payload["mediaToken"] = _previewer.MediaToken;
            payload["settings"] = _settings;
            payload["drives"] = GetDrivesList();
            payload["quickFolders"] = GetQuickFolders();
            PostToUi(payload);
        }

        private void PostToUi(object obj)
        {
            if (!_webReady || _webView == null || IsDisposed || !IsHandleCreated) return;
            string json = _json.Serialize(obj);
            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            if (!IsDisposed && _webView != null && _webView.CoreWebView2 != null)
                            {
                                _webView.CoreWebView2.PostWebMessageAsJson(json);
                            }
                        }
                        catch { }
                    }));
                }
                catch { }
            }
            else
            {
                if (_webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.PostWebMessageAsJson(json);
                }
            }
        }

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                Dictionary<string, object> msg = _json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson);
                if (msg == null || !msg.ContainsKey("type")) return;
                string type = Convert.ToString(msg["type"]);

                if (type == "ready")
                {
                    _webReady = true;
                    SendInitState();
                    BeginInvoke(new Action(delegate { RevealWindow(); }));
                }
                else if (type == "search")
                {
                    HandleSearchMessage(msg);
                }
                else if (type == "preview")
                {
                    HandlePreviewMessage(msg);
                }
                else if (type == "open")
                {
                    string path = GetString(msg, "fullPath");
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try { FilePreviewer.OpenFile(path); } catch { }
                    });
                    if (_autoHideOnBlur) Hide();
                }
                else if (type == "reveal")
                {
                    string path = GetString(msg, "fullPath");
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try { FilePreviewer.RevealInExplorer(path); } catch { }
                    });
                }
                else if (type == "copyPath")
                {
                    string path = GetString(msg, "fullPath");
                    if (!string.IsNullOrEmpty(path)) Clipboard.SetText(path);
                }
                else if (type == "copyFile")
                {
                    string path = GetString(msg, "fullPath");
                    if (!string.IsNullOrEmpty(path) && (File.Exists(path) || Directory.Exists(path)))
                    {
                        StringCollection sc = new StringCollection();
                        sc.Add(path);
                        Clipboard.SetFileDropList(sc);
                    }
                }
                else if (type == "copyFileText")
                {
                    string path = GetString(msg, "fullPath");
                    HandleCopyFileText(path);
                }
                else if (type == "startDrag")
                {
                    string path = GetString(msg, "fullPath");
                    StartNativeFileDrag(path);
                }
                else if (type == "deleteItem")
                {
                    string path = GetString(msg, "fullPath");
                    HandleDeleteItem(path);
                }
                else if (type == "launchEverything")
                {
                    LaunchEverythingExe();
                }
                else if (type == "theme")
                {
                    bool dark = GetBool(msg, "dark");
                    _settings.dark = dark;
                    SaveSettings();
                    BackColor = dark ? Color.FromArgb(19, 20, 24) : Color.White;
                    if (_webView != null) _webView.DefaultBackgroundColor = BackColor;
                    ApplyDwmEffects(dark);
                }
                else if (type == "setPreviewOpen")
                {
                    bool open = GetBool(msg, "open");
                    _settings.previewOpen = open;
                    SetPreviewWidth(open);
                    CaptureWindowBounds();
                    SaveSettings();
                }
                else if (type == "saveSettings")
                {
                    if (msg.ContainsKey("cleanNoise")) _settings.cleanNoise = GetBool(msg, "cleanNoise");
                    if (msg.ContainsKey("matchCase")) _settings.matchCase = GetBool(msg, "matchCase");
                    if (msg.ContainsKey("regex")) _settings.regex = GetBool(msg, "regex");
                    if (msg.ContainsKey("sort")) _settings.sort = GetString(msg, "sort");
                    if (msg.ContainsKey("scope")) _settings.scope = GetString(msg, "scope");
                    if (msg.ContainsKey("previewWidth"))
                    {
                        int pw = GetInt(msg, "previewWidth", 368);
                        if (pw >= 240 && pw <= 620) _settings.previewWidth = pw;
                    }
                    if (msg.ContainsKey("recentScopes") && msg["recentScopes"] is System.Collections.ArrayList)
                    {
                        List<string> rs = new List<string>();
                        foreach (object item in (System.Collections.ArrayList)msg["recentScopes"])
                        {
                            string s = Convert.ToString(item);
                            if (!string.IsNullOrEmpty(s)) rs.Add(s);
                        }
                        _settings.recentScopes = rs;
                    }
                    if (msg.ContainsKey("quickSlots") && msg["quickSlots"] is System.Collections.ArrayList)
                    {
                        List<QuickSlot> qs = new List<QuickSlot>();
                        foreach (object item in (System.Collections.ArrayList)msg["quickSlots"])
                        {
                            Dictionary<string, object> d = item as Dictionary<string, object>;
                            QuickSlot slot = new QuickSlot();
                            if (d != null)
                            {
                                slot.name = GetString(d, "name");
                                slot.path = GetString(d, "path");
                            }
                            qs.Add(slot);
                        }
                        _settings.quickSlots = qs;
                    }
                    if (msg.ContainsKey("categoryOrder") && msg["categoryOrder"] is System.Collections.ArrayList)
                    {
                        List<string> co = new List<string>();
                        foreach (object item in (System.Collections.ArrayList)msg["categoryOrder"])
                        {
                            string s = Convert.ToString(item);
                            if (!string.IsNullOrEmpty(s)) co.Add(s);
                        }
                        _settings.categoryOrder = co;
                    }
                    SaveSettings();
                }
                else if (type == "pickScopeFolder")
                {
                    int slotIndex = GetInt(msg, "slotIndex", -1);
                    PickScopeFolder(slotIndex);
                }
                else if (type == "window")
                {
                    HandleWindowAction(GetString(msg, "action"), GetString(msg, "edge"));
                }
            }
            catch { }
        }

        private void SetPreviewWidth(bool open)
        {
            _previewOpen = open;
            if (WindowState == FormWindowState.Maximized) return;
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int targetW = open
                ? Math.Min(Math.Max(Width, DEFAULT_WIDTH), wa.Width - 32)
                : Math.Min(COMPACT_WIDTH, wa.Width - 32);
            int centerX = Left + Width / 2;
            int newLeft = centerX - targetW / 2;
            if (newLeft < wa.Left + 12) newLeft = wa.Left + 12;
            if (newLeft + targetW > wa.Right - 12) newLeft = wa.Right - 12 - targetW;
            SetBounds(newLeft, Top, targetW, Height);
        }

        private void HandleDeleteItem(string path)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["type"] = "deleteResult";
                res["fullPath"] = path;
                try
                {
                    if (string.IsNullOrEmpty(path) || (!File.Exists(path) && !Directory.Exists(path)))
                    {
                        res["ok"] = false;
                        res["error"] = "文件或文件夹不存在";
                        PostToUi(res);
                        return;
                    }

                    SHFILEOPSTRUCT op = new SHFILEOPSTRUCT();
                    op.hwnd = IntPtr.Zero;
                    op.wFunc = FO_DELETE;
                    op.pFrom = path + "\0\0";
                    op.pTo = null;
                    op.fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI);
                    op.fAnyOperationsAborted = false;
                    op.hNameMappings = IntPtr.Zero;
                    op.lpszProgressTitle = null;

                    int code = SHFileOperation(ref op);
                    bool stillExists = File.Exists(path) || Directory.Exists(path);
                    if (code == 0 && !op.fAnyOperationsAborted && !stillExists)
                    {
                        res["ok"] = true;
                    }
                    else
                    {
                        res["ok"] = false;
                        res["error"] = stillExists ? "删除失败（文件可能正在被占用或权限不足）" : ("操作已取消 (" + code + ")");
                    }
                }
                catch (Exception ex)
                {
                    res["ok"] = false;
                    res["error"] = ex.Message;
                }
                PostToUi(res);
            });
        }

        private void StartNativeFileDrag(string path)
        {
            if (_isDraggingFile || string.IsNullOrEmpty(path)) return;
            if (!File.Exists(path) && !Directory.Exists(path)) return;

            BeginInvoke(new Action(delegate
            {
                if (_isDraggingFile || IsDisposed) return;
                _isDraggingFile = true;
                try
                {
                    ReleaseCapture();
                    DataObject data = new DataObject();
                    StringCollection sc = new StringCollection();
                    sc.Add(path);
                    data.SetFileDropList(sc);
                    DoDragDrop(data, DragDropEffects.Copy | DragDropEffects.Link);
                }
                catch { }
                finally
                {
                    _isDraggingFile = false;
                    Dictionary<string, object> done = new Dictionary<string, object>();
                    done["type"] = "dragEnd";
                    PostToUi(done);
                }
            }));
        }

        private void HandleCopyFileText(string path)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["type"] = "copyTextResult";
                try
                {
                    if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    {
                        res["ok"] = false;
                        res["error"] = "文件不存在";
                        PostToUi(res);
                        return;
                    }

                    const int maxBytes = 5 * 1024 * 1024;
                    byte[] raw;
                    bool truncated = false;
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        long len = fs.Length;
                        int toRead = (int)Math.Min(len, maxBytes);
                        truncated = len > maxBytes;
                        raw = new byte[toRead];
                        int offset = 0;
                        while (offset < toRead)
                        {
                            int n = fs.Read(raw, offset, toRead - offset);
                            if (n <= 0) break;
                            offset += n;
                        }
                        if (offset < toRead)
                        {
                            Array.Resize(ref raw, offset);
                        }
                    }

                    string text = DecodeTextBytes(raw);
                    if (text == null) text = "";

                    BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            if (text.Length > 0) Clipboard.SetText(text);
                            else Clipboard.Clear();
                            res["ok"] = true;
                            res["chars"] = text.Length;
                            res["truncated"] = truncated;
                            PostToUi(res);
                        }
                        catch (Exception ex2)
                        {
                            res["ok"] = false;
                            res["error"] = ex2.Message;
                            PostToUi(res);
                        }
                    }));
                }
                catch (Exception ex)
                {
                    res["ok"] = false;
                    res["error"] = ex.Message;
                    PostToUi(res);
                }
            });
        }

        private static string DecodeTextBytes(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return "";
            if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
                return Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
            if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
                return Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
            if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2);
            try
            {
                UTF8Encoding strictUtf8 = new UTF8Encoding(false, true);
                return strictUtf8.GetString(raw);
            }
            catch
            {
                try { return Encoding.GetEncoding(936).GetString(raw); }
                catch { return Encoding.Default.GetString(raw); }
            }
        }

        private void PickScopeFolder(int slotIndex)
        {
            BeginInvoke(new Action(delegate
            {
                _isDialogOpen = true;
                try
                {
                    using (FolderBrowserDialog dlg = new FolderBrowserDialog())
                    {
                        dlg.Description = slotIndex >= 0
                            ? ("选择快捷方式 " + (slotIndex + 1) + " 要绑定的文件夹")
                            : "选择瞬搜的限定搜索文件夹";
                        dlg.ShowNewFolderButton = false;
                        if (!string.IsNullOrEmpty(_settings.scope) && Directory.Exists(_settings.scope))
                        {
                            dlg.SelectedPath = _settings.scope;
                        }
                        if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                        {
                            Dictionary<string, object> res = new Dictionary<string, object>();
                            res["type"] = "scopePicked";
                            res["path"] = dlg.SelectedPath;
                            res["slotIndex"] = slotIndex;
                            PostToUi(res);
                        }
                    }
                }
                catch { }
                finally
                {
                    _isDialogOpen = false;
                    Activate();
                }
            }));
        }

        private static string BuildRegexTerm(string raw)
        {
            if (raw.StartsWith("regex:", StringComparison.OrdinalIgnoreCase)) return raw;
            if (raw.IndexOf(' ') >= 0 || raw.IndexOf('"') >= 0)
            {
                return "regex:\"" + raw.Replace("\"", "&quot:") + "\"";
            }
            return "regex:" + raw;
        }

        private void HandleSearchMessage(Dictionary<string, object> msg)
        {
            int seq = GetInt(msg, "seq", 0);
            Interlocked.Exchange(ref _latestSearchSeq, seq);

            string rawQuery = GetString(msg, "query").Trim();
            string category = GetString(msg, "category");
            string scope = GetString(msg, "scope").Trim();
            string sort = GetString(msg, "sort");
            bool matchCase = GetBool(msg, "matchCase");
            bool regex = GetBool(msg, "regex");
            bool matchPath = GetBool(msg, "matchPath");
            bool cleanNoise = GetBool(msg, "cleanNoise");
            int limit = GetInt(msg, "limit", 120);
            int offset = GetInt(msg, "offset", 0);

            List<string> parts = new List<string>();

            if (!string.IsNullOrEmpty(scope))
            {
                string normScope = scope.TrimEnd('\\') + "\\";
                parts.Add("\"" + normScope + "\"");
            }

            string catFilter;
            if (CategoryFilters.TryGetValue(category, out catFilter) && !string.IsNullOrEmpty(catFilter))
            {
                parts.Add(catFilter);
            }

            if (cleanNoise && string.IsNullOrEmpty(rawQuery) && string.IsNullOrEmpty(scope))
            {
                parts.Add(CleanNoiseFilter);
            }

            if (!string.IsNullOrEmpty(rawQuery))
            {
                if (regex)
                {
                    parts.Add(BuildRegexTerm(rawQuery));
                }
                else
                {
                    parts.Add(rawQuery);
                }
            }
            string effectiveQuery = string.Join(" ", parts.ToArray());

            uint sortCode = EverythingIpcClient.SORT_DATE_MODIFIED_DESC;
            if (sort == "name_asc") sortCode = EverythingIpcClient.SORT_NAME_ASC;
            else if (sort == "size_desc") sortCode = EverythingIpcClient.SORT_SIZE_DESC;
            else if (sort == "path_asc") sortCode = EverythingIpcClient.SORT_PATH_ASC;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (Volatile.Read(ref _latestSearchSeq) != seq) return;

                    // Use Everything's inline regex: modifier so scope + category + regex work together!
                    SearchResponse res = _everything.Query(effectiveQuery, sortCode, matchCase, false, matchPath, limit, offset, seq);
                    if (res == null || res.error == "skipped") return;

                    if (Volatile.Read(ref _latestSearchSeq) != seq) return;

                    Dictionary<string, object> payload = new Dictionary<string, object>();
                    payload["type"] = "searchResult";
                    payload["seq"] = res.seq;
                    payload["ok"] = res.ok;
                    payload["dbLoading"] = res.dbLoading;
                    payload["error"] = res.error;
                    payload["totalCount"] = res.totalCount;
                    payload["elapsedMs"] = res.elapsedMs;
                    payload["items"] = res.items;
                    PostToUi(payload);
                    if (res.dbLoading) EnsureDbReadyWatcher();
                }
                catch (Exception ex)
                {
                    try { File.AppendAllText(Path.Combine(Environment.CurrentDirectory, "crash.log"), DateTime.Now.ToString("HH:mm:ss") + " SearchErr: " + ex + "\r\n"); } catch { }
                }
            });
        }

        private void HandlePreviewMessage(Dictionary<string, object> msg)
        {
            int seq = GetInt(msg, "seq", 0);
            Interlocked.Exchange(ref _latestPreviewSeq, seq);

            string fullPath = GetString(msg, "fullPath");
            bool isFolder = GetBool(msg, "isFolder");

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (Volatile.Read(ref _latestPreviewSeq) != seq) return;

                    PreviewResult pr = _previewer.BuildPreview(fullPath, isFolder, seq);
                    if (pr == null) return;

                    if (Volatile.Read(ref _latestPreviewSeq) != seq) return;

                    Dictionary<string, object> payload = new Dictionary<string, object>();
                    payload["type"] = "previewResult";
                    payload["data"] = pr;
                    PostToUi(payload);
                }
                catch (Exception ex)
                {
                    try { File.AppendAllText(Path.Combine(Environment.CurrentDirectory, "crash.log"), DateTime.Now.ToString("HH:mm:ss") + " PreviewErr: " + ex + "\r\n"); } catch { }
                }
            });
        }

        private void HandleWindowAction(string action, string edge)
        {
            if (action == "drag")
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(HT_CAPTION), IntPtr.Zero);
                CaptureWindowBounds();
                SaveSettings();
            }
            else if (action == "resize")
            {
                if (WindowState == FormWindowState.Maximized) return;
                int ht = 0;
                if (edge == "left") ht = HTLEFT;
                else if (edge == "right") ht = HTRIGHT;
                else if (edge == "top") ht = HTTOP;
                else if (edge == "bottom") ht = HTBOTTOM;
                else if (edge == "topleft") ht = HTTOPLEFT;
                else if (edge == "topright") ht = HTTOPRIGHT;
                else if (edge == "bottomleft") ht = HTBOTTOMLEFT;
                else if (edge == "bottomright") ht = HTBOTTOMRIGHT;
                if (ht != 0)
                {
                    ReleaseCapture();
                    SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(ht), IntPtr.Zero);
                    CaptureWindowBounds();
                    SaveSettings();
                }
            }
            else if (action == "maximize")
            {
                WindowState = (WindowState == FormWindowState.Maximized)
                    ? FormWindowState.Normal
                    : FormWindowState.Maximized;
                CaptureWindowBounds();
                SaveSettings();
                NotifyWindowState();
            }
            else if (action == "hide")
            {
                CaptureWindowBounds();
                SaveSettings();
                Hide();
            }
            else if (action == "close")
            {
                CaptureWindowBounds();
                SaveSettings();
                _forceExit = true;
                Close();
            }
            else if (action == "togglePin")
            {
                _autoHideOnBlur = !_autoHideOnBlur;
                _settings.pinned = !_autoHideOnBlur;
                SaveSettings();
                NotifyWindowState();
            }
        }

        private void NotifyWindowState()
        {
            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["type"] = "windowState";
            payload["pinned"] = !_autoHideOnBlur;
            payload["previewOpen"] = _previewOpen;
            payload["mediaBase"] = _previewer.MediaBaseUrl;
            payload["mediaToken"] = _previewer.MediaToken;
            payload["maximized"] = (WindowState == FormWindowState.Maximized);
            PostToUi(payload);
        }

        private void EnsureDbReadyWatcher()
        {
            if (Interlocked.CompareExchange(ref _dbWaitLoopActive, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    for (int i = 0; i < 75; i++)
                    {
                        if (IsDisposed) return;
                        Thread.Sleep(400);
                        if (_everything.IsDbLoaded())
                        {
                            SendInitState();
                            TrySaveBundledDb();
                            return;
                        }
                    }
                    SendInitState();
                }
                finally
                {
                    Interlocked.Exchange(ref _dbWaitLoopActive, 0);
                }
            });
        }

        private static void TrySaveBundledDb()
        {
            try
            {
                string bundled = Path.Combine(Environment.CurrentDirectory, "engine", "Everything.exe");
                string dbPath = Path.Combine(Environment.CurrentDirectory, "engine", "Everything.db");
                if (File.Exists(bundled) && !File.Exists(dbPath))
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = bundled;
                    psi.Arguments = "-update";
                    psi.WorkingDirectory = Path.GetDirectoryName(bundled);
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    Process.Start(psi);
                }
            }
            catch { }
        }

        private void LaunchEverythingExe()
        {
            string bundled = Path.Combine(Environment.CurrentDirectory, "engine", "Everything.exe");
            string[] candidates = new string[]
            {
                bundled,
                @"C:\Program Files\Everything\Everything.exe",
                @"C:\Program Files (x86)\Everything\Everything.exe"
            };
            foreach (string c in candidates)
            {
                if (File.Exists(c))
                {
                    try
                    {
                        ProcessStartInfo psi = new ProcessStartInfo();
                        psi.FileName = c;
                        psi.Arguments = "-startup";
                        psi.WorkingDirectory = Path.GetDirectoryName(c);
                        psi.UseShellExecute = true;
                        Process.Start(psi);
                        EnsureDbReadyWatcher();
                    }
                    catch { }
                    return;
                }
            }
        }

        private void ToggleVisibility()
        {
            if (Visible && WindowState != FormWindowState.Minimized)
            {
                Hide();
            }
            else
            {
                ShowAndFocus();
            }
        }

        private void ShowAndFocus()
        {
            if (WindowState != FormWindowState.Maximized)
            {
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                if (Left < wa.Left - Width + 80 || Left > wa.Right - 80 || Top < wa.Top || Top > wa.Bottom - 80)
                {
                    Left = wa.Left + (wa.Width - Width) / 2;
                    Top = wa.Top + Math.Max(20, (wa.Height - Height) / 3);
                }
            }

            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            SetForegroundWindow(Handle);

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["type"] = "focusSearch";
            PostToUi(payload);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            CaptureWindowBounds();
            SaveSettings();

            if (!_forceExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            if (_revealTimer != null) _revealTimer.Dispose();

            if (_hotkeyRegistered) UnregisterHotKey(Handle, HOTKEY_ID);
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            _everything.Dispose();
            _previewer.Dispose();
            base.OnFormClosing(e);
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            object v;
            return (d.TryGetValue(key, out v) && v != null) ? Convert.ToString(v) : "";
        }

        private static int GetInt(Dictionary<string, object> d, string key, int def)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            int r;
            return int.TryParse(Convert.ToString(v), out r) ? r : def;
        }

        private static bool GetBool(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return false;
            bool r;
            return bool.TryParse(Convert.ToString(v), out r) && r;
        }

        private static Icon CreateAppIcon()
        {
            using (Bitmap bmp = new Bitmap(64, 64))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (GraphicsPath path = RoundedRect(new Rectangle(4, 4, 56, 56), 16))
                using (LinearGradientBrush brush = new LinearGradientBrush(
                    new Point(4, 4), new Point(60, 60),
                    Color.FromArgb(37, 99, 235), Color.FromArgb(29, 78, 216)))
                {
                    g.FillPath(brush, path);
                }

                using (Pen p = new Pen(Color.White, 5.5f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawEllipse(p, 18, 17, 21, 21);
                    g.DrawLine(p, 35, 35, 47, 47);
                }

                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
