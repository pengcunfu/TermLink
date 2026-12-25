<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { useAppStore, errorMessage } from '@/stores/app'
import { useSessionsStore } from '@/stores/sessions'
import { useTerminalsStore } from '@/stores/terminals'
import { useSftpStore } from '@/stores/sftp'
import { installWindowResize } from '@/utils/windowResize'
import type { Session } from '@/bridge/contracts'
import TitleBar from '@/components/TitleBar.vue'
import SessionSidebar from '@/components/SessionSidebar.vue'
import TerminalTabs from '@/components/TerminalTabs.vue'
import TerminalPane from '@/components/TerminalPane.vue'
import StatusBar from '@/components/StatusBar.vue'
import SessionDialog from '@/components/SessionDialog.vue'
import SettingsDialog from '@/components/SettingsDialog.vue'
import HostKeyDialog from '@/components/HostKeyDialog.vue'
import AuthPromptDialog from '@/components/AuthPromptDialog.vue'
import SftpPanel from '@/components/SftpPanel.vue'
import AgentHistoryPanel from '@/components/AgentHistoryPanel.vue'
import AgentWorkspacePanel from '@/components/AgentWorkspacePanel.vue'
import ServerMonitorPanel from '@/components/ServerMonitorPanel.vue'
import type { SessionPreset } from '@/components/SessionSidebar.vue'

const app = useAppStore()
const sessions = useSessionsStore()
const terminals = useTerminalsStore()
const sftp = useSftpStore()

const sidebarOpen = ref(true)
const settingsOpen = ref(false)
const sessionDialogOpen = ref(false)
const editingSession = ref<Session | null>(null)
const sessionPreset = ref<SessionPreset | null>(null)
let uninstallResize: (() => void) | null = null

onMounted(async () => {
  terminals.init()
  sftp.init()
  await app.bootstrap()
  try {
    await sessions.load()
  } catch (error) {
    ElMessage.error(`加载会话失败：${errorMessage(error)}`)
  }
  uninstallResize = installWindowResize(() => !app.maximized)
  window.addEventListener('keydown', onGlobalKeydown)
})

onBeforeUnmount(() => {
  uninstallResize?.()
  window.removeEventListener('keydown', onGlobalKeydown)
})

function openNewSession(preset?: SessionPreset) {
  editingSession.value = null
  sessionPreset.value = preset ?? null
  sessionDialogOpen.value = true
}

function openEditSession(session: Session) {
  editingSession.value = session
  sessionPreset.value = null
  sessionDialogOpen.value = true
}

function onConnect(session: Session) {
  terminals.openSession(session)
}

function onAgent(session: Session) {
  terminals.openAgent(session)
}

function onSessionSaved(session: Session, connect: boolean) {
  if (connect) terminals.openSession(session)
}

async function closeActiveTab() {
  const tab = terminals.activeTab
  if (!tab) return
  if (tab.state === 'connected' || tab.state === 'connecting') {
    const isAgent = tab.kind === 'agent'
    try {
      await ElMessageBox.confirm(
        isAgent ? `关闭「${tab.title}」将结束当前 Claude Code 会话。` : `关闭「${tab.title}」将断开当前 SSH 连接。`,
        '关闭标签',
        {
          confirmButtonText: isAgent ? '结束并关闭' : '断开并关闭',
          cancelButtonText: '取消',
          type: 'warning',
        },
      )
    } catch {
      return
    }
  }
  await terminals.closeTab(tab.id)
}

function cycleTab(delta: number) {
  if (terminals.tabs.length < 2) return
  const index = terminals.tabs.findIndex((t) => t.id === terminals.activeTabId)
  const next = (index + delta + terminals.tabs.length) % terminals.tabs.length
  terminals.setActive(terminals.tabs[next].id)
}

function onGlobalKeydown(event: KeyboardEvent) {
  const ctrl = event.ctrlKey && !event.altKey && !event.metaKey
  if (!ctrl) return
  if (event.code === 'Comma') {
    event.preventDefault()
    settingsOpen.value = true
  } else if (!event.shiftKey && event.code === 'KeyB') {
    event.preventDefault()
    sidebarOpen.value = !sidebarOpen.value
  } else if (!event.shiftKey && event.code === 'KeyT') {
    event.preventDefault()
    openNewSession()
  } else if (event.shiftKey && event.code === 'KeyW') {
    event.preventDefault()
    void closeActiveTab()
  } else if (event.code === 'Tab') {
    event.preventDefault()
    cycleTab(event.shiftKey ? -1 : 1)
  } else if (event.shiftKey && event.code === 'KeyL' && app.vault.hasMasterPassword && !app.vault.locked) {
    event.preventDefault()
    void app.lockVault()
  }
}

async function importConfig() {
  try {
    const result = await sessions.importSshConfig()
    if (result.imported === 0 && result.skipped === 0) ElMessage.info('~/.ssh/config 中没有可导入的 Host')
    else ElMessage.success(`已导入 ${result.imported} 个会话`)
  } catch (error) {
    ElMessage.error(errorMessage(error))
  }
}
</script>

<template>
  <div class="app-shell">
    <TitleBar @open-settings="settingsOpen = true" />

    <div class="app-body">
      <SessionSidebar
        v-if="sidebarOpen"
        @connect="onConnect"
        @agent="onAgent"
        @edit="openEditSession"
        @new="openNewSession"
      />

      <main class="main-area">
        <div v-if="app.vault.locked" class="vault-banner">
          <span>凭据保险箱已锁定，已保存的密码与私钥口令暂时不可用。</span>
          <button class="banner-btn" @click="settingsOpen = true">去解锁</button>
        </div>

        <TerminalTabs @new="openNewSession()" />

        <div class="workspace">
          <div class="terminal-stage">
            <TerminalPane
              v-for="tab in terminals.tabs"
              :key="tab.id"
              :tab="tab"
              :active="tab.id === terminals.activeTabId"
            />

            <div v-if="terminals.tabs.length === 0" class="empty-state">
              <svg class="empty-logo" width="56" height="56" viewBox="0 0 24 24" aria-hidden="true">
                <rect x="2" y="4" width="20" height="16" rx="3.5" fill="none" stroke="currentColor" stroke-width="1.4" />
                <path
                  d="M6.5 9.5l3 2.5-3 2.5M12 14.5h5"
                  fill="none"
                  stroke="currentColor"
                  stroke-width="1.6"
                  stroke-linecap="round"
                  stroke-linejoin="round"
                />
              </svg>
              <h2>燧岚终端</h2>
              <p class="empty-sub">从左侧选择会话连接，或快速开始：</p>
              <div class="empty-actions">
                <button class="empty-btn primary" @click="openNewSession()">新建会话</button>
                <button class="empty-btn" @click="importConfig">导入 ~/.ssh/config</button>
                <button class="empty-btn" @click="settingsOpen = true">打开设置</button>
              </div>
              <ul class="tips">
                <li><kbd>Ctrl</kbd>+<kbd>T</kbd> 新建会话 · <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>W</kbd> 关闭标签 · <kbd>Ctrl</kbd>+<kbd>Tab</kbd> 切换标签</li>
                <li><kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>C</kbd> / <kbd>Ctrl</kbd>+<kbd>V</kbd> 复制粘贴 · <kbd>Ctrl</kbd>+<kbd>F</kbd> 查找 · <kbd>Ctrl</kbd>+<kbd>B</kbd> 折叠侧栏</li>
              </ul>
            </div>
          </div>
          <aside v-if="sftp.visible" class="side-dock">
            <div class="side-head">
              <button class="side-tab" :class="{ active: sftp.activeTab === 'sftp' }" @click="sftp.activeTab = 'sftp'">
                SFTP 文件
              </button>
              <button
                class="side-tab"
                :class="{ active: sftp.activeTab === 'history' }"
                @click="sftp.activeTab = 'history'"
              >
                命令记录
              </button>
              <button
                class="side-tab"
                :class="{ active: sftp.activeTab === 'workspace' }"
                @click="sftp.activeTab = 'workspace'"
              >
                工作目录
              </button>
              <button
                class="side-tab"
                :class="{ active: sftp.activeTab === 'monitor' }"
                @click="sftp.activeTab = 'monitor'"
              >
                监控
              </button>
              <span class="side-host ellipsis" :title="terminals.activeTab?.title">{{ terminals.activeTab?.title ?? '' }}</span>
              <button class="side-close" title="关闭侧边栏" @click="sftp.visible = false">
                <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true">
                  <path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" />
                </svg>
              </button>
            </div>
            <SftpPanel v-show="sftp.activeTab === 'sftp'" embedded />
            <AgentHistoryPanel
              v-show="sftp.activeTab === 'history'"
              :session-id="terminals.activeTab?.sessionId ?? ''"
            />
            <AgentWorkspacePanel
              v-show="sftp.activeTab === 'workspace'"
              :session-id="terminals.activeTab?.sessionId ?? ''"
              :active="sftp.activeTab === 'workspace'"
            />
            <ServerMonitorPanel
              v-show="sftp.activeTab === 'monitor'"
              :session-id="terminals.activeTab?.sessionId ?? ''"
              :active="sftp.activeTab === 'monitor' && sftp.visible"
            />
          </aside>
        </div>
      </main>
    </div>

    <StatusBar />

    <SessionDialog
      v-model="sessionDialogOpen"
      :session="editingSession"
      :preset="sessionPreset"
      @saved="onSessionSaved"
    />
    <SettingsDialog v-model="settingsOpen" />
    <HostKeyDialog />
    <AuthPromptDialog />
  </div>
</template>

<style scoped>
.app-shell {
  height: 100%;
  display: flex;
  flex-direction: column;
  background: var(--bg-editor);
  color: var(--text);
  min-width: 0;
}
.app-body {
  flex: 1;
  min-height: 0;
  display: flex;
}
.main-area {
  flex: 1;
  min-width: 0;
  min-height: 0;
  display: flex;
  flex-direction: column;
  background: var(--bg-editor);
}
.vault-banner {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 12px;
  padding: 6px 12px;
  font-size: 12px;
  color: var(--warn-text);
  background: var(--warn-bg);
  border-bottom: 1px solid var(--yellow);
  flex-shrink: 0;
}
.banner-btn {
  height: 22px;
  padding: 0 10px;
  border: 1px solid var(--yellow);
  border-radius: 4px;
  background: transparent;
  color: var(--warn-text);
  font-size: 11.5px;
  cursor: pointer;
}
.banner-btn:hover {
  background: var(--bg-hover);
}
.side-dock {
  width: 360px;
  flex-shrink: 0;
  display: flex;
  flex-direction: column;
  min-height: 0;
  background: var(--bg-sidebar);
  border-left: 1px solid var(--border-subtle);
}
.side-head {
  height: 34px;
  display: flex;
  align-items: stretch;
  gap: 2px;
  padding: 0 6px 0 4px;
  border-bottom: 1px solid var(--border-subtle);
  flex-shrink: 0;
}
.side-tab {
  border: none;
  background: transparent;
  color: var(--text-muted);
  font-size: 12px;
  padding: 0 9px;
  cursor: pointer;
  position: relative;
  white-space: nowrap;
}
.side-tab:hover {
  color: var(--text);
}
.side-tab.active {
  color: var(--text);
  font-weight: 600;
}
.side-tab.active::after {
  content: '';
  position: absolute;
  left: 8px;
  right: 8px;
  bottom: 0;
  height: 2px;
  background: var(--accent-text);
  border-radius: 1px 1px 0 0;
}
.side-host {
  flex: 1;
  min-width: 0;
  align-self: center;
  text-align: right;
  font-size: 11px;
  color: var(--text-muted);
  padding: 0 4px;
}
.side-close {
  align-self: center;
  width: 22px;
  height: 22px;
  border: none;
  border-radius: 4px;
  background: transparent;
  color: var(--text-dim);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  flex-shrink: 0;
}
.side-close:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.workspace {
  flex: 1;
  min-height: 0;
  min-width: 0;
  display: flex;
}
.terminal-stage {
  position: relative;
  flex: 1;
  min-width: 0;
  min-height: 0;
  background: var(--terminal-bg);
}
.empty-state {
  position: absolute;
  inset: 0;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  color: var(--text-dim);
  padding: 24px;
  text-align: center;
}
.empty-logo {
  color: var(--accent-text);
  opacity: 0.85;
  margin-bottom: 12px;
}
.empty-state h2 {
  margin: 0 0 6px;
  font-size: 18px;
  font-weight: 600;
  color: var(--text);
}
.empty-sub {
  margin: 0 0 16px;
  font-size: 12.5px;
  color: var(--text-muted);
}
.empty-actions {
  display: flex;
  gap: 10px;
  flex-wrap: wrap;
  justify-content: center;
}
.empty-btn {
  height: 32px;
  padding: 0 18px;
  border: 1px solid var(--border-strong);
  border-radius: 6px;
  background: transparent;
  color: var(--text);
  font-size: 12.5px;
  cursor: pointer;
}
.empty-btn:hover {
  background: var(--bg-hover);
}
.empty-btn.primary {
  background: var(--btn-primary);
  border-color: var(--btn-primary);
  color: var(--on-accent);
}
.empty-btn.primary:hover {
  background: var(--btn-primary-hover);
}
.tips {
  margin: 26px 0 0;
  padding: 0;
  list-style: none;
  font-size: 11.5px;
  color: var(--text-muted);
  line-height: 1.9;
}
kbd {
  display: inline-block;
  padding: 0 5px;
  border: 1px solid var(--border-strong);
  border-radius: 3px;
  background: var(--bg-panel-2);
  font-family: var(--font-mono);
  font-size: 10.5px;
  color: var(--text-dim);
  line-height: 1.6;
}
</style>
