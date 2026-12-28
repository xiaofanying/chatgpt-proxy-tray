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
            Run("配置原子保存与失败保护", TestConfigProtection);
            Run("未归类子进程诊断", TestUnclassifiedProcesses);
            Run("守护与托盘策略", TestGuardAndTrayPolicy);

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

        private static string UnitTestLastResultPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "last-result.txt");
        }

        private static void WithSavedLastResult(Action action)
        {
            string lastResult = UnitTestLastResultPath();
            byte[] prior = File.Exists(lastResult) ? File.ReadAllBytes(lastResult) : null;
            try
            {
                action();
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

        private static void TestConfigProtection()
        {
            string root = Path.Combine(Path.GetTempPath(), "ChatGptProxyTray-unit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string path = Path.Combine(root, "config.ini");
                AppConfig cfg = AppConfig.LoadFrom(path);
                Check("首次加载会生成默认配置", File.Exists(path) && cfg.ProxyPort == 7897 && cfg.LastError.Length == 0, cfg.LastError);
                string original = File.ReadAllText(path, Encoding.UTF8);
                bool multiple = cfg.SetValues(new ConfigChange[]
                {
                    new ConfigChange("guard", "enabled", "false"),
                    new ConfigChange("guard", "auto_takeover", "true")
                });
                AppConfig reloaded = AppConfig.LoadFrom(path);
                Check("SetValues 一次保存多个配置项", multiple && !reloaded.GuardEnabled && reloaded.GuardAutoTakeover);
                Check("保存前自动生成原配置备份", File.Exists(path + ".bak") && File.ReadAllText(path + ".bak", Encoding.UTF8) == original);
                Check("保存成功后无残留临时文件", Directory.GetFiles(root, "*.tmp-*").Length == 0);

                string minimal = Path.Combine(root, "minimal.ini");
                File.WriteAllText(minimal, "[guard]\r\nenabled=true\r\n", new UTF8Encoding(false));
                AppConfig minimalCfg = AppConfig.LoadFrom(minimal);
                bool inserted = minimalCfg.SetValue("guard", "auto_takeover", "true");
                string minimalText = File.ReadAllText(minimal, Encoding.UTF8);
                int sectionIndex = minimalText.IndexOf("[guard]", StringComparison.Ordinal);
                int keyIndex = minimalText.IndexOf("auto_takeover=true", StringComparison.Ordinal);
                Check("缺失键会插入对应节内", inserted && sectionIndex >= 0 && keyIndex > sectionIndex && AppConfig.LoadFrom(minimal).GuardAutoTakeover);

                string fallback = Path.Combine(root, "fallback.ini");
                string fallbackBackup = "[guard]\r\nenabled=false\r\nauto_takeover=true\r\n";
                File.WriteAllText(fallback, "# broken\r\n", new UTF8Encoding(false));
                File.WriteAllText(fallback + ".bak", fallbackBackup, new UTF8Encoding(false));
                AppConfig fallbackCfg = AppConfig.LoadFrom(fallback);
                bool recovered = fallbackCfg.SetValue("guard", "enabled", "true");
                AppConfig fallbackReloaded = AppConfig.LoadFrom(fallback);
                Check("主配置损坏时可从备份加载", !fallbackCfg.GuardEnabled && fallbackCfg.GuardAutoTakeover);
                Check("保存时以有效备份为底稿并保留备份", recovered && fallbackReloaded.GuardEnabled && fallbackReloaded.GuardAutoTakeover &&
                      File.ReadAllText(fallback + ".bak", Encoding.UTF8) == fallbackBackup, fallbackCfg.LastError);

                string directoryTarget = Path.Combine(root, "config-dir.ini");
                Directory.CreateDirectory(directoryTarget);
                AppConfig directoryCfg = new AppConfig();
                directoryCfg.ConfigPath = directoryTarget;
                bool directorySaved = directoryCfg.SetValue("guard", "enabled", "true");
                Check("写入失败时返回 false 并给出错误", !directorySaved && directoryCfg.LastError.Length > 0, directoryCfg.LastError);
                Check("写入失败后清理临时文件", Directory.GetFiles(root, "*.tmp-*").Length == 0);

                string lockedPath = Path.Combine(root, "locked.ini");
                string lockedText = "# original\r\n[guard]\r\nenabled=true\r\n";
                File.WriteAllText(lockedPath, lockedText, new UTF8Encoding(false));
                AppConfig lockedCfg = AppConfig.LoadFrom(lockedPath);
                bool lockedSaved;
                int guardCode = 0;
                string guardText = "";
                using (FileStream exclusive = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    lockedSaved = lockedCfg.SetValue("guard", "enabled", "false");
                    WithSavedLastResult(delegate
                    {
                        guardCode = Convert.ToInt32(InvokeStatic(typeof(Program), "GuardCommand", lockedCfg, new string[] { "--guard", "on" }));
                        guardText = File.Exists(UnitTestLastResultPath()) ? File.ReadAllText(UnitTestLastResultPath(), Encoding.UTF8) : "";
                    });
                }
                Check("主配置不可读且无备份时拒绝保存", !lockedSaved && lockedCfg.LastError.Length > 0, lockedCfg.LastError);
                string writeFailureDetail = Convert.ToString(InvokeStatic(typeof(Program), "ConfigErrorText", new AppConfig { LastError = "写入配置文件失败: 目标文件只读" }));
                Check("写入失败提示不重复前缀", writeFailureDetail == "目标文件只读", writeFailureDetail);
                WithSavedLastResult(delegate
                {
                    Check("--guard 保存失败返回 1 并显示原因", guardCode == 1 && guardText.IndexOf("写入配置文件失败", StringComparison.Ordinal) >= 0, "code=" + guardCode + " text=" + guardText);
                });
                Check("保存失败后原配置内容保持不变", File.ReadAllText(lockedPath, Encoding.UTF8) == lockedText);
                Check("保存失败后无备份或临时文件残留", !File.Exists(lockedPath + ".bak") && Directory.GetFiles(root, "*.tmp-*").Length == 0);

                string lockedBackup = Path.Combine(root, "locked-backup.ini");
                string lockedBackupText = "[guard]\r\nenabled=true\r\nauto_takeover=false\r\n";
                string validBackup = "[guard]\r\nenabled=false\r\nauto_takeover=true\r\n";
                File.WriteAllText(lockedBackup, lockedBackupText, new UTF8Encoding(false));
                File.WriteAllText(lockedBackup + ".bak", validBackup, new UTF8Encoding(false));
                AppConfig lockedBackupCfg = AppConfig.LoadFrom(lockedBackup);
                bool replaceFailed;
                using (FileStream exclusive = new FileStream(lockedBackup, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    replaceFailed = !lockedBackupCfg.SetValue("guard", "enabled", "true");
                }
                Check("主配置被占用无法替换时保存失败", replaceFailed && lockedBackupCfg.LastError.Length > 0, lockedBackupCfg.LastError);
                Check("替换失败后主配置与备份均保持原样", File.ReadAllText(lockedBackup, Encoding.UTF8) == lockedBackupText &&
                      File.ReadAllText(lockedBackup + ".bak", Encoding.UTF8) == validBackup);
                Check("替换失败后无临时文件残留", Directory.GetFiles(root, "*.tmp-*").Length == 0);

                WithSavedLastResult(delegate
                {
                    string autoPath = Path.Combine(root, "auto.ini");
                    AppConfig autoCfg = AppConfig.LoadFrom(autoPath);
                    autoCfg.GuardEnabled = false;
                    int code = Convert.ToInt32(InvokeStatic(typeof(Program), "GuardAutoCommand", autoCfg, new string[] { "--guard-auto", "on" }));
                    AppConfig saved = AppConfig.LoadFrom(autoPath);
                    Check("--guard-auto on 原子写入 auto_takeover 与 enabled", code == 0 && saved.GuardEnabled && saved.GuardAutoTakeover, "code=" + code);
                });
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        private static void TestUnclassifiedProcesses()
        {
            DateTime t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            ProcEntry explorer = Proc(500005, 1, "explorer.exe", t0.AddMinutes(-10), "");
            ProcEntry root = Proc(500010, 500005, "ChatGPT.exe", t0, "ChatGPT.exe --proxy-server=http://127.0.0.1:7897");
            ProcEntry utility = Proc(500012, 500010, "ChatGPT.exe", t0.AddSeconds(1), "ChatGPT.exe --type=utility");
            ProcEntry codex = Proc(500020, 500012, "codex.exe", t0.AddSeconds(2), "codex.exe app-server");
            ProcEntry nodeRepl = Proc(500021, 500020, "node_repl.exe", t0.AddSeconds(3), "node_repl.exe");
            ProcEntry bridge = Proc(500023, 500012, "codex-chrome-native-host.exe", t0.AddSeconds(2), "");
            ProcEntry unknown = Proc(500080, 500012, "newtool.exe", t0.AddSeconds(4), "C:\\new\\newtool.exe --stdio --token=abc");
            ProcEntry grandchild = Proc(500084, 500080, "host.exe", t0.AddSeconds(5), "C:\\new\\host.exe --serve");
            ProcEntry unownedCodex = Proc(500082, 500005, "codex.exe", t0.AddSeconds(2), "codex.exe");
            ProcEntry unownedUnknown = Proc(500081, 500005, "newtool.exe", t0.AddSeconds(4), "newtool.exe");
            ProcEntry reused = Proc(500085, 500010, "newtool.exe", t0.AddSeconds(-10), "newtool.exe");
            ProcEntry skydive = Proc(500040, 500005, "Skydive.exe", t0.AddSeconds(2), "Skydive.exe");

            List<ProcEntry> candidates = new List<ProcEntry> { root, utility, codex, nodeRepl, bridge, unownedCodex };
            List<ProcEntry> all = new List<ProcEntry>(candidates);
            all.Add(explorer);
            all.Add(unknown);
            all.Add(grandchild);
            all.Add(unownedUnknown);
            all.Add(reused);
            all.Add(skydive);

            List<ProcEntry> owned = AppProcess.SelectOwnedProcesses(candidates, all);
            List<ProcEntry> unclassified = AppProcess.CollectUnclassifiedProcesses(all, owned);
            Check("未归类诊断只保留已确认 ChatGPT 后代的未知进程", PidList(unclassified) == "500080,500084", "got=" + PidList(unclassified));
            Check("未归类诊断包含多级未知子进程", ContainsPid(unclassified, 500084) && !ContainsPid(unclassified, 500081));
            Check("桥接/已知候选/独立/Skydive 不进入未归类", !ContainsPid(unclassified, 500023) && !ContainsPid(unclassified, 500082) && !ContainsPid(unclassified, 500040));
            Check("PID 复用（父进程晚于子进程）不误报未归类", !ContainsPid(unclassified, 500085));
            Check("未归类进程保持 Unknown 类型", unknown.Kind == ProcessKind.Unknown && unclassified[0].Kind == ProcessKind.Unknown);

            AppConfig cfg = new AppConfig();
            cfg.ClashEnabled = false;
            ProxyProbeResult probe = new ProxyProbeResult();
            probe.Port = 7897;
            probe.PortOpen = true;
            probe.TunnelOk = true;
            probe.ProxyUrl = "http://127.0.0.1:7897";
            StatusReport report = StatusEvaluator.EvaluateSynthetic(cfg, probe, owned, unclassified, new List<ProcEntry>(), new List<TcpRow>());
            Check("状态报告保存未归类子进程列表", PidList(report.UnclassifiedProcesses) == "500080,500084");
            Check("未归类进程不混入已归属进程", report.Processes.Count == 4 && !ContainsPid(report.Processes, 500080));
            string reportText = (string)InvokeStatic(typeof(Program), "BuildReportText", report, cfg);
            Check("文字状态报告提示未归类子进程数量", reportText.IndexOf("未归类子进程: 2 个", StringComparison.Ordinal) >= 0 && reportText.IndexOf("详见 --diag", StringComparison.Ordinal) >= 0, reportText);

            StringBuilder diag = new StringBuilder();
            InvokeStatic(typeof(Diag), "AppendUnclassifiedProcesses", diag, report);
            string diagText = diag.ToString();
            Check("诊断列出未归类进程 PID/父 PID/名称", diagText.IndexOf("- pid=500080 ppid=500012 newtool.exe", StringComparison.Ordinal) >= 0, diagText);
            Check("诊断列出未归类进程命令行", diagText.IndexOf("cmd: C:\\new\\newtool.exe --stdio --token=abc", StringComparison.Ordinal) >= 0, diagText);
            Check("诊断提示未归类进程未纳入代理统计", diagText.IndexOf("提示:", StringComparison.Ordinal) >= 0 && diagText.IndexOf("未纳入本工具的走代理/泄漏统计", StringComparison.Ordinal) >= 0, diagText);

            StatusReport emptyReport = StatusEvaluator.EvaluateSynthetic(cfg, probe, new List<ProcEntry>(), new List<ProcEntry>(), new List<ProcEntry>(), new List<TcpRow>());
            StringBuilder emptyDiag = new StringBuilder();
            InvokeStatic(typeof(Diag), "AppendUnclassifiedProcesses", emptyDiag, emptyReport);
            Check("无未归类进程时诊断输出（无）", emptyDiag.ToString().IndexOf("（无）", StringComparison.Ordinal) >= 0, emptyDiag.ToString());
        }

        private static StatusReport MakeTrayReport(AppState app, bool portOpen, bool tunnelOk, bool leak)
        {
            StatusReport report = new StatusReport();
            ProxyProbeResult probe = new ProxyProbeResult();
            probe.Port = 7897;
            probe.PortOpen = portOpen;
            probe.TunnelOk = tunnelOk;
            probe.ProxyUrl = "http://127.0.0.1:7897";
            report.Proxy = probe;
            report.App = app;
            if (leak)
            {
                report.DirectRemotes.Add("1.1.1.1:443");
                report.DirectRemotes.Add("2.2.2.2:443");
            }
            return report;
        }

        private static void TestGuardAndTrayPolicy()
        {
            TimeSpan cool = TimeSpan.FromSeconds(GuardPolicy.CooldownSeconds);
            TimeSpan beforeCool = TimeSpan.FromSeconds(GuardPolicy.CooldownSeconds - 1);
            Check("守护：已代理时清除直连提示", GuardPolicy.Decide(AppState.Proxied, true, true, false, true, false, false, cool) == GuardAction.ClearNotification);
            Check("守护：未运行时清除直连提示", GuardPolicy.Decide(AppState.NotRunning, true, true, false, true, false, false, cool) == GuardAction.ClearNotification);
            Check("守护：代理端口不一致也会进入提示", GuardPolicy.Decide(AppState.ProxiedOtherPort, true, true, false, false, false, false, cool) == GuardAction.Notify);
            Check("守护：关闭时只提示不接管", GuardPolicy.Decide(AppState.Unproxied, true, true, false, false, false, false, cool) == GuardAction.Notify);
            Check("守护：开启自动接管时返回 Takeover", GuardPolicy.Decide(AppState.Unproxied, true, true, true, false, false, false, cool) == GuardAction.Takeover);
            Check("守护：代理不可用时不提示不接管", GuardPolicy.Decide(AppState.Unproxied, false, true, true, false, false, false, cool) == GuardAction.None);
            Check("守护：关闭守护后不提示", GuardPolicy.Decide(AppState.Unproxied, true, false, false, false, false, false, cool) == GuardAction.None);
            Check("守护：已提示过不重复提示", GuardPolicy.Decide(AppState.Unproxied, true, true, false, true, false, false, cool) == GuardAction.None);
            Check("守护：自动接管运行中不重入", GuardPolicy.Decide(AppState.Unproxied, true, true, true, false, true, false, cool) == GuardAction.None);
            Check("守护：其它操作进行中不打断", GuardPolicy.Decide(AppState.Unproxied, true, true, true, false, false, true, cool) == GuardAction.None);
            Check("守护：29 秒冷却内不提示", GuardPolicy.Decide(AppState.Unproxied, true, true, false, false, false, false, beforeCool) == GuardAction.None);
            Check("守护：30 秒冷却后可提示", GuardPolicy.Decide(AppState.Unproxied, true, true, false, false, false, false, cool) == GuardAction.Notify);
            Check("守护：代理不可用不消耗提示状态，恢复后仍可提示", GuardPolicy.Decide(AppState.Unproxied, false, true, false, false, false, false, cool) == GuardAction.None &&
                  GuardPolicy.Decide(AppState.Unproxied, true, true, false, false, false, false, cool) == GuardAction.Notify);

            TimeSpan quiet = TimeSpan.FromSeconds(SkydivePolicy.BalloonQuietSeconds);
            TimeSpan beforeQuiet = TimeSpan.FromSeconds(SkydivePolicy.BalloonQuietSeconds - 1);
            Check("Skydive：停止后清除已提示状态", SkydivePolicy.Decide(false, true, false, false, TimeSpan.Zero) == SkydiveAction.ClearNotification);
            Check("Skydive：已提示过不重复提示", SkydivePolicy.Decide(true, true, false, false, quiet) == SkydiveAction.None);
            Check("Skydive：8 秒内避免气泡连发", SkydivePolicy.Decide(true, false, false, false, beforeQuiet) == SkydiveAction.None);
            Check("Skydive：8 秒后可提示", SkydivePolicy.Decide(true, false, false, false, quiet) == SkydiveAction.Notify);
            Check("Skydive：其它操作中不提示", SkydivePolicy.Decide(true, false, true, false, quiet) == SkydiveAction.None);
            Check("Skydive：自动接管中不提示", SkydivePolicy.Decide(true, false, false, true, quiet) == SkydiveAction.None);

            TrayVisual nullVisual = TrayPolicy.Describe(null);
            Check("托盘：空报告为灰色且无提示文字", nullVisual.Color == TrayColor.Gray && nullVisual.Tooltip.Length == 0);
            TrayVisual portDown = TrayPolicy.Describe(MakeTrayReport(AppState.Proxied, false, false, false));
            Check("托盘：Clash 不可用为红色", portDown.Color == TrayColor.Red && portDown.Tooltip == "Clash :7897 不可用", portDown.Tooltip);
            TrayVisual leak = TrayPolicy.Describe(MakeTrayReport(AppState.Proxied, true, true, true));
            Check("托盘：代理模式疑似直连为红色并带数量", leak.Color == TrayColor.Red && leak.Tooltip == "代理模式下检测到疑似直连 2 条", leak.Tooltip);
            TrayVisual tunnelFail = TrayPolicy.Describe(MakeTrayReport(AppState.Proxied, true, false, false));
            Check("托盘：CONNECT 验证失败为黄色", tunnelFail.Color == TrayColor.Yellow && tunnelFail.Tooltip == "Clash :7897 端口通但出网验证失败", tunnelFail.Tooltip);
            TrayVisual proxied = TrayPolicy.Describe(MakeTrayReport(AppState.Proxied, true, true, false));
            Check("托盘：已代理为绿色", proxied.Color == TrayColor.Green && proxied.Tooltip == "ChatGPT 已走代理 :7897", proxied.Tooltip);
            TrayVisual otherPort = TrayPolicy.Describe(MakeTrayReport(AppState.ProxiedOtherPort, true, true, false));
            Check("托盘：代理端口不一致为黄色", otherPort.Color == TrayColor.Yellow && otherPort.Tooltip == "ChatGPT 代理端口不一致", otherPort.Tooltip);
            TrayVisual direct = TrayPolicy.Describe(MakeTrayReport(AppState.Unproxied, true, true, false));
            Check("托盘：直连为黄色", direct.Color == TrayColor.Yellow && direct.Tooltip == "ChatGPT 直连中 · 右键重启", direct.Tooltip);
            TrayVisual runningNone = TrayPolicy.Describe(MakeTrayReport(AppState.NotRunning, true, true, false));
            Check("托盘：未运行且代理可用为灰色", runningNone.Color == TrayColor.Gray && runningNone.Tooltip == "ChatGPT 未运行 · Clash :7897", runningNone.Tooltip);

            StatusReport skyGreen = MakeTrayReport(AppState.Proxied, true, true, false);
            skyGreen.SkydiveProcesses.Add(Proc(600010, 1, "Skydive.exe", DateTime.Now, ""));
            TrayVisual skyGreenVisual = TrayPolicy.Describe(skyGreen);
            Check("托盘：Skydive 覆盖绿色为黄色并说明风险", skyGreenVisual.Color == TrayColor.Yellow &&
                  skyGreenVisual.Tooltip == "ChatGPT 已走代理 · Skydive 运行中（WebRTC 可能直连）", skyGreenVisual.Tooltip);
            StatusReport skyGray = MakeTrayReport(AppState.NotRunning, true, true, false);
            skyGray.SkydiveProcesses.Add(Proc(600011, 1, "Skydive.exe", DateTime.Now, ""));
            TrayVisual skyGrayVisual = TrayPolicy.Describe(skyGray);
            Check("托盘：未运行但 Skydive 运行时提示黄色", skyGrayVisual.Color == TrayColor.Yellow &&
                  skyGrayVisual.Tooltip == "ChatGPT 未运行 · Skydive 运行中（WebRTC 可能直连）", skyGrayVisual.Tooltip);
            StatusReport skyDirect = MakeTrayReport(AppState.Unproxied, true, true, false);
            skyDirect.SkydiveProcesses.Add(Proc(600012, 1, "Skydive.exe", DateTime.Now, ""));
            TrayVisual skyDirectVisual = TrayPolicy.Describe(skyDirect);
            Check("托盘：直连时追加 Skydive 风险说明", skyDirectVisual.Color == TrayColor.Yellow &&
                  skyDirectVisual.Tooltip.IndexOf("Skydive 运行中", StringComparison.Ordinal) > 0, skyDirectVisual.Tooltip);
            StatusReport skyRed = MakeTrayReport(AppState.Proxied, false, false, false);
            skyRed.SkydiveProcesses.Add(Proc(600013, 1, "Skydive.exe", DateTime.Now, ""));
            TrayVisual skyRedVisual = TrayPolicy.Describe(skyRed);
            Check("托盘：红色告警不会被 Skydive 降级", skyRedVisual.Color == TrayColor.Red && skyRedVisual.Tooltip.Length <= TrayPolicy.MaxTooltipLength, skyRedVisual.Tooltip);
            Check("托盘：提示文字不超过 62 字符上限", TrayPolicy.MaxTooltipLength == 62 &&
                  portDown.Tooltip.Length <= 62 && leak.Tooltip.Length <= 62 && skyGreenVisual.Tooltip.Length <= 62 && skyGrayVisual.Tooltip.Length <= 62);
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
