<div align="center">

<img src="TermLink/Resources/icon.png" width="96" alt="TermLink logo" />

# TermLink · 燧岚终端

**面向开发者与运维人员的 Windows 桌面 SSH / SFTP 终端客户端**

[![Release](https://img.shields.io/github/v/release/pengcunfu/TermLink?color=4f8cff&label=release)](https://github.com/pengcunfu/TermLink/releases)
[![CI](https://img.shields.io/github/actions/workflow/status/pengcunfu/TermLink/ci.yml?branch=main&label=ci)](https://github.com/pengcunfu/TermLink/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/pengcunfu/TermLink?label=license)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-blue)
![.NET](https://img.shields.io/badge/.NET-10-512bd4)
![Vue](https://img.shields.io/badge/Vue-3-42b883)

以 WindTerm 为参考的现代化远程终端：多标签 SSH、跳板机、代理、端口转发、SFTP 文件管理，以及内置的 AI 运维 Agent。

</div>

## 目录

- [功能特性](#功能特性)
- [下载安装](#下载安装)
- [快速开始](#快速开始)
- [从源码构建](#从源码构建)
- [项目结构](#项目结构)
- [开发与测试](#开发与测试)
- [贡献指南](#贡献指南)
- [许可证](#许可证)

## 功能特性

### 终端与会话

- **多标签终端**：基于 xterm.js（WebGL 渲染、Unicode11、链接识别），支持搜索、字号缩放、复制粘贴（多行粘贴确认）、右键菜单与标签栏右键菜单
- **会话管理**：分组树、会话新建 / 编辑 / 复制 / 删除、快速连接（`user@host:port`）、导入 `~/.ssh/config`（含 `ProxyJump` 解析）
- **连接能力**：密码、公钥（含口令私钥）、键盘交互认证；SOCKS4/5 与 HTTP 代理；多跳跳板机链；断开重连与状态卡片
- **编码支持**：UTF-8 / GBK / GB18030 / Big5 / Shift_JIS / ISO-8859-1
- **端口转发**：规划中（见 [产品规划](docs/产品规划.md)）

### SFTP 文件管理

- 右侧停靠面板，支持目录浏览（路径栏、隐藏文件、符号链接）、新建文件夹、重命名、递归删除
- 上传 / 下载（覆盖确认、进度与速度、取消、清除已完成）
- 前端目录缓存与按连接保留浏览状态，大目录流畅浏览

### 安全

- **凭据保险箱**：Windows DPAPI 加密存储，支持设置主密码（PBKDF2-SHA512 + AES-256-GCM）、锁定与解锁
- **主机指纹校验**：首次连接确认、指纹变化告警，known_hosts 查看 / 删除 / 导入 OpenSSH `known_hosts`
- 敏感数据仅在本地服务层处理，不传入渲染进程、不写入日志

### AI 运维 Agent

- 为每台服务器提供独立工作目录，在终端标签中运行 [Claude Code](https://www.anthropic.com/claude-code) CLI
- 本地桥接命令 `termlink-remote` 复用 TermLink 托管的 SSH 连接与凭据执行远端命令、上传 / 下载文件，凭据不落地
- 右侧边栏提供：
  - **命令记录**：每次远端命令、上传、下载的时间、耗时、退出码与 stdout / stderr
  - **工作目录**：浏览与预览 AI 工作目录文件，Markdown 支持渲染预览与源码切换
  - **服务器监控**：主机信息、CPU 与负载、内存 / Swap、磁盘、网络速率、Top 进程，每 3 秒自动刷新

### 其他

- 外观主题（深色 / 浅色）、终端字体与回滚缓冲、交互行为设置中心
- 标签栏批量操作：关闭其他 / 右侧 / 左侧 / 所有标签

## 下载安装

前往 [GitHub Releases](https://github.com/pengcunfu/TermLink/releases) 下载最新版本：

| 文件 | 说明 |
| --- | --- |
| `TermLink.exe` | 单文件可执行程序（框架依赖） |
| `TermLink-<version>-win-x64.zip` | 完整压缩包 |
| `*.sha256` | 对应产物的 SHA-256 校验值 |

**运行环境**（Windows 10 / 11 x64）：

- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
- Microsoft Edge WebView2 Runtime（Windows 11 通常已预装）

## 快速开始

1. 启动 TermLink，点击侧边栏「新建会话」，填写主机、端口、用户名与认证方式。
2. 首次连接时确认服务器主机指纹。
3. 双击会话打开终端；如需传输文件，点击标签栏右侧或状态栏的 **SFTP 文件** 按钮。
4. 如需 AI 运维助手，点击会话旁的 ✦ 按钮，即可为该服务器打开 AI Agent 标签，并在右侧「记录」「目录」「监控」标签页查看运行情况。

> 应用数据默认保存在用户数据目录，可通过环境变量 `TERMLINK_DATA_DIR` 指定自定义目录，便于多实例调试。

## 从源码构建

### 前置要求

- Windows 10 / 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Node.js](https://nodejs.org/) 20+（CI 使用 24）
- GNU Make（Windows 下使用 Git for Windows 自带的 `make` 与 `sh`）

### 常用命令

```bash
make webui   # 构建 Vue 单页（首次自动 npm install）
make build   # Release 构建整个解决方案
make run     # 启动 Vite dev server + Debug 宿主（默认端口 15173）
make test    # xunit 单元测试
make publish # 单文件发布 -> publish/win-x64/TermLink.exe
make verify  # 版本一致性校验
```

调试环境变量：

| 变量 | 说明 |
| --- | --- |
| `TERMLINK_DATA_DIR` | 数据目录 |
| `TERMLINK_WEBUI_URL` | Vite dev server 地址 |
| `TERMLINK_WEBUI_DEVTOOLS=1` | 启用 DevTools |

## 项目结构

```text
TermLink/
├── TermLink/          WPF 薄宿主（无边框窗口、WebView2、WebShellBridge）
├── TermLink.Core/     服务层（net10.0，不依赖 WPF，可单测）
│   ├── Settings/      全局设置
│   ├── Sessions/      会话、分组与 SSH config 解析
│   ├── Vault/         凭据保险箱
│   ├── KnownHosts/    主机指纹
│   ├── Ssh/           SSH 连接、认证与终端输出
│   └── Services/      核心服务定位器
├── TermLink.Tests/    xunit 测试（仅引用 Core）
├── webui/             Vue 3 + Vite + TypeScript + Pinia + Element Plus
├── docs/              产品规划与技术文档
├── scripts/           构建、发布、校验与本地测试脚本
└── Makefile           统一构建入口
```

架构说明：桌面宿主仅承载 WebView2 与窗口生命周期；界面由 Vue 3 单页实现，通过进程内 WebMessage JSON-RPC 调用 `TermLink.Core` 服务层，不启动本地 HTTP 服务。终端输出采用 base64 字节流 + 确认流控（`ssh.ack`）。

## 开发与测试

- 设计约定与编码规范见 [AGENTS.md](AGENTS.md)，产品规划见 [docs/产品规划.md](docs/产品规划.md)。
- 变更记录见 [CHANGELOG.md](CHANGELOG.md)，版本号由根目录 `VERSION` 维护，`make verify` 校验 `VERSION`、项目文件与 CHANGELOG 的一致性。
- 本地集成测试可借助 `scripts/ssh-test-server.py` 启动测试用 SSH / SFTP 服务。
- 提交信息使用中文，格式参考 `功能: ...`、`修复: ...`、`杂项: ...`。

## 贡献指南

欢迎提交 Issue 与 Pull Request：

1. Fork 本仓库并创建特性分支（如 `feat/port-forwarding`）。
2. 保持改动聚焦，并在 [CHANGELOG.md](CHANGELOG.md) 中记录用户可见变更。
3. 确保 `make test` 与 `make build` 通过。
4. 提交 Pull Request，描述变更内容与验证方式。

- 问题反馈：[GitHub Issues](https://github.com/pengcunfu/TermLink/issues)
- 安全相关问题请勿公开提交 Issue，请联系维护者。

## 许可证

本项目基于 [Apache License 2.0](LICENSE) 开源，版权归 TermLink 贡献者所有。详见 [LICENSE](LICENSE) 与 [NOTICE](NOTICE)。
