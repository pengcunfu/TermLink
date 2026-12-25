import { defineStore } from 'pinia'
import { ElMessage } from 'element-plus'
import { rpc, RpcError } from '@/bridge/rpc'
import type { AppInfo, AppSettings, VaultStatus } from '@/bridge/contracts'
import { applyDocumentTheme, storeTheme } from '@/utils/theme'

export function defaultSettings(): AppSettings {
  return {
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
}

export function errorMessage(error: unknown): string {
  if (error instanceof RpcError) return error.message
  if (error instanceof Error) return error.message
  return String(error)
}

export const useAppStore = defineStore('app', {
  state: () => ({
    info: null as AppInfo | null,
    settings: defaultSettings(),
    vault: {
      initialized: false,
      locked: false,
      hasMasterPassword: false,
      mode: 'dpapi',
      entryCount: 0,
    } as VaultStatus,
    maximized: false,
    bootstrapped: false,
  }),

  getters: {
    isDark: (state) => state.settings.theme === 'dark',
  },

  actions: {
    async bootstrap() {
      try {
        await rpc.invoke('app.ready')
        const [info, settingsRes, vault] = await Promise.all([
          rpc.invoke('app.info'),
          rpc.invoke('settings.get'),
          rpc.invoke('vault.status'),
        ])
        this.info = info
        this.settings = settingsRes.settings
        this.vault = vault
        this.applyTheme()
        rpc.on('window.stateChanged', (payload) => {
          this.maximized = payload.maximized
        })
      } catch (error) {
        ElMessage.error(`初始化失败：${errorMessage(error)}`)
      } finally {
        this.bootstrapped = true
      }
    },

    applyTheme() {
      applyDocumentTheme(this.settings.theme)
      storeTheme(this.settings.theme)
    },

    async saveSettings(next: AppSettings) {
      const res = await rpc.invoke('settings.set', { settings: next })
      this.settings = res.settings
      this.applyTheme()
    },

    async resetSettings() {
      const res = await rpc.invoke('settings.reset')
      this.settings = res.settings
      this.applyTheme()
    },

    async toggleMaximize() {
      const res = await rpc.invoke('window.maximize')
      this.maximized = res.maximized
    },

    async refreshVault() {
      this.vault = await rpc.invoke('vault.status')
    },

    async unlockVault(password?: string): Promise<boolean> {
      try {
        this.vault = await rpc.invoke('vault.unlock', { password })
        return true
      } catch (error) {
        ElMessage.error(errorMessage(error))
        return false
      }
    },

    async lockVault() {
      this.vault = await rpc.invoke('vault.lock')
    },

    async setMasterPassword(password: string): Promise<boolean> {
      try {
        this.vault = await rpc.invoke('vault.setMasterPassword', { password })
        ElMessage.success('主密码已设置')
        return true
      } catch (error) {
        ElMessage.error(errorMessage(error))
        return false
      }
    },

    async removeMasterPassword(): Promise<boolean> {
      try {
        this.vault = await rpc.invoke('vault.removeMasterPassword')
        ElMessage.success('已移除主密码，改用系统凭据保护')
        return true
      } catch (error) {
        ElMessage.error(errorMessage(error))
        return false
      }
    },
  },
})
