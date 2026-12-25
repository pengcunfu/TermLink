<script setup lang="ts">
import { nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { ElMessageBox } from 'element-plus'
import { Terminal } from '@xterm/xterm'
import { FitAddon } from '@xterm/addon-fit'
import { SearchAddon } from '@xterm/addon-search'
import { Unicode11Addon } from '@xterm/addon-unicode11'
import { WebLinksAddon } from '@xterm/addon-web-links'
import { WebglAddon } from '@xterm/addon-webgl'
import '@xterm/xterm/css/xterm.css'
import { rpc } from '@/bridge/rpc'
import { errorMessage, useAppStore } from '@/stores/app'
import { useTerminalsStore, type Tab } from '@/stores/terminals'
import { createOutputDecoder, decodeOutput } from '@/utils/encoding'
import { xtermTheme } from '@/utils/theme'

const props = defineProps<{ tab: Tab; active: boolean }>()

const app = useAppStore()
const terminals = useTerminalsStore()

const host = ref<HTMLDivElement>()
const searchInput = ref<HTMLInputElement>()
const searchOpen = ref(false)
const searchTerm = ref('')
const searchCase = ref(false)
const searchRegex = ref(false)
const menu = ref<{ x: number; y: number; hasSelection: boolean } | null>(null)

let term: Terminal | null = null
let fitAddon: FitAddon | null = null
let searchAddon: SearchAddon | null = null
let webglAddon: WebglAddon | null = null
let webglRetryTimer = 0
let webglRetryCount = 0
let resizeObserver: ResizeObserver | null = null
let resizeTimer = 0
let inputBuffer = ''
let inputTimer = 0
let currentConnectionId: string | null = null
let disposed = false
let lastConnectToken = 0
let outputDecoder: TextDecoder | null = null
const MAX_WEBGL_RETRIES = 2

function initTerminal() {
  if (!host.value || term) return
  const t = app.settings.terminal
  term = new Terminal({
    fontFamily: t.fontFamily,
    fontSize: t.fontSize,
    lineHeight: t.lineHeight,
    cursorBlink: t.cursorBlink,
    scrollback: t.scrollback,
    allowProposedApi: true,
    minimumContrastRatio: app.isDark ? 1 : 4.5,
    theme: xtermTheme(app.isDark),
  })

  fitAddon = new FitAddon()
  term.loadAddon(fitAddon)
  searchAddon = new SearchAddon()
  term.loadAddon(searchAddon)
  term.loadAddon(new Unicode11Addon())
  term.unicode.activeVersion = '11'
  term.loadAddon(
    new WebLinksAddon((_event, uri) => {
      void rpc.invoke('app.openExternal', { url: uri }).catch(() => {})
    }),
  )

  term.open(host.value)
  setupCompositionFix(term)
  loadWebglAddon()

  term.onData((data) => {
    inputBuffer += data
    if (!inputTimer) inputTimer = window.setTimeout(flushInput, 8)
  })

  term.onSelectionChange(() => {
    if (app.settings.behavior.copyOnSelect && term?.hasSelection()) void copySelection()
  })

  term.attachCustomKeyEventHandler((event) => {
    if (event.type !== 'keydown' || !term) return true
    const ctrl = event.ctrlKey && !event.altKey && !event.metaKey
    const shift = event.shiftKey
    if (ctrl && shift && event.code === 'KeyC') {
      void copySelection()
      return false
    }
    if (ctrl && shift && event.code === 'KeyV') {
      void paste()
      return false
    }
    if (ctrl && !shift && event.code === 'KeyC' && term.hasSelection()) {
      void copySelection()
      return false
    }
    if (ctrl && !shift && event.code === 'KeyV') {
      void paste()
      return false
    }
    if (ctrl && !shift && event.code === 'KeyF') {
      openSearch()
      return false
    }
    if (ctrl && !shift && event.code === 'KeyC') {
      // 无选区时交给终端发送 Ctrl+C (SIGINT)
      return true
    }
    return true
  })

  host.value.addEventListener('contextmenu', onContextMenu)
  window.addEventListener('mousedown', onWindowMouseDown, true)

  resizeObserver = new ResizeObserver(() => {
    if (props.active) scheduleFit()
  })
  resizeObserver.observe(host.value)

  window.addEventListener('keydown', onPaneKeydown)
}

function loadWebglAddon() {
  if (disposed || !term || webglAddon) return
  try {
    const addon = new WebglAddon()
    addon.onContextLoss(() => {
      addon.dispose()
      if (webglAddon === addon) webglAddon = null
      if (disposed || !term || webglAddon || webglRetryCount >= MAX_WEBGL_RETRIES) return
      webglRetryCount++
      if (webglRetryTimer) window.clearTimeout(webglRetryTimer)
      webglRetryTimer = window.setTimeout(() => {
        webglRetryTimer = 0
        loadWebglAddon()
      }, 800 * webglRetryCount)
    })
    term.loadAddon(addon)
    webglAddon = addon
  } catch {
    webglAddon = null
    // WebGL 不可用时 xterm 自动退回 DOM 渲染
  }
}

/** 修正中文输入法候选窗位置：xterm 的 composition-view 在 WebView2 下会飘出终端区域。 */
function setupCompositionFix(t: Terminal) {
  const textarea = t.textarea
  if (!textarea) return
  const getView = () => host.value?.querySelector<HTMLElement>('.composition-view') ?? null
  const reposition = () => {
    const view = getView()
    const hostEl = host.value
    if (!view || !hostEl) return
    view.style.transform = ''
    const hostRect = hostEl.getBoundingClientRect()
    const viewRect = view.getBoundingClientRect()
    const dx = Math.max(hostRect.left - viewRect.left, Math.min(0, hostRect.right - 6 - viewRect.right))
    const dy = Math.min(0, hostRect.bottom - 2 - viewRect.bottom)
    if (dx < 0 || dy < 0) view.style.transform = `translate(${dx}px, ${dy}px)`
  }
  const scheduleReposition = () => requestAnimationFrame(reposition)
  const resetTransform = () => {
    const view = getView()
    if (view) view.style.transform = ''
  }
  textarea.addEventListener('compositionstart', scheduleReposition)
  textarea.addEventListener('compositionupdate', scheduleReposition)
  textarea.addEventListener('compositionend', resetTransform)
  textarea.addEventListener('blur', resetTransform)
}

function flushInput() {
  inputTimer = 0
  if (!inputBuffer) return
  const text = inputBuffer
  inputBuffer = ''
  const connectionId = props.tab.connectionId
  if (!connectionId) return
  // 输入文本交给 Core 按会话编码转码（UTF-8 / GBK / GB18030 等）
  void rpc
    .invoke('ssh.write', { connectionId, text, encoding: props.tab.encoding })
    .catch((error) => console.warn('[terminal] 写入失败', errorMessage(error)))
}

function scheduleFit() {
  if (resizeTimer) window.clearTimeout(resizeTimer)
  resizeTimer = window.setTimeout(() => {
    resizeTimer = 0
    fit()
  }, 60)
}

function fit() {
  if (!fitAddon || !term || !host.value) return
  if (host.value.clientWidth < 20 || host.value.clientHeight < 20) return
  try {
    fitAddon.fit()
  } catch {
    return
  }
  terminals.updateTabSize(props.tab.id, term.cols, term.rows)
}

function writeOutput(bytes: Uint8Array) {
  if (!term || disposed) return
  const connectionId = props.tab.connectionId
  if (!connectionId) return
  const done = () => terminals.acknowledge(connectionId, bytes.length)
  if (!outputDecoder) outputDecoder = createOutputDecoder(props.tab.encoding)
  if (outputDecoder) term.write(decodeOutput(bytes, props.tab.encoding, outputDecoder), done)
  else term.write(bytes, done)
}

async function connectNow() {
  if (disposed || !term) return
  fit()
  await terminals.connectTab(props.tab.id, term.cols, term.rows)
}

async function copySelection() {
  const text = term?.getSelection() ?? ''
  if (!text) return
  try {
    await navigator.clipboard.writeText(text)
  } catch {
    try {
      document.execCommand('copy')
    } catch {
      // 忽略
    }
  }
}

async function paste() {
  let text = ''
  try {
    text = await navigator.clipboard.readText()
  } catch {
    return
  }
  if (!text) return
  if (app.settings.behavior.multiLinePasteConfirm && /[\r\n]/.test(text)) {
    const lines = text.split(/\r?\n/).length
    try {
      await ElMessageBox.confirm(`剪贴板包含 ${lines} 行文本，确认粘贴到终端？`, '粘贴确认', {
        confirmButtonText: '粘贴',
        cancelButtonText: '取消',
        type: 'warning',
      })
    } catch {
      return
    }
  }
  term?.paste(text)
}

function openSearch() {
  searchOpen.value = true
  void nextTick(() => searchInput.value?.focus())
}

function closeSearch() {
  searchOpen.value = false
  searchAddon?.clearDecorations()
  term?.focus()
}

function findNext() {
  if (!searchAddon || !searchTerm.value) return
  searchAddon.findNext(searchTerm.value, { caseSensitive: searchCase.value, regex: searchRegex.value })
}

function findPrevious() {
  if (!searchAddon || !searchTerm.value) return
  searchAddon.findPrevious(searchTerm.value, { caseSensitive: searchCase.value, regex: searchRegex.value })
}

function onSearchKeydown(event: KeyboardEvent) {
  if (event.key === 'Enter') {
    event.preventDefault()
    if (event.shiftKey) findPrevious()
    else findNext()
  } else if (event.key === 'Escape') {
    event.preventDefault()
    closeSearch()
  }
}

function onContextMenu(event: MouseEvent) {
  event.preventDefault()
  if (!term) return
  if (app.settings.behavior.rightClickMode === 'paste' && !event.shiftKey) {
    void paste()
    return
  }
  menu.value = {
    x: Math.min(event.clientX, window.innerWidth - 170),
    y: Math.min(event.clientY, window.innerHeight - 220),
    hasSelection: term.hasSelection(),
  }
}

function onWindowMouseDown(event: MouseEvent) {
  if (menu.value && !(event.target as HTMLElement).closest('.term-menu')) menu.value = null
}

function stateTitle(state: Tab['state']): string {
  if (props.tab.kind === 'agent') {
    if (state === 'connecting') return '正在启动 Claude Code…'
    if (state === 'failed') return 'Agent 启动失败'
    return 'Claude Code 已退出'
  }
  return state === 'connecting' ? '正在连接…' : state === 'failed' ? '连接失败' : '连接已断开'
}

function reconnectLabel(): string {
  return props.tab.kind === 'agent' ? '重新启动' : '重新连接'
}

function disconnectLabel(): string {
  return props.tab.kind === 'agent' ? '结束 Agent' : '断开连接'
}

function menuAction(action: string) {
  menu.value = null
  if (!term) return
  switch (action) {
    case 'copy':
      void copySelection()
      break
    case 'paste':
      void paste()
      break
    case 'selectAll':
      term.selectAll()
      break
    case 'clear':
      term.clear()
      break
    case 'search':
      openSearch()
      break
    case 'disconnect':
      terminals.disconnectTab(props.tab.id)
      break
    case 'reconnect':
      terminals.reconnectTab(props.tab.id)
      break
  }
  term.focus()
}

function onPaneKeydown(event: KeyboardEvent) {
  if (!props.active) return
  if (event.key === 'Escape' && menu.value) menu.value = null
}

function applySettings() {
  if (!term) return
  const t = app.settings.terminal
  term.options.fontFamily = t.fontFamily
  term.options.fontSize = t.fontSize
  term.options.lineHeight = t.lineHeight
  term.options.cursorBlink = t.cursorBlink
  term.options.scrollback = t.scrollback
  term.options.theme = xtermTheme(app.isDark)
  term.options.minimumContrastRatio = app.isDark ? 1 : 4.5
  scheduleFit()
}

function onResizeHandle(event: MouseEvent) {
  event.preventDefault()
  void rpc.invoke('window.resize', { edge: 'se' }).catch(() => {})
}

onMounted(async () => {
  initTerminal()
  outputDecoder = createOutputDecoder(props.tab.encoding)
  await nextTick()
  fit()
  lastConnectToken = props.tab.reconnectToken
  void connectNow()
  if (props.active) term?.focus()
})

watch(
  () => props.tab.connectionId,
  (connectionId) => {
    if (currentConnectionId && currentConnectionId !== connectionId) {
      terminals.unregisterWriter(currentConnectionId)
      currentConnectionId = null
    }
    if (connectionId) {
      currentConnectionId = connectionId
      terminals.registerWriter(connectionId, writeOutput)
    }
  },
  { immediate: true },
)

watch(
  () => props.tab.reconnectToken,
  (token) => {
    if (token === lastConnectToken) return
    lastConnectToken = token
    if (currentConnectionId) {
      terminals.unregisterWriter(currentConnectionId)
      currentConnectionId = null
    }
    void connectNow()
  },
)

watch(
  () => props.active,
  (active) => {
    if (!active) return
    void nextTick(() => {
      fit()
      term?.focus()
    })
  },
)

watch(
  () => [app.settings, app.settings.theme],
  () => applySettings(),
  { deep: true },
)

onBeforeUnmount(() => {
  disposed = true
  window.removeEventListener('mousedown', onWindowMouseDown, true)
  window.removeEventListener('keydown', onPaneKeydown)
  host.value?.removeEventListener('contextmenu', onContextMenu)
  resizeObserver?.disconnect()
  if (resizeTimer) window.clearTimeout(resizeTimer)
  if (inputTimer) window.clearTimeout(inputTimer)
  if (webglRetryTimer) window.clearTimeout(webglRetryTimer)
  if (currentConnectionId) terminals.unregisterWriter(currentConnectionId)
  try {
    webglAddon?.dispose()
  } catch {
    // ignore
  }
  term?.dispose()
  term = null
})
</script>

<template>
  <div class="pane" :class="{ active }" @mousedown="active && term?.focus()">
    <div ref="host" class="terminal-host"></div>

    <div v-if="searchOpen" class="search-bar" @mousedown.stop>
      <input
        ref="searchInput"
        v-model="searchTerm"
        class="search-input"
        placeholder="在终端中查找"
        spellcheck="false"
        @keydown="onSearchKeydown"
        @input="findNext"
      />
      <label class="search-opt" title="区分大小写"><input v-model="searchCase" type="checkbox" @change="findNext" />Aa</label>
      <label class="search-opt" title="正则表达式"><input v-model="searchRegex" type="checkbox" @change="findNext" />.*</label>
      <button class="search-btn" title="上一个 (Shift+Enter)" @click="findPrevious">↑</button>
      <button class="search-btn" title="下一个 (Enter)" @click="findNext">↓</button>
      <button class="search-btn" title="关闭 (Esc)" @click="closeSearch">✕</button>
    </div>

    <div v-if="tab.state !== 'connected'" class="state-overlay" @mousedown.stop>
      <div class="state-card" :class="tab.state">
        <div v-if="tab.state === 'connecting'" class="spinner"></div>
        <div class="state-title">
          {{ stateTitle(tab.state) }}
        </div>
        <div v-if="tab.message" class="state-message">{{ tab.message }}</div>
        <div v-if="tab.state !== 'connecting'" class="state-actions">
          <button class="state-btn primary" @click="terminals.reconnectTab(tab.id)">{{ reconnectLabel() }}</button>
          <button class="state-btn" @click="terminals.closeTab(tab.id)">关闭标签</button>
        </div>
      </div>
    </div>

    <div v-if="menu" class="term-menu" :style="{ left: `${menu.x}px`, top: `${menu.y}px` }" @mousedown.stop>
      <button class="menu-item" :disabled="!menu.hasSelection" @click="menuAction('copy')">复制 <span>Ctrl+Shift+C</span></button>
      <button class="menu-item" @click="menuAction('paste')">粘贴 <span>Ctrl+V</span></button>
      <button class="menu-item" @click="menuAction('selectAll')">全选</button>
      <button class="menu-item" @click="menuAction('search')">查找 <span>Ctrl+F</span></button>
      <button class="menu-item" @click="menuAction('clear')">清屏</button>
      <div class="menu-sep"></div>
      <button v-if="tab.state === 'connected' || tab.state === 'connecting'" class="menu-item" @click="menuAction('disconnect')">{{ disconnectLabel() }}</button>
      <button v-else class="menu-item" @click="menuAction('reconnect')">{{ reconnectLabel() }}</button>
    </div>

    <div class="resize-handle" title="拖动调整窗口大小" @mousedown="onResizeHandle"></div>
  </div>
</template>

<style scoped>
.pane {
  position: absolute;
  inset: 0;
  display: none;
  background: var(--terminal-bg);
}
.pane.active {
  display: block;
}
.terminal-host {
  position: absolute;
  inset: 0;
  padding: 6px 4px 4px 8px;
  background: var(--terminal-bg);
}
.terminal-host :deep(.xterm) {
  height: 100%;
}
.terminal-host :deep(.xterm-viewport) {
  background-color: transparent !important;
}
.search-bar {
  position: absolute;
  top: 8px;
  right: 18px;
  display: flex;
  align-items: center;
  gap: 4px;
  padding: 4px 6px;
  background: var(--bg-panel-2);
  border: 1px solid var(--border-strong);
  border-radius: 6px;
  box-shadow: 0 4px 14px var(--shadow);
  z-index: 5;
}
.search-input {
  width: 190px;
  height: 24px;
  padding: 0 6px;
  border: 1px solid var(--border);
  border-radius: 4px;
  background: var(--bg-input);
  color: var(--text);
  font-size: 12px;
  outline: none;
}
.search-input:focus {
  border-color: var(--focus);
}
.search-opt {
  display: inline-flex;
  align-items: center;
  gap: 2px;
  font-size: 11px;
  color: var(--text-dim);
  cursor: pointer;
  user-select: none;
}
.search-opt input {
  margin: 0;
}
.search-btn {
  width: 24px;
  height: 24px;
  border: none;
  border-radius: 4px;
  background: transparent;
  color: var(--text-dim);
  cursor: pointer;
  font-size: 12px;
}
.search-btn:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.state-overlay {
  position: absolute;
  inset: 0;
  display: flex;
  align-items: center;
  justify-content: center;
  background: color-mix(in srgb, var(--terminal-bg) 72%, transparent);
  z-index: 4;
}
.state-card {
  min-width: 260px;
  max-width: 480px;
  padding: 18px 22px;
  border-radius: 8px;
  border: 1px solid var(--border-strong);
  background: var(--bg-panel-2);
  box-shadow: 0 8px 28px var(--shadow);
  text-align: center;
}
.state-title {
  font-size: 14px;
  font-weight: 600;
  color: var(--text);
}
.state-card.failed .state-title {
  color: var(--red-text);
}
.state-message {
  margin-top: 8px;
  font-size: 12px;
  color: var(--text-dim);
  word-break: break-word;
  white-space: pre-wrap;
}
.state-actions {
  margin-top: 14px;
  display: flex;
  justify-content: center;
  gap: 8px;
}
.state-btn {
  height: 28px;
  padding: 0 14px;
  border: 1px solid var(--border-strong);
  border-radius: 5px;
  background: transparent;
  color: var(--text);
  font-size: 12px;
  cursor: pointer;
}
.state-btn:hover {
  background: var(--bg-hover);
}
.state-btn.primary {
  background: var(--btn-primary);
  border-color: var(--btn-primary);
  color: var(--on-accent);
}
.state-btn.primary:hover {
  background: var(--btn-primary-hover);
}
.spinner {
  width: 22px;
  height: 22px;
  margin: 0 auto 10px;
  border: 2px solid var(--border-strong);
  border-top-color: var(--accent-text);
  border-radius: 50%;
  animation: spin 0.8s linear infinite;
}
@keyframes spin {
  to {
    transform: rotate(360deg);
  }
}
.term-menu {
  position: fixed;
  z-index: 50;
  min-width: 160px;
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
.menu-item span {
  font-size: 10.5px;
  color: var(--text-muted);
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
.resize-handle {
  position: absolute;
  right: 0;
  bottom: 0;
  width: 12px;
  height: 12px;
  cursor: nwse-resize;
  z-index: 6;
}
</style>
