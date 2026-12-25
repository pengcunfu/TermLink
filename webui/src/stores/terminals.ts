import { defineStore } from 'pinia'
import { ElMessageBox } from 'element-plus'
import { rpc } from '@/bridge/rpc'
import type { AuthPrompt, HostKeyPrompt, Session } from '@/bridge/contracts'
import { base64ToBytes } from '@/utils/base64'

export interface Tab {
  id: string
  kind: 'ssh' | 'agent'
  sessionId: string
  title: string
  encoding: string
  connectionId: string | null
  state: 'connecting' | 'connected' | 'disconnected' | 'failed'
  message: string
  reconnectToken: number
  cols: number
  rows: number
  workspaceDir?: string
}

type Writer = (bytes: Uint8Array) => void

interface SshStatePayload {
  connectionId: string
  sessionId: string
  state: Tab['state']
  message?: string
}

// xterm 实例与写入回调不放进响应式状态，按 connectionId 登记
const writers = new Map<string, Writer>()
const pendingData = new Map<string, Uint8Array[]>()
const pendingBytes = new Map<string, number>()
const earlyStates = new Map<string, SshStatePayload>()
const MAX_PENDING_PER_CONNECTION = 8 * 1024 * 1024
let eventsBound = false
let tabSeq = 0

function nextTabId() {
  tabSeq += 1
  return `tab_${Date.now().toString(36)}_${tabSeq}`
}

export const useTerminalsStore = defineStore('terminals', {
  state: () => ({
    tabs: [] as Tab[],
    activeTabId: null as string | null,
    hostKeyPrompt: null as HostKeyPrompt | null,
    authPrompt: null as AuthPrompt | null,
    closeRequestActiveCount: 0,
  }),

  getters: {
    activeTab: (state) => state.tabs.find((t) => t.id === state.activeTabId) ?? null,
    connectedCount: (state) => state.tabs.filter((t) => t.state === 'connected').length,
  },

  actions: {
    init() {
      if (eventsBound) return
      eventsBound = true

      rpc.on('ssh.data', (payload) => {
        const bytes = base64ToBytes(payload.data)
        const writer = writers.get(payload.connectionId)
        if (writer) {
          writer(bytes)
          return
        }
        const total = (pendingBytes.get(payload.connectionId) ?? 0) + bytes.length
        if (total > MAX_PENDING_PER_CONNECTION) return
        pendingBytes.set(payload.connectionId, total)
        const list = pendingData.get(payload.connectionId) ?? []
        list.push(bytes)
        pendingData.set(payload.connectionId, list)
      })

      rpc.on('ssh.state', (payload) => {
        const tab = this.tabs.find((t) => t.connectionId === payload.connectionId)
        if (!tab) {
          earlyStates.set(payload.connectionId, payload)
          return
        }
        this.applyState(tab, payload)
      })

      rpc.on('ssh.hostKeyPrompt', (payload) => {
        this.hostKeyPrompt = payload
      })

      rpc.on('ssh.authPrompt', (payload) => {
        this.authPrompt = payload
      })

      rpc.on('window.closeRequested', (payload) => {
        this.closeRequestActiveCount = payload.activeCount
        void this.confirmCloseWindow()
      })
    },

    applyState(tab: Tab, payload: SshStatePayload) {
      tab.state = payload.state
      tab.message = payload.message ?? ''
      if (payload.state === 'connected' || payload.state === 'connecting') tab.message = ''
    },

    openSession(session: Session): Tab {
      const tab: Tab = {
        id: nextTabId(),
        kind: 'ssh',
        sessionId: session.id,
        title: session.name || session.host,
        encoding: session.terminal?.encoding || 'utf-8',
        connectionId: null,
        state: 'connecting',
        message: '',
        reconnectToken: 0,
        cols: session.terminal?.cols || 120,
        rows: session.terminal?.rows || 40,
      }
      this.tabs.push(tab)
      this.activeTabId = tab.id
      return tab
    },

    openAgent(session: Session): Tab {
      const tab: Tab = {
        id: nextTabId(),
        kind: 'agent',
        sessionId: session.id,
        title: `AI · ${session.name || session.host}`,
        encoding: 'utf-8',
        connectionId: null,
        state: 'connecting',
        message: '',
        reconnectToken: 0,
        cols: session.terminal?.cols || 120,
        rows: session.terminal?.rows || 36,
      }
      this.tabs.push(tab)
      this.activeTabId = tab.id
      return tab
    },

    setActive(tabId: string) {
      if (this.tabs.some((t) => t.id === tabId)) this.activeTabId = tabId
    },

    async connectTab(tabId: string, cols: number, rows: number) {
      const tab = this.tabs.find((t) => t.id === tabId)
      if (!tab || tab.connectionId) return
      tab.state = 'connecting'
      tab.message = ''
      tab.cols = cols
      tab.rows = rows
      try {
        let connectionId: string
        if (tab.kind === 'agent') {
          const res = await rpc.invoke('agent.open', { sessionId: tab.sessionId, cols, rows })
          connectionId = res.connectionId
          tab.workspaceDir = res.workspaceDir
          if (res.title) tab.title = res.title
        } else {
          const res = await rpc.invoke('ssh.connect', { sessionId: tab.sessionId, cols, rows })
          connectionId = res.connectionId
        }
        // 标签可能在等待响应期间被关闭
        if (!this.tabs.some((t) => t.id === tabId)) {
          void rpc.invoke('ssh.disconnect', { connectionId }).catch(() => {})
          return
        }
        tab.connectionId = connectionId
        const early = earlyStates.get(connectionId)
        if (early) {
          earlyStates.delete(connectionId)
          this.applyState(tab, early)
        }
      } catch (error) {
        tab.state = 'failed'
        tab.message = error instanceof Error ? error.message : String(error)
      }
    },

    reconnectTab(tabId: string) {
      const tab = this.tabs.find((t) => t.id === tabId)
      if (!tab) return
      if (tab.connectionId) {
        unregisterWriter(tab.connectionId)
        void rpc.invoke('ssh.disconnect', { connectionId: tab.connectionId }).catch(() => {})
      }
      tab.connectionId = null
      tab.state = 'connecting'
      tab.message = ''
      tab.reconnectToken += 1
    },

    async closeTab(tabId: string) {
      const index = this.tabs.findIndex((t) => t.id === tabId)
      if (index < 0) return
      const tab = this.tabs[index]
      if (tab.connectionId) {
        unregisterWriter(tab.connectionId)
        void rpc.invoke('ssh.disconnect', { connectionId: tab.connectionId }).catch(() => {})
      }
      this.tabs.splice(index, 1)
      if (this.activeTabId === tabId) {
        const next = this.tabs[Math.min(index, this.tabs.length - 1)]
        this.activeTabId = next?.id ?? null
      }
    },

    disconnectTab(tabId: string) {
      const tab = this.tabs.find((t) => t.id === tabId)
      if (!tab || !tab.connectionId) return
      void rpc.invoke('ssh.disconnect', { connectionId: tab.connectionId }).catch(() => {})
    },

    updateTabSize(tabId: string, cols: number, rows: number) {
      const tab = this.tabs.find((t) => t.id === tabId)
      if (!tab) return
      if (tab.cols === cols && tab.rows === rows) return
      tab.cols = cols
      tab.rows = rows
      if (tab.connectionId && tab.state === 'connected') {
        void rpc.invoke('ssh.resize', { connectionId: tab.connectionId, cols, rows }).catch(() => {})
      }
    },

    registerWriter(connectionId: string, writer: Writer) {
      writers.set(connectionId, writer)
      const pending = pendingData.get(connectionId)
      if (pending?.length) {
        pendingData.delete(connectionId)
        pendingBytes.delete(connectionId)
        for (const bytes of pending) writer(bytes)
      }
    },

    unregisterWriter(connectionId: string) {
      writers.delete(connectionId)
      pendingData.delete(connectionId)
      pendingBytes.delete(connectionId)
      earlyStates.delete(connectionId)
    },

    acknowledge(connectionId: string, bytes: number) {
      void rpc.invoke('ssh.ack', { connectionId, bytes }).catch(() => {})
    },

    async respondHostKey(accept: boolean) {
      const prompt = this.hostKeyPrompt
      if (!prompt) return
      this.hostKeyPrompt = null
      await rpc.invoke('ssh.hostKeyDecision', { promptId: prompt.promptId, accept }).catch(() => {})
    },

    async respondAuth(responses: string[] | null) {
      const prompt = this.authPrompt
      if (!prompt) return
      this.authPrompt = null
      await rpc.invoke('ssh.authRespond', { promptId: prompt.promptId, responses }).catch(() => {})
    },

    async confirmCloseWindow() {
      const count = this.closeRequestActiveCount
      try {
        await ElMessageBox.confirm(
          `当前还有 ${count} 个活动终端会话，关闭窗口将全部断开。`,
          '确认退出',
          { confirmButtonText: '断开并退出', cancelButtonText: '取消', type: 'warning' },
        )
        await rpc.invoke('window.close', { force: true })
      } catch {
        // 用户取消
      }
    },
  },
})

export function unregisterWriter(connectionId: string) {
  writers.delete(connectionId)
  pendingData.delete(connectionId)
  pendingBytes.delete(connectionId)
  earlyStates.delete(connectionId)
}
