<script setup lang="ts">
import { computed } from 'vue'
import { useAppStore } from '@/stores/app'
import { useSessionsStore } from '@/stores/sessions'
import { useTerminalsStore } from '@/stores/terminals'

const app = useAppStore()
const sessions = useSessionsStore()
const terminals = useTerminalsStore()

const active = computed(() => terminals.activeTab)
const activeSession = computed(() => sessions.sessions.find((s) => s.id === active.value?.sessionId))

const stateLabel = computed(() => {
  const tab = active.value
  if (!tab) return '就绪'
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
</style>
