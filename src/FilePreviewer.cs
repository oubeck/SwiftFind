using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SwiftFind
{
    public class PreviewResult
    {
        public int seq;
        public string fullPath;
        public string kind;
        public string textContent;
        public bool truncated;
        public string mediaUrl;
        public long size;
        public string createdStr;
        public string modifiedStr;
        public List<FolderEntry> entries;
        public string note;
    }

    public class FolderEntry
    {
        public string name;
        public bool isFolder;
        public long size;
    }

    public sealed class FilePreviewer : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        private const uint SHGFI_ICON = 0x000000100;
        private const uint SHGFI_LARGEICON = 0x000000000;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static readonly HashSet<string> ImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "png", "jpg", "jpeg", "gif", "webp", "bmp", "ico", "svg"
        };

        private static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mp4", "webm", "mov", "mkv", "m4v"
        };

        private static readonly HashSet<string> AudioExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mp3", "wav", "ogg", "m4a", "flac", "aac"
        };

        private static readonly HashSet<string> TextExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "txt", "md", "markdown", "log", "json", "jsonc", "xml", "yaml", "yml", "toml", "ini", "cfg", "conf",
            "csv", "tsv", "sql", "html", "htm", "css", "scss", "less", "js", "mjs", "cjs", "ts", "tsx", "jsx",
            "cs", "cpp", "c", "h", "hpp", "java", "kt", "py", "rb", "go", "rs", "php", "sh", "bash", "ps1",
            "bat", "cmd", "vue", "svelte", "env", "gitignore", "dockerfile", "makefile", "cmake", "gradle",
            "properties", "abap", "reg", "inf", "csproj", "sln", "xaml"
        };

        private HttpListener _listener;
        private Thread _serverThread;
        private readonly string _token;
        private int _port;
        private volatile bool _running;
        private readonly ConcurrentDictionary<string, byte[]> _iconCache = new ConcurrentDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        public string MediaBaseUrl { get { return _port > 0 ? ("http://127.0.0.1:" + _port) : ""; } }
        public string MediaToken { get { return _token; } }

        public FilePreviewer()
        {
            _token = Guid.NewGuid().ToString("N");
            StartMediaServer();
        }

        private void StartMediaServer()
        {
            Random rnd = new Random();
            for (int attempt = 0; attempt < 15; attempt++)
            {
                int port = rnd.Next(38100, 48900);
                try
                {
                    HttpListener listener = new HttpListener();
                    listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                    listener.Start();
                    _listener = listener;
                    _port = port;
                    _running = true;
                    _serverThread = new Thread(ServeLoop);
                    _serverThread.IsBackground = true;
                    _serverThread.Start();
                    return;
                }
                catch { }
            }
        }

        private void ServeLoop()
        {
            while (_running && _listener != null && _listener.IsListening)
            {
                try
                {
                    HttpListenerContext ctx = _listener.GetContext();
                    ThreadPool.QueueUserWorkItem(delegate { HandleHttpRequest(ctx); });
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private void HandleHttpRequest(HttpListenerContext ctx)
        {
            try
            {
                string tok = ctx.Request.QueryString["t"];
                string p = ctx.Request.QueryString["p"];
                if (tok != _token || string.IsNullOrEmpty(p))
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                    return;
                }

                string urlPath = ctx.Request.Url.AbsolutePath;
                if (urlPath == "/icon")
                {
                    HandleIconRequest(ctx, p);
                    return;
                }

                if (!File.Exists(p))
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                    return;
                }

                string ext = Path.GetExtension(p).TrimStart('.').ToLowerInvariant();
                ctx.Response.ContentType = GetMimeType(ext);
                ctx.Response.AddHeader("Accept-Ranges", "bytes");
                ctx.Response.AddHeader("Cache-Control", "no-store");

                FileInfo fi = new FileInfo(p);
                long totalLen = fi.Length;
                long start = 0;
                long end = totalLen - 1;

                string rangeHeader = ctx.Request.Headers["Range"];
                if (!string.IsNullOrEmpty(rangeHeader) && rangeHeader.StartsWith("bytes="))
                {
                    string[] parts = rangeHeader.Substring(6).Split('-');
                    long parsedStart;
                    if (parts.Length > 0 && long.TryParse(parts[0], out parsedStart)) start = parsedStart;
                    long parsedEnd;
                    if (parts.Length > 1 && long.TryParse(parts[1], out parsedEnd)) end = parsedEnd;
                    if (end >= totalLen) end = totalLen - 1;
                    if (start > end || start < 0) start = 0;

                    ctx.Response.StatusCode = 206;
                    ctx.Response.AddHeader("Content-Range", "bytes " + start + "-" + end + "/" + totalLen);
                }
                else
                {
                    ctx.Response.StatusCode = 200;
                }

                long contentLen = end - start + 1;
                ctx.Response.ContentLength64 = contentLen;

                using (FileStream fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    fs.Seek(start, SeekOrigin.Begin);
                    byte[] buf = new byte[65536];
                    long remaining = contentLen;
                    while (remaining > 0)
                    {
                        int toRead = (int)Math.Min(buf.Length, remaining);
                        int read = fs.Read(buf, 0, toRead);
                        if (read <= 0) break;
                        ctx.Response.OutputStream.Write(buf, 0, read);
                        remaining -= read;
                    }
                }
                ctx.Response.OutputStream.Close();
            }
            catch
            {
                try { ctx.Response.Abort(); } catch { }
            }
        }

        private void HandleIconRequest(HttpListenerContext ctx, string fullPath)
        {
            byte[] pngBytes;
            if (!_iconCache.TryGetValue(fullPath, out pngBytes))
            {
                pngBytes = ExtractIconPng(fullPath);
                if (pngBytes != null && _iconCache.Count < 800)
                {
                    _iconCache[fullPath] = pngBytes;
                }
            }

            if (pngBytes == null || pngBytes.Length == 0)
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
                return;
            }

            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "image/png";
            ctx.Response.AddHeader("Cache-Control", "public, max-age=3600");
            ctx.Response.ContentLength64 = pngBytes.Length;
            ctx.Response.OutputStream.Write(pngBytes, 0, pngBytes.Length);
            ctx.Response.OutputStream.Close();
        }

        private static byte[] ExtractIconPng(string fullPath)
        {
            if (!File.Exists(fullPath)) return null;
            IntPtr hIcon = IntPtr.Zero;
            try
            {
                SHFILEINFO shfi = new SHFILEINFO();
                IntPtr res = SHGetFileInfo(fullPath, 0, ref shfi, (uint)Marshal.SizeOf(shfi), SHGFI_ICON | SHGFI_LARGEICON);
                if (res != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                {
                    hIcon = shfi.hIcon;
                    using (Icon ic = Icon.FromHandle(hIcon))
                    using (Bitmap bmp = ic.ToBitmap())
                    using (MemoryStream ms = new MemoryStream())
                    {
                        bmp.Save(ms, ImageFormat.Png);
                        return ms.ToArray();
                    }
                }
            }
            catch { }
            finally
            {
                if (hIcon != IntPtr.Zero)
                {
                    try { DestroyIcon(hIcon); } catch { }
                }
            }
            return null;
        }

        private string BuildMediaUrl(string fullPath)
        {
            if (_port <= 0) return "";
            return "http://127.0.0.1:" + _port + "/media?t=" + _token + "&p=" + Uri.EscapeDataString(fullPath);
        }

        public PreviewResult BuildPreview(string fullPath, bool isFolder, int seq)
        {
            PreviewResult r = new PreviewResult();
            r.seq = seq;
            r.fullPath = fullPath;
            r.entries = new List<FolderEntry>();

            try
            {
                if (isFolder || Directory.Exists(fullPath))
                {
                    DirectoryInfo di = new DirectoryInfo(fullPath);
                    if (!di.Exists)
                    {
                        r.kind = "missing";
                        r.note = "文件夹不存在或已被移动";
                        return r;
                    }
                    r.kind = "folder";
                    r.createdStr = di.CreationTime.ToString("yyyy-MM-dd HH:mm");
                    r.modifiedStr = di.LastWriteTime.ToString("yyyy-MM-dd HH:mm");

                    int count = 0;
                    foreach (DirectoryInfo sub in di.EnumerateDirectories())
                    {
                        FolderEntry fe = new FolderEntry();
                        fe.name = sub.Name;
                        fe.isFolder = true;
                        fe.size = -1;
                        r.entries.Add(fe);
                        if (++count >= 40) break;
                    }
                    if (count < 40)
                    {
                        foreach (FileInfo f in di.EnumerateFiles())
                        {
                            FolderEntry fe = new FolderEntry();
                            fe.name = f.Name;
                            fe.isFolder = false;
                            fe.size = f.Length;
                            r.entries.Add(fe);
                            if (++count >= 40) break;
                        }
                    }
                    if (count >= 40) r.truncated = true;
                    return r;
                }

                if (!File.Exists(fullPath))
                {
                    r.kind = "missing";
                    r.note = "文件不存在、已删除或无访问权限";
                    return r;
                }

                FileInfo info = new FileInfo(fullPath);
                r.size = info.Length;
                r.createdStr = info.CreationTime.ToString("yyyy-MM-dd HH:mm");
                r.modifiedStr = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm");

                string ext = info.Extension.TrimStart('.').ToLowerInvariant();

                if (ImageExts.Contains(ext))
                {
                    if (info.Length <= 50 * 1024 * 1024)
                    {
                        r.kind = "image";
                        r.mediaUrl = BuildMediaUrl(fullPath);
                    }
                    else
                    {
                        r.kind = "binary";
                        r.note = "图片体积超过 50 MB，请直接打开查看";
                    }
                    return r;
                }

                if (ext == "pdf")
                {
                    r.kind = "pdf";
                    r.mediaUrl = BuildMediaUrl(fullPath) + "#toolbar=0&navpanes=0";
                    return r;
                }

                if (VideoExts.Contains(ext))
                {
                    r.kind = "video";
                    r.mediaUrl = BuildMediaUrl(fullPath);
                    return r;
                }

                if (AudioExts.Contains(ext))
                {
                    r.kind = "audio";
                    r.mediaUrl = BuildMediaUrl(fullPath);
                    return r;
                }

                if (ext == "zip")
                {
                    r.kind = "zip";
                    using (ZipArchive za = ZipFile.OpenRead(fullPath))
                    {
                        int n = 0;
                        foreach (ZipArchiveEntry e in za.Entries)
                        {
                            FolderEntry fe = new FolderEntry();
                            fe.name = e.FullName;
                            fe.isFolder = e.FullName.EndsWith("/");
                            fe.size = e.Length;
                            r.entries.Add(fe);
                            if (++n >= 60)
                            {
                                r.truncated = true;
                                break;
                            }
                        }
                        r.note = "共 " + za.Entries.Count + " 项";
                    }
                    return r;
                }

                bool isKnownText = TextExts.Contains(ext);
                if (isKnownText || info.Length <= 256 * 1024)
                {
                    const int maxBytes = 65536;
                    byte[] raw;
                    int readLen;
                    using (FileStream fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        int toRead = (int)Math.Min(maxBytes, info.Length);
                        raw = new byte[toRead];
                        readLen = fs.Read(raw, 0, toRead);
                    }

                    if (!isKnownText && LooksBinary(raw, readLen))
                    {
                        r.kind = "binary";
                        r.note = "此文件为二进制格式，可直接打开或定位目录";
                        return r;
                    }

                    r.kind = "text";
                    r.textContent = DecodeSmart(raw, readLen);
                    r.truncated = info.Length > maxBytes;
                    return r;
                }

                r.kind = "binary";
                r.note = "暂不支持直接预览此类型文件";
                return r;
            }
            catch (UnauthorizedAccessException)
            {
                r.kind = "binary";
                r.note = "无读取权限（系统受保护文件）";
                return r;
            }
            catch (Exception ex)
            {
                r.kind = "binary";
                r.note = "无法预览: " + ex.Message;
                return r;
            }
        }

        private static bool LooksBinary(byte[] data, int len)
        {
            if (len == 0) return false;
            int check = Math.Min(len, 4096);
            int nonPrintable = 0;
            for (int i = 0; i < check; i++)
            {
                byte b = data[i];
                if (b == 0) return true;
                if (b < 9 || (b > 13 && b < 32)) nonPrintable++;
            }
            return (double)nonPrintable / check > 0.15;
        }

        private static string DecodeSmart(byte[] data, int len)
        {
            if (len == 0) return "";
            if (len >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(data, 3, len - 3);
            }
            if (len >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(data, 2, len - 2);
            }
            if (len >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(data, 2, len - 2);
            }

            try
            {
                UTF8Encoding strictUtf8 = new UTF8Encoding(false, true);
                return strictUtf8.GetString(data, 0, len);
            }
            catch
            {
                try
                {
                    return Encoding.GetEncoding(936).GetString(data, 0, len);
                }
                catch
                {
                    return Encoding.Default.GetString(data, 0, len);
                }
            }
        }

        private static string GetMimeType(string ext)
        {
            switch (ext)
            {
                case "png": return "image/png";
                case "jpg":
                case "jpeg": return "image/jpeg";
                case "gif": return "image/gif";
                case "webp": return "image/webp";
                case "bmp": return "image/bmp";
                case "svg": return "image/svg+xml";
                case "ico": return "image/x-icon";
                case "pdf": return "application/pdf";
                case "mp4":
                case "m4v": return "video/mp4";
                case "webm": return "video/webm";
                case "mov": return "video/quicktime";
                case "mkv": return "video/x-matroska";
                case "mp3": return "audio/mpeg";
                case "wav": return "audio/wav";
                case "ogg": return "audio/ogg";
                case "m4a": return "audio/mp4";
                case "flac": return "audio/flac";
                case "aac": return "audio/aac";
                default: return "application/octet-stream";
            }
        }

        public static void OpenFile(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return;
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = fullPath;
            psi.UseShellExecute = true;
            Process.Start(psi);
        }

        public static void RevealInExplorer(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return;
            if (File.Exists(fullPath) || Directory.Exists(fullPath))
            {
                Process.Start("explorer.exe", "/select,\"" + fullPath + "\"");
            }
            else
            {
                string dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Process.Start("explorer.exe", "\"" + dir + "\"");
                }
            }
        }

        public void Dispose()
        {
            _running = false;
            try
            {
                if (_listener != null)
                {
                    _listener.Stop();
                    _listener.Close();
                }
            }
            catch { }
        }
    }
}
