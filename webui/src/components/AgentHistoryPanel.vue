<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { rpc } from '@/bridge/rpc'
import type { AgentCommandRecord } from '@/bridge/contracts'
import { errorMessage } from '@/stores/app'

const props = defineProps<{ sessionId: string }>()

const records = ref<AgentCommandRecord[]>([])
const loading = ref(false)
const expanded = ref<Record<string, boolean>>({})
const filter = ref<'all' | 'exec' | 'upload' | 'download'>('all')

let loadSeq = 0
let unsubscribe: (() => void) | null = null

const filtered = computed(() =>
  filter.value === 'all' ? records.value : records.value.filter((r) => r.action === filter.value),
)
const filterItems = computed(() => [
  { key: 'all' as const, label: '全部', count: records.value.length },
  { key: 'exec' as const, label: '命令', count: records.value.filter((r) => r.action === 'exec').length },
  { key: 'upload' as const, label: '上传', count: records.value.filter((r) => r.action === 'upload').length },
  { key: 'download' as const, label: '下载', count: records.value.filter((r) => r.action === 'download').length },
])

async function load() {
  const sessionId = props.sessionId
  if (!sessionId) {
    records.value = []
    loading.value = false
    return
  }
  const seq = ++loadSeq
  loading.value = true
  try {
    const res = await rpc.invoke('agent.history', { sessionId, limit: 300 })
    if (seq === loadSeq && sessionId === props.sessionId) records.value = res.records
  } catch (error) {
    ElMessage.error(`加载命令记录失败：${errorMessage(error)}`)
  } finally {
    if (seq === loadSeq) loading.value = false
  }
}

function onCommand(record: AgentCommandRecord) {
  if (!props.sessionId || record.sessionId !== props.sessionId) return
  if (records.value.some((r) => r.id === record.id)) return
  records.value = [record, ...records.value].slice(0, 500)
}

async function clearRecords() {
  const sessionId = props.sessionId
  if (!sessionId) return
  try {
    await ElMessageBox.confirm('清空当前会话的命令执行记录？此操作不可恢复。', '清空记录', {
      confirmButtonText: '清空',
      cancelButtonText: '取消',
      type: 'warning',
    })
  } catch {
    return
  }
  try {
    await rpc.invoke('agent.clearHistory', { sessionId })
    records.value = []
    expanded.value = {}
    ElMessage.success('已清空命令记录')
  } catch (error) {
    ElMessage.error(errorMessage(error))
  }
}

function pad(n: number): string {
  return String(n).padStart(2, '0')
}

function formatTime(ms: number): string {
  const date = new Date(ms)
  if (Number.isNaN(date.getTime())) return ''
  const now = new Date()
  const datePart =
    date.getFullYear() === now.getFullYear()
      ? `${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
      : `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
  return `${datePart} ${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`
}

function formatDuration(ms: number): string {
  if (!Number.isFinite(ms) || ms < 0) return ''
  if (ms < 1000) return `${Math.round(ms)} ms`
  if (ms < 60000) return `${(ms / 1000).toFixed(ms < 10000 ? 2 : 1)} s`
  const minutes = Math.floor(ms / 60000)
  const seconds = Math.round((ms % 60000) / 1000)
  return `${minutes} 分 ${seconds} 秒`
}

function actionLabel(action: string): string {
  if (action === 'exec') return '命令'
  if (action === 'upload') return '上传'
  if (action === 'download') return '下载'
  return action
}

type StatusKind = 'ok' | 'warn' | 'fail'

function statusOf(record: AgentCommandRecord): { kind: StatusKind; label: string } {
  if (!record.ok) return { kind: 'fail', label: '失败' }
  if (record.action === 'exec') {
    if (record.exitCode === 0 || record.exitCode === null || record.exitCode === undefined) {
      return { kind: 'ok', label: '成功' }
    }
    return { kind: 'warn', label: `退出码 ${record.exitCode}` }
  }
  return { kind: 'ok', label: '成功' }
}

function hasDetail(record: AgentCommandRecord): boolean {
  return !!(record.stdout || record.stderr || record.error)
}

function toggle(id: string) {
  expanded.value = { ...expanded.value, [id]: !expanded.value[id] }
}

function summary(record: AgentCommandRecord): string {
  if (record.action === 'exec') return record.command ?? ''
  if (record.action === 'upload') return `${record.localPath ?? ''} → ${record.remotePath ?? ''}`
  return `${record.remotePath ?? ''} → ${record.localPath ?? ''}`
}

async function copyCommand(record: AgentCommandRecord) {
  const text = record.command ?? ''
  if (!text) return
  try {
    await navigator.clipboard.writeText(text)
    ElMessage.success('已复制命令')
  } catch {
    // 忽略剪贴板失败
  }
}

watch(
  () => props.sessionId,
  () => {
    expanded.value = {}
    filter.value = 'all'
    records.value = []
    void load()
  },
  { immediate: true },
)

onMounted(() => {
  unsubscribe = rpc.on('agent.command', onCommand)
})

onBeforeUnmount(() => {
  unsubscribe?.()
  unsubscribe = null
})
</script>

<template>
  <div class="history-panel">
    <div class="toolbar">
      <button
        v-for="item in filterItems"
        :key="item.key"
        class="filter-btn"
        :class="{ active: filter === item.key }"
        @click="filter = item.key"
      >
        {{ item.label }}<span class="filter-count">{{ item.count }}</span>
      </button>
      <span class="spacer"></span>
      <button class="head-btn" title="刷新" :disabled="!sessionId || loading" @click="load">
        <svg width="12" height="12" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M13 8a5 5 0 1 1-1.5-3.55M13 2.5v3h-3" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
      </button>
      <button class="head-btn danger" title="清空记录" :disabled="!sessionId || records.length === 0 || loading" @click="clearRecords">
        <svg width="12" height="12" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M2.5 4.5h11M6 4.5V3h4v1.5M4 4.5l.6 8.2c.05.7.6 1.3 1.3 1.3h4.2c.7 0 1.25-.6 1.3-1.3l.6-8.2M6.7 7v4.2M9.3 7v4.2" fill="none" stroke="currentColor" stroke-width="1.25" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
      </button>
    </div>

    <div class="record-list">
      <div v-if="!sessionId" class="empty">
        <p>暂无命令执行记录</p>
        <p class="empty-sub">打开一个 SSH 或 AI Agent 标签后，这里会显示该服务器的命令执行记录。</p>
      </div>
      <div v-else-if="loading && records.length === 0" class="empty">加载中…</div>
      <div v-else-if="filtered.length === 0" class="empty">
        <template v-if="records.length === 0">
          <p>暂无命令执行记录</p>
          <p class="empty-sub">
            在 AI Agent 标签中让 Claude 执行命令后，每次通过 termlink-remote 调用的远端命令、上传与下载都会记录在这里。
          </p>
        </template>
        <p v-else>当前筛选条件下没有记录</p>
      </div>

      <div
        v-for="record in filtered"
        :key="record.id"
        class="record"
        :class="[statusOf(record).kind, { expanded: expanded[record.id] }]"
      >
        <div class="record-head" @click="hasDetail(record) && toggle(record.id)">
          <span class="time">{{ formatTime(record.time) }}</span>
          <span class="action-badge" :class="record.action">{{ actionLabel(record.action) }}</span>
          <span class="status-badge" :class="statusOf(record).kind">{{ statusOf(record).label }}</span>
          <span class="duration">{{ formatDuration(record.durationMs) }}</span>
          <span v-if="hasDetail(record)" class="chevron" :class="{ open: expanded[record.id] }">›</span>
        </div>
        <div class="record-body">
          <code class="command selectable">{{ summary(record) }}</code>
          <button
            v-if="record.action === 'exec' && record.command"
            class="copy-btn"
            title="复制命令"
            @click.stop="copyCommand(record)"
          >
            复制
          </button>
        </div>
        <div v-if="expanded[record.id]" class="record-detail" @click.stop>
          <template v-if="record.stdout">
            <div class="detail-label">标准输出</div>
            <pre class="output selectable">{{ record.stdout }}</pre>
          </template>
          <template v-if="record.stderr">
            <div class="detail-label err">标准错误</div>
            <pre class="output err selectable">{{ record.stderr }}</pre>
          </template>
          <template v-if="record.error">
            <div class="detail-label err">错误</div>
            <pre class="output err selectable">{{ record.error }}</pre>
          </template>
          <div v-if="!hasDetail(record)" class="detail-empty">没有输出内容</div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.history-panel {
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
  gap: 3px;
  padding: 6px 6px;
  flex-shrink: 0;
  border-bottom: 1px solid var(--border-subtle);
}
.filter-btn {
  height: 22px;
  padding: 0 5px;
  border: 1px solid transparent;
  border-radius: 4px;
  background: transparent;
  color: var(--text-dim);
  font-size: 11px;
  cursor: pointer;
  display: inline-flex;
  align-items: center;
  gap: 3px;
  white-space: nowrap;
}
.filter-btn:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.filter-btn.active {
  background: var(--accent-soft);
  border-color: var(--accent-border);
  color: var(--accent-text);
}
.filter-count {
  font-size: 10px;
  opacity: 0.8;
  font-family: var(--font-mono);
}
.spacer {
  flex: 1;
  min-width: 2px;
}
.head-btn {
  width: 24px;
  height: 22px;
  border: none;
  border-radius: 4px;
  background: transparent;
  color: var(--text-dim);
  cursor: pointer;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  padding: 0;
  flex-shrink: 0;
}
.head-btn:hover:not(:disabled) {
  background: var(--bg-hover);
  color: var(--text);
}
.head-btn.danger:hover:not(:disabled) {
  color: var(--red-text);
}
.head-btn:disabled {
  opacity: 0.4;
  cursor: default;
}
.record-list {
  flex: 1;
  min-height: 0;
  overflow-y: auto;
  padding: 8px 8px 14px;
}
.empty {
  padding: 36px 14px;
  text-align: center;
  color: var(--text-muted);
  font-size: 12px;
}
.empty p {
  margin: 0 0 6px;
}
.empty-sub {
  font-size: 11px;
  line-height: 1.7;
  color: var(--text-muted);
}
.record {
  margin-bottom: 7px;
  border: 1px solid var(--border-subtle);
  border-left: 3px solid var(--border-strong);
  border-radius: 6px;
  background: var(--bg-panel);
  overflow: hidden;
}
.record.ok {
  border-left-color: var(--green);
}
.record.warn {
  border-left-color: var(--yellow);
}
.record.fail {
  border-left-color: var(--red);
}
.record-head {
  display: flex;
  align-items: center;
  gap: 5px;
  padding: 5px 7px;
  font-size: 10.5px;
  color: var(--text-muted);
  cursor: default;
  user-select: none;
}
.record:has(.chevron) .record-head {
  cursor: pointer;
}
.record-head:hover {
  background: var(--bg-hover);
}
.time {
  font-family: var(--font-mono);
  font-size: 10px;
  flex-shrink: 0;
}
.action-badge,
.status-badge {
  flex-shrink: 0;
  padding: 1px 5px;
  border-radius: 3px;
  font-size: 10px;
  line-height: 14px;
}
.action-badge.exec {
  background: color-mix(in srgb, var(--accent-text) 18%, transparent);
  color: var(--accent-text);
}
.action-badge.upload {
  background: color-mix(in srgb, var(--purple) 20%, transparent);
  color: var(--purple);
}
.action-badge.download {
  background: color-mix(in srgb, var(--cyan) 18%, transparent);
  color: var(--cyan);
}
.status-badge.ok {
  background: color-mix(in srgb, var(--green) 16%, transparent);
  color: var(--green);
}
.status-badge.warn {
  background: var(--warn-bg);
  color: var(--warn-text);
}
.status-badge.fail {
  background: var(--danger-soft);
  color: var(--red-text);
}
.duration {
  margin-left: auto;
  font-family: var(--font-mono);
  font-size: 10px;
  flex-shrink: 0;
}
.chevron {
  flex-shrink: 0;
  font-size: 12px;
  line-height: 1;
  transition: transform 0.12s ease;
}
.chevron.open {
  transform: rotate(90deg);
}
.record-body {
  display: flex;
  align-items: flex-start;
  gap: 6px;
  padding: 0 7px 7px;
}
.command {
  flex: 1;
  min-width: 0;
  font-family: var(--font-mono);
  font-size: 11.5px;
  line-height: 1.55;
  color: var(--text);
  white-space: pre-wrap;
  word-break: break-word;
  user-select: text;
}
.copy-btn {
  flex-shrink: 0;
  height: 19px;
  padding: 0 6px;
  border: 1px solid var(--border);
  border-radius: 3px;
  background: transparent;
  color: var(--text-muted);
  font-size: 10px;
  cursor: pointer;
}
.copy-btn:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.record-detail {
  padding: 6px 7px 8px;
  border-top: 1px solid var(--border-subtle);
  background: var(--bg-editor);
}
.detail-label {
  font-size: 10px;
  color: var(--text-muted);
  margin: 4px 0 2px;
}
.detail-label.err {
  color: var(--red-text);
}
.output {
  margin: 0;
  padding: 6px 7px;
  max-height: 260px;
  overflow: auto;
  border: 1px solid var(--border-subtle);
  border-radius: 4px;
  background: var(--bg-panel-2);
  color: var(--text);
  font-family: var(--font-mono);
  font-size: 11px;
  line-height: 1.5;
  white-space: pre-wrap;
  word-break: break-word;
  user-select: text;
}
.output.err {
  color: var(--red-text);
}
.detail-empty {
  font-size: 11px;
  color: var(--text-muted);
}
</style>
