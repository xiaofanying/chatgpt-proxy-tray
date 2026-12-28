using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ChatGptProxyTray
{
    internal static class Diag
    {
        private const int TcpStateEstablished = 5;

        public static string DirectoryPath
        {
            get { return Path.Combine(Log.BaseDirectory, "diag"); }
        }

        public static string Collect(AppConfig cfg, out string error)
        {
            error = "";
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                string path = Path.Combine(DirectoryPath, "diag-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");

                StringBuilder builder = new StringBuilder();
                builder.AppendLine("== ChatGPT 代理助手 诊断报告 ==");
                builder.AppendLine("生成时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                builder.AppendLine("程序: " + System.Reflection.Assembly.GetExecutingAssembly().Location);
                builder.AppendLine("系统: " + Environment.OSVersion.VersionString + "  64bit=" + Environment.Is64BitOperatingSystem);
                builder.AppendLine();

                builder.AppendLine("== 配置 ==");
                builder.AppendLine("文件: " + cfg.ConfigPath + (File.Exists(cfg.ConfigPath) ? "" : "（缺失，使用默认值）"));
                builder.AppendLine("代理: " + cfg.BuildProxyUrl(cfg.ProxyPort) + "  verify_connect=" + cfg.VerifyConnect + "  verify_host=" + cfg.VerifyHost);
                builder.AppendLine("备选端口: " + JoinPorts(cfg.FallbackPorts));
                builder.AppendLine("bypass_list: " + cfg.BypassList);
                builder.AppendLine("no_proxy: " + cfg.NoProxy);
                builder.AppendLine("目标: package=" + cfg.PackageName + "  alias=" + cfg.AliasName);
                builder.AppendLine("  exe_path=" + cfg.ExePath + "  extra_args=" + cfg.ExtraArgs);
                builder.AppendLine("Clash 联动: enabled=" + cfg.ClashEnabled + "  auto_launch=" + cfg.AutoLaunchOnClash +
                                   "  pipe_name=" + cfg.ClashPipeName + "  api_url=" + cfg.ClashApiUrl +
                                   "  api_secret=" + (cfg.ClashApiSecret.Length > 0 ? "(已设置)" : ""));
                builder.AppendLine("守护模式: enabled=" + cfg.GuardEnabled + "  auto_takeover=" + cfg.GuardAutoTakeover);
                builder.AppendLine("界面: refresh=" + cfg.RefreshSeconds + "s  verify=" + cfg.VerifySeconds + "s");
                builder.AppendLine("开机自启: " + (AutoStart.IsEnabled() ? "开：" + AutoStart.CommandLine() : "关"));
                builder.AppendLine();

                ProxyProbeResult probe = ClashProbe.Detect(cfg);
                StatusReport report = StatusEvaluator.Evaluate(cfg, probe);

                builder.AppendLine("== 代理与状态 ==");
                builder.AppendLine("探测: " + probe.ProxyUrl + "  open=" + probe.PortOpen + "  tunnel=" + probe.TunnelOk);
                if (probe.Detail.Length > 0) builder.AppendLine("  " + probe.Detail);
                builder.AppendLine("ChatGPT: " + report.App + " — " + report.AppStateText);
                if (report.DetectedProxyUrl.Length > 0) builder.AppendLine("  检测到的代理: " + report.DetectedProxyUrl);
                if (report.MainCommandLine.Length > 0) builder.AppendLine("  根进程命令行: " + Truncate(report.MainCommandLine, 600));
                builder.AppendLine("连接: 经代理=" + report.ProxiedConnections + "  本地回环=" + report.LoopbackConnections + "  外部=" + report.ExternalConnections);
                builder.AppendLine("codex: 存在=" + report.CodexPresent + "  走代理=" + report.CodexViaProxy);
                if (report.SkydiveRunning)
                {
                    builder.AppendLine("Skydive: 运行中（" + report.SkydiveProcesses.Count +
                                       " 个进程） — 其 WebRTC/STUN/TURN 流量不保证经过 HTTP 代理");
                }
                if (report.UnclassifiedProcesses.Count > 0)
                {
                    builder.AppendLine("未归类子进程: " + report.UnclassifiedProcesses.Count +
                                       " 个（不在已知辅助进程名单中，请确认是否走代理）");
                }
                builder.AppendLine("疑似直连: " + (report.HasLeak ? string.Join(", ", report.DirectRemotes.ToArray()) : "无"));
                builder.AppendLine();

                builder.AppendLine("== 相关进程（" + report.Processes.Count + " 个） ==");
                AppendProcesses(builder, report);
                builder.AppendLine();

                builder.AppendLine("== 相关进程的 ESTABLISHED 连接（最多 40 条） ==");
                AppendConnections(builder, report);
                builder.AppendLine();

                if (report.SkydiveRunning)
                {
                    builder.AppendLine("== Skydive（" + report.SkydiveProcesses.Count + " 个进程） ==");
                    for (int i = 0; i < report.SkydiveProcesses.Count; i++)
                    {
                        ProcEntry sky = report.SkydiveProcesses[i];
                        builder.AppendLine("- pid=" + sky.Pid + " " + sky.Name);
                    }
                    builder.AppendLine("提示: Skydive 的 WebRTC/STUN/TURN 流量不保证经过 HTTP 代理；本工具不关闭 Skydive。");
                    builder.AppendLine();
                }

                builder.AppendLine("== 未归类子进程（" + report.UnclassifiedProcesses.Count + " 个） ==");
                AppendUnclassifiedProcesses(builder, report);
                builder.AppendLine();

                if (cfg.ClashEnabled)
                {
                    builder.AppendLine("== Clash 联动 ==");
                    ClashState clash = ClashApi.GetState(cfg);
                    if (clash.ApiAvailable)
                    {
                        builder.AppendLine("API: 可用  通道=" + clash.EndpointDisplay);
                        builder.AppendLine("版本=" + clash.Version + "  mode=" + clash.Mode + "  tun=" + clash.TunEnabled + "  GLOBAL=" + clash.GlobalNow);
                        builder.AppendLine("策略组 " + clash.Groups.Count + " 个:");
                        for (int i = 0; i < clash.Groups.Count; i++)
                        {
                            ClashGroup group = clash.Groups[i];
                            builder.AppendLine("  - " + group.Name + " → " + group.Now + "（" + group.Options.Count + " 项）");
                        }
                    }
                    else
                    {
                        builder.AppendLine("API: 不可用 — " + clash.Error);
                    }
                    builder.AppendLine();
                }

                builder.AppendLine("== 日志尾部（最后 80 行） ==");
                AppendLogTail(builder, 80);

                File.WriteAllText(path, builder.ToString(), Encoding.UTF8);
                Log.Info("已生成诊断报告: " + path);
                return path;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Error("生成诊断报告失败", ex);
                return null;
            }
        }

        private static void AppendProcesses(StringBuilder builder, StatusReport report)
        {
            List<ProcEntry> processes = report.Processes;
            List<TcpRow> rows = report.AppConnections;
            if (processes.Count == 0)
            {
                builder.AppendLine("（没有 ChatGPT 相关进程）");
                return;
            }
            for (int i = 0; i < processes.Count; i++)
            {
                ProcEntry entry = processes[i];
                int established = 0;
                int proxied = 0;
                int external = 0;
                for (int j = 0; j < rows.Count; j++)
                {
                    TcpRow row = rows[j];
                    if (row.Pid != entry.Pid || row.State != TcpStateEstablished) continue;
                    established++;
                    if (report.Proxy.PortOpen && StatusEvaluator.MatchesProxyEndpoint(row, report.Proxy.Port, report.ProxyAddresses))
                    {
                        proxied++;
                    }
                    else if (!row.IsLoopbackRemote())
                    {
                        external++;
                    }
                }
                builder.AppendLine("- pid=" + entry.Pid + " ppid=" + entry.ParentPid + " kind=" + entry.Kind + " " + entry.Name +
                                   "  established=" + established + " 经代理=" + proxied + " 外部=" + external);
                if (entry.CommandLine != null && entry.CommandLine.Length > 0)
                {
                    builder.AppendLine("    cmd: " + Truncate(entry.CommandLine, 600));
                }
            }
        }

        private static void AppendConnections(StringBuilder builder, StatusReport report)
        {
            List<ProcEntry> processes = report.Processes;
            List<TcpRow> rows = report.AppConnections;
            if (processes.Count == 0)
            {
                builder.AppendLine("（没有相关进程）");
                return;
            }

            int count = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                TcpRow row = rows[i];
                if (row.State != TcpStateEstablished) continue;
                if (count >= 40)
                {
                    builder.AppendLine("…（已截断）");
                    break;
                }
                string kind;
                if (report.Proxy.PortOpen && StatusEvaluator.MatchesProxyEndpoint(row, report.Proxy.Port, report.ProxyAddresses)) kind = "经代理";
                else if (row.IsLoopbackRemote()) kind = "本地";
                else kind = "直连!";
                builder.AppendLine("  pid=" + row.Pid + " " + row.LocalAddress + ":" + row.LocalPort +
                                   " -> " + row.RemoteAddress + ":" + row.RemotePort + " [" + kind + "]");
                count++;
            }
            if (count == 0) builder.AppendLine("（没有 ESTABLISHED 连接）");
        }

        private static void AppendUnclassifiedProcesses(StringBuilder builder, StatusReport report)
        {
            List<ProcEntry> processes = report.UnclassifiedProcesses;
            if (processes == null || processes.Count == 0)
            {
                builder.AppendLine("（无）");
                return;
            }
            AppProcess.FillCommandLines(processes);
            for (int i = 0; i < processes.Count; i++)
            {
                ProcEntry entry = processes[i];
                builder.AppendLine("- pid=" + entry.Pid + " ppid=" + entry.ParentPid + " " + entry.Name);
                if (entry.CommandLine != null && entry.CommandLine.Length > 0)
                {
                    builder.AppendLine("    cmd: " + Truncate(entry.CommandLine, 600));
                }
                else
                {
                    builder.AppendLine("    cmd: （无法读取命令行）");
                }
            }
            builder.AppendLine("提示: 这些进程未纳入本工具的走代理/泄漏统计；请根据命令行确认其流量是否走代理。");
        }

        private static void AppendLogTail(StringBuilder builder, int maxLines)
        {
            try
            {
                if (!File.Exists(Log.LogFile))
                {
                    builder.AppendLine("（没有日志文件）");
                    return;
                }
                string[] lines = File.ReadAllLines(Log.LogFile, Encoding.UTF8);
                int start = Math.Max(0, lines.Length - maxLines);
                for (int i = start; i < lines.Length; i++) builder.AppendLine(lines[i]);
            }
            catch (Exception ex)
            {
                builder.AppendLine("（读取日志失败: " + ex.Message + "）");
            }
        }

        private static string JoinPorts(List<int> ports)
        {
            string text = "";
            for (int i = 0; i < ports.Count; i++)
            {
                if (i > 0) text += ",";
                text += ports[i];
            }
            return text;
        }

        private static string Truncate(string text, int maxLength)
        {
            if (text == null) return "";
            if (text.Length <= maxLength) return text;
            return text.Substring(0, maxLength) + "…";
        }
    }
}
