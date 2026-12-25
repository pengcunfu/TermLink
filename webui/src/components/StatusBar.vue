<script setup lang="ts">
import { computed } from 'vue'
import { useAppStore } from '@/stores/app'
import { useSessionsStore } from '@/stores/sessions'
import { useTerminalsStore } from '@/stores/terminals'
import { useSftpStore } from '@/stores/sftp'

const app = useAppStore()
const sessions = useSessionsStore()
const terminals = useTerminalsStore()
const sftp = useSftpStore()

const active = computed(() => terminals.activeTab)
const activeSession = computed(() => sessions.sessions.find((s) => s.id === active.value?.sessionId))

const stateLabel = computed(() => {
  const tab = active.value
  if (!tab) return '就绪'
  if (tab.kind === 'agent') {
    switch (tab.state) {
      case 'connecting':
        return 'Agent 启动中…'
      case 'connected':
        return 'Agent 运行中'
      case 'failed':
        return tab.message ? `Agent 启动失败：${tab.message}` : 'Agent 启动失败'
      default:
        return tab.message || 'Agent 已退出'
    }
  }
  switch (tab.state) {
    case 'connecting':
      return '连接中…'
    case 'connected':
      return '已连接'
    case 'failed':
      return tab.message ? `连接失败：${tab.message}` : '连接失败'
    default:
      return tab.message || '已断开'
  }
})
</script>

<template>
  <footer class="statusbar">
    <span class="status-item ellipsis" :class="{ error: active?.state === 'failed', ok: active?.state === 'connected' }">
      {{ stateLabel }}
    </span>
    <span class="spacer"></span>
    <span v-if="activeSession" class="status-item mono">{{ activeSession.username }}@{{ activeSession.host }}:{{ activeSession.port }}</span>
    <span v-if="active" class="status-item mono">{{ active.cols }}×{{ active.rows }}</span>
    <span v-if="active" class="status-item mono">{{ active.encoding }}</span>
    <button
      class="status-btn"
      :class="{ active: sftp.visible && sftp.activeTab === 'sftp' }"
      title="显示/隐藏 SFTP 文件面板"
      @click="sftp.togglePanel('sftp')"
    >
      SFTP 文件
    </button>
    <span v-if="app.info" class="status-item">v{{ app.info.version }}</span>
  </footer>
</template>

<style scoped>
.statusbar {
  height: var(--statusbar-h);
  display: flex;
  align-items: center;
  gap: 14px;
  padding: 0 12px;
  background: var(--statusbar-bg);
  border-top: 1px solid var(--statusbar-border);
  color: var(--statusbar-fg);
  font-size: 11.5px;
  flex-shrink: 0;
}
.status-item.ok {
  color: var(--green);
}
.status-item.error {
  color: var(--red-text);
}
.status-item.mono {
  font-family: var(--font-mono);
  font-size: 11px;
}
.spacer {
  flex: 1;
}
.status-btn {
  height: 18px;
  padding: 0 7px;
  border: 1px solid transparent;
  border-radius: 3px;
  background: transparent;
  color: var(--statusbar-fg);
  font-size: 10.5px;
  font-family: var(--font-mono);
  cursor: pointer;
  display: inline-flex;
  align-items: center;
}
.status-btn:hover {
  background: var(--statusbar-hover);
  color: var(--statusbar-fg-strong);
}
.status-btn.active {
  background: var(--accent-soft);
  border-color: var(--accent-border);
  color: var(--accent-text);
}
</style>
