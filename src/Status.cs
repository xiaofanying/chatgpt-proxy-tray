using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace ChatGptProxyTray
{
    internal sealed class StatusReport
    {
        public ProxyProbeResult Proxy = new ProxyProbeResult();
        public List<ProcEntry> Processes = new List<ProcEntry>();
        public List<ProcEntry> UnclassifiedProcesses = new List<ProcEntry>();
        public AppState App = AppState.NotRunning;
        public string DetectedProxyUrl = "";
        public string MainCommandLine = "";
        public int ProxiedConnections;
        public int LoopbackConnections;
        public int ExternalConnections;
        public List<string> DirectRemotes = new List<string>();
        public List<IPAddress> ProxyAddresses = new List<IPAddress>();
        public List<TcpRow> AppConnections = new List<TcpRow>();
        public List<ProcEntry> SkydiveProcesses = new List<ProcEntry>();
        public bool CodexPresent;
        public bool CodexViaProxy;
        public DateTime UpdatedAt = DateTime.Now;

        public bool SkydiveRunning
        {
            get { return SkydiveProcesses != null && SkydiveProcesses.Count > 0; }
        }

        public bool HasLeak
        {
            get { return DirectRemotes.Count > 0; }
        }

        public string AppStateText
        {
            get
            {
                switch (App)
                {
                    case AppState.Proxied:
                        return "已走代理（" + ProxiedConnections + " 条经代理连接）";
                    case AppState.ProxiedOtherPort:
                        return "运行中，代理端口不一致（" + DetectedProxyUrl + "）";
                    case AppState.Unproxied:
                        return "运行中，直连（未注入代理参数）";
                    default:
                        return "未运行";
                }
            }
        }
    }

    internal static class StatusEvaluator
    {
        private const int TcpStateEstablished = 5;

        public static StatusReport Evaluate(AppConfig cfg, ProxyProbeResult probe)
        {
            List<ProcEntry> unclassified;
            List<ProcEntry> processes = AppProcess.QueryWithUnclassified(out unclassified);
            return EvaluateSynthetic(cfg, probe, processes, unclassified, AppProcess.QuerySkydive(), TcpTable.GetConnections());
        }

        // 拆出合成数据入口，供单元测试覆盖归属、连接与 Skydive 状态，不依赖真实进程和网络。
        public static StatusReport EvaluateSynthetic(AppConfig cfg, ProxyProbeResult probe, List<ProcEntry> processes, List<ProcEntry> skydiveProcesses, List<TcpRow> rows)
        {
            return EvaluateSynthetic(cfg, probe, processes, null, skydiveProcesses, rows);
        }

        public static StatusReport EvaluateSynthetic(AppConfig cfg, ProxyProbeResult probe, List<ProcEntry> processes, List<ProcEntry> unclassifiedProcesses, List<ProcEntry> skydiveProcesses, List<TcpRow> rows)
        {
            StatusReport report = new StatusReport();
            report.Proxy = probe ?? new ProxyProbeResult();
            report.Processes = processes ?? new List<ProcEntry>();
            report.UnclassifiedProcesses = unclassifiedProcesses ?? new List<ProcEntry>();
            report.SkydiveProcesses = skydiveProcesses ?? new List<ProcEntry>();

            string detected;
            ProcEntry main;
            report.App = AppProcess.Evaluate(report.Processes, report.Proxy.ProxyUrl, out detected, out main);
            report.DetectedProxyUrl = detected;
            if (main != null) report.MainCommandLine = main.CommandLine == null ? "" : main.CommandLine;

            Dictionary<int, string> names = new Dictionary<int, string>();
            for (int i = 0; i < report.Processes.Count; i++)
            {
                ProcEntry entry = report.Processes[i];
                if (!names.ContainsKey(entry.Pid)) names.Add(entry.Pid, entry.Name);
                if (entry.Kind == ProcessKind.Codex) report.CodexPresent = true;
            }

            report.ProxyAddresses = ResolveProxyAddresses(cfg.ProxyHost);
            if (names.Count > 0)
            {
                List<TcpRow> connectionRows = rows ?? new List<TcpRow>();
                for (int i = 0; i < connectionRows.Count; i++)
                {
                    TcpRow row = connectionRows[i];
                    if (row.State != TcpStateEstablished) continue;
                    if (!names.ContainsKey(row.Pid)) continue;

                    report.AppConnections.Add(row);
                    if (report.Proxy.PortOpen && MatchesProxyEndpoint(row, report.Proxy.Port, report.ProxyAddresses))
                    {
                        report.ProxiedConnections++;
                        if (names[row.Pid] != null)
                        {
                            for (int j = 0; j < report.Processes.Count; j++)
                            {
                                if (report.Processes[j].Pid == row.Pid)
                                {
                                    if (report.Processes[j].Kind == ProcessKind.Codex) report.CodexViaProxy = true;
                                    break;
                                }
                            }
                        }
                    }
                    else if (row.IsLoopbackRemote())
                    {
                        report.LoopbackConnections++;
                    }
                    else
                    {
                        report.ExternalConnections++;
                        string remote = row.RemoteAddress.ToString() + ":" + row.RemotePort;
                        if (!report.DirectRemotes.Contains(remote) && report.DirectRemotes.Count < 8) report.DirectRemotes.Add(remote);
                    }
                }
            }

            report.UpdatedAt = DateTime.Now;
            return report;
        }

        // 代理可能运行在本机（127.0.0.1），也可能运行在局域网另一台机器（如 192.168.1.10）。
        // 这里把“远端等于代理主机:端口”的连接一律算作经代理，避免局域网代理被误报成直连泄漏。
        public static List<IPAddress> ResolveProxyAddresses(string host)
        {
            List<IPAddress> addresses = new List<IPAddress>();
            try
            {
                IPAddress literal;
                if (IPAddress.TryParse(host, out literal))
                {
                    addresses.Add(NormalizeAddress(literal));
                    return addresses;
                }
                IPAddress[] resolved = Dns.GetHostAddresses(host);
                for (int i = 0; i < resolved.Length; i++)
                {
                    IPAddress address = NormalizeAddress(resolved[i]);
                    if (address == null) continue;
                    if (!addresses.Contains(address)) addresses.Add(address);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("解析代理主机失败: " + ex.Message);
            }
            return addresses;
        }

        public static bool MatchesProxyEndpoint(TcpRow row, int proxyPort, List<IPAddress> proxyAddresses)
        {
            if (row.RemotePort != proxyPort) return false;
            IPAddress remote = NormalizeAddress(row.RemoteAddress);
            if (remote == null) return false;
            if (proxyAddresses.Count == 0) return row.IsLoopbackRemote();
            for (int i = 0; i < proxyAddresses.Count; i++)
            {
                if (proxyAddresses[i].Equals(remote)) return true;
            }
            return false;
        }

        public static Dictionary<int, string> BuildLocalPortProcessMap(List<ProcEntry> processes, List<TcpRow> rows)
        {
            Dictionary<int, string> pidNames = new Dictionary<int, string>();
            if (processes != null)
            {
                for (int i = 0; i < processes.Count; i++)
                {
                    ProcEntry entry = processes[i];
                    if (!pidNames.ContainsKey(entry.Pid)) pidNames.Add(entry.Pid, entry.Name);
                }
            }

            Dictionary<int, string> portMap = new Dictionary<int, string>();
            if (rows != null && pidNames.Count > 0)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    TcpRow row = rows[i];
                    // 排除 LISTEN（State=2），其余活跃/半关闭出站连接均记录源端口用于与 Clash /connections 关联
                    if (row.State == 2 || row.LocalPort <= 0) continue;
                    string name;
                    if (!pidNames.TryGetValue(row.Pid, out name)) continue;
                    if (!portMap.ContainsKey(row.LocalPort)) portMap.Add(row.LocalPort, name);
                }
            }
            return portMap;
        }

        public static string ResolveConnectionProcess(ClashConnection connection, Dictionary<int, string> localPortMap)
        {
            if (connection == null) return null;
            if (localPortMap != null && connection.SourcePort > 0)
            {
                string matched;
                if (localPortMap.TryGetValue(connection.SourcePort, out matched)) return matched;
            }
            // 仅保留无歧义的 ChatGPT* 名称回退；codex.exe/node.exe 等可能与独立 CLI、
            // VS Code 扩展或其他 Electron 应用同名，必须依赖本机端口映射确认归属。
            if (AppProcess.IsChatGptProcessName(connection.Process)) return connection.Process;
            return null;
        }

        private static IPAddress NormalizeAddress(IPAddress address)
        {
            if (address == null) return null;
            if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv4MappedToIPv6) return address.MapToIPv4();
            return address;
        }
    }
}
