import type { AppSettings, Session, SessionGroup, VaultStatus } from './contracts'

export interface Transport {
  send(message: unknown): void
  onMessage(handler: (data: unknown) => void): () => void
}

declare global {
  interface Window {
    chrome?: {
      webview?: {
        postMessage(message: unknown): void
        addEventListener(type: 'message', listener: (event: MessageEvent) => void): void
        removeEventListener(type: 'message', listener: (event: MessageEvent) => void): void
      }
    }
  }
}

/** WebView2：JS → C# 用 postMessage，C# → JS 用 PostWebMessageAsJson。 */
class WebViewTransport implements Transport {
  private readonly webview = window.chrome!.webview!

  send(message: unknown): void {
    this.webview.postMessage(message)
  }

  onMessage(handler: (data: unknown) => void): () => void {
    const listener = (event: MessageEvent) => handler(event.data)
    this.webview.addEventListener('message', listener)
    return () => this.webview.removeEventListener('message', listener)
  }
}

const defaultSettings: AppSettings = {
  theme: 'dark',
  language: 'zh-CN',
  terminal: {
    fontSize: 14,
    fontFamily: "Cascadia Mono, JetBrains Mono, Consolas, 'Courier New', monospace",
    scrollback: 50000,
    cursorBlink: true,
    lineHeight: 1.15,
  },
  behavior: {
    copyOnSelect: false,
    rightClickMode: 'menu',
    multiLinePasteConfirm: true,
    autoReconnect: false,
    logSessions: false,
  },
  security: { autoLockMinutes: 0, clearClipboard: false, clipboardClearSeconds: 30 },
  agent: { claudePath: '', extraArgs: '' },
}

/** 普通浏览器里预览 UI 用的最小假数据后端。 */
class MockTransport implements Transport {
  private settings: AppSettings = JSON.parse(JSON.stringify(defaultSettings)) as AppSettings
  private groups: SessionGroup[] = [{ id: 'grp_demo', name: '示例分组', parentId: null, order: 0, expanded: true }]
  private sessions: Session[] = [
    {
      id: 'sess_demo',
      name: 'demo-server',
      groupId: 'grp_demo',
      protocol: 'ssh',
      host: '192.168.1.10',
      port: 22,
      username: 'root',
      auth: { type: 'password' },
      proxy: { type: 'none', host: '', port: 1080 },
      jumpHosts: [],
      terminal: { type: 'xterm-256color', encoding: 'utf-8', cols: 120, rows: 40 },
      keepAlive: { enabled: true, intervalSec: 30 },
      forwarding: [],
      startupCommand: '',
      options: { compression: true, legacyAlgorithms: false, autoReconnect: false },
      notes: '',
    },
  ]
  private vault: VaultStatus = { initialized: false, locked: false, hasMasterPassword: false, mode: 'dpapi', entryCount: 0 }

  send(message: unknown): void {
    const request = message as { id: number; method: string; params?: Record<string, unknown> }
    window.setTimeout(() => {
      try {
        const result = this.handle(request.method, request.params ?? {})
        window.dispatchEvent(new MessageEvent('message', { data: { id: request.id, result } }))
      } catch (error) {
        window.dispatchEvent(
          new MessageEvent('message', {
            data: {
              id: request.id,
              error: { code: 'E_MOCK', message: error instanceof Error ? error.message : String(error) },
            },
          }),
        )
      }
    }, 10)
  }

  onMessage(handler: (data: unknown) => void): () => void {
    const listener = (event: MessageEvent) => handler(event.data)
    window.addEventListener('message', listener)
    return () => window.removeEventListener('message', listener)
  }

  private handle(method: string, params: Record<string, unknown>): unknown {
    switch (method) {
      case 'app.ready':
        return { ok: true }
      case 'app.info':
        return {
          name: '燧岚终端（浏览器预览）',
          version: '0.1.0',
          dataDir: '(mock)',
          devMode: true,
          platform: 'windows',
        }
      case 'settings.get':
        return { settings: this.settings }
      case 'settings.set':
        this.settings = params.settings as AppSettings
        return { settings: this.settings }
      case 'settings.reset':
        this.settings = JSON.parse(JSON.stringify(defaultSettings)) as AppSettings
        return { settings: this.settings }
      case 'session.tree':
        return { groups: this.groups, sessions: this.sessions }
      case 'session.save': {
        const session = params.session as Session
        const index = this.sessions.findIndex((s) => s.id === session.id)
        if (index >= 0) this.sessions[index] = session
        else this.sessions.push(session)
        return { session }
      }
      case 'session.delete':
        this.sessions = this.sessions.filter((s) => s.id !== params.id)
        return { ok: true }
      case 'session.duplicate': {
        const source = this.sessions.find((s) => s.id === params.id)
        if (!source) throw new Error('会话不存在')
        const copy = { ...source, id: `sess_${Date.now()}`, name: `${source.name} (副本)` }
        this.sessions.push(copy)
        return { session: copy }
      }
      case 'session.move':
        return { ok: true }
      case 'group.save': {
        const group = params.group as SessionGroup
        const index = this.groups.findIndex((g) => g.id === group.id)
        if (index >= 0) this.groups[index] = group
        else this.groups.push(group)
        return { group }
      }
      case 'group.delete':
        this.groups = this.groups.filter((g) => g.id !== params.id)
        return { ok: true }
      case 'session.importSshConfig':
        return { imported: 0, skipped: 0, sessions: [] }
      case 'vault.status':
        return this.vault
      case 'vault.unlock':
      case 'vault.lock':
      case 'vault.setMasterPassword':
      case 'vault.removeMasterPassword':
        this.vault = { ...this.vault, locked: false }
        return this.vault
      case 'knownHosts.list':
        return { hosts: [] }
      case 'knownHosts.remove':
      case 'knownHosts.import':
        return { ok: true, count: 0 }
      case 'ssh.connect':
        throw new Error('浏览器预览模式下无法建立 SSH 连接，请使用桌面应用')
      case 'app.pickFile':
        return { path: null }
      case 'app.openExternal':
        window.open(String(params.url ?? ''), '_blank')
        return { ok: true }
      default:
        return {}
    }
  }
}

export function createTransport(): Transport {
  return window.chrome?.webview ? new WebViewTransport() : new MockTransport()
}
