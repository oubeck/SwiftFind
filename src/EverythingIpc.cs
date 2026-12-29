using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace SwiftFind
{
    public class SearchItem
    {
        public string name;
        public string path;
        public string fullPath;
        public bool isFolder;
        public long size;
        public long modifiedMs;
        public string ext;
    }

    public class SearchResponse
    {
        public int seq;
        public bool ok;
        public bool dbLoading;
        public string error;
        public long totalCount;
        public long elapsedMs;
        public List<SearchItem> items;
    }

    /// <summary>
    /// Native Everything IPC v2 client running on a dedicated STA message-pump thread.
    /// Supports UIPI WM_COPYDATA allowance and accurate 12-byte EVERYTHING_IPC_LIST2 parsing.
    /// </summary>
    public sealed class EverythingIpcClient : IDisposable
    {
        private const int WM_COPYDATA = 0x004A;
        private const int WM_USER = 0x0400;
        private const int EVERYTHING_IPC_COPYDATA_QUERY2W = 18;
        private const int EVERYTHING_IPC_IS_DB_LOADED = 401;
        private const uint MSGFLT_ALLOW = 1;

        public const uint SORT_NAME_ASC = 1;
        public const uint SORT_NAME_DESC = 2;
        public const uint SORT_PATH_ASC = 3;
        public const uint SORT_PATH_DESC = 4;
        public const uint SORT_SIZE_ASC = 5;
        public const uint SORT_SIZE_DESC = 6;
        public const uint SORT_DATE_MODIFIED_ASC = 13;
        public const uint SORT_DATE_MODIFIED_DESC = 14;

        private const uint REQUEST_FILE_NAME = 0x00000001;
        private const uint REQUEST_PATH = 0x00000002;
        private const uint REQUEST_SIZE = 0x00000010;
        private const uint REQUEST_DATE_MODIFIED = 0x00000040;

        private const uint FLAG_MATCH_CASE = 0x00000001;
        private const uint FLAG_MATCH_PATH = 0x00000004;
        private const uint FLAG_REGEX = 0x00000008;

        private const uint ITEM_FOLDER_FLAG = 0x00000001;
        private const uint ITEM_DRIVE_FLAG = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        private struct COPYDATASTRUCT
        {
            public IntPtr dwData;
            public int cbData;
            public IntPtr lpData;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct EVERYTHING_IPC_QUERY2
        {
            public uint reply_hwnd;
            public uint reply_copydata_message;
            public uint search_flags;
            public uint offset;
            public uint max_results;
            public uint request_flags;
            public uint sort_type;
        }

        // Everything IPC v2 list header is 12 bytes (3 uint32 fields)!
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct EVERYTHING_IPC_LIST2
        {
            public uint totitems;
            public uint numitems;
            public uint offset;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct EVERYTHING_IPC_ITEM2
        {
            public uint flags;
            public uint data_offset;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr pChangeFilterStruct);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            int Msg,
            IntPtr wParam,
            ref COPYDATASTRUCT lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            int Msg,
            IntPtr wParam,
            IntPtr lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        private const uint SMTO_ABORTIFHUNG = 0x0002;

        private sealed class ReplyWindow : NativeWindow
        {
            public Action<IntPtr, int> OnReply;

            public ReplyWindow()
            {
                CreateParams cp = new CreateParams();
                cp.Caption = "SwiftFind_IPC_Reply";
                CreateHandle(cp);
                try { ChangeWindowMessageFilterEx(Handle, WM_COPYDATA, MSGFLT_ALLOW, IntPtr.Zero); } catch { }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_COPYDATA)
                {
                    COPYDATASTRUCT cds = (COPYDATASTRUCT)Marshal.PtrToStructure(m.LParam, typeof(COPYDATASTRUCT));
                    if (OnReply != null)
                    {
                        OnReply(cds.lpData, cds.cbData);
                    }
                    m.Result = (IntPtr)1;
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private sealed class QueryWork
        {
            public string searchText;
            public uint sortType;
            public bool matchCase;
            public bool regex;
            public bool matchPath;
            public int maxResults;
            public int offset;
            public int seq;
            public SearchResponse result;
            public ManualResetEventSlim done = new ManualResetEventSlim(false);
        }

        private readonly object _queueLock = new object();
        private readonly Queue<QueryWork> _queue = new Queue<QueryWork>();
        private readonly AutoResetEvent _signal = new AutoResetEvent(false);
        private readonly Thread _staThread;
        private volatile bool _disposed;

        public EverythingIpcClient()
        {
            _staThread = new Thread(StaWorkerLoop);
            _staThread.SetApartmentState(ApartmentState.STA);
            _staThread.IsBackground = true;
            _staThread.Name = "SwiftFind_Everything_STA";
            _staThread.Start();
        }

        public bool IsEverythingRunning()
        {
            return FindEverythingWindow() != IntPtr.Zero;
        }

        public bool IsDbLoaded()
        {
            IntPtr hwnd = FindEverythingWindow();
            return IsDbLoaded(hwnd);
        }

        private static bool IsDbLoaded(IntPtr evHwnd)
        {
            if (evHwnd == IntPtr.Zero) return false;
            IntPtr res;
            IntPtr ok = SendMessageTimeout(
                evHwnd,
                WM_USER,
                new IntPtr(EVERYTHING_IPC_IS_DB_LOADED),
                IntPtr.Zero,
                SMTO_ABORTIFHUNG,
                500,
                out res);
            return ok != IntPtr.Zero && res != IntPtr.Zero;
        }

        private static IntPtr FindEverythingWindow()
        {
            IntPtr hwnd = FindWindow("EVERYTHING_TASKBAR_NOTIFICATION", null);
            if (hwnd == IntPtr.Zero)
            {
                hwnd = FindWindow("EVERYTHING_TASKBAR_NOTIFICATION_(1.5a)", null);
            }
            return hwnd;
        }

        public SearchResponse Query(string searchText, uint sortType, bool matchCase, bool regex, bool matchPath, int maxResults, int offset, int seq)
        {
            if (_disposed)
            {
                SearchResponse r = new SearchResponse();
                r.seq = seq;
                r.ok = false;
                r.error = "Disposed";
                r.items = new List<SearchItem>();
                return r;
            }

            QueryWork work = new QueryWork();
            work.searchText = searchText;
            work.sortType = sortType;
            work.matchCase = matchCase;
            work.regex = regex;
            work.matchPath = matchPath;
            work.maxResults = maxResults;
            work.offset = offset;
            work.seq = seq;

            lock (_queueLock)
            {
                _queue.Enqueue(work);
            }
            _signal.Set();

            if (!work.done.Wait(5500))
            {
                SearchResponse timeout = new SearchResponse();
                timeout.seq = seq;
                timeout.ok = false;
                timeout.error = "Everything 查询超时，请重试。";
                timeout.items = new List<SearchItem>();
                return timeout;
            }
            return work.result;
        }

        private void StaWorkerLoop()
        {
            ReplyWindow replyWin = new ReplyWindow();
            try
            {
                while (!_disposed)
                {
                    QueryWork work = null;
                    lock (_queueLock)
                    {
                        while (_queue.Count > 1)
                        {
                            QueryWork skipped = _queue.Dequeue();
                            skipped.result = new SearchResponse { seq = skipped.seq, ok = false, error = "skipped", items = new List<SearchItem>() };
                            skipped.done.Set();
                        }
                        if (_queue.Count > 0) work = _queue.Dequeue();
                    }

                    if (work == null)
                    {
                        _signal.WaitOne(80);
                        try { Application.DoEvents(); } catch { }
                        continue;
                    }

                    try
                    {
                        work.result = ExecuteQueryOnSta(replyWin, work);
                    }
                    catch (Exception ex)
                    {
                        work.result = new SearchResponse { seq = work.seq, ok = false, error = ex.Message, items = new List<SearchItem>() };
                    }
                    finally
                    {
                        work.done.Set();
                    }
                }
            }
            finally
            {
                try { replyWin.DestroyHandle(); } catch { }
            }
        }

        private static SearchResponse ExecuteQueryOnSta(ReplyWindow replyWin, QueryWork work)
        {
            SearchResponse resp = new SearchResponse();
            resp.seq = work.seq;
            resp.items = new List<SearchItem>();

            Stopwatch sw = Stopwatch.StartNew();
            IntPtr evHwnd = FindEverythingWindow();
            if (evHwnd == IntPtr.Zero)
            {
                resp.ok = false;
                resp.error = "未检测到 Everything 正在运行，请先启动 Everything。";
                return resp;
            }

            if (!IsDbLoaded(evHwnd))
            {
                resp.ok = false;
                resp.dbLoading = true;
                resp.error = "内置搜索引擎正在初始化文件索引，请稍候…";
                return resp;
            }

            IntPtr buffer = IntPtr.Zero;
            try
            {
                bool gotReply = false;
                replyWin.OnReply = delegate(IntPtr dataPtr, int dataLen)
                {
                    ParseReply2(dataPtr, dataLen, resp);
                    gotReply = true;
                };

                string q = work.searchText ?? "";
                byte[] strBytes = Encoding.Unicode.GetBytes(q + "\0");
                int headerSize = Marshal.SizeOf(typeof(EVERYTHING_IPC_QUERY2));
                int totalSize = headerSize + strBytes.Length;

                EVERYTHING_IPC_QUERY2 query2 = new EVERYTHING_IPC_QUERY2();
                query2.reply_hwnd = (uint)replyWin.Handle.ToInt64();
                query2.reply_copydata_message = 1;
                query2.search_flags = 0;
                if (work.matchCase) query2.search_flags |= FLAG_MATCH_CASE;
                if (work.regex) query2.search_flags |= FLAG_REGEX;
                if (work.matchPath) query2.search_flags |= FLAG_MATCH_PATH;
                query2.offset = (uint)(work.offset < 0 ? 0 : work.offset);
                query2.max_results = (uint)(work.maxResults <= 0 ? 120 : work.maxResults);
                query2.request_flags = REQUEST_FILE_NAME | REQUEST_PATH | REQUEST_SIZE | REQUEST_DATE_MODIFIED;
                query2.sort_type = work.sortType;

                buffer = Marshal.AllocHGlobal(totalSize);
                Marshal.StructureToPtr(query2, buffer, false);
                Marshal.Copy(strBytes, 0, new IntPtr(buffer.ToInt64() + headerSize), strBytes.Length);

                COPYDATASTRUCT cds = new COPYDATASTRUCT();
                cds.dwData = new IntPtr(EVERYTHING_IPC_COPYDATA_QUERY2W);
                cds.cbData = totalSize;
                cds.lpData = buffer;

                IntPtr sendResult;
                IntPtr ok = SendMessageTimeout(
                    evHwnd,
                    WM_COPYDATA,
                    replyWin.Handle,
                    ref cds,
                    SMTO_ABORTIFHUNG,
                    4000,
                    out sendResult);

                if (ok == IntPtr.Zero)
                {
                    resp.ok = false;
                    resp.error = "Everything 响应超时，可能正在重建索引。";
                    return resp;
                }

                int spin = 0;
                while (!gotReply && spin++ < 250)
                {
                    Application.DoEvents();
                    if (gotReply) break;
                    Thread.Sleep(2);
                }

                sw.Stop();
                resp.elapsedMs = sw.ElapsedMilliseconds;
                resp.ok = gotReply;
                if (!gotReply)
                {
                    resp.error = "未收到 Everything 回复（请确认 Everything 正常运行）。";
                }
                return resp;
            }
            catch (Exception ex)
            {
                resp.ok = false;
                resp.error = "查询异常: " + ex.Message;
                return resp;
            }
            finally
            {
                replyWin.OnReply = null;
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            }
        }

        private static void ParseReply2(IntPtr basePtr, int totalBytes, SearchResponse resp)
        {
            int listHeaderSize = Marshal.SizeOf(typeof(EVERYTHING_IPC_LIST2));
            if (basePtr == IntPtr.Zero || totalBytes < listHeaderSize) return;

            EVERYTHING_IPC_LIST2 list2 = (EVERYTHING_IPC_LIST2)Marshal.PtrToStructure(basePtr, typeof(EVERYTHING_IPC_LIST2));
            resp.totalCount = list2.totitems;

            int itemStructSize = Marshal.SizeOf(typeof(EVERYTHING_IPC_ITEM2));
            long baseAddr = basePtr.ToInt64();
            long endAddr = baseAddr + totalBytes;

            uint count = list2.numitems;
            if (count > 500) count = 500;

            for (uint i = 0; i < count; i++)
            {
                long itemPtrAddr = baseAddr + listHeaderSize + (i * itemStructSize);
                if (itemPtrAddr + itemStructSize > endAddr) break;

                EVERYTHING_IPC_ITEM2 item2 = (EVERYTHING_IPC_ITEM2)Marshal.PtrToStructure(new IntPtr(itemPtrAddr), typeof(EVERYTHING_IPC_ITEM2));
                long cursor = baseAddr + item2.data_offset;

                // IPC2 field order matches request_flags bit order:
                // 1. FILE_NAME (uint32 charLen + UTF16 chars + null)
                // 2. PATH (uint32 charLen + UTF16 chars + null)
                // 3. SIZE (int64)
                // 4. DATE_MODIFIED (FILETIME int64)
                string fileName = ReadLengthPrefixedUnicode(ref cursor, endAddr);
                if (string.IsNullOrEmpty(fileName)) continue;
                string filePath = ReadLengthPrefixedUnicode(ref cursor, endAddr);

                long fileSize = -1;
                if (cursor + 8 <= endAddr)
                {
                    fileSize = Marshal.ReadInt64(new IntPtr(cursor));
                    cursor += 8;
                }

                long modifiedMs = 0;
                if (cursor + 8 <= endAddr)
                {
                    long ft = Marshal.ReadInt64(new IntPtr(cursor));
                    cursor += 8;
                    if (ft > 0 && ft != -1)
                    {
                        try
                        {
                            DateTime dt = DateTime.FromFileTimeUtc(ft);
                            modifiedMs = (long)(dt - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                        }
                        catch { }
                    }
                }

                bool isFolder = (item2.flags & (ITEM_FOLDER_FLAG | ITEM_DRIVE_FLAG)) != 0;
                string fullPath;
                if (string.IsNullOrEmpty(filePath))
                {
                    fullPath = fileName;
                }
                else if (filePath.EndsWith("\\"))
                {
                    fullPath = filePath + fileName;
                }
                else
                {
                    fullPath = filePath + "\\" + fileName;
                }

                string ext = "";
                if (!isFolder && !string.IsNullOrEmpty(fileName))
                {
                    int dot = fileName.LastIndexOf('.');
                    if (dot > 0 && dot < fileName.Length - 1)
                    {
                        ext = fileName.Substring(dot + 1).ToLowerInvariant();
                    }
                }

                SearchItem si = new SearchItem();
                si.name = fileName;
                si.path = filePath;
                si.fullPath = fullPath;
                si.isFolder = isFolder;
                si.size = isFolder ? -1 : fileSize;
                si.modifiedMs = modifiedMs;
                si.ext = ext;
                resp.items.Add(si);
            }
        }

        private static string ReadLengthPrefixedUnicode(ref long cursor, long endAddr)
        {
            if (cursor + 4 > endAddr) return "";
            int charLen = Marshal.ReadInt32(new IntPtr(cursor));
            cursor += 4;
            if (charLen < 0) return "";
            long byteLen = (long)charLen * 2;
            if (cursor + byteLen > endAddr) return "";
            string s = Marshal.PtrToStringUni(new IntPtr(cursor), charLen);
            cursor += byteLen + 2;
            return s;
        }

        public void Dispose()
        {
            _disposed = true;
            _signal.Set();
        }
    }
}
