<script setup lang="ts">
import { ElMessageBox } from 'element-plus'
import { useTerminalsStore, type Tab } from '@/stores/terminals'

const emit = defineEmits<{ new: [] }>()

const terminals = useTerminalsStore()

async function close(tab: Tab) {
  if (tab.state === 'connected' || tab.state === 'connecting') {
    try {
      await ElMessageBox.confirm(`关闭「${tab.title}」将断开当前 SSH 连接。`, '关闭标签', {
        confirmButtonText: '断开并关闭',
        cancelButtonText: '取消',
        type: 'warning',
      })
    } catch {
      return
    }
  }
  await terminals.closeTab(tab.id)
}

function stateTitle(tab: Tab): string {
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
</script>

<template>
  <div class="tab-bar">
    <div
      v-for="tab in terminals.tabs"
      :key="tab.id"
      class="tab"
      :class="{ active: tab.id === terminals.activeTabId }"
      :title="stateTitle(tab)"
      @click="terminals.setActive(tab.id)"
      @mousedown.middle.prevent="close(tab)"
    >
      <span class="dot" :class="tab.state"></span>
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
</style>
