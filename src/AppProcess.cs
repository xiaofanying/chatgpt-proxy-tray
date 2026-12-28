using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ChatGptProxyTray
{
    internal enum ProcessKind
    {
        Unknown,
        ChatGpt,
        Codex,
        Helper,
        BrowserBridge,
        Skydive
    }

    internal sealed class ProcEntry
    {
        public int Pid;
        public int ParentPid;
        public string Name = "";
        public string CommandLine = "";
        public DateTime StartTime;
        public ProcessKind Kind;
    }

    internal enum AppState
    {
        NotRunning,
        Proxied,
        ProxiedOtherPort,
        Unproxied
    }

    internal static class AppProcess
    {
        private sealed class ProcCacheItem
        {
            public int ParentPid;
            public string Name = "";
            public string CommandLine = "";
            public DateTime StartTime;
            public ProcessKind Kind;
        }

        private sealed class LiveProcInfo
        {
            public string Name = "";
            public DateTime StartTime;
        }

        private static readonly object CacheSync = new object();
        private static readonly Dictionary<int, ProcCacheItem> ProcCache = new Dictionary<int, ProcCacheItem>();
        private static readonly int SelfPid = Process.GetCurrentProcess().Id;
        private static readonly int SelfSessionId = Process.GetCurrentProcess().SessionId;
        private static readonly HashSet<string> HelperProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "node", "node_repl", "rg", "extension-host", "dictation-ducking",
            "winpty-agent", "chrome_proxy", "chrome_pwa_launcher"
        };

        // 候选名称：ChatGPT 桌面版、codex 相关进程，以及 ChatGPT 运行时可能拉起的辅助进程。
        // 是否真正属于 ChatGPT 由 SelectOwnedProcesses 结合进程树判断；排除本工具自身与
        // Session 0 常驻的 Windows 系统沙箱服务（codex-windows-sandbox-service.exe 等）。
        public static bool IsTargetProcessName(string name)
        {
            return GetCandidateKind(name).HasValue;
        }

        public static bool IsChatGptProcessName(string name)
        {
            string lower = NormalizeName(name);
            if (lower.Length == 0) return false;
            if (lower.StartsWith("chatgptproxytray", StringComparison.Ordinal)) return false;
            if (lower == "chatgpt-windows-sandbox-service" || lower == "chatgpt-windows-sandbox-setup") return false;
            return lower == "chatgpt" ||
                   lower.StartsWith("chatgpt-", StringComparison.Ordinal) ||
                   lower.StartsWith("chatgpt_", StringComparison.Ordinal);
        }

        public static bool IsCodexProcessName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string lower = NormalizeName(name);
            if (lower == "codex-windows-sandbox-service" || lower == "codex-windows-sandbox-setup") return false;
            return lower == "codex" ||
                   lower.StartsWith("codex-", StringComparison.Ordinal) ||
                   lower.StartsWith("codex_", StringComparison.Ordinal);
        }

        // 由浏览器扩展按需拉起的本地桥接进程，不代表 ChatGPT 应用本身正在运行
        private static bool IsBrowserBridgeName(string name)
        {
            return NormalizeName(name) == "codex-chrome-native-host";
        }

        private static bool IsHelperProcessName(string name)
        {
            return HelperProcessNames.Contains(NormalizeName(name));
        }

        public static bool IsSkydiveProcessName(string name)
        {
            return NormalizeName(name) == "skydive";
        }

        private static ProcessKind? GetCandidateKind(string name)
        {
            string lower = NormalizeName(name);
            if (lower.Length == 0) return null;
            if (lower.StartsWith("chatgptproxytray", StringComparison.Ordinal)) return null;
            if (lower == "codex-windows-sandbox-service" || lower == "codex-windows-sandbox-setup") return null;
            if (IsChatGptProcessName(lower)) return ProcessKind.ChatGpt;
            if (IsCodexProcessName(lower))
            {
                if (IsBrowserBridgeName(lower)) return ProcessKind.BrowserBridge;
                return lower == "codex" ? ProcessKind.Codex : ProcessKind.Helper;
            }
            if (IsHelperProcessName(lower)) return ProcessKind.Helper;
            return null;
        }

        private static string NormalizeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string trimmed = name.Trim();
            int slash = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
            if (slash >= 0 && slash < trimmed.Length - 1) trimmed = trimmed.Substring(slash + 1);
            string lower = trimmed.ToLowerInvariant();
            if (lower.EndsWith(".exe", StringComparison.Ordinal))
            {
                lower = lower.Substring(0, lower.Length - 4);
            }
            return lower;
        }

        public static List<ProcEntry> Query()
        {
            List<ProcEntry> ignored;
            return QueryWithUnclassified(out ignored);
        }

        // 同时返回当前 ChatGPT 进程树中“不属于已知类别”的子进程，便于发现新版本
        // 新增的辅助进程（例如新的 node/REPL/工具宿主），避免它们悄悄绕过代理验证。
        public static List<ProcEntry> QueryWithUnclassified(out List<ProcEntry> unclassified)
        {
            unclassified = new List<ProcEntry>();
            Dictionary<int, ProcEntry> snapshot;
            TrySnapshotProcessTree(out snapshot);
            Dictionary<int, LiveProcInfo> live = new Dictionary<int, LiveProcInfo>();
            List<ProcEntry> allProcs = new List<ProcEntry>();
            Process[] all = null;
            try
            {
                all = Process.GetProcesses();
                for (int i = 0; i < all.Length; i++)
                {
                    Process process = all[i];
                    try
                    {
                        int pid = process.Id;
                        if (pid == SelfPid) continue;
                        // 仅管理当前用户桌面会话中的进程，自动跳过 Session 0 系统服务和其他用户会话
                        if (process.SessionId != SelfSessionId) continue;
                        string procName = process.ProcessName;
                        DateTime startTime = SafeGetStartTime(process);
                        ProcEntry allEntry = new ProcEntry();
                        allEntry.Pid = pid;
                        allEntry.Name = procName + ".exe";
                        allEntry.StartTime = startTime;
                        ProcEntry snap;
                        if (snapshot.TryGetValue(pid, out snap))
                        {
                            allEntry.ParentPid = snap.ParentPid;
                            if (!string.IsNullOrEmpty(snap.Name)) allEntry.Name = snap.Name;
                        }
                        allProcs.Add(allEntry);
                        if (!GetCandidateKind(allEntry.Name).HasValue) continue;
                        LiveProcInfo info = new LiveProcInfo();
                        info.Name = allEntry.Name;
                        info.StartTime = startTime;
                        live[pid] = info;
                    }
                    catch
                    {
                    }
                    finally
                    {
                        try { process.Dispose(); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("枚举进程失败: " + ex.Message);
                return QueryWmiFallback(out unclassified);
            }

            if (live.Count == 0)
            {
                lock (CacheSync)
                {
                    ProcCache.Clear();
                }
                return new List<ProcEntry>();
            }

            List<int> missingPids = new List<int>();
            lock (CacheSync)
            {
                // 清理已退出或 PID 被复用的旧缓存项
                List<int> stale = new List<int>();
                foreach (KeyValuePair<int, ProcCacheItem> pair in ProcCache)
                {
                    LiveProcInfo liveInfo;
                    if (!live.TryGetValue(pair.Key, out liveInfo) ||
                        !string.Equals(pair.Value.Name, liveInfo.Name, StringComparison.OrdinalIgnoreCase) ||
                        !StartTimesCompatible(pair.Value.StartTime, liveInfo.StartTime))
                    {
                        stale.Add(pair.Key);
                    }
                }
                for (int i = 0; i < stale.Count; i++) ProcCache.Remove(stale[i]);

                foreach (KeyValuePair<int, LiveProcInfo> pair in live)
                {
                    if (!ProcCache.ContainsKey(pair.Key)) missingPids.Add(pair.Key);
                }
            }

            if (missingPids.Count > 0)
            {
                FetchMissingFromWmi(missingPids);
                lock (CacheSync)
                {
                    for (int i = 0; i < missingPids.Count; i++)
                    {
                        ProcCacheItem cached;
                        LiveProcInfo info;
                        if (ProcCache.TryGetValue(missingPids[i], out cached) &&
                            cached.StartTime == DateTime.MinValue &&
                            live.TryGetValue(missingPids[i], out info))
                        {
                            cached.StartTime = info.StartTime;
                        }
                    }
                }
            }

            List<ProcEntry> result = new List<ProcEntry>(live.Count);
            List<ProcEntry> candidates = new List<ProcEntry>(live.Count);
            Dictionary<int, ProcEntry> allByPid = new Dictionary<int, ProcEntry>();
            for (int i = 0; i < allProcs.Count; i++)
            {
                if (!allByPid.ContainsKey(allProcs[i].Pid)) allByPid.Add(allProcs[i].Pid, allProcs[i]);
            }
            lock (CacheSync)
            {
                foreach (KeyValuePair<int, LiveProcInfo> pair in live)
                {
                    ProcEntry entry = new ProcEntry();
                    entry.Pid = pair.Key;
                    ProcCacheItem cached;
                    if (ProcCache.TryGetValue(pair.Key, out cached))
                    {
                        entry.ParentPid = cached.ParentPid;
                        entry.Name = string.IsNullOrEmpty(cached.Name) ? pair.Value.Name : cached.Name;
                        entry.CommandLine = cached.CommandLine;
                        entry.StartTime = cached.StartTime != DateTime.MinValue ? cached.StartTime : pair.Value.StartTime;
                        entry.Kind = cached.Kind;
                    }
                    else
                    {
                        entry.Name = pair.Value.Name;
                        entry.CommandLine = "";
                        entry.StartTime = pair.Value.StartTime;
                    }
                    ProcEntry liveEntry;
                    if (allByPid.TryGetValue(pair.Key, out liveEntry) && liveEntry.ParentPid > 0)
                    {
                        entry.ParentPid = liveEntry.ParentPid;
                    }
                    candidates.Add(entry);
                }
            }

            result = SelectOwnedProcesses(candidates, allProcs);
            unclassified = CollectUnclassifiedProcesses(allProcs, result);
            lock (CacheSync)
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    ProcCacheItem cached;
                    if (ProcCache.TryGetValue(candidates[i].Pid, out cached)) cached.Kind = candidates[i].Kind;
                }
            }
            return result;
        }

        public static List<ProcEntry> CollectUnclassifiedProcesses(List<ProcEntry> allProcesses, List<ProcEntry> owned)
        {
            List<ProcEntry> result = new List<ProcEntry>();
            if (allProcesses == null || allProcesses.Count == 0) return result;
            HashSet<int> ownedPids = new HashSet<int>();
            if (owned != null)
            {
                for (int i = 0; i < owned.Count; i++)
                {
                    if (owned[i] != null) ownedPids.Add(owned[i].Pid);
                }
            }
            for (int i = 0; i < allProcesses.Count; i++)
            {
                ProcEntry entry = allProcesses[i];
                if (entry == null || entry.Pid == SelfPid || ownedPids.Contains(entry.Pid)) continue;
                if (IsSkydiveProcessName(entry.Name) || IsChatGptProcessName(entry.Name)) continue;
                // 已知候选进程若未通过归属校验，不当成“新辅助进程”重复报告
                if (GetCandidateKind(entry.Name).HasValue) continue;
                if (!HasChatGptAncestor(entry, allProcesses)) continue;
                result.Add(entry);
            }
            result.Sort(delegate(ProcEntry left, ProcEntry right) { return left.Pid.CompareTo(right.Pid); });
            return result;
        }

        // 诊断时按需补全命令行；普通状态轮询不调用，避免频繁 WMI 查询拖慢托盘刷新
        public static void FillCommandLines(List<ProcEntry> processes)
        {
            if (processes == null || processes.Count == 0) return;
            const int batchSize = 32;
            for (int offset = 0; offset < processes.Count; offset += batchSize)
            {
                int count = Math.Min(batchSize, processes.Count - offset);
                StringBuilder query = new StringBuilder("SELECT ProcessId, CommandLine FROM Win32_Process WHERE ");
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) query.Append(" OR ");
                    query.Append("ProcessId=").Append(processes[offset + i].Pid.ToString(CultureInfo.InvariantCulture));
                }
                try
                {
                    using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(query.ToString()))
                    {
                        using (ManagementObjectCollection results = searcher.Get())
                        {
                            foreach (ManagementObject item in results)
                            {
                                using (item)
                                {
                                    int pid = Convert.ToInt32(item["ProcessId"], CultureInfo.InvariantCulture);
                                    string commandLine = Convert.ToString(item["CommandLine"]) ?? "";
                                    for (int i = 0; i < processes.Count; i++)
                                    {
                                        if (processes[i].Pid == pid)
                                        {
                                            processes[i].CommandLine = commandLine;
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("WMI 查询未归类进程命令行失败: " + ex.Message);
                }
            }
        }

        private static bool TrySnapshotProcessTree(out Dictionary<int, ProcEntry> entries)
        {
            entries = new Dictionary<int, ProcEntry>();
            IntPtr snapshot = NativeMethods.CreateToolhelp32Snapshot(0x00000002, 0);
            if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return false;
            try
            {
                PROCESSENTRY32W native = new PROCESSENTRY32W();
                native.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W));
                bool ok = NativeMethods.Process32FirstW(snapshot, ref native);
                while (ok)
                {
                    ProcEntry entry = new ProcEntry();
                    entry.Pid = (int)native.th32ProcessID;
                    entry.ParentPid = (int)native.th32ParentProcessID;
                    entry.Name = native.szExeFile ?? "";
                    if (!entries.ContainsKey(entry.Pid)) entries.Add(entry.Pid, entry);
                    native.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W));
                    ok = NativeMethods.Process32NextW(snapshot, ref native);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("枚举进程树失败: " + ex.Message);
            }
            finally
            {
                try { NativeMethods.CloseHandle(snapshot); } catch { }
            }
            return entries.Count > 0;
        }

        // 判断进程是否位于某个 ChatGPT* 进程的子树中。父 PID 可能被复用，
        // 因此沿父链向上时必须校验父进程的启动时间不晚于子进程。
        public static bool HasChatGptAncestor(ProcEntry entry, List<ProcEntry> allProcesses)
        {
            if (entry == null || allProcesses == null || entry.ParentPid <= 0) return false;
            Dictionary<int, ProcEntry> byPid = new Dictionary<int, ProcEntry>();
            for (int i = 0; i < allProcesses.Count; i++)
            {
                if (!byPid.ContainsKey(allProcesses[i].Pid)) byPid.Add(allProcesses[i].Pid, allProcesses[i]);
            }
            HashSet<int> visited = new HashSet<int>();
            int currentPid = entry.ParentPid;
            ProcEntry child = entry;
            for (int depth = 0; depth < 64; depth++)
            {
                if (currentPid <= 0 || currentPid == entry.Pid || !visited.Add(currentPid)) return false;
                ProcEntry parent;
                if (!byPid.TryGetValue(currentPid, out parent)) return false;
                if (parent.StartTime != DateTime.MinValue &&
                    child.StartTime != DateTime.MinValue &&
                    parent.StartTime > child.StartTime.AddSeconds(2))
                {
                    return false;
                }
                if (IsChatGptProcessName(parent.Name)) return true;
                child = parent;
                currentPid = parent.ParentPid;
            }
            return false;
        }

        // 从候选进程中筛出归属于 ChatGPT 的进程：
        // ChatGPT* 本身直接纳入；codex 与辅助进程必须位于 ChatGPT 进程树中。
        // 已缓存的 Codex/Helper 在父进程先退出时继续保留，避免主进程退出瞬间漏掉孤儿。
        public static List<ProcEntry> SelectOwnedProcesses(List<ProcEntry> candidates, List<ProcEntry> allProcesses)
        {
            List<ProcEntry> owned = new List<ProcEntry>();
            if (candidates == null) return owned;
            for (int i = 0; i < candidates.Count; i++)
            {
                ProcEntry entry = candidates[i];
                if (entry == null) continue;
                ProcessKind? baseKind = GetCandidateKind(entry.Name);
                if (!baseKind.HasValue) continue;
                ProcessKind kind = baseKind.Value;
                if (kind == ProcessKind.ChatGpt)
                {
                    entry.Kind = kind;
                    owned.Add(entry);
                    continue;
                }
                if (kind == ProcessKind.BrowserBridge)
                {
                    entry.Kind = ProcessKind.Unknown;
                    continue;
                }
                if (HasChatGptAncestor(entry, allProcesses))
                {
                    entry.Kind = kind;
                    owned.Add(entry);
                    continue;
                }
                if ((kind == ProcessKind.Codex && entry.Kind == ProcessKind.Codex) ||
                    (kind == ProcessKind.Helper && entry.Kind == ProcessKind.Helper))
                {
                    // 运行时归属已经确认过，保留缓存归属。
                    owned.Add(entry);
                    continue;
                }
                entry.Kind = ProcessKind.Unknown;
            }
            return owned;
        }

        public static List<ProcEntry> QuerySkydive()
        {
            List<ProcEntry> list = new List<ProcEntry>();
            Process[] all = null;
            try
            {
                all = Process.GetProcesses();
                for (int i = 0; i < all.Length; i++)
                {
                    Process process = all[i];
                    try
                    {
                        int pid = process.Id;
                        if (pid == SelfPid) continue;
                        if (process.SessionId != SelfSessionId) continue;
                        if (!IsSkydiveProcessName(process.ProcessName)) continue;
                        ProcEntry entry = new ProcEntry();
                        entry.Pid = pid;
                        entry.Name = process.ProcessName + ".exe";
                        entry.StartTime = SafeGetStartTime(process);
                        entry.Kind = ProcessKind.Skydive;
                        list.Add(entry);
                    }
                    catch
                    {
                    }
                    finally
                    {
                        try { process.Dispose(); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("枚举 Skydive 进程失败: " + ex.Message);
            }
            return list;
        }

        private static DateTime SafeGetStartTime(Process process)
        {
            try
            {
                return process.StartTime;
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        private static DateTime SafeGetStartTime(int pid)
        {
            try
            {
                using (Process process = Process.GetProcessById(pid))
                {
                    return SafeGetStartTime(process);
                }
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        private static bool StartTimesCompatible(DateTime cached, DateTime live)
        {
            if (cached == DateTime.MinValue || live == DateTime.MinValue) return true;
            return Math.Abs((cached - live).TotalSeconds) <= 2;
        }

        private static void FetchMissingFromWmi(List<int> pids)
        {
            const int batchSize = 32;
            for (int offset = 0; offset < pids.Count; offset += batchSize)
            {
                int count = Math.Min(batchSize, pids.Count - offset);
                StringBuilder query = new StringBuilder("SELECT ProcessId, ParentProcessId, Name, CommandLine FROM Win32_Process WHERE ");
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) query.Append(" OR ");
                    query.Append("ProcessId=").Append(pids[offset + i].ToString(CultureInfo.InvariantCulture));
                }

                try
                {
                    using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(query.ToString()))
                    {
                        using (ManagementObjectCollection results = searcher.Get())
                        {
                            foreach (ManagementObject item in results)
                            {
                                using (item)
                                {
                                    int pid = Convert.ToInt32(item["ProcessId"], CultureInfo.InvariantCulture);
                                    object parent = item["ParentProcessId"];
                                    ProcCacheItem cached = new ProcCacheItem();
                                    cached.ParentPid = parent == null ? 0 : Convert.ToInt32(parent, CultureInfo.InvariantCulture);
                                    cached.Name = Convert.ToString(item["Name"]) ?? "";
                                    cached.CommandLine = Convert.ToString(item["CommandLine"]) ?? "";
                                    lock (CacheSync)
                                    {
                                        ProcCache[pid] = cached;
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("WMI 按需查询命令行失败: " + ex.Message);
                }
            }
        }

        private static List<ProcEntry> QueryWmiFallback(out List<ProcEntry> unclassified)
        {
            unclassified = new List<ProcEntry>();
            List<ProcEntry> candidates = new List<ProcEntry>();
            List<ProcEntry> allProcs = new List<ProcEntry>();
            try
            {
                const string queryText =
                    "SELECT ProcessId, ParentProcessId, SessionId, Name, CommandLine FROM Win32_Process";
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(queryText))
                {
                    using (ManagementObjectCollection results = searcher.Get())
                    {
                        foreach (ManagementObject item in results)
                        {
                            using (item)
                            {
                                int pid = Convert.ToInt32(item["ProcessId"], CultureInfo.InvariantCulture);
                                object sessionObj = item["SessionId"];
                                int sessionId = sessionObj == null ? -1 : Convert.ToInt32(sessionObj, CultureInfo.InvariantCulture);
                                string name = Convert.ToString(item["Name"]) ?? "";
                                if (pid == SelfPid || sessionId != SelfSessionId || string.IsNullOrEmpty(name)) continue;
                                ProcEntry entry = new ProcEntry();
                                entry.Pid = pid;
                                object parent = item["ParentProcessId"];
                                entry.ParentPid = parent == null ? 0 : Convert.ToInt32(parent, CultureInfo.InvariantCulture);
                                entry.Name = name;
                                entry.CommandLine = Convert.ToString(item["CommandLine"]) ?? "";
                                ProcessKind? kind = GetCandidateKind(name);
                                if (!kind.HasValue) entry.StartTime = DateTime.MinValue;
                                else entry.StartTime = SafeGetStartTime(pid);
                                allProcs.Add(entry);
                                if (kind.HasValue) candidates.Add(entry);
                            }
                        }
                    }
                }
                List<ProcEntry> owned = SelectOwnedProcesses(candidates, allProcs);
                unclassified = CollectUnclassifiedProcesses(allProcs, owned);
                lock (CacheSync)
                {
                    ProcCache.Clear();
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        ProcEntry entry = candidates[i];
                        ProcCacheItem cached = new ProcCacheItem();
                        cached.ParentPid = entry.ParentPid;
                        cached.Name = entry.Name;
                        cached.CommandLine = entry.CommandLine;
                        cached.StartTime = entry.StartTime;
                        cached.Kind = entry.Kind;
                        ProcCache[entry.Pid] = cached;
                    }
                }
                return owned;
            }
            catch (Exception ex)
            {
                Log.Warn("WMI 进程查询失败: " + ex.Message);
            }
            return new List<ProcEntry>();
        }

        public static ProcEntry FindMain(List<ProcEntry> processes)
        {
            if (processes == null || processes.Count == 0) return null;

            ProcEntry rootChatGpt = FindRootByName(processes, "ChatGPT.exe");
            if (rootChatGpt != null) return rootChatGpt;

            for (int i = 0; i < processes.Count; i++)
            {
                if (string.Equals(processes[i].Name, "ChatGPT.exe", StringComparison.OrdinalIgnoreCase)) return processes[i];
            }

            ProcEntry rootCodex = FindRootByName(processes, "codex.exe");
            if (rootCodex != null) return rootCodex;

            for (int i = 0; i < processes.Count; i++)
            {
                if (!IsBrowserBridgeName(processes[i].Name)) return processes[i];
            }
            return null;
        }

        private static ProcEntry FindRootByName(List<ProcEntry> processes, string targetName)
        {
            List<ProcEntry> candidates = new List<ProcEntry>();
            for (int i = 0; i < processes.Count; i++)
            {
                ProcEntry entry = processes[i];
                if (!string.Equals(entry.Name, targetName, StringComparison.OrdinalIgnoreCase)) continue;
                candidates.Add(entry);
            }
            if (candidates.Count == 0) return null;

            // Chromium 的主进程没有 --type=，renderer/utility/gpu/crashpad 等子进程都带 --type=。
            // 仅凭“父 PID 不在目标进程集合里”判断根进程并不可靠：启动器退出后，
            // 它的 PID 可能在 ChatGPT 运行期间被自己的子进程复用，于是主进程的 ParentPid
            // 恰好指向集合内的子进程，真正的根反而被排除，工具会误把 utility 子进程当成主进程。
            for (int i = 0; i < candidates.Count; i++)
            {
                ProcEntry entry = candidates[i];
                if (HasChromiumTypeSwitch(entry.CommandLine)) continue;
                if (!HasLiveParent(entry, processes)) return entry;
            }

            // WMI 命令行暂时缺失或父 PID 无法判定时，优先选择带代理参数且不是 Chromium 子进程的实例。
            for (int i = 0; i < candidates.Count; i++)
            {
                ProcEntry entry = candidates[i];
                if (HasChromiumTypeSwitch(entry.CommandLine)) continue;
                if (!string.IsNullOrEmpty(ProxyProfile.ExtractProxyServer(entry.CommandLine))) return entry;
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                ProcEntry entry = candidates[i];
                if (!HasChromiumTypeSwitch(entry.CommandLine)) return entry;
            }

            // 兼容旧逻辑：找不到无 --type= 的实例时，退回“父 PID 不在集合内”的判断。
            for (int i = 0; i < candidates.Count; i++)
            {
                ProcEntry entry = candidates[i];
                if (!HasLiveParent(entry, processes)) return entry;
            }
            return null;
        }

        private static bool HasChromiumTypeSwitch(string commandLine)
        {
            if (string.IsNullOrEmpty(commandLine)) return false;
            return (" " + commandLine).IndexOf(" --type=", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool HasLiveParent(ProcEntry entry, List<ProcEntry> processes)
        {
            if (entry == null || processes == null) return false;
            for (int i = 0; i < processes.Count; i++)
            {
                ProcEntry candidateParent = processes[i];
                if (candidateParent.Pid != entry.ParentPid || candidateParent.Pid == entry.Pid) continue;
                if (entry.StartTime != DateTime.MinValue &&
                    candidateParent.StartTime != DateTime.MinValue &&
                    candidateParent.StartTime > entry.StartTime.AddSeconds(2))
                {
                    // 父进程不可能晚于子进程创建；说明该 ParentPid 已被更年轻的目标进程复用。
                    return false;
                }
                return true;
            }
            return false;
        }

        public static AppState Evaluate(List<ProcEntry> processes, string expectedProxyUrl, out string detectedProxyUrl, out ProcEntry main)
        {
            detectedProxyUrl = "";
            main = FindMain(processes);
            if (processes == null || processes.Count == 0 || main == null) return AppState.NotRunning;
            detectedProxyUrl = ProxyProfile.ExtractProxyServer(main.CommandLine);
            if (string.IsNullOrEmpty(detectedProxyUrl)) return AppState.Unproxied;
            if (string.Equals(detectedProxyUrl, expectedProxyUrl, StringComparison.OrdinalIgnoreCase)) return AppState.Proxied;
            return AppState.ProxiedOtherPort;
        }

        // 过滤出参与生命周期管理（启动冲突检测 / 关闭 / 重启）的进程，
        // 排除由浏览器扩展拉起的本地桥接进程（codex-chrome-native-host.exe）。
        public static List<ProcEntry> FilterLifecycleProcesses(List<ProcEntry> processes)
        {
            List<ProcEntry> result = new List<ProcEntry>();
            if (processes == null) return result;
            for (int i = 0; i < processes.Count; i++)
            {
                if (!IsBrowserBridgeName(processes[i].Name)) result.Add(processes[i]);
            }
            return result;
        }

        public static bool CloseAll(List<ProcEntry> processes, int timeoutMs)
        {
            List<ProcEntry> targets = FilterLifecycleProcesses(processes);
            if (targets.Count == 0) return true;
            Stopwatch stopwatch = Stopwatch.StartNew();

            // 1) 枚举所有可见窗口并逐个发 WM_CLOSE。ChatGPT 是 Electron，
            //    主窗口之外还有若干辅助窗口，全部收到关闭消息才会干净退出；
            //    以前只对 MainWindowHandle 调用 CloseMainWindow，常常拿不到句柄而空等 10 秒。
            HashSet<int> pids = new HashSet<int>();
            for (int i = 0; i < targets.Count; i++) pids.Add(targets[i].Pid);
            ProcEntry main = FindMain(targets);
            int rootPid = main != null ? main.Pid : targets[0].Pid;
            int windows = CloseAppWindows(pids, true);
            if (windows == 0)
            {
                // 窗口隐藏/最小化到托盘时，尝试向根进程的隐藏顶层窗口或主窗口发送关闭信号
                HashSet<int> rootSet = new HashSet<int>();
                rootSet.Add(rootPid);
                windows = CloseAppWindows(rootSet, false);
                if (windows == 0) TryCloseMainWindow(rootPid);
            }
            Log.Info("已向 " + windows + " 个窗口发送 WM_CLOSE（相关进程 " + targets.Count + " 个，根进程 pid=" + rootPid + "）");

            // 2) 轮询等待。只要"根进程退出"或"所有可见窗口消失"，就说明用户侧已经关闭，
            //    给子进程最多 2 秒收尾时间（每 200ms 轮询，提前退完即返回），超时后强制清理。
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (FilterLifecycleProcesses(Query()).Count == 0)
                {
                    Log.Info("ChatGPT 已关闭，耗时 " + stopwatch.ElapsedMilliseconds + " ms");
                    return true;
                }

                bool rootAlive = ProcessExists(rootPid);
                bool windowAlive = HasVisibleWindows(pids);
                if (!rootAlive || !windowAlive)
                {
                    Log.Info("主窗口/根进程已结束（根进程存活=" + rootAlive + "，可见窗口=" + windowAlive + "），等待收尾");
                    if (WaitForExit(2000))
                    {
                        Log.Info("关闭完成: True，耗时 " + stopwatch.ElapsedMilliseconds + " ms");
                        return true;
                    }
                    List<ProcEntry> rest = FilterLifecycleProcesses(Query());
                    if (rest.Count > 0)
                    {
                        HashSet<int> restPids = new HashSet<int>();
                        for (int i = 0; i < rest.Count; i++) restPids.Add(rest[i].Pid);
                        CloseAppWindows(restPids, true);
                        Log.Info("强制清理残留子进程 " + rest.Count + " 个");
                        KillAll(rest);
                        WaitForExit(500);
                    }
                    bool finished = FilterLifecycleProcesses(Query()).Count == 0;
                    Log.Info("关闭完成: " + finished + "，耗时 " + stopwatch.ElapsedMilliseconds + " ms");
                    return finished;
                }
                Thread.Sleep(200);
            }

            // 3) 兜底：对残留窗口再补发一次 WM_CLOSE，然后强杀
            List<ProcEntry> remaining = FilterLifecycleProcesses(Query());
            if (remaining.Count > 0)
            {
                HashSet<int> remainingPids = new HashSet<int>();
                for (int i = 0; i < remaining.Count; i++) remainingPids.Add(remaining[i].Pid);
                CloseAppWindows(remainingPids, true);
            }
            Log.Warn("优雅关闭超时，强制结束 ChatGPT 进程（剩余 " + remaining.Count + " 个）");
            KillAll(remaining);
            WaitForExit(600);
            bool done = FilterLifecycleProcesses(Query()).Count == 0;
            Log.Info("强制关闭完成: " + done + "，耗时 " + stopwatch.ElapsedMilliseconds + " ms");
            return done;
        }

        private static bool WaitForExit(int maxWaitMs)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(maxWaitMs);
            while (DateTime.UtcNow < end)
            {
                if (FilterLifecycleProcesses(Query()).Count == 0) return true;
                Thread.Sleep(200);
            }
            return FilterLifecycleProcesses(Query()).Count == 0;
        }

        private static void TryCloseMainWindow(int pid)
        {
            try
            {
                using (Process process = Process.GetProcessById(pid))
                {
                    process.CloseMainWindow();
                }
            }
            catch
            {
            }
        }

        private static bool ProcessExists(int pid)
        {
            try
            {
                using (Process process = Process.GetProcessById(pid))
                {
                    return !process.HasExited;
                }
            }
            catch
            {
                return false;
            }
        }

        // 是否还有属于目标进程的可见顶层窗口。
        public static bool HasVisibleWindows(HashSet<int> pids)
        {
            bool found = false;
            try
            {
                NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    if (found) return false;
                    try
                    {
                        if (!NativeMethods.IsWindowVisible(hWnd)) return true;
                        uint pid;
                        NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                        if (pid != 0 && pids.Contains((int)pid)) found = true;
                    }
                    catch
                    {
                    }
                    return !found;
                }, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Log.Warn("枚举窗口失败: " + ex.Message);
            }
            return found;
        }

        // 给属于目标进程的顶层窗口发送 WM_CLOSE。
        public static int CloseAppWindows(HashSet<int> pids, bool visibleOnly)
        {
            int sent = 0;
            try
            {
                NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    try
                    {
                        if (visibleOnly && !NativeMethods.IsWindowVisible(hWnd)) return true;
                        uint pid;
                        NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                        if (pid == 0 || !pids.Contains((int)pid)) return true;
                        if (NativeMethods.PostMessage(hWnd, 0x0010, IntPtr.Zero, IntPtr.Zero)) sent++;
                    }
                    catch
                    {
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Log.Warn("枚举窗口失败: " + ex.Message);
            }
            return sent;
        }

        public static void KillAll(List<ProcEntry> processes)
        {
            for (int i = 0; i < processes.Count; i++)
            {
                try
                {
                    using (Process process = Process.GetProcessById(processes[i].Pid))
                    {
                        if (process.HasExited) continue;
                        process.Kill();
                    }
                }
                catch (ArgumentException)
                {
                    // 进程已自行退出
                }
                catch (InvalidOperationException)
                {
                    // 进程正在退出
                }
                catch (Exception ex)
                {
                    Log.Warn("结束进程失败 pid=" + processes[i].Pid + ": " + ex.Message);
                }
            }
        }
    }

    internal static class Launcher
    {
        public static string ResolveExecutable(AppConfig cfg, out string error)
        {
            error = "";
            if (!string.IsNullOrEmpty(cfg.ExePath))
            {
                if (File.Exists(cfg.ExePath)) return cfg.ExePath;
                error = "config.ini 中 target.exe_path 指向的文件不存在: " + cfg.ExePath;
                return null;
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string aliasDirectory = Path.Combine(localAppData, "Microsoft", "WindowsApps");
            string aliasPath = Path.Combine(aliasDirectory, cfg.AliasName);
            if (File.Exists(aliasPath)) return aliasPath;

            try
            {
                if (Directory.Exists(aliasDirectory))
                {
                    string[] directories = Directory.GetDirectories(aliasDirectory);
                    for (int i = 0; i < directories.Length; i++)
                    {
                        string candidate = Path.Combine(directories[i], cfg.AliasName);
                        if (File.Exists(candidate)) return candidate;
                    }

                    string[] files = Directory.GetFiles(aliasDirectory, "*chatgpt*.exe");
                    if (files.Length > 0) return files[0];
                }
            }
            catch (Exception ex)
            {
                Log.Warn("扫描执行别名目录失败: " + ex.Message);
            }

            error = "找不到执行别名 " + cfg.AliasName + "（应在 %LOCALAPPDATA%\\Microsoft\\WindowsApps）。" +
                    "请确认 ChatGPT 桌面版已安装，或在 config.ini 的 target.exe_path 中指定真实 exe 路径。";
            return null;
        }

        public static int Launch(AppConfig cfg, int proxyPort, out string executable, out string arguments)
        {
            string error;
            executable = ResolveExecutable(cfg, out error);
            if (executable == null) throw new InvalidOperationException(error);
            arguments = ProxyProfile.BuildArguments(cfg, proxyPort);

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = executable;
            psi.Arguments = arguments;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            ProxyProfile.ApplyEnvironment(psi, cfg, proxyPort);

            string lower = executable.ToLowerInvariant();
            if (lower.IndexOf("\\microsoft\\windowsapps\\", StringComparison.Ordinal) < 0)
            {
                string parent = Path.GetDirectoryName(executable);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) psi.WorkingDirectory = parent;
            }

            using (Process process = Process.Start(psi))
            {
                if (process == null) throw new InvalidOperationException("Process.Start 返回 null，无法启动 ChatGPT");
                int pid = process.Id;
                Log.Info("已启动 ChatGPT: pid=" + pid + " exe=" + executable + " args=" + arguments);
                return pid;
            }
        }
    }
}
