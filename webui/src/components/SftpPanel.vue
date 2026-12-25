<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { rpc } from '@/bridge/rpc'
import { errorMessage } from '@/stores/app'
import { useSftpStore, type SftpView } from '@/stores/sftp'
import { useTerminalsStore } from '@/stores/terminals'
import type { SftpEntry, SftpTransfer } from '@/bridge/contracts'

const props = defineProps<{ embedded?: boolean }>()

const terminals = useTerminalsStore()
const sftp = useSftpStore()

const activeTab = computed(() => terminals.activeTab)
const connectionId = computed(() => {
  const tab = activeTab.value
  return tab && tab.state === 'connected' && tab.connectionId ? tab.connectionId : null
})

const emptyView: SftpView = {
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

const view = computed<SftpView>(() => {
  const cid = connectionId.value
  return (cid && sftp.views[cid]) || emptyView
})

const pathInput = ref('')
const menu = ref<{ x: number; y: number; entry: SftpEntry } | null>(null)

const collator = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' })

const filteredEntries = computed(() => {
  const list = view.value.showHidden
    ? view.value.entries
    : view.value.entries.filter((e) => !e.name.startsWith('.'))
  return [...list].sort((a, b) => {
    if (a.isDirectory !== b.isDirectory) return a.isDirectory ? -1 : 1
    return collator.compare(a.name, b.name)
  })
})

const parentPath = computed(() => {
  const path = view.value.currentPath || '/'
  const index = path.lastIndexOf('/')
  return index <= 0 ? '/' : path.slice(0, index)
})

const isRoot = computed(() => view.value.currentPath === '/' || view.value.currentPath === '')

const currentTransfers = computed<SftpTransfer[]>(() => {
  const cid = connectionId.value
  if (!cid) return []
  return sftp.transfers.filter((t) => t.connectionId === cid)
})

const completedKey = computed(() =>
  currentTransfers.value
    .filter((t) => t.state === 'done')
    .map((t) => t.transferId)
    .join(','),
)

watch(
  () => view.value.currentPath,
  (path) => {
    pathInput.value = path
  },
  { immediate: true },
)

watch(
  connectionId,
  (cid) => {
    menu.value = null
    if (!cid) {
      pathInput.value = ''
      return
    }
    void sftp.open(cid)
  },
  { immediate: true },
)

watch(completedKey, (next, prev) => {
  const cid = connectionId.value
  if (!cid || !next || next === prev) return
  void sftp.refresh(cid)
})

function joinPath(dir: string, name: string): string {
  const base = dir.replace(/\/+$/, '')
  return `${base}/${name.replace(/^\/+/, '')}`
}

function baseName(localPath: string): string {
  const parts = localPath.split(/[\\/]/)
  return parts[parts.length - 1] || localPath
}

function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  const units = ['KB', 'MB', 'GB', 'TB']
  let value = bytes / 1024
  let unit = 0
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024
    unit++
  }
  return `${value >= 100 ? value.toFixed(0) : value.toFixed(1)} ${units[unit]}`
}

function formatSpeed(bytesPerSec: number): string {
  if (!Number.isFinite(bytesPerSec) || bytesPerSec <= 0) return ''
  return `${formatSize(bytesPerSec)}/s`
}

function formatTime(ms: number): string {
  if (!ms) return ''
  const date = new Date(ms)
  if (Number.isNaN(date.getTime())) return ''
  const pad = (n: number) => String(n).padStart(2, '0')
  const now = new Date()
  const datePart =
    date.getFullYear() === now.getFullYear()
      ? `${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
      : `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
  return `${datePart} ${pad(date.getHours())}:${pad(date.getMinutes())}`
}

function transferPercent(t: SftpTransfer): number {
  if (t.state === 'done') return 100
  if (t.totalBytes <= 0) return 0
  return Math.min(100, Math.round((t.transferredBytes / t.totalBytes) * 100))
}

function transferStateLabel(t: SftpTransfer): string {
  switch (t.state) {
    case 'queued':
      return '等待中'
    case 'transferring':
      return `${transferPercent(t)}%`
    case 'done':
      return '已完成'
    case 'failed':
      return '失败'
    default:
      return '已取消'
  }
}

function load(path: string) {
  const cid = connectionId.value
  if (!cid) return
  void sftp.navigate(cid, path)
}

function submitPath() {
  const value = pathInput.value.trim()
  if (!value) {
    pathInput.value = view.value.currentPath
    return
  }
  load(value)
}

function goUp() {
  if (isRoot.value) return
  load(parentPath.value)
}

function refresh() {
  const cid = connectionId.value
  if (cid) void sftp.refresh(cid)
}

function selectPath(path: string | null) {
  const cid = connectionId.value
  if (cid) sftp.select(cid, path)
}

function toggleHidden() {
  const cid = connectionId.value
  if (cid) sftp.toggleHidden(cid)
}

function openEntry(entry: SftpEntry) {
  if (entry.isDirectory) {
    load(entry.path)
  } else {
    void downloadEntry(entry)
  }
}

async function uploadFiles() {
  const cid = connectionId.value
  if (!cid) return
  let paths: string[]
  try {
    const res = await rpc.invoke('app.pickFiles', { title: '选择要上传的文件' })
    paths = res.paths
  } catch (e) {
    ElMessage.error(errorMessage(e))
    return
  }
  if (paths.length === 0) return
  const dir = view.value.currentPath || '/'
  for (const localPath of paths) {
    const name = baseName(localPath)
    const remotePath = joinPath(dir, name)
    const exists = view.value.entries.some((e) => e.name === name)
    if (exists) {
      try {
        await ElMessageBox.confirm(`远端已存在「${name}」，是否覆盖？`, '覆盖确认', {
          confirmButtonText: '覆盖',
          cancelButtonText: '取消',
          type: 'warning',
        })
      } catch {
        continue
      }
    }
    try {
      await sftp.upload(cid, localPath, remotePath, exists)
    } catch (e) {
      ElMessage.error(`上传 ${name} 失败：${errorMessage(e)}`)
    }
  }
}

async function downloadEntry(entry: SftpEntry) {
  const cid = connectionId.value
  if (!cid) return
  if (entry.isDirectory) {
    ElMessage.info('暂不支持下载文件夹')
    return
  }
  let localPath: string | null | undefined
  try {
    const res = await rpc.invoke('app.pickSaveFile', { title: '保存到本地', defaultName: entry.name })
    localPath = res.path
  } catch (e) {
    ElMessage.error(errorMessage(e))
    return
  }
  if (!localPath) return
  try {
    await sftp.download(cid, entry.path, localPath)
  } catch (e) {
    ElMessage.error(`下载 ${entry.name} 失败：${errorMessage(e)}`)
  }
}

async function newFolder() {
  const cid = connectionId.value
  if (!cid) return
  let name: string
  try {
    const res = await ElMessageBox.prompt('新文件夹名称', '新建文件夹', {
      confirmButtonText: '创建',
      cancelButtonText: '取消',
      inputValidator: (v) => {
        const value = (v ?? '').trim()
        if (!value) return '请输入文件夹名称'
        if (value.includes('/')) return '名称不能包含 /'
        return true
      },
    })
    name = res.value.trim()
  } catch {
    return
  }
  try {
    await rpc.invoke('sftp.mkdir', { connectionId: cid, path: joinPath(view.value.currentPath || '/', name) })
    sftp.invalidate(cid, view.value.currentPath)
    await sftp.refresh(cid)
  } catch (e) {
    ElMessage.error(errorMessage(e))
  }
}

async function renameEntry(entry: SftpEntry) {
  const cid = connectionId.value
  if (!cid) return
  let name: string
  try {
    const res = await ElMessageBox.prompt('新名称', '重命名', {
      confirmButtonText: '保存',
      cancelButtonText: '取消',
      inputValue: entry.name,
      inputValidator: (v) => {
        const value = (v ?? '').trim()
        if (!value) return '请输入名称'
        if (value.includes('/')) return '名称不能包含 /'
        return true
      },
    })
    name = res.value.trim()
  } catch {
    return
  }
  if (name === entry.name) return
  const index = entry.path.lastIndexOf('/')
  const parent = index <= 0 ? '/' : entry.path.slice(0, index)
  try {
    await rpc.invoke('sftp.rename', { connectionId: cid, path: entry.path, newPath: joinPath(parent, name) })
    sftp.invalidate(cid, view.value.currentPath)
    await sftp.refresh(cid)
  } catch (e) {
    ElMessage.error(errorMessage(e))
  }
}

async function deleteEntry(entry: SftpEntry) {
  const cid = connectionId.value
  if (!cid) return
  try {
    await ElMessageBox.confirm(
      entry.isDirectory
        ? `递归删除目录「${entry.name}」及其中所有内容？此操作不可恢复。`
        : `删除文件「${entry.name}」？此操作不可恢复。`,
      '删除确认',
      { confirmButtonText: '删除', cancelButtonText: '取消', type: 'warning' },
    )
  } catch {
    return
  }
  try {
    const res = await rpc.invoke('sftp.remove', { connectionId: cid, paths: [entry.path], recursive: true })
    if (res.failed.length > 0) {
      ElMessage.error(`删除失败：${res.failed[0].error}`)
    }
    sftp.invalidate(cid, view.value.currentPath)
    await sftp.refresh(cid)
  } catch (e) {
    ElMessage.error(errorMessage(e))
  }
}

async function copyPath(entry: SftpEntry) {
  try {
    await navigator.clipboard.writeText(entry.path)
    ElMessage.success('已复制路径')
  } catch {
    // 忽略剪贴板失败
  }
}

function openMenu(entry: SftpEntry, event: MouseEvent) {
  event.preventDefault()
  selectPath(entry.path)
  const width = 160
  const height = 180
  menu.value = {
    x: Math.max(4, Math.min(event.clientX, window.innerWidth - width)),
    y: Math.max(4, Math.min(event.clientY, window.innerHeight - height)),
    entry,
  }
}

function runMenuAction(action: string) {
  const entry = menu.value?.entry
  menu.value = null
  if (!entry) return
  switch (action) {
    case 'open':
      load(entry.path)
      break
    case 'download':
      void downloadEntry(entry)
      break
    case 'rename':
      void renameEntry(entry)
      break
    case 'delete':
      void deleteEntry(entry)
      break
    case 'copyPath':
      void copyPath(entry)
      break
  }
}

function onWindowMouseDown(event: MouseEvent) {
  if (menu.value && !(event.target as HTMLElement).closest('.sftp-menu')) menu.value = null
}

function onWindowKeydown(event: KeyboardEvent) {
  if (event.key === 'Escape' && menu.value) menu.value = null
}

onMounted(() => {
  sftp.init()
  window.addEventListener('mousedown', onWindowMouseDown, true)
  window.addEventListener('keydown', onWindowKeydown)
})

onBeforeUnmount(() => {
  window.removeEventListener('mousedown', onWindowMouseDown, true)
  window.removeEventListener('keydown', onWindowKeydown)
})
</script>

<template>
  <aside class="sftp-panel" :class="{ embedded: props.embedded }">
    <div v-if="!props.embedded" class="panel-head">
      <span class="panel-title">SFTP 文件</span>
      <span class="panel-host ellipsis" :title="activeTab?.title">{{ activeTab?.title ?? '' }}</span>
      <button class="head-btn" title="关闭文件面板" @click="sftp.togglePanel('sftp')">
        <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true">
          <path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" />
        </svg>
      </button>
    </div>

    <div class="toolbar">
      <button class="tool-btn" title="上一级" :disabled="!connectionId || isRoot" @click="goUp">
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M8 12V4M4 7.5L8 3.5l4 4" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
      </button>
      <button class="tool-btn" :class="{ spinning: view.loading || view.refreshing }" title="刷新" :disabled="!connectionId" @click="refresh">
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M13 8a5 5 0 1 1-1.5-3.55M13 2.5v3h-3" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
      </button>
      <button class="tool-btn" title="新建文件夹" :disabled="!connectionId" @click="newFolder">
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3l1.4 1.5h6.2c.7 0 1.2.5 1.2 1.2v6.1c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2V4.2z" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linejoin="round" />
          <path d="M8 6.8v4M6 8.8h4" stroke="currentColor" stroke-width="1.2" stroke-linecap="round" />
        </svg>
      </button>
      <button class="tool-btn" title="上传文件到当前目录" :disabled="!connectionId" @click="uploadFiles">
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M8 10.5V2.8M5 5.5L8 2.5l3 3M2.5 10.5v2.2c0 .4.3.8.8.8h9.4c.5 0 .8-.4.8-.8v-2.2" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
      </button>
      <span class="toolbar-spacer"></span>
      <button class="tool-btn" :class="{ active: view.showHidden }" title="显示隐藏文件" :disabled="!connectionId" @click="toggleHidden">
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M1.5 8s2.4-4 6.5-4 6.5 4 6.5 4-2.4 4-6.5 4-6.5-4-6.5-4z" fill="none" stroke="currentColor" stroke-width="1.3" />
          <circle cx="8" cy="8" r="1.8" fill="none" stroke="currentColor" stroke-width="1.3" />
        </svg>
      </button>
    </div>

    <div class="path-row">
      <input
        v-model="pathInput"
        class="path-input"
        spellcheck="false"
        placeholder="/"
        :disabled="!connectionId"
        @keydown.enter="submitPath"
        @keydown.esc="pathInput = view.currentPath"
      />
    </div>

    <div class="list-head">
      <span class="col-name">名称</span>
      <span class="col-size">大小</span>
      <span class="col-time">修改时间</span>
    </div>

    <div class="list-wrap">
      <div v-if="view.refreshing || (view.loading && view.entries.length > 0)" class="refresh-bar"></div>
      <div class="list" @click.self="selectPath(null)">
        <div v-if="!connectionId" class="panel-hint">
          {{ activeTab ? '连接建立后可浏览远端文件' : '打开一个 SSH 会话后使用 SFTP 文件面板' }}
        </div>
        <div v-else-if="view.error && view.entries.length === 0" class="panel-hint error">
          <span>{{ view.error }}</span>
          <button class="retry-btn" @click="refresh">重试</button>
        </div>
        <div v-else-if="view.loading && view.entries.length === 0" class="panel-hint loading-hint">
          <span class="spinner"></span>
          <span>加载中…</span>
        </div>
        <div v-else-if="filteredEntries.length === 0" class="panel-hint">{{ view.loading ? '加载中…' : '空目录' }}</div>
        <div v-if="view.error && view.entries.length > 0" class="error-bar">{{ view.error }}</div>

        <div
          v-for="entry in filteredEntries"
          :key="entry.path"
          class="file-row"
          :class="{ selected: view.selectedPath === entry.path }"
          :title="`${entry.permissions}  ${entry.name}`"
          @click="selectPath(entry.path)"
          @dblclick="openEntry(entry)"
          @contextmenu="openMenu(entry, $event)"
        >
          <span class="col-name">
            <svg v-if="entry.isDirectory" class="file-icon dir" width="14" height="14" viewBox="0 0 16 16" aria-hidden="true">
              <path d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3l1.4 1.5h6.2c.7 0 1.2.5 1.2 1.2v6.1c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2V4.2z" fill="currentColor" opacity="0.85" />
            </svg>
            <svg v-else class="file-icon" width="14" height="14" viewBox="0 0 16 16" aria-hidden="true">
              <path d="M3.5 1.8h5.2l3.8 3.8v8.6c0 .5-.4.9-.9.9H3.5c-.5 0-.9-.4-.9-.9V2.7c0-.5.4-.9.9-.9z" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linejoin="round" />
              <path d="M8.7 1.8v3.8h3.8" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linejoin="round" />
            </svg>
            <span class="file-name ellipsis">{{ entry.name }}</span>
            <span v-if="entry.isSymlink" class="link-badge" title="符号链接">↪</span>
          </span>
          <span class="col-size">{{ entry.isDirectory ? '' : formatSize(entry.size) }}</span>
          <span class="col-time">{{ formatTime(entry.modified) }}</span>
        </div>
      </div>
    </div>

    <div v-if="currentTransfers.length > 0" class="transfers">
      <div class="transfers-head">
        <span>传输</span>
        <button class="link-btn" @click="sftp.clearFinished()">清除已完成</button>
      </div>
      <div class="transfer-list">
        <div v-for="t in currentTransfers" :key="t.transferId" class="transfer-item" :class="t.state">
          <div class="transfer-row">
            <span class="transfer-dir" :title="t.direction === 'upload' ? '上传' : '下载'">
              {{ t.direction === 'upload' ? '↑' : '↓' }}
            </span>
            <span class="transfer-name ellipsis" :title="`${t.localPath}\n${t.remotePath}`">{{ t.fileName }}</span>
            <span class="transfer-state">
              {{ transferStateLabel(t) }}
              <template v-if="t.state === 'transferring' && sftp.speeds[t.transferId]">
                · {{ formatSpeed(sftp.speeds[t.transferId]) }}
              </template>
            </span>
            <button
              v-if="t.state === 'queued' || t.state === 'transferring'"
              class="transfer-btn"
              title="取消"
              @click="sftp.cancelTransfer(t.transferId)"
            >
              ✕
            </button>
          </div>
          <div class="progress-track">
            <div
              class="progress-fill"
              :class="t.state"
              :style="{ width: `${transferPercent(t)}%` }"
            ></div>
          </div>
          <div v-if="t.state === 'failed' && t.error" class="transfer-error ellipsis" :title="t.error">{{ t.error }}</div>
          <div v-else-if="t.state === 'transferring' || t.state === 'done'" class="transfer-meta">
            {{ formatSize(t.transferredBytes) }} / {{ formatSize(t.totalBytes) }}
          </div>
        </div>
      </div>
    </div>

    <div v-if="menu" class="sftp-menu" :style="{ left: `${menu.x}px`, top: `${menu.y}px` }" @mousedown.stop>
      <button v-if="menu.entry.isDirectory" class="menu-item" @click="runMenuAction('open')">打开</button>
      <button v-else class="menu-item" @click="runMenuAction('download')">下载</button>
      <button class="menu-item" @click="runMenuAction('rename')">重命名</button>
      <button class="menu-item" @click="runMenuAction('delete')">删除</button>
      <div class="menu-sep"></div>
      <button class="menu-item" @click="runMenuAction('copyPath')">复制路径</button>
    </div>
  </aside>
</template>

<style scoped>
.sftp-panel {
  width: 360px;
  flex-shrink: 0;
  display: flex;
  flex-direction: column;
  min-height: 0;
  background: var(--bg-sidebar);
  border-left: 1px solid var(--border-subtle);
  color: var(--text);
  font-size: 12px;
}
.sftp-panel.embedded {
  width: 100%;
  flex: 1;
  border-left: none;
  min-height: 0;
}
.panel-head {
  height: 34px;
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 0 6px 0 10px;
  border-bottom: 1px solid var(--border-subtle);
  flex-shrink: 0;
}
.panel-title {
  font-weight: 600;
  font-size: 12px;
  color: var(--text);
}
.panel-host {
  flex: 1;
  min-width: 0;
  color: var(--text-muted);
  font-size: 11px;
}
.head-btn {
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
.head-btn:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.toolbar {
  display: flex;
  align-items: center;
  gap: 2px;
  padding: 4px 6px;
  flex-shrink: 0;
}
.toolbar-spacer {
  flex: 1;
}
.tool-btn {
  width: 26px;
  height: 24px;
  border: none;
  border-radius: 4px;
  background: transparent;
  color: var(--text-dim);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  padding: 0;
}
.tool-btn:hover:not(:disabled) {
  background: var(--bg-hover);
  color: var(--text);
}
.tool-btn.active {
  background: var(--accent-soft);
  color: var(--accent-text);
}
.tool-btn.spinning svg {
  animation: tool-spin 0.8s linear infinite;
}
@keyframes tool-spin {
  to {
    transform: rotate(360deg);
  }
}
.tool-btn:disabled {
  opacity: 0.4;
  cursor: default;
}
.path-row {
  padding: 0 8px 6px;
  flex-shrink: 0;
}
.path-input {
  width: 100%;
  height: 26px;
  padding: 0 8px;
  border: 1px solid var(--border);
  border-radius: 4px;
  background: var(--bg-input);
  color: var(--text);
  font-family: var(--font-mono);
  font-size: 11.5px;
  outline: none;
  box-sizing: border-box;
}
.path-input:focus {
  border-color: var(--focus);
}
.path-input:disabled {
  opacity: 0.5;
}
.list-head,
.file-row {
  display: grid;
  grid-template-columns: minmax(0, 1fr) 62px 78px;
  align-items: center;
  column-gap: 6px;
  padding: 0 8px 0 10px;
}
.list-head {
  height: 24px;
  font-size: 10.5px;
  color: var(--text-muted);
  border-bottom: 1px solid var(--border-subtle);
  border-top: 1px solid var(--border-subtle);
  flex-shrink: 0;
}
.col-size,
.col-time {
  text-align: right;
  font-family: var(--font-mono);
  font-size: 10.5px;
  color: var(--text-muted);
  white-space: nowrap;
  overflow: hidden;
}
.col-name {
  display: flex;
  align-items: center;
  gap: 6px;
  min-width: 0;
}
.file-icon {
  flex-shrink: 0;
  color: var(--text-muted);
}
.file-icon.dir {
  color: var(--icon-yellow);
}
.file-name {
  min-width: 0;
}
.link-badge {
  color: var(--accent-text);
  font-size: 11px;
  flex-shrink: 0;
}
.list-wrap {
  position: relative;
  flex: 1;
  min-height: 0;
  display: flex;
  flex-direction: column;
}
.refresh-bar {
  position: absolute;
  left: 0;
  right: 0;
  top: 0;
  height: 2px;
  z-index: 3;
  overflow: hidden;
  background: transparent;
  pointer-events: none;
}
.refresh-bar::after {
  content: '';
  position: absolute;
  top: 0;
  left: 0;
  width: 35%;
  height: 100%;
  background: var(--accent-text);
  animation: refresh-slide 0.9s ease-in-out infinite;
}
@keyframes refresh-slide {
  0% {
    transform: translateX(-100%);
  }
  100% {
    transform: translateX(320%);
  }
}
.list {
  flex: 1;
  min-height: 0;
  overflow-y: auto;
  padding: 2px 0 6px;
}
.error-bar {
  margin: 2px 8px 4px;
  padding: 4px 8px;
  border-radius: 4px;
  background: var(--danger-soft);
  color: var(--red-text);
  font-size: 11px;
  word-break: break-word;
}
.file-row {
  height: 28px;
  cursor: default;
  user-select: none;
  content-visibility: auto;
  contain-intrinsic-size: auto 28px;
}
.file-row:hover {
  background: var(--bg-hover);
}
.file-row.selected {
  background: var(--accent-soft);
}
.panel-hint {
  padding: 22px 14px;
  text-align: center;
  color: var(--text-muted);
  font-size: 12px;
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 8px;
}
.panel-hint.error {
  color: var(--red-text);
  word-break: break-word;
}
.panel-hint.loading-hint {
  flex-direction: row;
  justify-content: center;
  align-items: center;
  gap: 8px;
}
.spinner {
  width: 12px;
  height: 12px;
  border: 1.5px solid var(--border-strong);
  border-top-color: var(--accent-text);
  border-radius: 50%;
  animation: tool-spin 0.8s linear infinite;
  flex-shrink: 0;
}
.retry-btn {
  height: 24px;
  padding: 0 12px;
  border: 1px solid var(--border-strong);
  border-radius: 4px;
  background: transparent;
  color: var(--text);
  font-size: 11.5px;
  cursor: pointer;
}
.retry-btn:hover {
  background: var(--bg-hover);
}
.transfers {
  border-top: 1px solid var(--border-subtle);
  flex-shrink: 0;
  max-height: 190px;
  display: flex;
  flex-direction: column;
}
.transfers-head {
  height: 26px;
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 0 10px;
  font-size: 11px;
  font-weight: 600;
  color: var(--text-dim);
  flex-shrink: 0;
}
.link-btn {
  border: none;
  background: none;
  color: var(--accent-text);
  font-size: 11px;
  cursor: pointer;
  padding: 0;
}
.link-btn:hover {
  text-decoration: underline;
}
.transfer-list {
  overflow-y: auto;
  padding: 0 8px 6px;
}
.transfer-item {
  padding: 4px 2px 5px;
}
.transfer-row {
  display: flex;
  align-items: center;
  gap: 6px;
  min-width: 0;
}
.transfer-dir {
  color: var(--accent-text);
  font-size: 12px;
  flex-shrink: 0;
}
.transfer-item.download .transfer-dir {
  color: var(--cyan);
}
.transfer-name {
  flex: 1;
  min-width: 0;
  font-size: 11.5px;
  color: var(--text);
}
.transfer-state {
  font-size: 10.5px;
  color: var(--text-muted);
  font-family: var(--font-mono);
  white-space: nowrap;
  flex-shrink: 0;
}
.transfer-item.done .transfer-state {
  color: var(--green);
}
.transfer-item.failed .transfer-state {
  color: var(--red-text);
}
.transfer-btn {
  width: 18px;
  height: 18px;
  border: none;
  border-radius: 3px;
  background: transparent;
  color: var(--text-muted);
  font-size: 10px;
  cursor: pointer;
  padding: 0;
  flex-shrink: 0;
}
.transfer-btn:hover {
  background: var(--bg-active);
  color: var(--text);
}
.progress-track {
  height: 3px;
  margin-top: 3px;
  border-radius: 2px;
  background: var(--border-subtle);
  overflow: hidden;
}
.progress-fill {
  height: 100%;
  background: var(--accent-text);
  transition: width 0.15s linear;
}
.progress-fill.done {
  background: var(--green);
}
.progress-fill.failed {
  background: var(--red);
}
.progress-fill.canceled {
  background: var(--text-muted);
}
.transfer-meta {
  margin-top: 2px;
  font-size: 10px;
  color: var(--text-muted);
  font-family: var(--font-mono);
}
.transfer-error {
  margin-top: 2px;
  font-size: 10.5px;
  color: var(--red-text);
}
.sftp-menu {
  position: fixed;
  z-index: 60;
  min-width: 140px;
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
  padding: 6px 10px;
  border: none;
  border-radius: 4px;
  background: transparent;
  color: var(--text);
  font-size: 12.5px;
  cursor: pointer;
  text-align: left;
}
.menu-item:hover {
  background: var(--bg-hover);
}
.menu-sep {
  height: 1px;
  margin: 4px 6px;
  background: var(--border-subtle);
}
</style>
