using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;

namespace ChatGptProxyTray
{
    // 单元测试不依赖真实 ChatGPT / Clash：进程树、连接归属全部用合成数据，
    // 代理校验用本机 TcpListener 模拟 200/407 响应。
    internal static class UnitTests
    {
        private static int _passed;
        private static int _failed;

        public static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
            Console.WriteLine("== 单元测试 ==");

            Run("进程名称分类", TestProcessNames);
            Run("进程树归属与孤儿缓存", TestOwnership);
            Run("PID 复用与进程环", TestPidReuseAndCycle);
            Run("主进程选择与代理参数判定", TestFindMainAndEvaluate);
            Run("Clash 连接按源端口归属", TestConnectionAttribution);
            Run("状态统计、Skydive 与报告", TestStatusAndReport);
            Run("CONNECT 校验与启动门禁", TestProbeAndGates);

            Console.WriteLine();
            Console.WriteLine("== 结果: 通过 " + _passed + " 项，失败 " + _failed + " 项 ==");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string title, Action test)
        {
            Console.WriteLine("-- " + title);
            try
            {
                test();
            }
            catch (Exception ex)
            {
                Check(title + " 未抛异常", false, ex.ToString());
            }
        }

        private static void Check(string name, bool condition)
        {
            Check(name, condition, "");
        }

        private static void Check(string name, bool condition, string detail)
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine("  [PASS] " + name);
            }
            else
            {
                _failed++;
                Console.WriteLine("  [FAIL] " + name + (string.IsNullOrEmpty(detail) ? "" : " — " + detail));
            }
        }

        private static ProcEntry Proc(int pid, int parentPid, string name, DateTime start, string commandLine)
        {
            ProcEntry entry = new ProcEntry();
            entry.Pid = pid;
            entry.ParentPid = parentPid;
            entry.Name = name;
            entry.StartTime = start;
            entry.CommandLine = commandLine ?? "";
            return entry;
        }

        private static string PidList(List<ProcEntry> entries)
        {
            List<int> pids = new List<int>();
            for (int i = 0; i < entries.Count; i++) pids.Add(entries[i].Pid);
            pids.Sort();
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < pids.Count; i++)
            {
                if (i > 0) builder.Append(",");
                builder.Append(pids[i]);
            }
            return builder.ToString();
        }

        private static bool ContainsPid(List<ProcEntry> entries, int pid)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].Pid == pid) return true;
            }
            return false;
        }

        private static ProcEntry FindPid(List<ProcEntry> entries, int pid)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].Pid == pid) return entries[i];
            }
            return null;
        }

        private static TcpRow Row(int pid, int localPort, string remoteAddress, int remotePort, int state)
        {
            TcpRow row = new TcpRow();
            row.Pid = pid;
            row.LocalAddress = IPAddress.Loopback;
            row.LocalPort = localPort;
            row.RemoteAddress = IPAddress.Parse(remoteAddress);
            row.RemotePort = remotePort;
            row.State = state;
            return row;
        }

        private static object InvokeStatic(Type type, string methodName, params object[] arguments)
        {
            MethodInfo method = type.GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
            if (method == null) throw new MissingMethodException(type.Name, methodName);
            return method.Invoke(null, arguments);
        }

        private static void TestProcessNames()
        {
            Check("ChatGPT.exe 是目标候选", AppProcess.IsTargetProcessName("ChatGPT.exe"));
            Check("chatgpt-desktop 启动别名是目标候选", AppProcess.IsTargetProcessName("chatgpt-desktop.exe"));
            Check("codex-helper.exe 是目标候选", AppProcess.IsTargetProcessName("codex-helper.exe"));
            Check("node_repl.exe 是辅助候选", AppProcess.IsTargetProcessName("node_repl.exe"));
            Check("extension-host.exe 是辅助候选", AppProcess.IsTargetProcessName("extension-host.exe"));
            Check("独立 chrome.exe 不是候选", !AppProcess.IsTargetProcessName("chrome.exe"));
            Check("代理助手自身不是候选", !AppProcess.IsTargetProcessName("ChatGptProxyTray.exe"));
            Check("codex 沙箱服务被排除", !AppProcess.IsTargetProcessName("codex-windows-sandbox-service.exe"));
            Check("chatgpt 沙箱服务被排除", !AppProcess.IsTargetProcessName("chatgpt-windows-sandbox-service.exe"));
            Check("skydive 不是 ChatGPT 生命周期候选", !AppProcess.IsTargetProcessName("skydive.exe") && !AppProcess.IsTargetProcessName("Skydive.exe"));

            Check("codex 辅助进程被识别为 codex 名称", AppProcess.IsCodexProcessName("codex-computer-use-swift.exe"));
            Check("codex 沙箱服务不算 codex 进程", !AppProcess.IsCodexProcessName("codex-windows-sandbox-service.exe"));
            Check("浏览器桥接进程属于 codex 命名族", AppProcess.IsCodexProcessName("codex-chrome-native-host.exe"));
            Check("Skydive 单独识别（含全路径）", AppProcess.IsSkydiveProcessName("C:\\Program Files\\Skydive\\skydive.exe"));
            Check("普通 node.exe 不是 Skydive", !AppProcess.IsSkydiveProcessName("node.exe"));
        }

        private static void TestOwnership()
        {
            DateTime t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            ProcEntry explorer = Proc(5, 1, "explorer.exe", t0.AddMinutes(-10), "");
            ProcEntry root = Proc(10, 5, "ChatGPT.exe", t0, "ChatGPT.exe --proxy-server=http://127.0.0.1:7897");
            ProcEntry renderer = Proc(11, 10, "ChatGPT.exe", t0.AddSeconds(1), "ChatGPT.exe --type=renderer");
            ProcEntry utility = Proc(12, 10, "ChatGPT.exe", t0.AddSeconds(1), "ChatGPT.exe --type=utility");
            ProcEntry codex = Proc(20, 12, "codex.exe", t0.AddSeconds(2), "codex.exe app-server");
            ProcEntry nodeRepl = Proc(21, 20, "node_repl.exe", t0.AddSeconds(3), "node_repl.exe");
            ProcEntry nodeHelper = Proc(22, 12, "node.exe", t0.AddSeconds(2), "node.exe host-daemon");
            ProcEntry bridge = Proc(23, 12, "codex-chrome-native-host.exe", t0.AddSeconds(2), "codex-chrome-native-host.exe");
            ProcEntry standaloneCodex = Proc(30, 5, "codex.exe", t0.AddSeconds(2), "codex.exe");
            ProcEntry standaloneNode = Proc(31, 5, "node.exe", t0.AddSeconds(2), "node.exe server.js");
            ProcEntry skydive = Proc(40, 5, "Skydive.exe", t0.AddSeconds(2), "Skydive.exe");

            List<ProcEntry> candidates = new List<ProcEntry> { root, renderer, utility, codex, nodeRepl, nodeHelper, bridge, standaloneCodex, standaloneNode };
            List<ProcEntry> all = new List<ProcEntry>(candidates);
            all.Add(explorer);
            all.Add(skydive);

            List<ProcEntry> owned = AppProcess.SelectOwnedProcesses(candidates, all);

            Check("进程树归属结果正确", PidList(owned) == "10,11,12,20,21,22", "got=" + PidList(owned));
            Check("root 标记为 ChatGpt", root.Kind == ProcessKind.ChatGpt);
            Check("codex 标记为 Codex", codex.Kind == ProcessKind.Codex);
            Check("node_repl 标记为 Helper", nodeRepl.Kind == ProcessKind.Helper);
            Check("node 标记为 Helper", nodeHelper.Kind == ProcessKind.Helper);
            Check("浏览器桥接被排除并清空 Kind", bridge.Kind == ProcessKind.Unknown && !ContainsPid(owned, bridge.Pid));
            Check("独立 codex.exe 被排除", standaloneCodex.Kind == ProcessKind.Unknown && !ContainsPid(owned, standaloneCodex.Pid));
            Check("独立 node.exe 被排除", standaloneNode.Kind == ProcessKind.Unknown && !ContainsPid(owned, standaloneNode.Pid));
            Check("Skydive 不进入 ChatGPT 归属", !ContainsPid(owned, skydive.Pid));

            // 父进程先退出时，已经确认过归属的 codex/helper 通过缓存继续保留。
            ProcEntry orphanCodex = Proc(50, 999, "codex.exe", t0.AddSeconds(2), "");
            orphanCodex.Kind = ProcessKind.Codex;
            ProcEntry orphanNode = Proc(51, 998, "node.exe", t0.AddSeconds(2), "");
            orphanNode.Kind = ProcessKind.Helper;
            ProcEntry unknownCodex = Proc(52, 997, "codex.exe", t0.AddSeconds(2), "");
            ProcEntry unknownNode = Proc(53, 996, "node.exe", t0.AddSeconds(2), "");
            List<ProcEntry> orphanCandidates = new List<ProcEntry> { orphanCodex, orphanNode, unknownCodex, unknownNode };
            List<ProcEntry> orphanAll = new List<ProcEntry>(orphanCandidates);
            orphanAll.Add(explorer);
            List<ProcEntry> orphanOwned = AppProcess.SelectOwnedProcesses(orphanCandidates, orphanAll);
            Check("已缓存 Codex/Helper 孤儿被保留", PidList(orphanOwned) == "50,51", "got=" + PidList(orphanOwned));
            Check("未知归属的独立进程仍被排除", unknownCodex.Kind == ProcessKind.Unknown && unknownNode.Kind == ProcessKind.Unknown);
        }

        private static void TestPidReuseAndCycle()
        {
            DateTime t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            ProcEntry explorer = Proc(5, 1, "explorer.exe", t0.AddMinutes(-10), "");

            // PID 复用：codex 的 ParentPid=61，但当前 61 是后来启动的 ChatGPT 子进程。
            ProcEntry reusedCodex = Proc(60, 61, "codex.exe", t0, "");
            ProcEntry youngerChatGpt = Proc(61, 5, "ChatGPT.exe", t0.AddSeconds(5), "ChatGPT.exe --type=utility");
            List<ProcEntry> reusedAll = new List<ProcEntry> { explorer, reusedCodex, youngerChatGpt };
            List<ProcEntry> reusedOwned = AppProcess.SelectOwnedProcesses(new List<ProcEntry> { reusedCodex }, reusedAll);
            Check("父进程晚于子进程时不算祖先（PID 复用）", reusedOwned.Count == 0 && reusedCodex.Kind == ProcessKind.Unknown, "got=" + PidList(reusedOwned));

            // 合法祖先：ChatGPT 根进程早于 codex 启动。
            ProcEntry validCodex = Proc(62, 63, "codex.exe", t0.AddSeconds(5), "");
            ProcEntry olderChatGpt = Proc(63, 5, "ChatGPT.exe", t0, "ChatGPT.exe");
            List<ProcEntry> validAll = new List<ProcEntry> { explorer, validCodex, olderChatGpt };
            List<ProcEntry> validOwned = AppProcess.SelectOwnedProcesses(new List<ProcEntry> { validCodex }, validAll);
            Check("合法进程树的祖先判定通过", PidList(validOwned) == "62" && validCodex.Kind == ProcessKind.Codex, "got=" + PidList(validOwned));

            // 进程父子关系成环时不能死循环，也不能误纳入。
            ProcEntry cycleNode = Proc(70, 71, "node.exe", t0, "");
            ProcEntry cycleRepl = Proc(71, 70, "node_repl.exe", t0, "");
            List<ProcEntry> cycleAll = new List<ProcEntry> { explorer, cycleNode, cycleRepl };
            List<ProcEntry> cycleOwned = AppProcess.SelectOwnedProcesses(new List<ProcEntry> { cycleNode, cycleRepl }, cycleAll);
            Check("进程父子环被安全排除", cycleOwned.Count == 0, "got=" + PidList(cycleOwned));
        }

        private static void TestFindMainAndEvaluate()
        {
            DateTime t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            ProcEntry root = Proc(100, 200, "ChatGPT.exe", t0, "ChatGPT.exe --proxy-server=http://127.0.0.1:7897 --disable-quic");
            ProcEntry utility = Proc(200, 100, "ChatGPT.exe", t0.AddSeconds(5), "ChatGPT.exe --type=utility --utils=false");
            ProcEntry codex = Proc(300, 200, "codex.exe", t0.AddSeconds(6), "codex.exe app-server");
            List<ProcEntry> processes = new List<ProcEntry> { utility, codex, root };

            ProcEntry main = AppProcess.FindMain(processes);
            Check("ParentPid 指向子进程时仍选中真正主进程", main != null && main.Pid == 100, main == null ? "main=null" : "main=" + main.Pid);

            string detected;
            ProcEntry evaluatedMain;
            AppState state = AppProcess.Evaluate(processes, "http://127.0.0.1:7897", out detected, out evaluatedMain);
            Check("带匹配代理参数判定为 Proxied", state == AppState.Proxied && evaluatedMain != null && evaluatedMain.Pid == 100 && detected == "http://127.0.0.1:7897", "state=" + state + " detected=" + detected);

            root.CommandLine = "ChatGPT.exe --disable-quic";
            state = AppProcess.Evaluate(processes, "http://127.0.0.1:7897", out detected, out evaluatedMain);
            Check("不带代理参数判定为 Unproxied", state == AppState.Unproxied && detected == "", "state=" + state + " detected=" + detected);

            root.CommandLine = "ChatGPT.exe --proxy-server=http://127.0.0.1:7890 --disable-quic";
            state = AppProcess.Evaluate(processes, "http://127.0.0.1:7897", out detected, out evaluatedMain);
            Check("代理端口不一致判定为 ProxiedOtherPort", state == AppState.ProxiedOtherPort && detected == "http://127.0.0.1:7890", "state=" + state + " detected=" + detected);
        }

        private static void TestConnectionAttribution()
        {
            DateTime t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            ProcEntry root = Proc(100, 5, "ChatGPT.exe", t0, "");
            ProcEntry codex = Proc(300, 100, "codex.exe", t0.AddSeconds(1), "");
            ProcEntry helper = Proc(301, 300, "node.exe", t0.AddSeconds(2), "");
            List<ProcEntry> processes = new List<ProcEntry> { root, codex, helper };
            List<TcpRow> rows = new List<TcpRow>();
            rows.Add(Row(300, 50000, "127.0.0.1", 7897, 5));
            rows.Add(Row(301, 50001, "127.0.0.1", 7897, 5));
            rows.Add(Row(100, 50002, "127.0.0.1", 7897, 5));
            rows.Add(Row(300, 50010, "0.0.0.0", 0, 2));
            rows.Add(Row(999, 50003, "127.0.0.1", 7897, 5));

            Dictionary<int, string> portMap = StatusEvaluator.BuildLocalPortProcessMap(processes, rows);
            Check("端口映射记录 codex 源端口", portMap.ContainsKey(50000) && portMap[50000] == "codex.exe");
            Check("端口映射记录辅助进程源端口", portMap.ContainsKey(50001) && portMap[50001] == "node.exe");
            Check("端口映射忽略 LISTEN 行", !portMap.ContainsKey(50010));
            Check("端口映射忽略不在 ChatGPT 进程表中的 PID", !portMap.ContainsKey(50003));

            ClashConnection nodeConnection = new ClashConnection();
            nodeConnection.Process = "node.exe";
            nodeConnection.SourcePort = 50000;
            Check("源端口优先于 Clash 中的进程名", StatusEvaluator.ResolveConnectionProcess(nodeConnection, portMap) == "codex.exe");

            ClashConnection codexConnection = new ClashConnection();
            codexConnection.Process = "codex.exe";
            codexConnection.SourcePort = 50001;
            Check("同一源端口可归属到辅助进程", StatusEvaluator.ResolveConnectionProcess(codexConnection, portMap) == "node.exe");

            ClashConnection unknownCodex = new ClashConnection();
            unknownCodex.Process = "codex.exe";
            unknownCodex.SourcePort = 59999;
            Check("无源端口映射的 codex.exe 不做名称回退", StatusEvaluator.ResolveConnectionProcess(unknownCodex, portMap) == null);

            ClashConnection unknownNode = new ClashConnection();
            unknownNode.Process = "node.exe";
            unknownNode.SourcePort = 59998;
            Check("无源端口映射的 node.exe 不做名称回退", StatusEvaluator.ResolveConnectionProcess(unknownNode, portMap) == null);

            ClashConnection chatGptConnection = new ClashConnection();
            chatGptConnection.Process = "ChatGPT.exe";
            chatGptConnection.SourcePort = 59997;
            Check("ChatGPT* 名称可走无歧义回退", StatusEvaluator.ResolveConnectionProcess(chatGptConnection, portMap) == "ChatGPT.exe");

            ClashConnection bridgeConnection = new ClashConnection();
            bridgeConnection.Process = "codex-chrome-native-host.exe";
            bridgeConnection.SourcePort = 59996;
            Check("桥接进程名不做回退", StatusEvaluator.ResolveConnectionProcess(bridgeConnection, portMap) == null);
            Check("空连接安全返回 null", StatusEvaluator.ResolveConnectionProcess(null, portMap) == null);
        }

        private static void TestStatusAndReport()
        {
            DateTime t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            ProcEntry explorer = Proc(5, 1, "explorer.exe", t0.AddMinutes(-10), "");
            ProcEntry root = Proc(100, 5, "ChatGPT.exe", t0, "ChatGPT.exe --proxy-server=http://127.0.0.1:7897");
            ProcEntry codex = Proc(300, 100, "codex.exe", t0.AddSeconds(2), "codex.exe app-server");
            ProcEntry helper = Proc(301, 300, "node.exe", t0.AddSeconds(3), "node.exe host-daemon");
            ProcEntry bridge = Proc(400, 100, "codex-chrome-native-host.exe", t0.AddSeconds(3), "");
            ProcEntry skydive = Proc(500, 5, "Skydive.exe", t0.AddSeconds(4), "Skydive.exe");

            List<ProcEntry> candidates = new List<ProcEntry> { root, codex, helper, bridge };
            List<ProcEntry> all = new List<ProcEntry> { explorer, root, codex, helper, bridge };
            List<ProcEntry> owned = AppProcess.SelectOwnedProcesses(candidates, all);
            List<ProcEntry> skydiveList = new List<ProcEntry> { skydive };

            ProxyProbeResult probe = new ProxyProbeResult();
            probe.PortOpen = true;
            probe.Port = 7897;
            probe.TunnelOk = true;
            probe.ProxyUrl = "http://127.0.0.1:7897";
            probe.Detail = "HTTP/1.1 200 Connection Established";

            AppConfig cfg = new AppConfig();
            cfg.ProxyHost = "127.0.0.1";
            cfg.ProxyPort = 7897;
            cfg.FallbackPorts = new List<int>();
            cfg.ClashEnabled = false;
            cfg.GuardEnabled = false;

            List<TcpRow> rows = new List<TcpRow>();
            rows.Add(Row(100, 51000, "127.0.0.1", 7897, 5));
            rows.Add(Row(300, 51001, "127.0.0.1", 7897, 5));
            rows.Add(Row(301, 51002, "127.0.0.1", 7897, 5));
            rows.Add(Row(300, 51003, "8.8.8.8", 443, 5));
            rows.Add(Row(301, 51004, "127.0.0.1", 9222, 5));
            rows.Add(Row(999, 51005, "1.1.1.1", 443, 5));
            rows.Add(Row(300, 51006, "127.0.0.1", 7897, 2));

            StatusReport report = StatusEvaluator.EvaluateSynthetic(cfg, probe, owned, skydiveList, rows);
            Check("报告统计 ChatGPT 归属进程为 3 个", report.Processes.Count == 3, "count=" + report.Processes.Count);
            Check("报告判定 ChatGPT 为 Proxied", report.App == AppState.Proxied && report.ProxiedConnections == 3, "app=" + report.App + " proxied=" + report.ProxiedConnections);
            Check("报告统计本地回环连接", report.LoopbackConnections == 1, "loopback=" + report.LoopbackConnections);
            Check("报告统计外部直连连接", report.ExternalConnections == 1 && report.HasLeak && report.DirectRemotes.Count == 1 && report.DirectRemotes[0] == "8.8.8.8:443");
            Check("报告只保留归属进程的已建立连接", report.AppConnections.Count == 5, "count=" + report.AppConnections.Count);
            Check("报告识别 codex 存在且走代理", report.CodexPresent && report.CodexViaProxy);
            Check("报告识别 Skydive 但不混入 ChatGPT 进程", report.SkydiveRunning && report.SkydiveProcesses.Count == 1 && report.Processes.Count == 3);

            string reportText = (string)InvokeStatic(typeof(Program), "BuildReportText", report, cfg);
            Check("文本报告含 Proxied 进程数", reportText.IndexOf("ChatGPT: Proxied（3 个相关进程）", StringComparison.Ordinal) >= 0, reportText);
            Check("文本报告含 codex 行", reportText.IndexOf("codex: 存在=True  走代理=True", StringComparison.Ordinal) >= 0, reportText);
            Check("文本报告含 Skydive 提示", reportText.IndexOf("Skydive: 运行中（1 个进程）", StringComparison.Ordinal) >= 0 && reportText.IndexOf("WebRTC/STUN/TURN", StringComparison.Ordinal) >= 0, reportText);
            Check("文本报告含直连远端", reportText.IndexOf("疑似直连: 8.8.8.8:443", StringComparison.Ordinal) >= 0, reportText);

            StringBuilder diagText = new StringBuilder();
            InvokeStatic(typeof(Diag), "AppendProcesses", diagText, report);
            string diag = diagText.ToString();
            Check("诊断进程列表标注 kind=Codex", diag.IndexOf("kind=Codex codex.exe", StringComparison.Ordinal) >= 0, diag);
            Check("诊断进程列表标注 kind=Helper", diag.IndexOf("kind=Helper node.exe", StringComparison.Ordinal) >= 0, diag);
            Check("诊断进程列表不包含桥接进程", diag.IndexOf("codex-chrome-native-host", StringComparison.Ordinal) < 0, diag);

            List<TcpRow> cleanRows = new List<TcpRow>();
            cleanRows.Add(Row(100, 52000, "127.0.0.1", 7897, 5));
            cleanRows.Add(Row(300, 52001, "127.0.0.1", 7897, 5));
            cleanRows.Add(Row(301, 52002, "127.0.0.1", 7897, 5));
            StatusReport clean = StatusEvaluator.EvaluateSynthetic(cfg, probe, owned, new List<ProcEntry>(), cleanRows);
            Check("无泄漏且无 Skydive 的报告状态正确", clean.App == AppState.Proxied && clean.ProxiedConnections == 3 && clean.ExternalConnections == 0 && !clean.HasLeak && !clean.SkydiveRunning);
            string cleanText = (string)InvokeStatic(typeof(Program), "BuildReportText", clean, cfg);
            Check("干净报告不含 Skydive 提示且直连为无", cleanText.IndexOf("Skydive:", StringComparison.Ordinal) < 0 && cleanText.IndexOf("疑似直连: 无", StringComparison.Ordinal) >= 0, cleanText);
        }

        private static void TestProbeAndGates()
        {
            AppConfig cfg = new AppConfig();
            cfg.ProxyHost = "127.0.0.1";
            cfg.FallbackPorts = new List<int>();
            cfg.VerifyConnect = true;
            cfg.VerifyHost = "chatgpt.com:443";
            cfg.ClashEnabled = false;
            cfg.GuardEnabled = false;
            cfg.ExePath = Path.Combine(Path.GetTempPath(), "chatgpt-proxy-missing-" + Guid.NewGuid().ToString("N") + ".exe");
            cfg.PackageName = "OpenAI.Codex";
            cfg.AliasName = "chatgpt-desktop.exe";

            ProxyProbeResult truth = new ProxyProbeResult();
            truth.PortOpen = true;
            truth.TunnelOk = true;
            Check("Usable 真值表 PortOpen&&TunnelOk", truth.Usable);
            truth.TunnelOk = false;
            Check("Usable 在 CONNECT 失败时为 false", !truth.Usable);
            truth.PortOpen = false;
            truth.TunnelOk = true;
            Check("Usable 在端口未监听时为 false", !truth.Usable);

            using (FakeProxy ok = new FakeProxy("HTTP/1.1 200 Connection Established\r\n\r\n"))
            {
                cfg.ProxyPort = ok.Port;
                ProxyProbeResult result = ClashProbe.Detect(cfg);
                Check("假代理 200：端口打开且 CONNECT 通过", result.PortOpen && result.TunnelOk && result.Usable && result.Port == ok.Port, "detail=" + result.Detail);
                Check("假代理 200：Detail 记录响应行", result.Detail.IndexOf("200", StringComparison.Ordinal) >= 0, result.Detail);
                Check("假代理 200：ProxyUrl 指向测试端口", result.ProxyUrl == "http://127.0.0.1:" + ok.Port, result.ProxyUrl);
            }

            using (FakeProxy auth = new FakeProxy("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n"))
            {
                cfg.ProxyPort = auth.Port;
                ProxyProbeResult result = ClashProbe.Detect(cfg);
                Check("假代理 407：端口打开但 CONNECT 失败", result.PortOpen && !result.TunnelOk && !result.Usable && result.Detail.IndexOf("407", StringComparison.Ordinal) >= 0, "detail=" + result.Detail);
            }

            using (FakeProxy disabled = new FakeProxy(""))
            {
                cfg.ProxyPort = disabled.Port;
                cfg.VerifyConnect = false;
                ProxyProbeResult result = ClashProbe.Detect(cfg);
                Check("关闭 verify_connect 时只校验端口", result.PortOpen && result.TunnelOk && result.Usable && result.Detail.IndexOf("未启用", StringComparison.Ordinal) >= 0, "detail=" + result.Detail);
                cfg.VerifyConnect = true;
            }

            string lastResult = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "last-result.txt");
            byte[] prior = File.Exists(lastResult) ? File.ReadAllBytes(lastResult) : null;
            try
            {
                using (FakeProxy auth = new FakeProxy("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n"))
                {
                    cfg.ProxyPort = auth.Port;
                    if (File.Exists(lastResult)) File.Delete(lastResult);
                    int code = Convert.ToInt32(InvokeStatic(typeof(Program), "LaunchCommand", cfg, false));
                    string text = File.Exists(lastResult) ? File.ReadAllText(lastResult, Encoding.UTF8) : "";
                    Check("CONNECT 失败时 --launch 返回 1 而不是启动", code == 1, "code=" + code + " text=" + text);
                    Check("CONNECT 失败时 --launch 提示取消启动", text.IndexOf("CONNECT 验证失败，取消启动", StringComparison.Ordinal) >= 0 && text.IndexOf("tunnel=False", StringComparison.Ordinal) >= 0, text);
                }

                using (FakeProxy auth = new FakeProxy("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n"))
                {
                    cfg.ProxyPort = auth.Port;
                    if (File.Exists(lastResult)) File.Delete(lastResult);
                    int code = Convert.ToInt32(InvokeStatic(typeof(Program), "PrintStatus", cfg));
                    string text = File.Exists(lastResult) ? File.ReadAllText(lastResult, Encoding.UTF8) : "";
                    Check("CONNECT 失败时 --status 返回 1", code == 1, "code=" + code + " text=" + text);
                    Check("CONNECT 失败时状态报告显示 tunnel=False", text.IndexOf("port_open=True  tunnel=False", StringComparison.Ordinal) >= 0 && text.IndexOf("407", StringComparison.Ordinal) >= 0, text);
                }
            }
            finally
            {
                if (prior != null)
                {
                    try { File.WriteAllBytes(lastResult, prior); } catch { }
                }
                else
                {
                    try { if (File.Exists(lastResult)) File.Delete(lastResult); } catch { }
                }
            }
        }

        private sealed class FakeProxy : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly Thread _thread;
            private readonly string _response;
            private volatile bool _running = true;

            public int Port
            {
                get { return ((IPEndPoint)_listener.LocalEndpoint).Port; }
            }

            public FakeProxy(string response)
            {
                _response = response ?? "";
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                _thread = new Thread(AcceptLoop);
                _thread.IsBackground = true;
                _thread.Start();
            }

            private void AcceptLoop()
            {
                while (_running)
                {
                    TcpClient client = null;
                    try
                    {
                        client = _listener.AcceptTcpClient();
                    }
                    catch
                    {
                        break;
                    }
                    ThreadPool.QueueUserWorkItem(HandleClient, client);
                }
            }

            private void HandleClient(object state)
            {
                TcpClient client = (TcpClient)state;
                try
                {
                    using (client)
                    {
                        client.ReceiveTimeout = 2000;
                        NetworkStream stream = client.GetStream();
                        byte[] buffer = new byte[4096];
                        int total = 0;
                        while (total < buffer.Length)
                        {
                            int read = stream.Read(buffer, total, buffer.Length - total);
                            if (read <= 0) break;
                            total += read;
                            bool end = false;
                            for (int i = 0; i + 3 < total; i++)
                            {
                                if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                                {
                                    end = true;
                                    break;
                                }
                            }
                            if (end) break;
                        }
                        if (_response.Length > 0)
                        {
                            byte[] responseBytes = Encoding.ASCII.GetBytes(_response);
                            stream.Write(responseBytes, 0, responseBytes.Length);
                            stream.Flush();
                        }
                    }
                }
                catch
                {
                }
            }

            public void Dispose()
            {
                _running = false;
                try { _listener.Stop(); } catch { }
                try { _thread.Join(1000); } catch { }
            }
        }
    }
}
