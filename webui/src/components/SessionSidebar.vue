<script setup lang="ts">
import { computed, reactive, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { useSessionsStore } from '@/stores/sessions'
import { errorMessage } from '@/stores/app'
import type { Session, SessionGroup } from '@/bridge/contracts'

export interface SessionPreset {
  host?: string
  port?: number
  username?: string
  groupId?: string | null
}

const emit = defineEmits<{
  connect: [session: Session]
  edit: [session: Session]
  new: [preset?: SessionPreset]
}>()

const sessions = useSessionsStore()
const filter = ref('')
const quickConnect = ref('')
const collapsed = reactive<Record<string, boolean>>({})
const importing = ref(false)

const keyword = computed(() => filter.value.trim().toLowerCase())

function matches(session: Session): boolean {
  const kw = keyword.value
  if (!kw) return true
  return (
    session.name.toLowerCase().includes(kw) ||
    session.host.toLowerCase().includes(kw) ||
    session.username.toLowerCase().includes(kw)
  )
}

const rootSessions = computed(() => sessions.sessionsInGroup(null).filter(matches))

function groupSessions(groupId: string): Session[] {
  return sessions.sessionsInGroup(groupId).filter(matches)
}

const visibleGroups = computed<SessionGroup[]>(() => {
  if (!keyword.value) return [...sessions.groups].sort((a, b) => a.order - b.order || a.name.localeCompare(b.name))
  return sessions.groups.filter((g) => g.name.toLowerCase().includes(keyword.value) || groupSessions(g.id).length > 0)
})

function isExpanded(group: SessionGroup): boolean {
  return !collapsed[group.id]
}

function toggleGroup(group: SessionGroup) {
  collapsed[group.id] = !collapsed[group.id]
}

function submitQuickConnect() {
  const raw = quickConnect.value.trim()
  if (!raw) return
  let user: string | undefined
  let hostPort = raw
  const at = raw.lastIndexOf('@')
  if (at > 0) {
    user = raw.slice(0, at)
    hostPort = raw.slice(at + 1)
  }
  let host = hostPort
  let port: number | undefined
  const colon = hostPort.lastIndexOf(':')
  if (colon > 0 && !hostPort.includes(']')) {
    const parsed = Number(hostPort.slice(colon + 1))
    if (Number.isInteger(parsed) && parsed > 0 && parsed <= 65535) {
      port = parsed
      host = hostPort.slice(0, colon)
    }
  }
  if (!host) return
  emit('new', { host, port, username: user })
  quickConnect.value = ''
}

async function onNewGroup() {
  try {
    const { value } = await ElMessageBox.prompt('分组名称', '新建分组', {
      confirmButtonText: '创建',
      cancelButtonText: '取消',
      inputValidator: (v) => (v && v.trim().length > 0 ? true : '请输入分组名称'),
    })
    await sessions.saveGroup({
      id: `grp_${Date.now().toString(36)}`,
      name: value.trim(),
      parentId: null,
      order: sessions.groups.length,
      expanded: true,
    })
  } catch (error) {
    if (error !== 'cancel' && error !== 'close') ElMessage.error(errorMessage(error))
  }
}

async function onRenameGroup(group: SessionGroup) {
  try {
    const { value } = await ElMessageBox.prompt('分组名称', '重命名分组', {
      confirmButtonText: '保存',
      cancelButtonText: '取消',
      inputValue: group.name,
      inputValidator: (v) => (v && v.trim().length > 0 ? true : '请输入分组名称'),
    })
    await sessions.saveGroup({ ...group, name: value.trim() })
  } catch (error) {
    if (error !== 'cancel' && error !== 'close') ElMessage.error(errorMessage(error))
  }
}

async function onDeleteGroup(group: SessionGroup) {
  try {
    await ElMessageBox.confirm(`删除分组「${group.name}」？分组内的会话会移到上一级，不会被删除。`, '删除分组', {
      confirmButtonText: '删除',
      cancelButtonText: '取消',
      type: 'warning',
    })
    await sessions.deleteGroup(group.id)
  } catch (error) {
    if (error !== 'cancel' && error !== 'close') ElMessage.error(errorMessage(error))
  }
}

async function onDuplicate(session: Session) {
  try {
    await sessions.duplicate(session.id)
    ElMessage.success('已复制会话')
  } catch (error) {
    ElMessage.error(errorMessage(error))
  }
}

async function onDelete(session: Session) {
  try {
    await ElMessageBox.confirm(`删除会话「${session.name}」？关联的已保存凭据也会一并清理。`, '删除会话', {
      confirmButtonText: '删除',
      cancelButtonText: '取消',
      type: 'warning',
    })
    await sessions.remove(session.id)
  } catch (error) {
    if (error !== 'cancel' && error !== 'close') ElMessage.error(errorMessage(error))
  }
}

async function onImport() {
  importing.value = true
  try {
    const result = await sessions.importSshConfig()
    if (result.imported === 0 && result.skipped === 0) {
      ElMessage.info('~/.ssh/config 中没有可导入的 Host')
    } else {
      ElMessage.success(`已导入 ${result.imported} 个会话${result.skipped > 0 ? `，跳过 ${result.skipped} 个重名` : ''}`)
    }
  } catch (error) {
    ElMessage.error(errorMessage(error))
  } finally {
    importing.value = false
  }
}
</script>

<template>
  <aside class="sidebar">
    <div class="sidebar-head">
      <input v-model="filter" class="filter-input" placeholder="搜索会话 / 主机" spellcheck="false" />
      <button class="icon-btn" title="新建会话 (Ctrl+T)" @click="emit('new')">
        <svg width="14" height="14" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M8 3v10M3 8h10" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" />
        </svg>
      </button>
      <button class="icon-btn" title="新建分组" @click="onNewGroup">
        <svg width="14" height="14" viewBox="0 0 16 16" aria-hidden="true">
          <path d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3l1.4 1.5h6.2c.7 0 1.2.5 1.2 1.2v6.1c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2V4.2z" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linejoin="round" />
        </svg>
      </button>
    </div>

    <div class="quick-connect">
      <input
        v-model="quickConnect"
        class="filter-input"
        placeholder="user@host:port 快速连接"
        spellcheck="false"
        @keydown.enter="submitQuickConnect"
      />
    </div>

    <div class="tree">
      <div v-if="rootSessions.length === 0 && visibleGroups.length === 0" class="tree-empty">
        <p>还没有会话</p>
        <button class="link-btn" @click="emit('new')">新建会话</button>
        <span class="sep">或</span>
        <button class="link-btn" :disabled="importing" @click="onImport">导入 ~/.ssh/config</button>
      </div>

      <template v-for="group in visibleGroups" :key="group.id">
        <div class="group-row" :title="group.name">
          <button class="chevron" :class="{ collapsed: !isExpanded(group) }" @click="toggleGroup(group)">
            <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true">
              <path d="M3 1.5L7 5 3 8.5" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
            </svg>
          </button>
          <span class="group-name ellipsis" @dblclick="onRenameGroup(group)">{{ group.name }}</span>
          <span class="count">{{ groupSessions(group.id).length }}</span>
          <span class="row-actions">
            <button class="mini-btn" title="在此分组新建会话" @click="emit('new', { groupId: group.id })">＋</button>
            <button class="mini-btn" title="重命名分组" @click="onRenameGroup(group)">✎</button>
            <button class="mini-btn" title="删除分组" @click="onDeleteGroup(group)">✕</button>
          </span>
        </div>

        <template v-if="isExpanded(group)">
          <div
            v-for="session in groupSessions(group.id)"
            :key="session.id"
            class="session-row"
            :title="`${session.username}@${session.host}:${session.port}`"
            @dblclick="emit('connect', session)"
          >
            <span class="session-icon">›_</span>
            <div class="session-text">
              <span class="session-name ellipsis">{{ session.name }}</span>
              <span class="session-host ellipsis">{{ session.username }}@{{ session.host }}:{{ session.port }}</span>
            </div>
            <span class="row-actions">
              <button class="mini-btn" title="连接" @click.stop="emit('connect', session)">▶</button>
              <button class="mini-btn" title="编辑" @click.stop="emit('edit', session)">✎</button>
              <button class="mini-btn" title="复制会话" @click.stop="onDuplicate(session)">⧉</button>
              <button class="mini-btn danger" title="删除会话" @click.stop="onDelete(session)">✕</button>
            </span>
          </div>
          <div v-if="groupSessions(group.id).length === 0" class="group-empty">（空分组）</div>
        </template>
      </template>

      <div
        v-for="session in rootSessions"
        :key="session.id"
        class="session-row"
        :title="`${session.username}@${session.host}:${session.port}`"
        @dblclick="emit('connect', session)"
      >
        <span class="session-icon">›_</span>
        <div class="session-text">
          <span class="session-name ellipsis">{{ session.name }}</span>
          <span class="session-host ellipsis">{{ session.username }}@{{ session.host }}:{{ session.port }}</span>
        </div>
        <span class="row-actions">
          <button class="mini-btn" title="连接" @click.stop="emit('connect', session)">▶</button>
          <button class="mini-btn" title="编辑" @click.stop="emit('edit', session)">✎</button>
          <button class="mini-btn" title="复制会话" @click.stop="onDuplicate(session)">⧉</button>
          <button class="mini-btn danger" title="删除会话" @click.stop="onDelete(session)">✕</button>
        </span>
      </div>
    </div>

    <div class="sidebar-foot">
      <button class="foot-btn" :disabled="importing" @click="onImport">导入 SSH Config</button>
      <button class="foot-btn" @click="emit('new')">新建会话</button>
    </div>
  </aside>
</template>

<style scoped>
.sidebar {
  width: 264px;
  flex-shrink: 0;
  display: flex;
  flex-direction: column;
  background: var(--bg-sidebar);
  border-right: 1px solid var(--border-subtle);
  min-height: 0;
}
.sidebar-head {
  display: flex;
  align-items: center;
  gap: 4px;
  padding: 8px 8px 4px;
}
.quick-connect {
  padding: 0 8px 6px;
}
.filter-input {
  flex: 1;
  min-width: 0;
  height: 28px;
  padding: 0 8px;
  border: 1px solid var(--border);
  border-radius: 5px;
  background: var(--bg-input);
  color: var(--text);
  font-size: 12px;
  outline: none;
  font-family: inherit;
}
.filter-input:focus {
  border-color: var(--focus);
}
.tree {
  flex: 1;
  min-height: 0;
  overflow-y: auto;
  padding: 2px 4px 8px;
}
.tree-empty {
  padding: 24px 12px;
  text-align: center;
  color: var(--text-muted);
  font-size: 12px;
}
.tree-empty p {
  margin: 0 0 10px;
}
.link-btn {
  border: none;
  background: none;
  color: var(--accent-text);
  cursor: pointer;
  font-size: 12px;
  padding: 2px 4px;
}
.link-btn:hover {
  text-decoration: underline;
}
.link-btn:disabled {
  opacity: 0.5;
  cursor: default;
}
.sep {
  margin: 0 4px;
  color: var(--text-muted);
}
.group-row,
.session-row {
  display: flex;
  align-items: center;
  gap: 4px;
  border-radius: 4px;
  min-height: 30px;
  padding: 0 6px;
  cursor: default;
  position: relative;
}
.group-row {
  margin-top: 4px;
  color: var(--text-dim);
  font-size: 12px;
  font-weight: 600;
}
.group-row:hover,
.session-row:hover {
  background: var(--bg-hover);
}
.chevron {
  width: 18px;
  height: 18px;
  border: none;
  background: none;
  color: var(--text-muted);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  padding: 0;
  cursor: pointer;
  transition: transform 0.12s ease;
}
.chevron.collapsed {
  transform: rotate(-90deg);
}
.group-name {
  flex: 1;
  min-width: 0;
}
.count {
  color: var(--text-muted);
  font-weight: 400;
  font-size: 11px;
}
.session-row {
  padding-left: 14px;
}
.session-icon {
  width: 20px;
  color: var(--accent-text);
  font-family: var(--font-mono);
  font-size: 10.5px;
  flex-shrink: 0;
  opacity: 0.85;
}
.session-text {
  flex: 1;
  min-width: 0;
  display: flex;
  flex-direction: column;
  line-height: 1.25;
  padding: 3px 0;
}
.session-name {
  font-size: 12.5px;
  color: var(--text);
}
.session-host {
  font-size: 10.5px;
  color: var(--text-muted);
  font-family: var(--font-mono);
}
.row-actions {
  display: none;
  align-items: center;
  gap: 1px;
  flex-shrink: 0;
}
.group-row:hover .row-actions,
.session-row:hover .row-actions {
  display: inline-flex;
}
.group-row:hover .count,
.session-row:hover .row-actions ~ .count {
  display: none;
}
.mini-btn {
  width: 20px;
  height: 20px;
  border: none;
  border-radius: 3px;
  background: transparent;
  color: var(--text-dim);
  font-size: 11px;
  cursor: pointer;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  padding: 0;
}
.mini-btn:hover {
  background: var(--bg-active);
  color: var(--text);
}
.mini-btn.danger:hover {
  color: var(--red-text);
}
.group-empty {
  padding: 2px 0 4px 38px;
  font-size: 11px;
  color: var(--text-muted);
}
.sidebar-foot {
  display: flex;
  gap: 6px;
  padding: 8px;
  border-top: 1px solid var(--border-subtle);
}
.foot-btn {
  flex: 1;
  height: 28px;
  border: 1px solid var(--border);
  border-radius: 5px;
  background: transparent;
  color: var(--text-dim);
  font-size: 12px;
  cursor: pointer;
}
.foot-btn:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.foot-btn:disabled {
  opacity: 0.5;
  cursor: default;
}
</style>
