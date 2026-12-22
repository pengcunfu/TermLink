# AGENTS.md

给在本仓库工作的 AI 编码助手（Claude Code / Cursor / Codex 等）的说明。写代码前先读本页。

## 项目

**TermLink**（显示名「燧岚终端」）：Windows 桌面 SSH / SFTP 终端客户端，对标 WindTerm。.NET 10 + WPF 薄宿主 + Vue 3 单页界面，主窗口由一个 WebView2 承载 SPA；进程内 WebMessage JSON-RPC 调用服务层，无本地 HTTP。解决方案是 `TermLink.slnx`。

- `TermLink/`：WPF 薄宿主（无边框窗口、WebView2 初始化、WebShellBridge、窗口状态）。程序集 / 进程 / 产物名是 `TermLink`
- `TermLink.Core/`：服务层（`net10.0`，不依赖 WPF，可单测）。模块按目录组织：`Settings`（全局设置）、`Sessions`（会话/分组/SSH config 解析）、`Vault`（凭据保险箱）、`KnownHosts`（主机指纹）、`Ssh`（SSH 连接、认证、终端输出）、`Services/CoreServices`（静态服务定位器）
- `TermLink.Tests/`：xunit，只引用 Core
- `webui/`：Vue 3 + Vite + TS + Pinia + Element Plus；终端 xterm.js
- `docs/`：规划与技术文档（`产品规划.md` 为准）

## 硬性约定

1. 前后端契约改动必须两处同步：`webui/src/bridge/contracts.ts` 与 `TermLink/WebShell/WebShellBridge.cs` 的 `DispatchAsync` switch。
2. Makefile 保持纯 ASCII（`LC_ALL=C grep -c '[^ -~	]' Makefile` 必须为 0）。
3. 版本与变更记录分开维护：`VERSION`、`TermLink/TermLink.csproj` 的 `<Version>` 与 `CHANGELOG.md` 顶部条目保持一致，`make verify` 校验。
4. 中文提交信息，不附加任何 AI 署名。
5. 前端对后端的所有调用走 `@/bridge/rpc`，不要直接 `window.chrome.webview`。
6. 私钥、密码、口令等敏感数据只在 `TermLink.Core` 中处理，不传给渲染进程，不写入日志。
7. 终端输出走 base64 字节流 + 确认流控（`ssh.ack`），不要绕过流控直接刷事件。
8. 不要结束用户正在运行的 TermLink 进程；需要验证时用独立的 `TERMLINK_DATA_DIR` 另起实例。

## 常用命令

```bash
make webui   # 构建 Vue 单页（首次自动 npm install）
make build   # Release 构建整个解决方案
make run     # 启动 Vite dev server + Debug 宿主（默认端口 15173）
make test    # xunit 单元测试
make publish # 单文件发布 -> publish/win-x64/TermLink.exe
make verify  # 版本一致性校验
```

调试环境变量：`TERMLINK_DATA_DIR`（数据目录）、`TERMLINK_WEBUI_URL`（Vite dev server）、`TERMLINK_WEBUI_DEVTOOLS=1`（DevTools）。
