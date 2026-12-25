# Changelog

本文件记录 TermLink（燧岚终端）的用户可见变更。格式参考 Keep a Changelog；版本号与根目录 `VERSION`、`TermLink/TermLink.csproj` 保持一致（`make verify` 校验）。每次程序更新都必须在此记录本次实际变更。

## [0.3.0] - 2026-12-25

### 新增

- AI 运维 Agent（Claude Code）：会话侧栏点击 ✦ 按钮即可为对应服务器打开 Agent 终端标签，通过本地 ConPTY 直接运行 Claude Code CLI
- 每台服务器一个独立工作目录（数据目录 `agents\<会话ID>`）：自动生成受管区块的 `CLAUDE.md`（服务器地址、跳板机链、用户备注、安全约定，保留用户自己写的内容）、`.termlink/` 连接配置与辅助脚本、`.claude/settings.json` 权限预置
- 本地桥接命令 `termlink-remote.cmd`：Claude Code 通过它复用 TermLink 托管的 SSH 连接与凭据在远端执行命令（`exec`，支持超时与退出码）、SFTP 上传/下载（`upload` / `download`）与 `info`，支持密码、私钥、跳板机、代理，凭据不落地、不暴露给子进程
- Agent 标签状态卡片、状态栏与标签栏文案区分 SSH / AI Agent；关闭与重开标签对应结束/重新启动 Claude Code 会话
- 命令执行记录：右侧边栏新增「命令记录」标签页（与「SFTP 文件」并列，可通过标签栏右侧「记录」按钮或标签右键菜单「查看命令记录」打开/切换），展示当前会话每次通过 `termlink-remote` 执行的远端命令、上传与下载，包括时间、耗时、退出码/状态、可展开的 stdout / stderr / 错误详情，支持按类型筛选、复制命令与清空；记录持久化到工作目录 `.termlink/history.jsonl`，新记录实时刷新
- AI 工作目录文件浏览：右侧边栏新增「工作目录」标签页（可通过标签栏右侧「目录」按钮或标签右键菜单「查看 AI 工作目录」打开/切换），浏览当前服务器 AI 工作目录下的文件与子目录（隐藏 `.termlink` / `.claude` 内部目录），支持进入子目录、预览文本文件（最多 512 KB）、复制内容、用系统默认程序打开文件、在资源管理器中打开工作目录；Claude 执行命令后自动刷新
- 设置中心新增「AI Agent」页：可配置 Claude Code CLI 路径（留空自动查找 PATH 与常见安装目录）与启动参数
- 单元测试新增 Agent 工作目录、CLI 定位、命名管道协议、ConPTY 终端、命令记录与辅助脚本端到端用例

### 修复

- 修复 AI Agent 标签激活时 SFTP 文件面板提示「SSH 连接不存在或已断开」：SFTP 面板现在可绑定 AI Agent 标签，按需复用同一会话的 SSH 凭据（含跳板机、代理、主机指纹校验）浏览与传输文件，Agent 退出时自动关闭对应 SFTP 通道

### 变更

- 抽取 SSH 连接链 `SshChain` 供终端会话与 Agent 远程执行复用（跳板机、代理、主机指纹校验行为不变）
- `SftpService` 支持注册外部 SFTP 客户端提供方，以复用 Agent 远程会话的连接能力

## [0.2.0] - 2026-12-23

### 变更

- 发布产物保持框架依赖单文件，不打包 .NET 运行时，用户需自行安装 .NET 10 Desktop Runtime 与 WebView2 Runtime

## [0.1.0] - 2026-12-23

### 新增

- 项目初始化：工程骨架（WPF 薄宿主 + WebView2 + Vue 3 单页 + JSON-RPC bridge）、Makefile、CI 工作流与发布脚本
- SSH 连接核心：密码、公钥（含口令私钥）、键盘交互认证；主机指纹首次确认与指纹变化告警；SOCKS4/5 与 HTTP 代理；跳板机链（多跳逐级认证）
- 终端：多标签、xterm.js（WebGL 渲染、Unicode11、链接识别、搜索）、输出合批与确认流控、复制粘贴（含多行粘贴确认）、右键菜单、字号缩放跟随设置、断开/失败状态卡片与重连
- 会话管理：分组树、会话新建/编辑/删除/复制、快速连接（`user@host:port`）、导入 `~/.ssh/config`（含 ProxyJump 解析）
- 凭据保险箱：Windows DPAPI 加密存储；支持设置主密码（PBKDF2-SHA512 + AES-256-GCM）、锁定与解锁
- known_hosts 管理：查看、删除已信任的主机指纹；支持导入 OpenSSH `known_hosts`（Core 能力）
- 设置中心：外观主题（深色/浅色）、终端字体与回滚缓冲、交互行为、安全（保险箱与 known_hosts）
- 编码支持：UTF-8 / GBK / GB18030 / Big5 / Shift_JIS / ISO-8859-1（输入由 Core 转码，输出流式解码）
- 标签栏右键菜单：断开/重新连接、关闭、关闭其他/右侧/左侧/所有标签（批量关闭前统一确认）
- SFTP 文件面板：右侧停靠，默认展开，标签栏右侧与状态栏 `SFTP 文件` 按钮开关；目录浏览（路径栏、上一级、刷新、隐藏文件、符号链接）、新建文件夹、重命名、递归删除、复制路径、上传/下载（覆盖确认、进度与速度、取消、清除已完成）
- SFTP 流畅度优化：目录列表前端缓存（重访秒开并后台刷新）、按连接保留浏览状态、符号链接类型并发判定、大目录行 `content-visibility` 优化、切换/刷新加载指示；侧栏移除快速连接输入框
- 单元测试（20 项）与本地 SSH / SFTP 集成测试（4 项，基于 `scripts/ssh-test-server.py`）
