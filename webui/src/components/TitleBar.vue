<script setup lang="ts">
import { computed } from 'vue'
import { rpc } from '@/bridge/rpc'
import { useAppStore } from '@/stores/app'
import { useTerminalsStore } from '@/stores/terminals'

const emit = defineEmits<{ 'open-settings': [] }>()

const app = useAppStore()
const terminals = useTerminalsStore()

const vaultLabel = computed(() => {
  if (app.vault.locked) return '保险箱已锁定'
  if (app.vault.hasMasterPassword) return '保险箱已解锁'
  return '保险箱 · 系统凭据保护'
})

function onMouseDown(event: MouseEvent) {
  if (event.button !== 0) return
  const target = event.target as HTMLElement
  if (target.closest('.win-buttons') || target.closest('button')) return
  void rpc.invoke('window.drag').catch(() => {})
}

function onDoubleClick(event: MouseEvent) {
  const target = event.target as HTMLElement
  if (target.closest('.win-buttons') || target.closest('button')) return
  void app.toggleMaximize()
}

function minimize() {
  void rpc.invoke('window.minimize').catch(() => {})
}

function close() {
  void rpc.invoke('window.close').catch(() => {})
}
</script>

<template>
  <header class="titlebar" @mousedown="onMouseDown" @dblclick="onDoubleClick">
    <div class="brand">
      <svg class="brand-logo" width="20" height="20" viewBox="0 0 24 24" aria-hidden="true">
        <rect x="2" y="4" width="20" height="16" rx="3.5" fill="none" stroke="currentColor" stroke-width="1.7" />
        <path
          d="M6.5 9.5l3 2.5-3 2.5M12 14.5h5"
          fill="none"
          stroke="currentColor"
          stroke-width="1.8"
          stroke-linecap="round"
          stroke-linejoin="round"
        />
      </svg>
      <span class="app-name">燧岚终端</span>
      <span v-if="app.info?.devMode" class="dev-badge" title="开发模式（Debug 构建），与正式版区分">DEV</span>
    </div>

    <div class="title-info">
      <span v-if="app.info" class="version">v{{ app.info.version }}</span>
      <span v-if="terminals.connectedCount > 0" class="conn-count">{{ terminals.connectedCount }} 个连接</span>
    </div>

    <div class="spacer"></div>

    <button
      class="vault-badge"
      :class="{ locked: app.vault.locked }"
      :title="vaultLabel"
      @click="emit('open-settings')"
    >
      <svg width="12" height="12" viewBox="0 0 16 16" aria-hidden="true">
        <rect x="3" y="7" width="10" height="7" rx="1.5" fill="none" stroke="currentColor" stroke-width="1.3" />
        <path d="M5.5 7V5a2.5 2.5 0 015 0v2" fill="none" stroke="currentColor" stroke-width="1.3" />
      </svg>
      <span>{{ vaultLabel }}</span>
    </button>

    <div class="win-buttons">
      <button class="win-btn" title="设置 (Ctrl+,)" @click="emit('open-settings')">
        <svg width="14" height="14" viewBox="0 0 16 16" aria-hidden="true">
          <circle cx="8" cy="8" r="2.1" fill="none" stroke="currentColor" stroke-width="1.3" />
          <path
            d="M8 1.5v1.6M8 12.9v1.6M1.5 8h1.6M12.9 8h1.6M3.4 3.4l1.1 1.1M11.5 11.5l1.1 1.1M12.6 3.4l-1.1 1.1M4.5 11.5l-1.1 1.1"
            stroke="currentColor"
            stroke-width="1.3"
            stroke-linecap="round"
          />
        </svg>
      </button>
      <button class="win-btn" title="最小化" @click="minimize">
        <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true"><path d="M0 5h10" stroke="currentColor" stroke-width="1.2" /></svg>
      </button>
      <button class="win-btn" :title="app.maximized ? '还原' : '最大化'" @click="app.toggleMaximize()">
        <svg v-if="!app.maximized" width="10" height="10" viewBox="0 0 10 10" aria-hidden="true">
          <rect x="0.6" y="0.6" width="8.8" height="8.8" fill="none" stroke="currentColor" stroke-width="1.2" />
        </svg>
        <svg v-else width="10" height="10" viewBox="0 0 10 10" aria-hidden="true">
          <rect x="0.6" y="2.6" width="6.8" height="6.8" fill="none" stroke="currentColor" stroke-width="1.2" />
          <path d="M2.6 2.6V0.6h6.8v6.8H7.4" fill="none" stroke="currentColor" stroke-width="1.2" />
        </svg>
      </button>
      <button class="win-btn close" title="关闭" @click="close">
        <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true">
          <path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.2" />
        </svg>
      </button>
    </div>
  </header>
</template>

<style scoped>
.titlebar {
  height: var(--titlebar-h);
  display: flex;
  align-items: center;
  gap: 12px;
  padding-left: 12px;
  background: var(--bg-titlebar);
  border-bottom: 1px solid var(--border-subtle);
  flex-shrink: 0;
}
.brand {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-shrink: 0;
}
.brand-logo {
  color: var(--accent-text);
}
.app-name {
  font-weight: 600;
  font-size: 12.5px;
  letter-spacing: 0.3px;
  color: var(--titlebar-text);
}
.dev-badge {
  font-size: 9.5px;
  font-weight: 700;
  letter-spacing: 0.6px;
  padding: 1px 5px;
  border-radius: 4px;
  background: var(--warn-bg);
  color: var(--warn-text);
  border: 1px solid var(--yellow);
}
.title-info {
  display: flex;
  align-items: center;
  gap: 10px;
  color: var(--titlebar-text-dim);
  font-size: 11.5px;
}
.version {
  opacity: 0.8;
}
.conn-count {
  padding: 1px 8px;
  border-radius: 10px;
  background: var(--accent-soft);
  color: var(--accent-text);
}
.spacer {
  flex: 1;
  min-width: 8px;
}
.vault-badge {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  height: 24px;
  padding: 0 10px;
  border: 1px solid var(--border);
  border-radius: 12px;
  background: transparent;
  color: var(--titlebar-text-dim);
  font-size: 11.5px;
  cursor: pointer;
}
.vault-badge:hover {
  background: var(--bg-hover);
  color: var(--titlebar-text);
}
.vault-badge.locked {
  color: var(--warn-text);
  border-color: var(--yellow);
  background: var(--warn-bg);
}
.win-buttons {
  display: flex;
  height: 100%;
  margin-left: 4px;
}
.win-btn {
  width: 44px;
  height: 100%;
  border: none;
  background: transparent;
  color: var(--titlebar-text-dim);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  padding: 0;
}
.win-btn:hover {
  background: var(--statusbar-hover);
  color: var(--titlebar-text);
}
.win-btn.close:hover {
  background: #e81123;
  color: #ffffff;
}
</style>
