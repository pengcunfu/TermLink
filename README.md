# TermLink（燧岚终端）

面向开发者与运维人员的 Windows 桌面 SSH / SFTP 终端客户端，对标 WindTerm，首版聚焦 SSH 核心闭环：会话管理、多标签分屏、密钥/密码认证、跳板机、代理、端口转发与 SFTP 文件管理。

- 产品显示名：**燧岚终端**
- 程序集 / 进程 / 可执行文件：`TermLink`（`TermLink.exe`）
- 技术栈：.NET 10 + WPF 薄宿主 + WebView2 + Vue 3 + xterm.js + Monaco
- 许可证：Apache License 2.0

> 当前状态：**开发中**（M1 工程骨架 + M2 核心终端 / 会话 / 保险箱 / SFTP 已落地，端口转发待实现）。规划见 [docs/产品规划.md](docs/产品规划.md)，验证记录见 [docs/技术验证报告.md](docs/技术验证报告.md)。

## 当前已实现

- SSH 连接：密码 / 公钥（含口令）/ 键盘交互、主机指纹校验、SOCKS/HTTP 代理、跳板机链
- 终端：多标签、xterm.js（WebGL）、搜索、复制粘贴、右键菜单、标签栏右键菜单、断开重连、GBK 等编码
- 会话：分组树、快速连接、导入 `~/.ssh/config`
- SFTP 文件面板：目录浏览、新建/重命名/递归删除、上传/下载（进度、取消、覆盖确认）
- 安全：DPAPI / 主密码保险箱、known_hosts 管理
- 设置中心：主题、字体与回滚、交互行为、AI Agent
- AI 运维 Agent：每台服务器独立工作目录，在终端标签中运行 Claude Code CLI，通过本地辅助命令复用 TermLink 的 SSH 连接与凭据执行远端命令、传输文件；命令执行记录、AI 工作目录文件与服务器监控（负载、CPU、内存、磁盘、网络、进程）在右侧边栏标签页展示（标签栏「记录」「目录」「监控」按钮），Markdown 文件支持渲染预览与源码切换
