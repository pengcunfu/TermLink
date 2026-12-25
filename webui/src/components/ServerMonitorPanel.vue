<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { rpc } from '@/bridge/rpc'
import type { ServerMetrics } from '@/bridge/contracts'
import { errorMessage } from '@/stores/app'

const props = defineProps<{ sessionId: string; active: boolean }>()

const POLL_INTERVAL_MS = 3000

const metrics = ref<ServerMetrics | null>(null)
const loading = ref(false)
const error = ref('')

let seq = 0
let inFlight = false
let timer = 0

const memPercent = computed(() => {
  const m = metrics.value
  if (!m || m.memTotalBytes <= 0) return 0
  return Math.min(100, (m.memUsedBytes / m.memTotalBytes) * 100)
})

const swapPercent = computed(() => {
  const m = metrics.value
  if (!m || m.swapTotalBytes <= 0) return 0
  return Math.min(100, (m.swapUsedBytes / m.swapTotalBytes) * 100)
})

async function collect(force = false) {
  const sid = props.sessionId
  if (!sid) {
    metrics.value = null
    loading.value = false
    error.value = ''
    inFlight = false
    return
  }
  if (inFlight && !force) return
  const my = ++seq
  inFlight = true
  loading.value = true
  try {
    const res = await rpc.invoke('monitor.collect', { sessionId: sid })
    if (my !== seq || sid !== props.sessionId) return
    metrics.value = res
    error.value = ''
  } catch (e) {
    if (my !== seq || sid !== props.sessionId) return
    error.value = errorMessage(e)
  } finally {
    if (my === seq) {
      inFlight = false
      loading.value = false
    }
  }
}

function formatBytes(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes <= 0) return '0 B'
  const units = ['B', 'KB', 'MB', 'GB', 'TB']
  let value = bytes
  let unit = 0
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024
    unit++
  }
  return `${unit === 0 || value >= 100 ? Math.round(value) : value.toFixed(1)} ${units[unit]}`
}

function formatRate(bytesPerSec: number): string {
  return `${formatBytes(bytesPerSec)}/s`
}

function formatUptime(seconds: number): string {
  const total = Math.max(0, Math.floor(seconds))
  const days = Math.floor(total / 86400)
  const hours = Math.floor((total % 86400) / 3600)
  const minutes = Math.floor((total % 3600) / 60)
  if (days > 0) return `${days} 天 ${hours} 小时`
  if (hours > 0) return `${hours} 小时 ${minutes} 分钟`
  return `${minutes} 分钟`
}

function pad(n: number): string {
  return String(n).padStart(2, '0')
}

function formatTime(ms: number): string {
  const date = new Date(ms)
  if (Number.isNaN(date.getTime())) return ''
  return `${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`
}

function usageClass(percent: number): string {
  if (percent >= 85) return 'danger'
  if (percent >= 70) return 'warn'
  return 'ok'
}

watch(
  () => props.sessionId,
  (sid) => {
    metrics.value = null
    error.value = ''
    loading.value = false
    inFlight = false
    seq++
    if (props.active && sid) void collect(true)
  },
)

watch(
  () => props.active,
  (active) => {
    if (active && props.sessionId) void collect(true)
  },
)

onMounted(() => {
  if (props.active && props.sessionId) void collect(true)
  timer = window.setInterval(() => {
    if (props.active && props.sessionId && !document.hidden) void collect()
  }, POLL_INTERVAL_MS)
})

onBeforeUnmount(() => {
  if (timer) window.clearInterval(timer)
})
</script>

<template>
  <div class="monitor-panel">
    <div class="toolbar">
      <span class="toolbar-title">服务器监控</span>
      <span v-if="metrics" class="updated" :title="`最后更新 ${formatTime(metrics.collectedAt)}`">
        {{ formatTime(metrics.collectedAt) }}
      </span>
      <span class="spacer"></span>
      <span class="auto-hint">每 3 秒</span>
      <button class="tool-btn" :class="{ spinning: loading }" title="立即刷新" :disabled="!sessionId" @click="collect(true)">
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M13 8a5 5 0 1 1-1.5-3.55M13 2.5v3h-3" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
      </button>
    </div>

    <div class="monitor-body">
      <div v-if="!sessionId" class="empty">
        <p>暂无服务器状态</p>
        <p class="empty-sub">打开一个 SSH 或 AI Agent 标签后，这里会自动采集该服务器的负载、资源使用与进程信息。</p>
      </div>
      <div v-else-if="!metrics && loading" class="empty">
        <span class="spinner"></span>
        <p>正在采集服务器状态…</p>
      </div>
      <div v-else-if="!metrics && error" class="empty error">
        <p>{{ error }}</p>
        <button class="retry-btn" @click="collect(true)">重试</button>
      </div>

      <template v-else-if="metrics">
        <div v-if="error" class="error-bar">
          <span class="ellipsis" :title="error">{{ error }}</span>
          <button class="mini-btn" @click="collect(true)">重试</button>
        </div>

        <div class="host-card">
          <div class="host-name ellipsis" :title="metrics.hostName">{{ metrics.hostName || '未知主机' }}</div>
          <div class="host-meta ellipsis" :title="`${metrics.os} · ${metrics.kernel}`">
            {{ metrics.os }}<template v-if="metrics.kernel"> · {{ metrics.kernel }}</template>
          </div>
          <div class="host-sub">
            <span>{{ metrics.cpuCores }} 核</span>
            <span>已运行 {{ formatUptime(metrics.uptimeSeconds) }}</span>
            <span>{{ metrics.processCount }} 个进程</span>
          </div>
        </div>

        <div class="cards">
          <div class="card">
            <div class="card-head">
              <span>CPU</span>
              <span class="card-value" :class="usageClass(metrics.cpuUsagePercent)">
                {{ metrics.cpuUsagePercent.toFixed(1) }}%
              </span>
            </div>
            <div class="bar">
              <div
                class="bar-fill"
                :class="usageClass(metrics.cpuUsagePercent)"
                :style="{ width: `${Math.min(100, Math.max(0, metrics.cpuUsagePercent))}%` }"
              ></div>
            </div>
            <div class="card-sub">
              负载 {{ metrics.load1.toFixed(2) }} / {{ metrics.load5.toFixed(2) }} / {{ metrics.load15.toFixed(2) }}
            </div>
          </div>

          <div class="card">
            <div class="card-head">
              <span>内存</span>
              <span class="card-value" :class="usageClass(memPercent)">{{ memPercent.toFixed(1) }}%</span>
            </div>
            <div class="bar">
              <div class="bar-fill" :class="usageClass(memPercent)" :style="{ width: `${memPercent}%` }"></div>
            </div>
            <div class="card-sub">{{ formatBytes(metrics.memUsedBytes) }} / {{ formatBytes(metrics.memTotalBytes) }}</div>
            <div v-if="metrics.swapTotalBytes > 0" class="card-sub">
              Swap {{ formatBytes(metrics.swapUsedBytes) }} / {{ formatBytes(metrics.swapTotalBytes) }}（{{ swapPercent.toFixed(0) }}%）
            </div>
          </div>
        </div>

        <div class="card">
          <div class="card-head"><span>网络</span></div>
          <div class="net-row">
            <span class="net-label rx">↓ 接收</span>
            <span class="net-rate">{{ formatRate(metrics.netRxBps) }}</span>
            <span class="net-total">累计 {{ formatBytes(metrics.netRxBytes) }}</span>
          </div>
          <div class="net-row">
            <span class="net-label tx">↑ 发送</span>
            <span class="net-rate">{{ formatRate(metrics.netTxBps) }}</span>
            <span class="net-total">累计 {{ formatBytes(metrics.netTxBytes) }}</span>
          </div>
        </div>

        <div class="section">
          <div class="section-title">磁盘</div>
          <div v-if="metrics.disks.length === 0" class="section-empty">未发现挂载的磁盘</div>
          <div
            v-for="disk in metrics.disks"
            :key="disk.mountPoint + disk.fileSystem"
            class="disk-row"
            :title="disk.fileSystem"
          >
            <div class="disk-head">
              <span class="disk-mount ellipsis">{{ disk.mountPoint }}</span>
              <span class="disk-usage" :class="usageClass(disk.usagePercent)">{{ disk.usagePercent.toFixed(0) }}%</span>
            </div>
            <div class="bar">
              <div
                class="bar-fill"
                :class="usageClass(disk.usagePercent)"
                :style="{ width: `${Math.min(100, Math.max(0, disk.usagePercent))}%` }"
              ></div>
            </div>
            <div class="card-sub">{{ formatBytes(disk.usedBytes) }} / {{ formatBytes(disk.totalBytes) }} · {{ disk.fileSystem }}</div>
          </div>
        </div>

        <div class="section">
          <div class="section-title">进程（按 CPU 前 {{ metrics.processes.length }} 位）</div>
          <div v-if="metrics.processes.length === 0" class="section-empty">无法读取进程列表</div>
          <div
            v-for="proc in metrics.processes"
            :key="`${proc.pid}-${proc.command}`"
            class="proc-row"
            :title="`${proc.user} · PID ${proc.pid} · ${formatBytes(proc.rssBytes)} · ${proc.args}`"
          >
            <div class="proc-main">
              <div class="proc-name ellipsis">{{ proc.command || proc.args || '未知进程' }}</div>
              <div class="proc-args ellipsis">{{ proc.user }} · {{ proc.args }}</div>
            </div>
            <div class="proc-side">
              <span class="proc-cpu" :class="proc.cpuPercent >= 50 ? 'danger' : proc.cpuPercent >= 15 ? 'warn' : ''">
                {{ proc.cpuPercent.toFixed(1) }}%
              </span>
              <span class="proc-mem">内存 {{ proc.memPercent.toFixed(1) }}%</span>
            </div>
          </div>
        </div>
      </template>
    </div>
  </div>
</template>

<style scoped>
.monitor-panel {
  flex: 1;
  min-height: 0;
  display: flex;
  flex-direction: column;
  background: var(--bg-sidebar);
  color: var(--text);
  font-size: 12px;
}
.toolbar {
  display: flex;
  align-items: center;
  gap: 6px;
  height: 32px;
  padding: 0 6px 0 10px;
  border-bottom: 1px solid var(--border-subtle);
  flex-shrink: 0;
}
.toolbar-title {
  font-size: 12px;
  font-weight: 600;
  color: var(--text);
}
.updated {
  font-family: var(--font-mono);
  font-size: 10.5px;
  color: var(--text-muted);
}
.spacer {
  flex: 1;
}
.auto-hint {
  font-size: 10px;
  color: var(--text-muted);
}
.tool-btn {
  width: 24px;
  height: 22px;
  border: none;
  border-radius: 4px;
  background: transparent;
  color: var(--text-dim);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  padding: 0;
  flex-shrink: 0;
}
.tool-btn:hover:not(:disabled) {
  background: var(--bg-hover);
  color: var(--text);
}
.tool-btn:disabled {
  opacity: 0.4;
  cursor: default;
}
.tool-btn.spinning svg {
  animation: monitor-spin 0.8s linear infinite;
}
@keyframes monitor-spin {
  to {
    transform: rotate(360deg);
  }
}
.monitor-body {
  flex: 1;
  min-height: 0;
  overflow-y: auto;
  padding: 8px 8px 16px;
}
.empty {
  padding: 36px 14px;
  text-align: center;
  color: var(--text-muted);
  font-size: 12px;
}
.empty.error {
  color: var(--red-text);
}
.empty p {
  margin: 0 0 6px;
}
.empty-sub {
  font-size: 11px;
  line-height: 1.7;
  color: var(--text-muted);
}
.spinner {
  display: inline-block;
  width: 18px;
  height: 18px;
  margin: 0 auto 8px;
  border: 2px solid var(--border-strong);
  border-top-color: var(--accent-text);
  border-radius: 50%;
  animation: monitor-spin 0.8s linear infinite;
}
.retry-btn {
  height: 24px;
  padding: 0 10px;
  border: 1px solid var(--border);
  border-radius: 4px;
  background: transparent;
  color: var(--text);
  font-size: 11.5px;
  cursor: pointer;
}
.retry-btn:hover {
  background: var(--bg-hover);
}
.error-bar {
  display: flex;
  align-items: center;
  gap: 6px;
  margin-bottom: 8px;
  padding: 5px 8px;
  border-radius: 4px;
  background: var(--danger-soft);
  color: var(--red-text);
  font-size: 11px;
}
.error-bar .ellipsis {
  flex: 1;
  min-width: 0;
}
.host-card {
  margin-bottom: 8px;
  padding: 8px 10px;
  border: 1px solid var(--border-subtle);
  border-radius: 6px;
  background: var(--bg-panel);
}
.host-name {
  font-size: 13px;
  font-weight: 600;
  color: var(--text);
}
.host-meta {
  margin-top: 2px;
  font-size: 10.5px;
  color: var(--text-muted);
}
.host-sub {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 10px;
  margin-top: 4px;
  font-size: 10.5px;
  color: var(--text-dim);
}
.cards {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 8px;
  margin-bottom: 8px;
}
.card {
  margin-bottom: 8px;
  padding: 8px 9px;
  border: 1px solid var(--border-subtle);
  border-radius: 6px;
  background: var(--bg-panel);
}
.cards .card {
  margin-bottom: 0;
}
.card-head {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 6px;
  font-size: 11px;
  color: var(--text-dim);
}
.card-value {
  font-family: var(--font-mono);
  font-size: 14px;
  font-weight: 600;
}
.card-value.ok,
.disk-usage.ok {
  color: var(--green);
}
.card-value.warn,
.disk-usage.warn {
  color: var(--yellow);
}
.card-value.danger,
.disk-usage.danger {
  color: var(--red-text);
}
.card-sub {
  margin-top: 5px;
  font-size: 10px;
  color: var(--text-muted);
  line-height: 1.5;
  font-family: var(--font-mono);
  word-break: break-word;
}
.bar {
  height: 5px;
  margin-top: 6px;
  border-radius: 3px;
  background: var(--bg-input);
  overflow: hidden;
}
.bar-fill {
  height: 100%;
  border-radius: 3px;
  transition: width 0.35s ease;
}
.bar-fill.ok {
  background: var(--green);
}
.bar-fill.warn {
  background: var(--yellow);
}
.bar-fill.danger {
  background: var(--red);
}
.net-row {
  display: flex;
  align-items: center;
  gap: 6px;
  margin-top: 6px;
  font-size: 11px;
}
.net-label {
  width: 46px;
  flex-shrink: 0;
  color: var(--text-dim);
}
.net-label.rx {
  color: var(--cyan);
}
.net-label.tx {
  color: var(--purple);
}
.net-rate {
  font-family: var(--font-mono);
  font-size: 11.5px;
  color: var(--text);
  min-width: 76px;
}
.net-total {
  margin-left: auto;
  font-family: var(--font-mono);
  font-size: 10px;
  color: var(--text-muted);
}
.section {
  margin-top: 10px;
}
.section-title {
  margin: 0 2px 5px;
  font-size: 11.5px;
  font-weight: 600;
  color: var(--text-dim);
}
.section-empty {
  padding: 8px 2px;
  font-size: 11px;
  color: var(--text-muted);
}
.disk-row {
  margin-bottom: 6px;
  padding: 7px 9px;
  border: 1px solid var(--border-subtle);
  border-radius: 6px;
  background: var(--bg-panel);
}
.disk-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}
.disk-mount {
  font-family: var(--font-mono);
  font-size: 11.5px;
  color: var(--text);
}
.disk-usage {
  font-family: var(--font-mono);
  font-size: 11px;
  flex-shrink: 0;
}
.proc-row {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 5px 8px;
  border-radius: 4px;
}
.proc-row:hover {
  background: var(--bg-hover);
}
.proc-main {
  flex: 1;
  min-width: 0;
}
.proc-name {
  font-size: 11.5px;
  color: var(--text);
}
.proc-args {
  margin-top: 1px;
  font-size: 10px;
  color: var(--text-muted);
  font-family: var(--font-mono);
}
.proc-side {
  flex-shrink: 0;
  display: flex;
  flex-direction: column;
  align-items: flex-end;
  gap: 1px;
}
.proc-cpu {
  font-family: var(--font-mono);
  font-size: 11px;
  color: var(--text);
}
.proc-cpu.warn {
  color: var(--yellow);
}
.proc-cpu.danger {
  color: var(--red-text);
}
.proc-mem {
  font-family: var(--font-mono);
  font-size: 9.5px;
  color: var(--text-muted);
}
</style>
