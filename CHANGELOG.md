# Changelog

本文件记录 TermLink（燧岚终端）的用户可见变更。格式参考 Keep a Changelog；版本号与根目录 `VERSION`、`TermLink/TermLink.csproj` 保持一致（`make verify` 校验）。每次程序更新都必须在此记录本次实际变更。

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
