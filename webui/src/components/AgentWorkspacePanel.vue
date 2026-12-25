<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { marked } from 'marked'
import DOMPurify from 'dompurify'
import { rpc } from '@/bridge/rpc'
import type { AgentCommandRecord, AgentWorkspaceEntry, AgentWorkspaceFile, AgentWorkspaceListing } from '@/bridge/contracts'
import { errorMessage } from '@/stores/app'

marked.setOptions({ gfm: true, breaks: false })

const props = defineProps<{ sessionId: string; active: boolean }>()

const listing = ref<AgentWorkspaceListing | null>(null)
const currentPath = ref('')
const loading = ref(false)
const listError = ref('')

const selectedPath = ref<string | null>(null)
const file = ref<AgentWorkspaceFile | null>(null)
const fileLoading = ref(false)
const fileError = ref('')
const mdMode = ref<'rendered' | 'source'>('rendered')
const markdownEl = ref<HTMLDivElement>()

let loadSeq = 0
let fileSeq = 0
let hydrateSeq = 0
let pollTimer = 0
let commandTimer = 0
let lastSessionId = ''
let unsubscribe: (() => void) | null = null

const isRoot = computed(() => currentPath.value === '')
const currentDisplay = computed(() => (currentPath.value ? `/ ${currentPath.value.split('/').join(' / ')}` : '/'))
const workspaceExists = computed(() => !!listing.value?.exists)
const isMarkdown = computed(() => isMarkdownPath(selectedPath.value ?? ''))
const renderedHtml = computed(() => {
  if (!file.value || file.value.binary || !isMarkdown.value || mdMode.value !== 'rendered') return ''
  try {
    const html = marked.parse(file.value.content, { async: false, gfm: true, breaks: false }) as string
    return DOMPurify.sanitize(html, { ADD_ATTR: ['id'] })
  } catch {
    return ''
  }
})

function isMarkdownPath(path: string): boolean {
  const lower = path.toLowerCase()
  return lower.endsWith('.md') || lower.endsWith('.markdown') || lower.endsWith('.mdown') || lower.endsWith('.mkd')
}

function resolveRelativePath(basePath: string, ref: string): string | null {
  let target = ref.trim()
  if (!target) return null
  if (target.startsWith('<') && target.endsWith('>')) target = target.slice(1, -1)
  const withoutFragment = target.split('#')[0].split('?')[0]
  if (!withoutFragment) return null
  let decoded: string
  try {
    decoded = decodeURIComponent(withoutFragment)
  } catch {
    decoded = withoutFragment
  }
  if (decoded.includes('\0')) return null
  const parts = basePath.split('/').slice(0, -1)
  for (const segment of decoded.replace(/\\/g, '/').split('/')) {
    if (!segment || segment === '.') continue
    if (segment === '..') {
      if (parts.length === 0) return null
      parts.pop()
      continue
    }
    parts.push(segment)
  }
  return parts.length > 0 ? parts.join('/') : null
}

function replaceBrokenImage(img: HTMLImageElement, rawSrc: string) {
  const span = document.createElement('span')
  span.className = 'img-missing'
  span.textContent = `[图片: ${img.alt || rawSrc}]`
  img.replaceWith(span)
}

async function hydrateMarkdownImages() {
  const root = markdownEl.value
  const currentFile = file.value
  if (!root || !currentFile || mdMode.value !== 'rendered') return
  const seq = ++hydrateSeq
  const images = Array.from(root.querySelectorAll('img'))
  for (const img of images) {
    const rawSrc = img.getAttribute('src') ?? ''
    if (!rawSrc) continue
    if (/^(https?:|data:)/i.test(rawSrc)) continue
    if (/^[a-z][a-z0-9+.-]*:/i.test(rawSrc)) {
      replaceBrokenImage(img, rawSrc)
      continue
    }
    const resolved = resolveRelativePath(currentFile.path, rawSrc)
    if (!resolved) {
      replaceBrokenImage(img, rawSrc)
      continue
    }
    try {
      const res = await rpc.invoke('agent.workspaceImage', { sessionId: props.sessionId, path: resolved })
      if (seq !== hydrateSeq) return
      img.src = `data:${res.mime};base64,${res.base64}`
    } catch {
      if (seq !== hydrateSeq) return
      replaceBrokenImage(img, rawSrc)
    }
  }
}

function onMarkdownClick(event: MouseEvent) {
  const target = event.target as HTMLElement | null
  const anchor = target?.closest('a')
  if (!anchor || !file.value) return
  const href = anchor.getAttribute('href') ?? ''
  if (!href) return
  event.preventDefault()
  if (href.startsWith('#')) {
    let id = href.slice(1)
    try {
      id = decodeURIComponent(id)
    } catch {
      // 保留原始 id
    }
    const el = id ? markdownEl.value?.querySelector<HTMLElement>(`[id="${CSS.escape(id)}"]`) : null
    el?.scrollIntoView({ behavior: 'smooth', block: 'start' })
    return
  }
  if (/^(https?:|mailto:)/i.test(href)) {
    void rpc.invoke('app.openExternal', { url: href }).catch(() => {})
    return
  }
  if (/^[a-z][a-z0-9+.-]*:/i.test(href)) return
  const resolved = resolveRelativePath(file.value.path, href)
  if (!resolved) return
  const dirEntry = listing.value?.entries.find((e) => e.path === resolved && e.isDirectory)
  if (dirEntry) {
    selectEntry(dirEntry)
    return
  }
  selectedPath.value = resolved
  file.value = null
  fileError.value = ''
  fileLoading.value = false
  mdMode.value = 'rendered'
  void openFile(resolved)
}

async function loadListing(showLoading = true) {
  const sid = props.sessionId
  if (!sid) {
    listing.value = null
    loading.value = false
    listError.value = ''
    return
  }
  const seq = ++loadSeq
  if (showLoading) loading.value = true
  try {
    const res = await rpc.invoke('agent.workspaceList', {
      sessionId: sid,
      path: currentPath.value || undefined,
    })
    if (seq !== loadSeq || sid !== props.sessionId) return
    listing.value = res
    listError.value = ''
    // 当前子目录被删除时退回根目录
    if (!res.exists && currentPath.value) {
      currentPath.value = ''
      void loadListing(false)
    }
  } catch (error) {
    if (seq !== loadSeq || sid !== props.sessionId) return
    listError.value = errorMessage(error)
  } finally {
    if (seq === loadSeq) loading.value = false
  }
}

async function openFile(path: string, silent = false) {
  const sid = props.sessionId
  if (!sid) return
  const seq = ++fileSeq
  if (!silent) {
    fileLoading.value = true
    fileError.value = ''
    file.value = null
  }
  try {
    const res = await rpc.invoke('agent.workspaceRead', { sessionId: sid, path })
    if (seq !== fileSeq || sid !== props.sessionId || selectedPath.value !== path) return
    file.value = res
    fileError.value = ''
  } catch (error) {
    if (seq !== fileSeq || sid !== props.sessionId || selectedPath.value !== path) return
    if (!silent) fileError.value = errorMessage(error)
  } finally {
    if (seq === fileSeq && !silent) fileLoading.value = false
  }
}

function selectEntry(entry: AgentWorkspaceEntry) {
  if (entry.isDirectory) {
    selectedPath.value = null
    file.value = null
    fileError.value = ''
    currentPath.value = entry.path
    void loadListing()
    return
  }
  selectedPath.value = entry.path
  file.value = null
  fileError.value = ''
  mdMode.value = 'rendered'
  void openFile(entry.path)
}

function closeFile() {
  selectedPath.value = null
  file.value = null
  fileError.value = ''
  fileLoading.value = false
  mdMode.value = 'rendered'
  fileSeq++
  void loadListing(false)
}

function goUp() {
  if (!currentPath.value) return
  const index = currentPath.value.lastIndexOf('/')
  currentPath.value = index <= 0 ? '' : currentPath.value.slice(0, index)
  selectedPath.value = null
  file.value = null
  fileError.value = ''
  void loadListing()
}

function refresh(showLoading = true) {
  if (!props.sessionId) return
  void loadListing(showLoading)
  if (selectedPath.value) void openFile(selectedPath.value, true)
}

function scheduleRefresh() {
  if (!props.active || !props.sessionId) return
  if (commandTimer) window.clearTimeout(commandTimer)
  commandTimer = window.setTimeout(() => {
    commandTimer = 0
    refresh(false)
  }, 350)
}

function onCommand(record: AgentCommandRecord) {
  if (record.sessionId !== props.sessionId) return
  scheduleRefresh()
}

async function revealWorkspace() {
  if (!props.sessionId) return
  try {
    await rpc.invoke('agent.revealWorkspace', { sessionId: props.sessionId })
  } catch (error) {
    ElMessage.error(errorMessage(error))
  }
}

async function openExternal() {
  const path = selectedPath.value
  if (!props.sessionId || !path) return
  try {
    await rpc.invoke('agent.openWorkspaceFile', { sessionId: props.sessionId, path })
  } catch (error) {
    ElMessage.error(errorMessage(error))
  }
}

async function copyContent() {
  const content = file.value?.content ?? ''
  if (!content) return
  try {
    await navigator.clipboard.writeText(content)
    ElMessage.success('已复制文件内容')
  } catch {
    // 忽略剪贴板失败
  }
}

function baseName(path: string): string {
  const index = path.lastIndexOf('/')
  return index >= 0 ? path.slice(index + 1) : path
}

function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  const units = ['KB', 'MB', 'GB']
  let value = bytes / 1024
  let unit = 0
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024
    unit++
  }
  return `${value >= 100 ? value.toFixed(0) : value.toFixed(1)} ${units[unit]}`
}

watch(renderedHtml, async () => {
  await nextTick()
  void hydrateMarkdownImages()
})

watch(
  () => props.sessionId,
  (sid) => {
    if (sid === lastSessionId) return
    lastSessionId = sid
    currentPath.value = ''
    selectedPath.value = null
    file.value = null
    fileError.value = ''
    listError.value = ''
    listing.value = null
    if (props.active && sid) void loadListing()
  },
)

watch(
  () => props.active,
  (active) => {
    if (!active || !props.sessionId) return
    void loadListing(!listing.value)
    if (selectedPath.value) void openFile(selectedPath.value, true)
  },
)

onMounted(() => {
  unsubscribe = rpc.on('agent.command', onCommand)
  if (props.active && props.sessionId) void loadListing()
  pollTimer = window.setInterval(() => {
    if (props.active && props.sessionId && !document.hidden) refresh(false)
  }, 4000)
})

onBeforeUnmount(() => {
  unsubscribe?.()
  unsubscribe = null
  if (pollTimer) window.clearInterval(pollTimer)
  if (commandTimer) window.clearTimeout(commandTimer)
})
</script>

<template>
  <div class="workspace-panel">
    <div class="toolbar">
      <button class="tool-btn" title="上一级" :disabled="!sessionId || isRoot || selectedPath !== null" @click="goUp">
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M8 12V4M4 7.5L8 3.5l4 4" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
      </button>
      <button class="tool-btn" :class="{ spinning: loading }" title="刷新" :disabled="!sessionId" @click="refresh(true)">
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M13 8a5 5 0 1 1-1.5-3.55M13 2.5v3h-3" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
      </button>
      <button class="tool-btn" title="在资源管理器中打开工作目录" :disabled="!sessionId || !workspaceExists" @click="revealWorkspace">
        <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3l1.4 1.5h6.2c.7 0 1.2.5 1.2 1.2v6.1c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2V4.2z" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" />
        </svg>
      </button>
      <span class="path-text ellipsis" :title="listing?.workspaceDir || ''">{{ currentDisplay }}</span>
    </div>

    <template v-if="selectedPath !== null">
      <div class="preview-head">
        <button class="back-btn" title="返回文件列表" @click="closeFile">←</button>
        <span class="file-name ellipsis" :title="selectedPath">{{ baseName(selectedPath) }}</span>
        <span v-if="file" class="file-meta">{{ formatSize(file.size) }}</span>
        <button v-if="!isMarkdown" class="mini-btn" title="复制文件内容" :disabled="!file?.content" @click="copyContent">复制</button>
        <button class="mini-btn" title="用系统默认程序打开" @click="openExternal">打开</button>
      </div>
      <div v-if="isMarkdown && file && !file.binary && !fileError" class="md-bar">
        <div class="md-switch">
          <button class="md-switch-btn" :class="{ active: mdMode === 'rendered' }" @click="mdMode = 'rendered'">渲染</button>
          <button class="md-switch-btn" :class="{ active: mdMode === 'source' }" @click="mdMode = 'source'">源码</button>
        </div>
        <span class="spacer"></span>
        <button class="mini-btn" title="复制 Markdown 源内容" :disabled="!file?.content" @click="copyContent">复制</button>
      </div>
      <div class="preview-body">
        <div v-if="fileLoading && !file" class="empty">加载中…</div>
        <div v-else-if="fileError" class="empty error">
          <p>{{ fileError }}</p>
          <button class="retry-btn" @click="openFile(selectedPath)">重试</button>
        </div>
        <template v-else-if="file">
          <div v-if="file.truncated" class="truncate-hint">
            文件较大，仅显示前 512 KB 内容（共 {{ formatSize(file.size) }}）
          </div>
          <div v-if="file.binary" class="empty">
            <p>二进制文件，无法以文本方式预览</p>
            <p class="empty-sub">文件大小 {{ formatSize(file.size) }}，可点击右上角「打开」用系统默认程序查看。</p>
          </div>
          <pre v-else-if="!isMarkdown || mdMode === 'source'" class="preview selectable">{{ file.content }}</pre>
          <div v-else ref="markdownEl" class="markdown-body selectable" v-html="renderedHtml" @click="onMarkdownClick"></div>
        </template>
      </div>
    </template>

    <div v-else class="file-list">
      <div v-if="!sessionId" class="empty">
        <p>暂无工作目录</p>
        <p class="empty-sub">打开一个 SSH 或 AI Agent 标签后，这里会显示该服务器的 AI 工作目录文件。</p>
      </div>
      <div v-else-if="listError" class="empty error">
        <p>{{ listError }}</p>
        <div class="empty-actions">
          <button class="retry-btn" @click="loadListing()">重试</button>
          <button v-if="!isRoot" class="retry-btn" @click="goUp">返回上一级</button>
        </div>
      </div>
      <div v-else-if="loading && !listing?.entries.length" class="empty">加载中…</div>
      <div v-else-if="listing && !listing.exists" class="empty">
        <p>该会话还没有 AI 工作目录</p>
        <p class="empty-sub">点击会话上的 ✦ 启动 AI Agent 后，会在下面位置创建独立工作目录：</p>
        <p class="empty-path selectable">{{ listing.workspaceDir }}</p>
      </div>
      <div v-else-if="listing && listing.entries.length === 0" class="empty">
        <p>目录为空</p>
        <p class="empty-sub">Claude 在工作目录中创建的文件会显示在这里。</p>
      </div>
      <div
        v-for="entry in listing?.entries ?? []"
        :key="entry.path"
        class="file-row"
        :title="entry.path"
        @click="selectEntry(entry)"
      >
        <svg v-if="entry.isDirectory" class="file-icon dir" width="14" height="14" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3l1.4 1.5h6.2c.7 0 1.2.5 1.2 1.2v6.1c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2V4.2z" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" />
        </svg>
        <svg v-else class="file-icon" width="14" height="14" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M4 2h5l3 3v9H4V2zM9 2v3h3" fill="none" stroke="currentColor" stroke-width="1.25" stroke-linejoin="round" />
        </svg>
        <span class="file-row-name ellipsis">{{ entry.name }}</span>
        <span class="file-row-meta">{{ entry.isDirectory ? '' : formatSize(entry.size) }}</span>
      </div>
    </div>
  </div>
</template>

<style scoped>
.workspace-panel {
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
  gap: 2px;
  padding: 4px 6px;
  border-bottom: 1px solid var(--border-subtle);
  flex-shrink: 0;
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
  animation: ws-spin 0.8s linear infinite;
}
@keyframes ws-spin {
  to {
    transform: rotate(360deg);
  }
}
.path-text {
  flex: 1;
  min-width: 0;
  margin-left: 4px;
  text-align: right;
  font-family: var(--font-mono);
  font-size: 11px;
  color: var(--text-muted);
}
.file-list {
  flex: 1;
  min-height: 0;
  overflow-y: auto;
  padding: 4px 0 10px;
}
.file-row {
  display: flex;
  align-items: center;
  gap: 6px;
  height: 28px;
  padding: 0 10px;
  cursor: pointer;
  color: var(--text);
  font-size: 12px;
}
.file-row:hover {
  background: var(--bg-hover);
}
.file-icon {
  flex-shrink: 0;
  color: var(--text-muted);
}
.file-icon.dir {
  color: var(--icon-yellow);
}
.file-row-name {
  flex: 1;
  min-width: 0;
}
.file-row-meta {
  flex-shrink: 0;
  font-family: var(--font-mono);
  font-size: 10.5px;
  color: var(--text-muted);
}
.empty {
  padding: 36px 16px;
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
  word-break: break-word;
}
.empty-path {
  margin: 8px 0 0;
  padding: 6px 8px;
  border: 1px solid var(--border-subtle);
  border-radius: 4px;
  background: var(--bg-panel-2);
  font-family: var(--font-mono);
  font-size: 10.5px;
  color: var(--text-dim);
  word-break: break-all;
  user-select: text;
}
.empty-actions {
  display: flex;
  justify-content: center;
  gap: 6px;
  margin-top: 8px;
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
.preview-head {
  display: flex;
  align-items: center;
  gap: 5px;
  height: 30px;
  padding: 0 6px;
  border-bottom: 1px solid var(--border-subtle);
  flex-shrink: 0;
}
.back-btn {
  width: 22px;
  height: 22px;
  border: none;
  border-radius: 4px;
  background: transparent;
  color: var(--text-dim);
  font-size: 14px;
  line-height: 1;
  cursor: pointer;
  flex-shrink: 0;
}
.back-btn:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.file-name {
  flex: 1;
  min-width: 0;
  font-size: 12px;
  font-weight: 600;
  color: var(--text);
}
.file-meta {
  flex-shrink: 0;
  font-family: var(--font-mono);
  font-size: 10.5px;
  color: var(--text-muted);
}
.mini-btn {
  flex-shrink: 0;
  height: 20px;
  padding: 0 6px;
  border: 1px solid var(--border);
  border-radius: 3px;
  background: transparent;
  color: var(--text-dim);
  font-size: 10.5px;
  cursor: pointer;
}
.mini-btn:hover:not(:disabled) {
  background: var(--bg-hover);
  color: var(--text);
}
.mini-btn:disabled {
  opacity: 0.4;
  cursor: default;
}
.preview-body {
  flex: 1;
  min-height: 0;
  display: flex;
  flex-direction: column;
  overflow: hidden;
  background: var(--bg-editor);
}
.truncate-hint {
  padding: 5px 10px;
  font-size: 10.5px;
  color: var(--warn-text);
  background: var(--warn-bg);
  border-bottom: 1px solid var(--border-subtle);
  flex-shrink: 0;
}
.preview {
  flex: 1;
  min-height: 0;
  margin: 0;
  padding: 8px 10px;
  overflow: auto;
  color: var(--text);
  font-family: var(--font-mono);
  font-size: 11.5px;
  line-height: 1.55;
  white-space: pre;
  tab-size: 4;
  user-select: text;
}
.md-bar {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 4px 8px;
  border-bottom: 1px solid var(--border-subtle);
  background: var(--bg-sidebar);
  flex-shrink: 0;
}
.md-switch {
  display: inline-flex;
  border: 1px solid var(--border);
  border-radius: 4px;
  overflow: hidden;
}
.md-switch-btn {
  height: 20px;
  padding: 0 8px;
  border: none;
  background: transparent;
  color: var(--text-dim);
  font-size: 10.5px;
  cursor: pointer;
}
.md-switch-btn + .md-switch-btn {
  border-left: 1px solid var(--border);
}
.md-switch-btn:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.md-switch-btn.active {
  background: var(--accent-soft);
  color: var(--accent-text);
}
.markdown-body {
  flex: 1;
  min-height: 0;
  overflow: auto;
  padding: 10px 12px 16px;
  color: var(--text);
  font-size: 12.5px;
  line-height: 1.7;
  word-break: break-word;
  user-select: text;
}
.markdown-body :deep(h1),
.markdown-body :deep(h2),
.markdown-body :deep(h3),
.markdown-body :deep(h4),
.markdown-body :deep(h5),
.markdown-body :deep(h6) {
  margin: 14px 0 8px;
  font-weight: 600;
  line-height: 1.35;
  color: var(--text);
}
.markdown-body :deep(h1) {
  font-size: 18px;
  padding-bottom: 6px;
  border-bottom: 1px solid var(--border-subtle);
}
.markdown-body :deep(h2) {
  font-size: 15.5px;
  padding-bottom: 4px;
  border-bottom: 1px solid var(--border-subtle);
}
.markdown-body :deep(h3) {
  font-size: 14px;
}
.markdown-body :deep(h4) {
  font-size: 13px;
}
.markdown-body :deep(h5),
.markdown-body :deep(h6) {
  font-size: 12.5px;
  color: var(--text-dim);
}
.markdown-body :deep(h1:first-child),
.markdown-body :deep(h2:first-child),
.markdown-body :deep(h3:first-child),
.markdown-body :deep(p:first-child),
.markdown-body :deep(ul:first-child),
.markdown-body :deep(ol:first-child),
.markdown-body :deep(blockquote:first-child),
.markdown-body :deep(pre:first-child),
.markdown-body :deep(table:first-child) {
  margin-top: 0;
}
.markdown-body :deep(h1:last-child),
.markdown-body :deep(h2:last-child),
.markdown-body :deep(h3:last-child),
.markdown-body :deep(p:last-child),
.markdown-body :deep(ul:last-child),
.markdown-body :deep(ol:last-child),
.markdown-body :deep(blockquote:last-child),
.markdown-body :deep(pre:last-child),
.markdown-body :deep(table:last-child) {
  margin-bottom: 0;
}
.markdown-body :deep(p) {
  margin: 0 0 10px;
}
.markdown-body :deep(a) {
  color: var(--accent-text);
  text-decoration: none;
  cursor: pointer;
}
.markdown-body :deep(a:hover) {
  text-decoration: underline;
}
.markdown-body :deep(ul),
.markdown-body :deep(ol) {
  margin: 0 0 10px;
  padding-left: 20px;
}
.markdown-body :deep(li) {
  margin: 2px 0;
}
.markdown-body :deep(li > p) {
  margin: 0 0 4px;
}
.markdown-body :deep(li:has(> input[type='checkbox'])) {
  list-style: none;
  margin-left: -18px;
}
.markdown-body :deep(input[type='checkbox']) {
  margin: 0 5px 0 0;
  vertical-align: -1px;
  accent-color: var(--accent);
}
.markdown-body :deep(blockquote) {
  margin: 0 0 10px;
  padding: 4px 10px;
  border-left: 3px solid var(--accent-border);
  background: color-mix(in srgb, var(--accent-text) 7%, transparent);
  color: var(--text-dim);
  border-radius: 0 4px 4px 0;
}
.markdown-body :deep(blockquote > :last-child) {
  margin-bottom: 0;
}
.markdown-body :deep(code) {
  padding: 1px 4px;
  border-radius: 3px;
  background: var(--bg-panel-2);
  color: var(--text);
  font-family: var(--font-mono);
  font-size: 11.5px;
}
.markdown-body :deep(pre) {
  margin: 0 0 10px;
  padding: 8px 10px;
  overflow-x: auto;
  border: 1px solid var(--border-subtle);
  border-radius: 5px;
  background: var(--bg-panel-2);
  line-height: 1.55;
}
.markdown-body :deep(pre code) {
  padding: 0;
  background: transparent;
  font-size: 11.5px;
  white-space: pre;
}
.markdown-body :deep(table) {
  display: block;
  max-width: 100%;
  margin: 0 0 10px;
  overflow-x: auto;
  border-collapse: collapse;
  font-size: 11.5px;
}
.markdown-body :deep(th),
.markdown-body :deep(td) {
  padding: 4px 8px;
  border: 1px solid var(--border);
  text-align: left;
  white-space: nowrap;
}
.markdown-body :deep(th) {
  background: var(--bg-panel-2);
  font-weight: 600;
}
.markdown-body :deep(tr:nth-child(even) td) {
  background: color-mix(in srgb, var(--bg-panel-2) 45%, transparent);
}
.markdown-body :deep(hr) {
  margin: 12px 0;
  border: none;
  border-top: 1px solid var(--border-subtle);
}
.markdown-body :deep(img) {
  max-width: 100%;
  border-radius: 4px;
  vertical-align: middle;
}
.markdown-body :deep(.img-missing) {
  display: inline-block;
  padding: 1px 6px;
  border: 1px dashed var(--border-strong);
  border-radius: 4px;
  color: var(--text-muted);
  font-size: 11px;
}
</style>
