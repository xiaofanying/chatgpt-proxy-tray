using System;

namespace ChatGptProxyTray
{
    internal enum TrayColor
    {
        Gray,
        Green,
        Yellow,
        Red
    }

    internal sealed class TrayVisual
    {
        public TrayColor Color;
        public string Tooltip = "";
    }

    internal enum GuardAction
    {
        None,
        ClearNotification,
        Notify,
        Takeover
    }

    internal static class GuardPolicy
    {
        public const int CooldownSeconds = 30;

        public static GuardAction Decide(
            AppState app,
            bool proxyUsable,
            bool guardEnabled,
            bool autoTakeover,
            bool directNotified,
            bool guardAutoRunning,
            bool actionBusy,
            TimeSpan sinceLastAutoTakeover)
        {
            if (app != AppState.Unproxied && app != AppState.ProxiedOtherPort) return GuardAction.ClearNotification;
            // 代理不可用或 CONNECT 验证失败时不锁死提示状态，等代理真正可用后再提示/接管
            if (!proxyUsable) return GuardAction.None;
            if (!guardEnabled || directNotified || guardAutoRunning || actionBusy) return GuardAction.None;
            if (sinceLastAutoTakeover.TotalSeconds < CooldownSeconds) return GuardAction.None;
            return autoTakeover ? GuardAction.Takeover : GuardAction.Notify;
        }
    }

    internal enum SkydiveAction
    {
        None,
        ClearNotification,
        Notify
    }

    internal static class SkydivePolicy
    {
        public const int BalloonQuietSeconds = 8;

        public static SkydiveAction Decide(
            bool running,
            bool notified,
            bool actionBusy,
            bool guardAutoRunning,
            TimeSpan sinceLastBalloon)
        {
            if (!running) return SkydiveAction.ClearNotification;
            if (notified) return SkydiveAction.None;
            if (sinceLastBalloon.TotalSeconds < BalloonQuietSeconds) return SkydiveAction.None;
            if (actionBusy || guardAutoRunning) return SkydiveAction.None;
            return SkydiveAction.Notify;
        }
    }

    internal static class TrayPolicy
    {
        public const int MaxTooltipLength = 62;
        private const string SkydiveSuffix = " · Skydive 运行中（WebRTC 可能直连）";

        public static TrayVisual Describe(StatusReport report)
        {
            TrayVisual visual = new TrayVisual();
            if (report == null)
            {
                visual.Color = TrayColor.Gray;
                return visual;
            }

            ProxyProbeResult proxy = report.Proxy ?? new ProxyProbeResult();
            if (!proxy.PortOpen)
            {
                visual.Color = TrayColor.Red;
                visual.Tooltip = "Clash :" + proxy.Port + " 不可用";
            }
            else if (report.App == AppState.Proxied && report.HasLeak)
            {
                visual.Color = TrayColor.Red;
                int directCount = report.DirectRemotes != null ? report.DirectRemotes.Count : 0;
                visual.Tooltip = "代理模式下检测到疑似直连 " + directCount + " 条";
            }
            else if (!proxy.TunnelOk)
            {
                visual.Color = TrayColor.Yellow;
                visual.Tooltip = "Clash :" + proxy.Port + " 端口通但出网验证失败";
            }
            else
            {
                switch (report.App)
                {
                    case AppState.Proxied:
                        visual.Color = TrayColor.Green;
                        visual.Tooltip = "ChatGPT 已走代理 :" + proxy.Port;
                        break;
                    case AppState.ProxiedOtherPort:
                        visual.Color = TrayColor.Yellow;
                        visual.Tooltip = "ChatGPT 代理端口不一致";
                        break;
                    case AppState.Unproxied:
                        visual.Color = TrayColor.Yellow;
                        visual.Tooltip = "ChatGPT 直连中 · 右键重启";
                        break;
                    default:
                        visual.Color = TrayColor.Gray;
                        visual.Tooltip = "ChatGPT 未运行 · Clash :" + proxy.Port;
                        break;
                }
            }

            if (report.SkydiveRunning)
            {
                if (visual.Color == TrayColor.Green)
                {
                    visual.Color = TrayColor.Yellow;
                    visual.Tooltip = "ChatGPT 已走代理 · Skydive 运行中（WebRTC 可能直连）";
                }
                else if (visual.Color == TrayColor.Gray)
                {
                    visual.Color = TrayColor.Yellow;
                    visual.Tooltip = "ChatGPT 未运行 · Skydive 运行中（WebRTC 可能直连）";
                }
                else
                {
                    visual.Tooltip += SkydiveSuffix;
                }
            }

            if (visual.Tooltip.Length > MaxTooltipLength)
            {
                visual.Tooltip = visual.Tooltip.Substring(0, MaxTooltipLength);
            }
            return visual;
        }
    }
}
