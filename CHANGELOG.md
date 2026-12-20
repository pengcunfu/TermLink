# Changelog

本文件记录 TermLink（燧岚终端）的用户可见变更。格式参考 Keep a Changelog；版本号与根目录 `VERSION`、`TermLink/TermLink.csproj` 保持一致（`make verify` 校验）。每次程序更新都必须在此记录本次实际变更。

## [0.1.0] - 2026-12-20

### 新增

- 项目初始化：工程骨架（WPF 薄宿主 + WebView2 + Vue 3 单页 + JSON-RPC bridge）、Makefile、CI 工作流与发布脚本
- SSH 连接核心：密码、公钥（含口令私钥）、键盘交互认证；主机指纹首次确认与指纹变化告警；SOCKS4/5 与 HTTP 代理；跳板机链（多跳逐级认证）
- 终端：多标签、xterm.js（WebGL 渲染、Unicode11、链接识别、搜索）、输出合批与确认流控、复制粘贴（含多行粘贴确认）、右键菜单、字号缩放跟随设置、断开/失败状态卡片与重连
- 会话管理：分组树、会话新建/编辑/删除/复制、快速连接（`user@host:port`）、导入 `~/.ssh/config`（含 ProxyJump 解析）
- 凭据保险箱：Windows DPAPI 加密存储；支持设置主密码（PBKDF2-SHA512 + AES-256-GCM）、锁定与解锁
- known_hosts 管理：查看、删除已信任的主机指纹；支持导入 OpenSSH `known_hosts`（Core 能力）
- 设置中心：外观主题（深色/浅色）、终端字体与回滚缓冲、交互行为、安全（保险箱与 known_hosts）
- 编码支持：UTF-8 / GBK / GB18030 / Big5 / Shift_JIS / ISO-8859-1（输入由 Core 转码，输出流式解码）
- 单元测试（20 项）与本地 SSH 集成测试（2 项，基于 `scripts/ssh-test-server.py`）
