import { defineStore } from 'pinia'
import { rpc } from '@/bridge/rpc'
import { errorMessage } from '@/stores/app'
import type { SftpEntry, SftpTransfer } from '@/bridge/contracts'

export interface SftpView {
  opened: boolean
  homePath: string
  currentPath: string
  entries: SftpEntry[]
  /** 目标目录没有缓存时的首屏加载 */
  loading: boolean
  /** 已有内容展示时的后台刷新 */
  refreshing: boolean
  error: string
  selectedPath: string | null
  showHidden: boolean
}

let eventsBound = false
const samples = new Map<string, { time: number; bytes: number }>()
// 目录列表缓存（非响应式）：再次进入目录时先展示缓存，再后台刷新
const dirCache = new Map<string, SftpEntry[]>()
const loadTokens = new Map<string, number>()

function cacheKey(connectionId: string, path: string): string {
  return `${connectionId}\u0000${path}`
}

function createView(): SftpView {
  return {
    opened: false,
    homePath: '',
    currentPath: '',
    entries: [],
    loading: false,
    refreshing: false,
    error: '',
    selectedPath: null,
    showHidden: false,
  }
}

export const useSftpStore = defineStore('sftp', {
  state: () => ({
    visible: true,
    activeTab: 'sftp' as 'sftp' | 'history' | 'workspace' | 'monitor',
    views: {} as Record<string, SftpView>,
    transfers: [] as SftpTransfer[],
    speeds: {} as Record<string, number>,
  }),

  getters: {
    activeTransfers: (state) => state.transfers.filter((t) => t.state === 'queued' || t.state === 'transferring'),
  },

  actions: {
    init() {
      if (eventsBound) return
      eventsBound = true
      rpc.on('sftp.progress', (payload) => this.applyTransfer(payload))
      rpc.on('sftp.transferDone', (payload) => this.applyTransfer(payload))
    },

    viewOf(connectionId: string): SftpView {
      if (!this.views[connectionId]) {
        this.views[connectionId] = createView()
      }
      return this.views[connectionId]
    },

    applyTransfer(next: SftpTransfer) {
      const index = this.transfers.findIndex((t) => t.transferId === next.transferId)
      if (index >= 0) this.transfers[index] = next
      else this.transfers.unshift(next)

      if (next.state === 'transferring' || next.state === 'queued') {
        const now = performance.now()
        const prev = samples.get(next.transferId)
        if (prev && now - prev.time >= 250) {
          const elapsed = (now - prev.time) / 1000
          const delta = next.transferredBytes - prev.bytes
          if (elapsed > 0 && delta >= 0) {
            const instant = delta / elapsed
            const old = this.speeds[next.transferId] ?? 0
            this.speeds[next.transferId] = old > 0 ? old * 0.6 + instant * 0.4 : instant
          }
          samples.set(next.transferId, { time: now, bytes: next.transferredBytes })
        } else if (!prev) {
          samples.set(next.transferId, { time: now, bytes: next.transferredBytes })
        }
      } else {
        samples.delete(next.transferId)
        if (this.speeds[next.transferId] !== undefined) delete this.speeds[next.transferId]
      }
    },

    togglePanel(tab: 'sftp' | 'history' | 'workspace' | 'monitor' = 'sftp') {
      if (this.visible && this.activeTab === tab) {
        this.visible = false
        return
      }
      this.visible = true
      this.activeTab = tab
    },

    showPanel(tab: 'sftp' | 'history' | 'workspace' | 'monitor') {
      this.visible = true
      this.activeTab = tab
    },

    async loadTransfers(connectionId: string) {
      try {
        const res = await rpc.invoke('sftp.transfers', { connectionId })
        for (const transfer of res.transfers) {
          if (!this.transfers.some((t) => t.transferId === transfer.transferId)) {
            this.transfers.push(transfer)
          }
        }
        this.transfers.sort((a, b) => b.createdAt - a.createdAt)
      } catch {
        // 忽略历史加载失败
      }
    },

    /** 打开 SFTP 通道并进入家目录；已打开过则直接回到上次目录并后台刷新。 */
    async open(connectionId: string) {
      const view = this.viewOf(connectionId)
      if (view.opened) {
        if (view.currentPath) await this.navigate(connectionId, view.currentPath)
        return
      }
      const token = (loadTokens.get(connectionId) ?? 0) + 1
      loadTokens.set(connectionId, token)
      view.loading = true
      view.error = ''
      try {
        const res = await rpc.invoke('sftp.open', { connectionId })
        if (loadTokens.get(connectionId) !== token) return
        view.opened = true
        view.homePath = res.homePath
        await this.navigate(connectionId, res.homePath)
        void this.loadTransfers(connectionId)
      } catch (e) {
        if (loadTokens.get(connectionId) !== token) return
        view.error = errorMessage(e)
        view.loading = false
      }
    },

    async navigate(connectionId: string, path: string) {
      const view = this.viewOf(connectionId)
      const key = cacheKey(connectionId, path)
      const cached = dirCache.get(key)
      const token = (loadTokens.get(connectionId) ?? 0) + 1
      loadTokens.set(connectionId, token)

      const pathChanged = view.currentPath !== path
      view.currentPath = path
      view.error = ''
      if (pathChanged) view.selectedPath = null

      if (cached) {
        view.entries = cached
        view.loading = false
        view.refreshing = true
      } else {
        view.entries = []
        view.loading = true
        view.refreshing = false
      }

      try {
        const res = await rpc.invoke('sftp.list', { connectionId, path })
        if (loadTokens.get(connectionId) !== token) return
        dirCache.set(key, res.entries)
        dirCache.set(cacheKey(connectionId, res.path), res.entries)
        view.currentPath = res.path
        view.entries = res.entries
        view.error = ''
        if (view.selectedPath && !res.entries.some((e) => e.path === view.selectedPath)) {
          view.selectedPath = null
        }
      } catch (e) {
        if (loadTokens.get(connectionId) !== token) return
        view.error = errorMessage(e)
        if (!cached) view.entries = []
      } finally {
        if (loadTokens.get(connectionId) === token) {
          view.loading = false
          view.refreshing = false
        }
      }
    },

    /** 后台刷新当前目录：保留已显示的条目，不闪烁。 */
    async refresh(connectionId: string) {
      const view = this.viewOf(connectionId)
      if (!view.currentPath) return
      const token = (loadTokens.get(connectionId) ?? 0) + 1
      loadTokens.set(connectionId, token)
      view.refreshing = true
      view.error = ''
      try {
        const res = await rpc.invoke('sftp.list', { connectionId, path: view.currentPath })
        if (loadTokens.get(connectionId) !== token) return
        dirCache.set(cacheKey(connectionId, view.currentPath), res.entries)
        dirCache.set(cacheKey(connectionId, res.path), res.entries)
        view.currentPath = res.path
        view.entries = res.entries
        view.loading = false
        if (view.selectedPath && !res.entries.some((e) => e.path === view.selectedPath)) {
          view.selectedPath = null
        }
      } catch (e) {
        if (loadTokens.get(connectionId) !== token) return
        view.error = errorMessage(e)
      } finally {
        if (loadTokens.get(connectionId) === token) {
          view.refreshing = false
          view.loading = false
        }
      }
    },

    invalidate(connectionId: string, path?: string) {
      if (path) {
        dirCache.delete(cacheKey(connectionId, path))
        return
      }
      const prefix = `${connectionId}\u0000`
      for (const key of [...dirCache.keys()]) {
        if (key.startsWith(prefix)) dirCache.delete(key)
      }
    },

    select(connectionId: string, path: string | null) {
      this.viewOf(connectionId).selectedPath = path
    },

    toggleHidden(connectionId: string) {
      const view = this.viewOf(connectionId)
      view.showHidden = !view.showHidden
    },

    async upload(connectionId: string, localPath: string, remotePath: string, overwrite: boolean) {
      const res = await rpc.invoke('sftp.upload', { connectionId, localPath, remotePath, overwrite })
      return res.transferId
    },

    async download(connectionId: string, remotePath: string, localPath: string) {
      const res = await rpc.invoke('sftp.download', { connectionId, remotePath, localPath })
      return res.transferId
    },

    async cancelTransfer(transferId: string) {
      await rpc.invoke('sftp.cancelTransfer', { transferId }).catch(() => {})
    },

    clearFinished() {
      this.transfers = this.transfers.filter((t) => t.state === 'queued' || t.state === 'transferring')
    },
  },
})
