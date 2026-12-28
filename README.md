# ChatGPT 代理助手（ChatGptProxyTray）

![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)

一个 Windows 托盘小工具：**只让 ChatGPT 桌面版（MSIX 应用 `OpenAI.Codex`）的网络走 Clash，不改系统代理、不需要 TUN、不需要管理员权限。**

它通过「注入 Chromium 代理参数 + 代理环境变量」的方式启动 ChatGPT，所以：

- 只影响由本工具启动的 ChatGPT 实例，其他程序完全不受影响；
- 企业 VPN / 系统代理设置零冲突；
- 托盘实时显示代理是否生效，并能检测「疑似直连」的连接。

**ChatGPT Proxy Tray** (English): a lightweight Windows tray app that routes **only** the ChatGPT desktop app (Microsoft Store MSIX package `OpenAI.Codex`) through your local Clash / mihomo proxy. It launches ChatGPT with Chromium `--proxy-server` flags and proxy environment variables, so the embedded `codex.exe` core inherits the proxy too; the tray icon reports whether traffic really goes through Clash and warns when ChatGPT is running unproxied. No TUN, no system proxy changes, no drivers, no admin rights. MIT licensed, portable single exe.

## 截图

以下为空白状态截图（ChatGPT 未运行、Clash 联动关闭，仅展示界面布局，不包含任何真实节点或连接信息）。

**状态面板**：代理 / 应用状态、连接统计，以及 ChatGPT / codex 每条连接命中的规则和代理链（`--panel`、菜单「打开状态面板」或双击托盘图标）。

![状态面板](docs/screenshots/panel.png)

**托盘菜单**：启动 / 重启 / 关闭、守护模式、Clash 联动（模式 / 节点 / TUN）、开机自启、诊断报告。

![托盘菜单](docs/screenshots/menu.png)

## 下载即用（Release）

不想自己编译的话，直接到 [Releases](https://github.com/xiaofanying/chatgpt-proxy-tray/releases/latest) 下载 `ChatGptProxyTray-v1.3.0-win-x64.zip`，解压后运行里面的 `ChatGptProxyTray.exe` 即可（绿色便携，不需要安装，也不写系统目录）。

`v1.3.0` 主要更新：适配 `OpenAI.Codex 26.1218.6710.0`，按进程树识别 ChatGPT / codex / Node 辅助进程并收紧关闭范围；启动前统一要求端口监听且 CONNECT 出网验证通过；Skydive 单独提示且不参与关闭；新增 72 项单元测试与 58 项冒烟回归。详见 [v1.3.0 更新说明](docs/releases/v1.3.0.md)。

> **开发分支更新（尚未打包进当前 Release）**：配置保存改为自动备份 + 临时文件原子替换，保存失败时保留原配置并在托盘 / 命令行明确提示；新增「未归类子进程」诊断，用来发现 ChatGPT 新版新增但尚未纳入名单的辅助进程；守护 / 托盘状态判断抽成纯函数并补充单元测试，同时接入 GitHub Actions CI。下面相关说明已按开发分支更新，下载区仍为 `v1.3.0` 发布包。

> exe 未做代码签名，首次运行可能被 SmartScreen 提示「Windows 已保护你的电脑」，点「更多信息 → 仍要运行」；如果还是被拦，先在 PowerShell 里执行 `Unblock-File .\ChatGptProxyTray.exe` 再运行。

## 环境要求

- Windows 10/11 x64
- 已安装 ChatGPT 桌面版（Microsoft Store 版，包名 `OpenAI.Codex`）
- 本机已运行 Clash / Clash Verge / Mihomo 等本地 HTTP 代理（默认混合端口 `127.0.0.1:7897`）
- .NET Framework 4.8（Windows 10 1803+ 自带）
- 编译只需要系统自带的 `csc.exe`，无需安装 .NET SDK / Visual Studio

## 快速开始

```powershell
# 1. 编译（生成 dist\ChatGptProxyTray.exe；默认保留已有的 dist\config.ini，加 -ResetConfig 可重置）
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 2. 运行
.\dist\ChatGptProxyTray.exe

# 3. 完整测试：单元测试 + 冒烟测试（可选，会启动/关闭一次 ChatGPT）
powershell -ExecutionPolicy Bypass -File .\test.ps1

# 只跑纯单元测试（不启动 ChatGPT、不修改配置/注册表）
powershell -ExecutionPolicy Bypass -File .\test-unit.ps1

# 4. 生成发布包（编译、打包并校验 dist\release\ChatGptProxyTray-v1.3.0-win-x64.zip）
powershell -ExecutionPolicy Bypass -File .\package.ps1
```

启动后托盘出现图标，右键菜单：

| 菜单项 | 作用 |
| --- | --- |
| Clash：`http://127.0.0.1:7897` 可用 | 当前代理探测状态（含 CONNECT 出网验证） |
| ChatGPT：已走代理（N 条经代理连接） | 当前应用状态 |
| 启动 / 重启为代理（一个按钮智能切换） | ChatGPT 未运行时显示「启动 ChatGPT（走代理）」；检测到直连或端口不一致时自动变成「重启为代理（接管当前实例）」，点一下即关闭并以代理方式重启；已走代理时显示「ChatGPT 已走代理」且不可点 |
| 关闭 ChatGPT | 关闭 ChatGPT 归属的全部进程（含 codex 与辅助进程；不含独立的 Codex CLI / Node，也不关闭 Skydive；会弹确认框，避免误点丢失正在生成的内容） |
| 打开状态面板 | 双击托盘图标（单击不响应，避免误触）或点此打开：支持缩放、高 DPI 与右键复制的状态/连接/规则命中窗口；底部单独显示 Skydive 运行状态，出现未归类子进程时显示橙色警告，点击可直接生成诊断 |
| 守护模式（发现直连时提示） | 勾选开关；ChatGPT 直连时弹气泡，点击气泡即接管 |
| 发现直连时自动接管（重启为代理） | 勾选开关（默认关）；发现直连自动重启为代理，会中断当前会话 |
| 开机自启（登录时启动托盘） | 勾选开关，写 `HKCU\...\Run`；不需要管理员 |
| 生成诊断报告 | 后台生成 `diag\diag-*.txt` 并打开所在文件夹 |
| Clash 联动 → 状态行 | mihomo 版本 / 代理模式 / TUN 状态（10 秒缓存，支持本机命名管道与 HTTP 外部控制） |
| Clash 联动 → 代理模式 | 规则 / 全局 / 直连，点击即切换（带勾选） |
| Clash 联动 → 选择节点 | 按策略组展开，勾选当前节点并显示最新测速延迟（ms），点击即切换 |
| Clash 联动 → TUN 模式 | 勾选开关；开启前会确认（会接管系统全部流量） |
| Clash 联动 → Clash 就绪时自动启动 ChatGPT | 勾选开关，写回 `config.ini`，默认关 |
| 重新检测 Clash | 强制刷新 Clash 状态并重新探测代理端口和出网 |
| 重新加载配置 | 手动重读 `config.ini`（托盘平时也会自动检测文件修改并热重载） |
| 打开配置文件 / 打开日志目录 | 打开 `config.ini` / `logs\` |
| 退出 | 退出托盘 |

图标颜色：**绿** = ChatGPT 已走代理且无直连泄漏；**黄** = ChatGPT 直连/端口不一致/出网验证失败，或检测到 Skydive 运行（屏幕 / 音频共享流量可能绕过代理）；**红** = 代理端口不可用，或代理模式下检测到疑似直连；**灰** = ChatGPT 未运行且 Skydive 未运行。

启动后约 8 秒会弹气泡报告验证结果（是否注入成功、有几条经代理连接、codex 核心是否继承、有无直连泄漏）。

## 命令行（便于脚本/排障）

```text
ChatGptProxyTray.exe                      启动托盘（默认）
ChatGptProxyTray.exe --status             打印代理/ChatGPT/连接状态
ChatGptProxyTray.exe --selftest           自检（配置/目标程序/代理/进程/TCP 表）
ChatGptProxyTray.exe --launch             启动 ChatGPT 并注入代理（已在运行返回 3）
ChatGptProxyTray.exe --launch --restart   先关闭再启动
ChatGptProxyTray.exe --close              关闭 ChatGPT
ChatGptProxyTray.exe --clash              打印 Clash 状态（版本/模式/TUN/策略组/当前节点）
ChatGptProxyTray.exe --clash-mode rule|global|direct   切换代理模式
ChatGptProxyTray.exe --clash-node <策略组> <节点>      切换策略组节点
ChatGptProxyTray.exe --clash-tun on|off   开关 TUN（全局接管，慎用）
ChatGptProxyTray.exe --clash-auto on|off  开关「Clash 就绪时自动启动 ChatGPT」
ChatGptProxyTray.exe --guard on|off       开关守护模式（发现直连时提示）
ChatGptProxyTray.exe --guard-auto on|off  发现直连时自动重启为代理（默认关）
ChatGptProxyTray.exe --autostart on|off   开机自启（HKCU Run）
ChatGptProxyTray.exe --diag               生成诊断报告到 diag\diag-*.txt
ChatGptProxyTray.exe --connections        打印进程连接与 Clash 规则/节点命中
ChatGptProxyTray.exe --panel              启动托盘并打开状态面板（托盘已在运行时直接唤醒置顶）
ChatGptProxyTray.exe --help / -h / /?     帮助
```

结果同时写入程序目录的 `last-result.txt`；退出码：`0` 成功、`1` 失败、`2` 参数错误、`3` 已在运行、`4` 启动失败。开启 `verify_connect` 时，若代理端口未监听或 CONNECT 验证失败，`--launch` 会拒绝启动并返回失败；`--status` 对应返回 `1`。`--guard`、`--guard-auto`、`--clash-auto`、`--autostart` 等写配置的命令在保存失败时返回 `1`，并输出 `写入配置文件失败: <原因>`（不会改动原配置）。

## 工作原理

1. **定位目标程序**：商店版 ChatGPT 的真实程序在 `C:\Program Files\WindowsApps\OpenAI.Codex_*\app\ChatGPT.exe`，但安装目录只读且直接 `CreateProcess` 会 `Access Denied`。本工具改为启动 **App Execution Alias**：
   `%LOCALAPPDATA%\Microsoft\WindowsApps\chatgpt-desktop.exe`（保留 MSIX 包身份，Windows 会把它路由到真实程序）。
2. **注入代理**：以 `UseShellExecute=false` 的 `CreateProcess` 方式启动，命令行附加
   `--proxy-server=http://127.0.0.1:7897 --proxy-bypass-list=localhost;127.0.0.1;[::1];<local> --disable-quic`
   （Chromium 网络栈强制走代理；禁用 QUIC，防止 UDP/HTTP3 绕过代理）。
   同时注入环境变量 `HTTP_PROXY / HTTPS_PROXY / ALL_PROXY / NO_PROXY`（大小写各一套）+ `NODE_USE_ENV_PROXY=1`，让子进程（如 `codex.exe`、`codex-command-runner.exe`）也继承代理。
   `NO_PROXY=127.0.0.1,localhost,::1` 必须保留 —— 否则本地网关（如 `127.0.0.1:3425`）也会被塞进代理，导致登录/推理接口失败。
   启动前按 `[proxy] verify_connect` 做端口 + CONNECT 出网门禁：验证通过才启动；端口未监听、CONNECT 失败（如返回 407 需要认证）或超时都会取消启动并在托盘提示，不会拉起一个无法联网的 ChatGPT。
3. **状态检测**：
   - 先用 Toolhelp32 快照构建进程树，只把 **ChatGPT 会话内的进程**纳入统计：`ChatGPT.exe` 根进程及其后代（`codex.exe`、`codex-*` 辅助进程、`node_repl.exe`、`node.exe`、`extension-host.exe` 等）。后代判定会用进程创建时间校验父子关系，避免 PID 复用造成误判；独立运行的 Codex CLI（`codex.exe`）和普通 Node 程序不计入，也不会被 `--close` 关闭；浏览器扩展桥接进程 `codex-chrome-native-host.exe` 不参与生命周期，仅 `ChatGpt` / `Codex` / `Helper` 归属进程参与状态、连接与关闭。
   - 仅对新出现的候选 PID 按需查 WMI `CommandLine` 并缓存；选择根进程时排除带 `--type=` 的子进程、校验父进程存活且不晚于子进程创建，避免根进程 PID 被回收给子进程后选错；从根进程命令行提取 `--proxy-server=` 与当前代理地址比对；
   - `GetExtendedTcpTable` 读内核 TCP 连接表：远端等于代理主机与端口的计入「经代理连接」，其他回环端口是本地服务，非回环远端即「疑似直连」；
   - 只有后代 `codex.exe` 会计入 `codex: 存在 / 走代理`，用来确认核心进程继承了环境变量；独立 Codex CLI 不会再被误报为 ChatGPT 的 codex 核心；
   - `Skydive.exe` 单独枚举，不进入 ChatGPT 进程集合：状态、诊断报告和面板会单独提示其运行，但不会把它算作 ChatGPT 代理成功，也不会关闭或重启它。
   - **未归类子进程**：对已确认属于 ChatGPT 根进程后代、但不在内置候选名单 / 桥接进程 / Skydive 中的进程（例如新版新增的工具宿主、`conhost.exe` 等）单独列出。状态报告提示数量，`--diag` 列出 PID、父 PID、命令行，状态面板显示橙色警告；它们**不会**计入「相关进程」、代理连接统计、泄漏判断或 `--close` 关闭范围，避免工具误杀未知进程。
4. **关闭**：只关闭 ChatGPT 归属进程（`ChatGpt` / `Codex` / `Helper`），不触碰独立 Codex CLI、普通 Node、浏览器扩展桥接进程或 Skydive。枚举属于这些进程的所有可见顶层窗口逐个 `PostMessage(WM_CLOSE)`（无可见窗口时对主窗补发关闭信号）；一旦「根进程退出」或「可见窗口全部消失」，每 200ms 轮询等待最多 2 秒收尾，提前退完即结束，超时再强制清理残留子进程。旧缓存中有归属标记的孤儿辅助进程会保留在清理范围内，避免子进程先退出父进程后残留。
5. **Clash 联动**：支持两种接入方式：
   - **本机命名管道（默认）**：自动发现 Clash Verge 的 `\\.\pipe\verge-mihomo-production-*` 管道；
   - **HTTP 外部控制（可选）**：在 `config.ini` `[clash]` 填入 `api_url` 与 `api_secret` 后，支持任意 Clash/mihomo 客户端及局域网软路由。
   通过 `/configs`、`/proxies`、`/connections` 读取模式、TUN、策略组（含节点测速延迟）与活跃连接命中，并支持热切换模式/节点/TUN。
6. **守护模式**：托盘每次刷新状态时，若代理已就绪（端口监听且 CONNECT 验证通过）且发现 ChatGPT 未走代理（直连或代理端口不一致），弹气泡提示；点击气泡或菜单「重启为代理」即可关闭并重启。也可打开「自动接管」（默认关，带 30 秒冷却）；CONNECT 验证失败时只会提示代理不可用，不会触发自动重启。
7. **开机自启**：写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `ChatGptProxyTray` 值（当前 exe 路径），不需要管理员；托盘启动时如果发现记录的是旧路径（比如移动了目录），会自动更新。
8. **诊断报告**：`--diag` 或菜单「生成诊断报告」把配置、代理探测、进程树、未归类子进程（含命令行）、TCP 连接、Clash 状态、日志尾部写成一个文本文件到程序目录的 `diag\`（`api_secret` 会自动脱敏）。
9. **状态面板**：双击托盘图标（或菜单「打开状态面板」、`--panel`，或再次运行 exe 唤醒已有实例）打开可缩放的高 DPI 面板，实时显示代理、ChatGPT、连接统计、Clash 模式/节点（含延迟）和守护开关，底部单独显示 Skydive 与未归类子进程状态（有未归类进程时点击提示行可生成诊断）；通过 `/connections` 列出 ChatGPT / codex 每条活跃连接命中的规则、代理链和上下行字节（**即使 Clash 未开启 `find-process-mode` 导致 `metadata.process` 为空，也会通过本机 TCP 连接表的源端口自动反查所属进程**；只有 `ChatGPT*` 进程名允许无源端口映射时的回退，`codex.exe` / `node.exe` 不做名称回退，避免独立 CLI 或 Node 连接被误归属），列表双缓冲防闪烁、刷新时保留选中行与滚动位置，并支持右键复制目标/规则/代理链。
10. **连接与命中查看**：`--connections` 在命令行输出同样两份数据——进程自己到代理端点的 ESTABLISHED 连接（区分「经代理 / 本地 / 直连!」），以及 Clash 侧每条连接的「进程 + 规则 + 代理链」（同样优先用源端口反查；只有 `ChatGPT*` 名称回退），用来确认流量到底走了哪个节点。
11. **配置热重载**：托盘每次刷新时检查 `config.ini` 的修改时间，变了就重新加载（代理端口、守护、Clash、UI 段全部生效），菜单里也有「重新加载配置」手动触发；改配置不需要重启托盘。
12. **配置保存保护**：托盘菜单 / 命令行写配置时，先把当前内容备份为 `config.ini.bak`，再把完整新内容写到同目录临时文件，最后通过 `File.Replace` 原子替换正式配置并保留备份。读取 / 替换失败时不会改动正式配置与备份，临时文件会清理；托盘弹错误气泡并写日志，命令行返回 `1` 和具体原因。`--guard-auto on` 同时写入 `enabled` 与 `auto_takeover` 时合并为一次保存，不会出现只写成功一半的状态。

## 配置（config.ini）

程序目录下的 `config.ini`，缺失会自动生成：

```ini
[proxy]
host=127.0.0.1
port=7897
# 配置端口不通时依次尝试
fallback_ports=7897,7890,7891,10808,10809,1080
# Chromium --proxy-bypass-list（分号分隔）
bypass_list=localhost;127.0.0.1;[::1];<local>
# 子进程 NO_PROXY（逗号分隔）
no_proxy=127.0.0.1,localhost,::1
# 启动前用端口 + CONNECT 验证出网；失败时取消启动
verify_connect=true
# CONNECT 验证目标主机和端口
verify_host=chatgpt.com:443

[target]
package_name=OpenAI.Codex
# MSIX 执行别名
alias_name=chatgpt-desktop.exe
# 可选：手动指定真实 ChatGPT.exe
exe_path=
# 追加 Chromium 参数
extra_args=

[clash]
# false = 隐藏 Clash 联动、跳过探测
enabled=true
# Clash 就绪时自动启动 ChatGPT
auto_launch=false
# 可选：手动指定 mihomo 命名管道名（留空自动发现）
pipe_name=
# 可选：Clash HTTP 外部控制地址（如 http://127.0.0.1:9097 或 http://192.168.1.10:9097）
# 填写后优先走 HTTP API（支持局域网与所有 Clash 客户端），留空则走本机命名管道
api_url=
# 可选：Clash HTTP 外部控制密钥（secret）
api_secret=

[guard]
# 守护模式：发现 ChatGPT 直连时弹提示
enabled=true
# 发现直连时自动重启为代理（会中断会话，默认关）
auto_takeover=false

[ui]
refresh_seconds=3
verify_seconds=8
```

程序通过菜单或命令行修改配置时会使用「备份 + 临时文件 + 原子替换」：原配置先复制为 `config.ini.bak`，写入失败时正式配置和备份都保持不变。若看到「保存配置失败 / 写入配置文件失败」，请检查 `config.ini` 是否被其他程序占用、只读或所在目录无写权限；释放占用后重试即可，无需手动修复被截断的配置文件。

### 局域网里的 Clash（代理在另一台机器）

代理跑在局域网另一台电脑 / 软路由上时：

1. 在跑 Clash 的那台机器上打开「允许局域网连接」（mihomo：`allow-lan: true`、`bind-address: "*"`），防火墙放行混合端口 TCP（默认 7897）；路由器若开了「客户端隔离 / AP 隔离」要关掉。
2. 在 ChatGPT 这台机器上把 `config.ini` 的 `[proxy] host` 改成代理机 IP；若想同时使用 Clash 联动（切换模式/节点、查看连接命中），在 `[clash]` 填入远端的 `api_url`（需远端开启 `external-controller`）和 `api_secret`：

   ```ini
   [proxy]
   host=192.168.1.10
   port=7897

   [clash]
   api_url=http://192.168.1.10:9097
   api_secret=你的secret
   ```

   其余不用改（`no_proxy` 仍保留 127.0.0.1，本机网关如 magpie 的 127.0.0.1:3425 不会被代理）。
3. 先跑 `--selftest`，确认输出里是 `代理: http://192.168.1.10:7897 open=True tunnel=True`，再 `--launch`。

- 状态检测、连接列表与诊断报告均已适配：连接远端等于「代理主机:端口」的会计入「经代理」，不会误报成直连泄漏。
- 代理若开了认证（`authentication`），本工具暂不支持用户名密码，建议内网不开认证，或改用防火墙限制来源 IP。

## 已验证（本项目实测）

测试环境：Windows 11 x64 + ChatGPT 桌面版 `OpenAI.Codex 26.1120.5083.0` + Clash Verge 2.5.10（混合端口 7897）。

> 2026-12-28 新版复测：ChatGPT 桌面版升级到 `OpenAI.Codex 26.1218.6710.0` 后，`--launch`、`--status`（正确识别根进程，显示 `Proxied`、外部连接 0）和 `--close` 均通过。该版本新增了 `Skydive.exe` 及若干 Node / 扩展桥接辅助进程；已补充按进程树归属、Skydive 独立提示、CONNECT 启动门禁和独立 codex/node 夹具回归测试，见下方说明与「已知限制」。

- `--selftest`：找到执行别名、代理 `127.0.0.1:7897` 可达、`CONNECT chatgpt.com:443` 返回 `HTTP/1.1 200`、TCP 表读取正常；
- `--launch`：ChatGPT 根进程命令行保留全部代理参数，8 秒内检测到多条 `127.0.0.1:7897` 连接，`codex: 存在=True 走代理=True`，外部远端 0 条；
- `--status`：`ChatGPT: Proxied`、`经代理=15 本地回环=2 外部=0`（本地回环是本地网关的正常流量）；
- `--launch`（已运行时）：返回 3 并提示用 `--restart`；
- `--launch --restart`：关闭后重启成功，状态回到 `Proxied`；
- `--close`：相关进程全部退出；改为「向所有可见窗口发 WM_CLOSE + 2 秒收尾」后，耗时从约 11 秒降到约 3 秒；
- `--clash`：读到 mihomo `v1.19.33`、`mode=rule`、`tun=false`、16 个策略组与 AI 组当前节点；
- `--clash-mode global` → 确认 `mode=global` → `--clash-mode rule` 还原：均成功；
- `--clash-node AI 香港节点` → 确认 `AI → 香港节点` → 还原 `AI → 默认节点`：均成功；
- `--clash-tun on` → 确认 TUN 开启 → `--clash-tun off` → 确认 TUN 关闭：测完 `baidu.com` 直连 200、经代理 `generate_204` 204；
- `--clash-auto on/off`：`config.ini [clash] auto_launch` 持久化正确；
- 托盘冒烟：启动后进程存活、日志无异常、第二个实例不会重复运行。
- 守护模式：直接从执行别名启动 ChatGPT（等价于从开始菜单启动）→ 日志出现「守护模式: 检测到 ChatGPT 未走代理（Unproxied）」，`--status` 显示 `ChatGPT: Unproxied`；
- 自动接管：开启 `--guard-auto on` 并重启托盘 → 30 秒内自动关闭直连实例并以代理方式重启，`--status` 回到 `Proxied`（`经代理=16 外部=0`，codex 走代理）；
- `--diag`：生成 `diag\diag-*.txt`（实测约 12 KB，随连接数和未归类进程数变化），包含配置、代理探测、进程、未归类子进程（PID / 父 PID / 命令行）、TCP 连接、Clash 状态与日志尾部；
- `--autostart on/off`：注册表 `HKCU\...\Run\ChatGptProxyTray` 写入当前 exe 路径，关闭后删除；
- 单实例唤醒：托盘运行中再次启动或执行 `--panel`，直接唤醒置顶已有状态面板并正常退出（无模态框）；
- `test.ps1`：一条命令跑完 10 组共 70 项冒烟测试 + 134 项纯单元测试，全部通过（0 失败）；其中夹具实测覆盖独立 `codex.exe` / `node.exe` 不计入、`Skydive.exe` 单独提示且不被关闭、伪装 `ChatGPT.exe` 的未归类子进程诊断、配置备份与保存失败保护；
- `test-unit.ps1`：不启动 ChatGPT、不改配置/注册表，覆盖进程名称分类、进程树归属与孤儿缓存、PID 复用/进程环、根进程选择、Clash 按源端口归属、状态统计与报告、假代理 200/407 下的 CONNECT 门禁（含 `--launch` / `--status`）、配置原子保存与失败保护、未归类子进程筛选、守护 / Skydive / 托盘图标策略；
- 2026-12-28 配置与诊断增强回归：
  - `--guard on/off` 后生成 `config.ini.bak`；独占锁住 `config.ini` 再执行 `--guard off` 时返回 `1` 且输出「写入配置文件失败」，原配置和备份内容逐字节不变、无临时文件残留；`--guard-auto on` 一次原子写入 `enabled` 与 `auto_takeover`；
  - 复制 `cmd.exe` 为 `ChatGPT.exe` 并拉起 `ping.exe` 的夹具：`--status` 报告 `ChatGPT: Unproxied` 与 `未归类子进程` 数量，`--diag` 列出 `conhost.exe` / `PING.EXE` 的 PID、父 PID、命令行和「未纳入本工具的走代理/泄漏统计」提示；相关进程数与 `--close` 范围不受影响；
  - 单元测试覆盖配置备份恢复、读取 / 写入 / 替换失败、原子替换后无残留、命令行失败提示去重、未归类子进程（已知候选 / 桥接 / 独立进程 / PID 复用不误报）、守护提示 / 自动接管 / 冷却 / 代理不可用分支、Skydive 提示节流、托盘颜色与提示文字上限；
- GitHub Actions CI：`.github/workflows/ci.yml` 在 push / pull_request 时运行 `build.ps1` 与 `test-unit.ps1`（不启动 ChatGPT、不修改系统配置，无需代理或注册表权限）；
- 2026-12-28 归属与门禁回归：独立 `codex.exe` / `node.exe` 不再计入 ChatGPT；由 ChatGPT 拉起的 `codex.exe` / `node_repl.exe` / `node.exe` 等归入同一会话并参与关闭；`Skydive.exe` 单独出现在状态、诊断、面板和托盘提示，但不进入生命周期；代理返回 407 时 `--launch` 拒绝启动并返回失败；`--connections` 优先按源端口归属，`codex` / `node` 不再做名称回退；
- `--connections` 与状态面板源端口反查：即使 Clash 未开启 `find-process-mode`（`metadata.process` 为空），仍通过本机 TCP 源端口精准反查全部 25/25 条 `ChatGPT.exe` / `codex.exe` 连接，完整列出域名、规则、代理链与上下行字节；
- Session 0 隔离：本机常驻 `codex-windows-sandbox-service.exe`（Session 0 系统服务）时不再误判为直连残留；
- 状态面板：`--panel` 打开高 DPI 可缩放窗口（带应用图标、双缓冲不闪烁、右键复制），`Shown` 后自动拉取连接列表（日志仅在命中数或错误变化时记录，不再刷屏）；
- 配置热重载：托盘运行中把 `dist\config.ini` 的 `refresh_seconds` 从 3 改成 6、再改回，日志各出现一次「配置已重新加载」，托盘无需重启；通过菜单开关写配置不再误触发二次重载；
- 托盘双击：弹出状态面板；单击不响应（避免误触，面板不常用时不会误开）；
- 启动菜单项智能切换：ChatGPT 未运行时显示「启动 ChatGPT（走代理）」，检测到直连运行时托盘变黄并切换为「重启为代理（接管当前实例）」，已走代理时显示「ChatGPT 已走代理」并禁用；
- 关闭确认：点「关闭 ChatGPT」会先弹确认框（默认焦点在「取消」），避免误关丢失正在生成的内容，且手动关闭后不会在开启自动启动时被立即拉起；
- Clash 模式 / 节点 / TUN 切换后的气泡会注明「仅当前 Clash 会话生效，重启 Clash 后恢复配置」，节点菜单附带最新测速延迟（ms）；

## 已知限制

- **只影响本工具启动的实例。** 从开始菜单 / 任务栏直接启动 ChatGPT 仍是直连；托盘检测到「直连」会变黄并提示「重启为代理」。
- **不是 fail-closed 强制。** 没有防火墙/TUN 兜底，代理进程若绕过环境变量仍可能直连（本工具会把它显示为「疑似直连」但不会阻断）。需要绝对强制时，应在 Clash 侧开 TUN + 进程规则，或加防火墙规则。
- **Skydive 只检测提示，不在代理保证或生命周期内。** `OpenAI.Codex 26.1218.6710.0` 引入了独立的 `resources\skydive\Skydive.exe`（WebRTC / STUN / TURN）。本工具会在 `--status` / `--diag` / 状态面板显示 Skydive 运行，托盘以黄色图标和提示气泡告知，但不会关闭或重启它，也不会把它算作代理成功。其 WebRTC / STUN / TURN（尤其 UDP）流量不保证经过 HTTP 代理，`--disable-quic` 和基于 TCP 的连接检测覆盖不到它，疑似直连统计也不包含 UDP/WebRTC 流量。使用屏幕 / 音频共享类功能后，建议在 Clash 侧用 TUN + 进程规则兜底检查。
- **未归类子进程只提示，不纳入代理保证或生命周期。** ChatGPT 新版新增的辅助进程如果在工具内置名单之外，会显示在 `--status` / `--diag` / 状态面板的「未归类子进程」中，但不会计入已代理进程、连接归属、疑似直连或 `--close` 范围。这能避免误关未知进程，也意味着若新版将关键联网组件改成全新名字，它的流量暂时不会被本工具的代理统计覆盖；看到橙色提示时请先看诊断命令行，必要时在 Clash 侧用 TUN + 进程规则兜底，或等待工具补充名单。
- **辅助进程按进程树归属，存在边界。** `node_repl.exe`、`node.exe`、`extension-host.exe`、`rg.exe` 等仅作为 ChatGPT 会话后代时才纳入状态、连接归属和关闭；先于托盘存在且无法追溯到 ChatGPT 根进程的孤儿辅助进程不会被纳入，独立运行的 Codex CLI（`codex.exe`）和普通 Node 程序也不会被误伤。浏览器扩展桥接进程 `codex-chrome-native-host.exe` 始终不参与生命周期，若它单独运行不会让状态变为「运行中」。PID 复用通过进程创建时间校验降低误判，但在极端快速复用或短命进程场景下仍可能有瞬态误差。
- MSIX 应用升级后包路径变化不影响本工具（始终走执行别名）；若别名名称变了，改 `config.ini` 的 `alias_name`。
- 仅支持 HTTP 代理（Clash 混合端口 / HTTP 端口）；SOCKS 未接入。
- **Clash 联动默认走本机 mihomo 命名管道**（Clash Verge 默认开启）；使用其他 Clash 客户端或局域网代理时，可在 `config.ini` 的 `[clash]` 填入 `api_url` 和 `api_secret` 改走 HTTP 外部控制。
- **TUN 开关是全局性的**：开启期间整个系统的流量都由 Clash 接管，关掉本工具不会自动还原，需要手动关回去。
- **Clash 的模式 / 节点 / TUN 切换只对当前 Clash 会话生效**（运行时热切换），重启 Clash 后会按其配置文件恢复默认值；要永久生效请直接改 Clash 配置。
- **守护模式的「自动接管」会中断 ChatGPT 当前会话**（未发出的输入可能丢失），默认只提示不自动重启。
- 单实例：托盘只允许运行一个；再次启动或执行 `--panel` 会直接唤醒已有托盘的状态面板。

## 故障排查

- 看 `logs\app.log` 和程序目录 `last-result.txt`；
- 启动失败提示找不到执行别名：在 `config.ini` 里把 `target.exe_path` 指向真实的 `ChatGPT.exe`；
- 启动被取消并提示 `代理端口已监听但 CONNECT 验证失败`：检查代理能否访问 `verify_host`（默认 `chatgpt.com:443`）、是否需要认证或 UDP/QUIC 是否正常；临时可设 `verify_connect=false` 跳过出网验证（仍做端口探测）；
- 启动后状态是「直连」：说明单实例机制复用了旧进程，用「重启为代理」；
- 本地网关（如 magpie `127.0.0.1:3425`）报网络错误：确认 `no_proxy` 含 `127.0.0.1`。
- 托盘或命令行提示「保存配置失败 / 写入配置文件失败」：检查 `config.ini` 是否被编辑器 / 杀毒软件占用、是否只读、目录是否可写；工具会保留原配置与 `.bak`，释放占用后重试即可。
- 状态显示「未归类子进程: N 个」：运行 `--diag` 或点击面板上的橙色提示查看这些进程的 PID、父 PID 和命令行，确认它们是否联网、是否走代理；工具不会自动关闭它们。

## 目录结构

```text
Codex_Proxy/
├─ build.ps1                    # csc 编译脚本
├─ package.ps1                  # 发布打包（版本/清单校验、zip、SHA256、发布说明）
├─ test.ps1                     # 完整测试（编译/单元/自检/状态/诊断/配置/自启/托盘/启动关闭/进程夹具）
├─ test-unit.ps1                # 纯单元测试（不启动 ChatGPT，不改配置/注册表）
├─ config.ini                   # 默认配置
├─ LICENSE                      # MIT 许可证
├─ docs/releases/               # 各版本更新说明
├─ docs/screenshots/            # README 截图（panel.png / menu.png）
├─ .github/workflows/ci.yml     # GitHub Actions：编译 + 纯单元测试
├─ .github/ISSUE_TEMPLATE/      # issue 模板（bug / feature）
├─ tools/CaptureMain.cs         # 开发用：重新生成 README 截图
├─ tests/UnitTests.cs           # 单元测试与假代理 CONNECT 夹具
├─ src/
│  ├─ app.manifest              # High-DPI（PerMonitorV2）与 Windows 10/11 兼容清单
│  ├─ Native.cs                 # P/Invoke（AttachConsole/GetExtendedTcpTable/DestroyIcon…）
│  ├─ AutoStart.cs              # 开机自启（HKCU Run）
│  ├─ Core.cs                   # 日志、配置解析、代理参数/环境变量
│  ├─ Probe.cs                  # Clash 端口探测、CONNECT 验证、TCP 连接表
│  ├─ Clash.cs                  # mihomo REST（命名管道 + HTTP 外部控制）：模式/节点/延迟/TUN/JSON 解析
│  ├─ Diag.cs                   # 诊断报告生成
│  ├─ AppProcess.cs             # 轻量进程枚举 + WMI 缓存、状态判定、关闭、定位与启动 ChatGPT
│  ├─ Status.cs                 # 状态聚合（代理/App/连接/泄漏/源端口反查）
│  ├─ Panel.cs                  # 状态面板（可缩放/双缓冲/连接与规则命中列表/右键复制）
│  ├─ TrayContext.cs            # 托盘 UI（NotifyIcon + 异步刷新 + 菜单 + 单实例唤醒）
│  ├─ TrayPolicy.cs             # 纯策略：守护 / Skydive 提示 / 托盘颜色与提示文字
│  └─ Program.cs                # 入口 + 命令行模式
├─ dist/                        # 编译输出
└─ logs/                        # 运行时日志
```

## 许可证

[MIT License](LICENSE) © 2026 xiaofanying
