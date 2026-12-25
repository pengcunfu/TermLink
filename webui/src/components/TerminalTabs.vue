<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { ElMessageBox } from 'element-plus'
import { useTerminalsStore, type Tab } from '@/stores/terminals'
import { useSftpStore } from '@/stores/sftp'

const emit = defineEmits<{ new: [] }>()

const terminals = useTerminalsStore()
const sftp = useSftpStore()

const menu = ref<{ x: number; y: number; tabId: string } | null>(null)

async function confirmClose(tabs: Tab[]): Promise<boolean> {
  const activeCount = tabs.filter((t) => t.state === 'connected' || t.state === 'connecting').length
  if (activeCount === 0) return true
  const single = tabs.length === 1 ? tabs[0] : null
  const singleIsAgent = single?.kind === 'agent'
  const message = single
    ? singleIsAgent
      ? `关闭「${single.title}」将结束当前 Claude Code 会话。`
      : `关闭「${single.title}」将断开当前 SSH 连接。`
    : `关闭 ${tabs.length} 个标签将结束其中 ${activeCount} 个活动终端会话。`
  try {
    await ElMessageBox.confirm(message, '关闭标签', {
      confirmButtonText: single ? (singleIsAgent ? '结束并关闭' : '断开并关闭') : '全部断开并关闭',
      cancelButtonText: '取消',
      type: 'warning',
    })
    return true
  } catch {
    return false
  }
}

async function closeTabs(tabs: Tab[]) {
  if (tabs.length === 0) return
  if (!(await confirmClose(tabs))) return
  for (const tab of tabs) await terminals.closeTab(tab.id)
}

async function close(tab: Tab) {
  await closeTabs([tab])
}

const menuTab = computed<Tab | null>(() => {
  const id = menu.value?.tabId
  return id ? terminals.tabs.find((t) => t.id === id) ?? null : null
})

const menuIndex = computed(() => {
  const tab = menuTab.value
  return tab ? terminals.tabs.findIndex((t) => t.id === tab.id) : -1
})

const menuTabActive = computed(() => {
  const state = menuTab.value?.state
  return state === 'connected' || state === 'connecting'
})

const canOpenHistory = computed(() => !!terminals.activeTab)

function toggleHistoryPanel() {
  sftp.togglePanel('history')
}

function openMenu(tab: Tab, event: MouseEvent) {
  event.preventDefault()
  const width = 190
  const height = 280
  menu.value = {
    tabId: tab.id,
    x: Math.max(4, Math.min(event.clientX, window.innerWidth - width)),
    y: Math.max(4, Math.min(event.clientY, window.innerHeight - height)),
  }
}

function onWindowMouseDown(event: MouseEvent) {
  if (menu.value && !(event.target as HTMLElement).closest('.tab-menu')) menu.value = null
}

function onWindowKeydown(event: KeyboardEvent) {
  if (event.key === 'Escape' && menu.value) menu.value = null
}

function runMenuAction(action: string) {
  const tab = menuTab.value
  const index = menuIndex.value
  menu.value = null
  if (!tab) return
  switch (action) {
    case 'reconnect':
      terminals.reconnectTab(tab.id)
      break
    case 'disconnect':
      terminals.disconnectTab(tab.id)
      break
    case 'history':
      terminals.setActive(tab.id)
      sftp.showPanel('history')
      break
    case 'workspace':
      terminals.setActive(tab.id)
      sftp.showPanel('workspace')
      break
    case 'monitor':
      terminals.setActive(tab.id)
      sftp.showPanel('monitor')
      break
    case 'close':
      void close(tab)
      break
    case 'closeOthers':
      void closeTabs(terminals.tabs.filter((t) => t.id !== tab.id))
      break
    case 'closeRight':
      void closeTabs(terminals.tabs.slice(index + 1))
      break
    case 'closeLeft':
      void closeTabs(terminals.tabs.slice(0, index))
      break
    case 'closeAll':
      void closeTabs([...terminals.tabs])
      break
  }
}

function stateTitle(tab: Tab): string {
  if (tab.kind === 'agent') {
    switch (tab.state) {
      case 'connected':
        return 'Agent 运行中'
      case 'connecting':
        return '启动中…'
      case 'failed':
        return tab.message || 'Agent 启动失败'
      default:
        return tab.message || 'Claude Code 已退出'
    }
  }
  switch (tab.state) {
    case 'connected':
      return '已连接'
    case 'connecting':
      return '连接中…'
    case 'failed':
      return tab.message || '连接失败'
    default:
      return tab.message || '已断开'
  }
}

onMounted(() => {
  window.addEventListener('mousedown', onWindowMouseDown, true)
  window.addEventListener('keydown', onWindowKeydown)
})

onBeforeUnmount(() => {
  window.removeEventListener('mousedown', onWindowMouseDown, true)
  window.removeEventListener('keydown', onWindowKeydown)
})
</script>

<template>
  <div class="tab-bar">
    <div
      v-for="(tab, index) in terminals.tabs"
      :key="tab.id"
      class="tab"
      :class="{ active: tab.id === terminals.activeTabId, agent: tab.kind === 'agent' }"
      :title="stateTitle(tab)"
      @click="terminals.setActive(tab.id)"
      @mousedown.middle.prevent="close(tab)"
      @contextmenu="openMenu(tab, $event)"
    >
      <span class="dot" :class="tab.state"></span>
      <span v-if="tab.kind === 'agent'" class="tab-badge">AI</span>
      <span class="tab-title ellipsis">{{ tab.title }}</span>
      <button class="tab-close" title="关闭" @click.stop="close(tab)">
        <svg width="8" height="8" viewBox="0 0 10 10" aria-hidden="true">
          <path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" />
        </svg>
      </button>
    </div>
    <button class="tab-add" title="新建会话 (Ctrl+T)" @click="emit('new')">
      <svg width="12" height="12" viewBox="0 0 16 16" aria-hidden="true">
        <path d="M8 3v10M3 8h10" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" />
      </svg>
    </button>
    <div class="tab-actions">
      <button
        class="tab-action"
        :class="{ active: sftp.visible && sftp.activeTab === 'monitor' }"
        :disabled="!canOpenHistory"
        title="显示/隐藏服务器监控（负载、CPU、内存、磁盘、网络、进程）"
        @click="sftp.togglePanel('monitor')"
      >
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M1.5 8.5h2.6l1.7-4.2 2.4 7.4 1.7-4.2h3.6" fill="none" stroke="currentColor" stroke-width="1.35" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
        <span>监控</span>
      </button>
      <button
        class="tab-action"
        :class="{ active: sftp.visible && sftp.activeTab === 'workspace' }"
        :disabled="!canOpenHistory"
        title="显示/隐藏 AI 工作目录文件"
        @click="sftp.togglePanel('workspace')"
      >
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3l1.4 1.5h6.2c.7 0 1.2.5 1.2 1.2v6.1c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2V4.2z" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" />
        </svg>
        <span>目录</span>
      </button>
      <button
        class="tab-action"
        :class="{ active: sftp.visible && sftp.activeTab === 'history' }"
        :disabled="!canOpenHistory"
        title="显示/隐藏当前会话的命令执行记录"
        @click="toggleHistoryPanel"
      >
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <circle cx="8" cy="8" r="5.8" fill="none" stroke="currentColor" stroke-width="1.3" />
          <path d="M8 4.8V8l2.2 1.4" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
        <span>记录</span>
      </button>
      <button
        class="tab-action"
        :class="{ active: sftp.visible && sftp.activeTab === 'sftp' }"
        title="显示/隐藏 SFTP 文件面板"
        @click="sftp.togglePanel('sftp')"
      >
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3l1.4 1.5h6.2c.7 0 1.2.5 1.2 1.2v6.1c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2V4.2z" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" />
        </svg>
        <span>SFTP</span>
      </button>
    </div>

    <div v-if="menu && menuTab" class="tab-menu" :style="{ left: `${menu.x}px`, top: `${menu.y}px` }" @mousedown.stop>
      <button v-if="menuTabActive" class="menu-item" @click="runMenuAction('disconnect')">
        {{ menuTab?.kind === 'agent' ? '结束 Agent' : '断开连接' }}
      </button>
      <button class="menu-item" @click="runMenuAction('reconnect')">
        {{ menuTab?.kind === 'agent' ? '重新启动' : '重新连接' }}
      </button>
      <button class="menu-item" @click="runMenuAction('history')">查看命令记录</button>
      <button class="menu-item" @click="runMenuAction('workspace')">查看 AI 工作目录</button>
      <button class="menu-item" @click="runMenuAction('monitor')">查看服务器监控</button>
      <div class="menu-sep"></div>
      <button class="menu-item" @click="runMenuAction('close')">关闭</button>
      <button class="menu-item" :disabled="terminals.tabs.length < 2" @click="runMenuAction('closeOthers')">
        关闭其他标签
      </button>
      <button
        class="menu-item"
        :disabled="menuIndex >= terminals.tabs.length - 1"
        @click="runMenuAction('closeRight')"
      >
        关闭右侧标签
      </button>
      <button class="menu-item" :disabled="menuIndex <= 0" @click="runMenuAction('closeLeft')">关闭左侧标签</button>
      <button class="menu-item" @click="runMenuAction('closeAll')">关闭所有标签</button>
    </div>
  </div>
</template>

<style scoped>
.tab-bar {
  height: 36px;
  display: flex;
  align-items: stretch;
  background: var(--bg-tab-bar);
  border-bottom: 1px solid var(--border-subtle);
  overflow-x: auto;
  overflow-y: hidden;
  flex-shrink: 0;
  position: relative;
}
.tab {
  display: flex;
  align-items: center;
  gap: 7px;
  padding: 0 8px 0 12px;
  min-width: 120px;
  max-width: 220px;
  border-right: 1px solid var(--border-subtle);
  color: var(--tab-inactive-text);
  font-size: 12.5px;
  cursor: pointer;
  position: relative;
  flex-shrink: 0;
}
.tab:hover {
  background: var(--bg-hover);
}
.tab.active {
  background: var(--bg-editor);
  color: var(--text);
}
.tab.active::after {
  content: '';
  position: absolute;
  left: 0;
  right: 0;
  top: 0;
  height: 2px;
  background: var(--accent-text);
}
.dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  flex-shrink: 0;
  background: var(--text-muted);
}
.dot.connecting {
  background: var(--yellow);
  animation: pulse 1s ease-in-out infinite;
}
.dot.connected {
  background: var(--green);
}
.dot.failed {
  background: var(--red);
}
.dot.disconnected {
  background: var(--text-muted);
}
@keyframes pulse {
  0%,
  100% {
    opacity: 1;
  }
  50% {
    opacity: 0.35;
  }
}
.tab-title {
  flex: 1;
  min-width: 0;
}
.tab-badge {
  flex-shrink: 0;
  padding: 0 4px;
  border-radius: 3px;
  background: color-mix(in srgb, var(--purple) 26%, transparent);
  color: var(--purple);
  font-size: 9.5px;
  font-weight: 700;
  line-height: 15px;
  letter-spacing: 0.3px;
}
.tab-close {
  width: 18px;
  height: 18px;
  border: none;
  border-radius: 3px;
  background: transparent;
  color: inherit;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  opacity: 0.55;
  padding: 0;
  flex-shrink: 0;
}
.tab-close:hover {
  opacity: 1;
  background: var(--bg-active);
}
.tab-add {
  width: 36px;
  border: none;
  background: transparent;
  color: var(--text-dim);
  cursor: pointer;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex-shrink: 0;
}
.tab-add:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.tab-actions {
  margin-left: auto;
  position: sticky;
  right: 0;
  height: 100%;
  display: flex;
  align-items: stretch;
  background: var(--bg-tab-bar);
  flex-shrink: 0;
}
.tab-action {
  height: 100%;
  padding: 0 10px;
  border: none;
  border-left: 1px solid var(--border-subtle);
  background: transparent;
  color: var(--tab-inactive-text);
  font-size: 11.5px;
  display: inline-flex;
  align-items: center;
  gap: 5px;
  cursor: pointer;
  flex-shrink: 0;
}
.tab-action:hover:not(:disabled) {
  background: var(--bg-hover);
  color: var(--text);
}
.tab-action.active {
  color: var(--accent-text);
  background: var(--bg-editor);
}
.tab-action:disabled {
  opacity: 0.4;
  cursor: default;
}
.tab-menu {
  position: fixed;
  z-index: 50;
  min-width: 170px;
  padding: 4px;
  background: var(--bg-panel-2);
  border: 1px solid var(--border-strong);
  border-radius: 6px;
  box-shadow: 0 6px 20px var(--shadow);
}
.menu-item {
  width: 100%;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  padding: 6px 10px;
  border: none;
  border-radius: 4px;
  background: transparent;
  color: var(--text);
  font-size: 12.5px;
  cursor: pointer;
  text-align: left;
}
.menu-item:hover:not(:disabled) {
  background: var(--bg-hover);
}
.menu-item:disabled {
  opacity: 0.45;
  cursor: default;
}
.menu-sep {
  height: 1px;
  margin: 4px 6px;
  background: var(--border-subtle);
}
</style>
