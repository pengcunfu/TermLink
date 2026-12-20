<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { rpc } from '@/bridge/rpc'
import type { Session, SessionSecrets } from '@/bridge/contracts'
import { errorMessage } from '@/stores/app'
import { useSessionsStore } from '@/stores/sessions'
import type { SessionPreset } from '@/components/SessionSidebar.vue'

const props = defineProps<{
  modelValue: boolean
  session: Session | null
  preset?: SessionPreset | null
}>()

const emit = defineEmits<{
  'update:modelValue': [value: boolean]
  saved: [session: Session, connect: boolean]
}>()

const sessions = useSessionsStore()
const saving = ref(false)
const picking = ref(false)

const form = reactive({
  id: '',
  name: '',
  groupId: null as string | null,
  host: '',
  port: 22,
  username: '',
  authType: 'password' as 'password' | 'publicKey' | 'keyboardInteractive',
  password: '',
  clearPassword: false,
  keyPath: '',
  passphrase: '',
  clearPassphrase: false,
  proxyType: 'none' as 'none' | 'socks4' | 'socks5' | 'http',
  proxyHost: '',
  proxyPort: 1080,
  jumpHosts: [] as string[],
  terminalType: 'xterm-256color',
  encoding: 'utf-8',
  keepAliveEnabled: true,
  keepAliveInterval: 30,
  startupCommand: '',
  notes: '',
})

const editing = computed(() => !!props.session)
const hasSavedPassword = computed(() => !!props.session?.auth?.passwordRef)
const hasSavedPassphrase = computed(() => !!props.session?.auth?.passphraseRef)
const jumpCandidates = computed(() => sessions.sessions.filter((s) => s.id !== form.id))

const encodings = [
  { value: 'utf-8', label: 'UTF-8' },
  { value: 'gbk', label: 'GBK' },
  { value: 'gb18030', label: 'GB18030' },
  { value: 'big5', label: 'Big5' },
  { value: 'shift_jis', label: 'Shift_JIS' },
  { value: 'iso-8859-1', label: 'ISO-8859-1' },
]

const terminalTypes = ['xterm-256color', 'xterm', 'vt100', 'linux', 'screen-256color']

function resetForm() {
  const source = props.session
  const preset = props.preset
  form.id = source?.id ?? ''
  form.name = source?.name ?? ''
  form.groupId = source ? (source.groupId ?? null) : (preset?.groupId ?? null)
  form.host = source?.host ?? preset?.host ?? ''
  form.port = source?.port ?? preset?.port ?? 22
  form.username = source?.username ?? preset?.username ?? ''
  form.authType = (source?.auth?.type as typeof form.authType) ?? 'password'
  form.password = ''
  form.clearPassword = false
  form.keyPath = source?.auth?.keyPath ?? ''
  form.passphrase = ''
  form.clearPassphrase = false
  form.proxyType = (source?.proxy?.type as typeof form.proxyType) ?? 'none'
  form.proxyHost = source?.proxy?.host ?? ''
  form.proxyPort = source?.proxy?.port ?? 1080
  form.jumpHosts = [...(source?.jumpHosts ?? [])]
  form.terminalType = source?.terminal?.type ?? 'xterm-256color'
  form.encoding = source?.terminal?.encoding ?? 'utf-8'
  form.keepAliveEnabled = source?.keepAlive?.enabled ?? true
  form.keepAliveInterval = source?.keepAlive?.intervalSec ?? 30
  form.startupCommand = source?.startupCommand ?? ''
  form.notes = source?.notes ?? ''
}

watch(
  () => props.modelValue,
  (open) => {
    if (open) resetForm()
  },
  { immediate: true },
)

async function pickKeyFile() {
  picking.value = true
  try {
    const res = await rpc.invoke('app.pickFile', {
      title: '选择私钥文件',
      filter: '私钥文件|id_*;*.pem;*.key|所有文件|*.*',
    })
    if (res.path) form.keyPath = res.path
  } catch (error) {
    ElMessage.error(errorMessage(error))
  } finally {
    picking.value = false
  }
}

function close() {
  emit('update:modelValue', false)
}

async function save(connect: boolean) {
  if (!form.host.trim()) {
    ElMessage.warning('请填写主机地址')
    return
  }
  const port = Number(form.port)
  if (!Number.isInteger(port) || port <= 0 || port > 65535) {
    ElMessage.warning('端口必须在 1-65535 之间')
    return
  }
  if (form.authType === 'publicKey' && !form.keyPath.trim() && !props.session?.auth?.keyId) {
    ElMessage.warning('请选择私钥文件')
    return
  }

  const existing = props.session
  const session: Session = {
    id: form.id || `sess_${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`,
    name: form.name.trim() || form.host.trim(),
    groupId: form.groupId,
    protocol: 'ssh',
    host: form.host.trim(),
    port,
    username: form.username.trim(),
    auth: {
      type: form.authType,
      passwordRef: existing?.auth?.passwordRef ?? null,
      keyId: existing?.auth?.keyId ?? null,
      keyPath: form.authType === 'publicKey' ? form.keyPath.trim() || null : null,
      passphraseRef: existing?.auth?.passphraseRef ?? null,
    },
    proxy: {
      type: form.proxyType,
      host: form.proxyType === 'none' ? '' : form.proxyHost.trim(),
      port: form.proxyType === 'none' ? 1080 : Number(form.proxyPort) || 1080,
      usernameRef: existing?.proxy?.usernameRef ?? null,
      passwordRef: existing?.proxy?.passwordRef ?? null,
    },
    jumpHosts: [...form.jumpHosts],
    terminal: {
      type: form.terminalType,
      encoding: form.encoding,
      cols: existing?.terminal?.cols ?? 120,
      rows: existing?.terminal?.rows ?? 40,
    },
    keepAlive: {
      enabled: form.keepAliveEnabled,
      intervalSec: Math.max(5, Number(form.keepAliveInterval) || 30),
    },
    forwarding: existing?.forwarding ?? [],
    startupCommand: form.startupCommand,
    options: existing?.options ?? { compression: true, legacyAlgorithms: false, autoReconnect: false },
    notes: form.notes,
    createdAt: existing?.createdAt,
    updatedAt: existing?.updatedAt,
  }

  const secrets: SessionSecrets = {}
  if (form.authType === 'password') {
    if (form.clearPassword) secrets.password = ''
    else if (form.password) secrets.password = form.password
  }
  if (form.authType === 'publicKey') {
    if (form.clearPassphrase) secrets.passphrase = ''
    else if (form.passphrase) secrets.passphrase = form.passphrase
  }
  const hasSecrets = Object.keys(secrets).length > 0

  saving.value = true
  try {
    const saved = await sessions.save(session, hasSecrets ? secrets : undefined)
    emit('update:modelValue', false)
    emit('saved', saved, connect)
  } catch (error) {
    ElMessage.error(errorMessage(error))
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <el-dialog
    :model-value="modelValue"
    :title="editing ? `编辑会话 · ${session?.name}` : '新建会话'"
    width="640px"
    :close-on-click-modal="false"
    append-to-body
    @update:model-value="(v: boolean) => emit('update:modelValue', v)"
  >
    <el-form label-position="top" size="small" class="session-form" @submit.prevent>
      <div class="grid-2">
        <el-form-item label="名称">
          <el-input v-model="form.name" placeholder="留空则使用主机地址" />
        </el-form-item>
        <el-form-item label="分组">
          <el-select v-model="form.groupId" clearable placeholder="未分组" style="width: 100%">
            <el-option v-for="g in sessions.groups" :key="g.id" :label="g.name" :value="g.id" />
          </el-select>
        </el-form-item>
      </div>

      <div class="grid-host">
        <el-form-item label="主机地址">
          <el-input v-model="form.host" placeholder="例如 192.168.1.10 或 example.com" />
        </el-form-item>
        <el-form-item label="端口">
          <el-input-number v-model="form.port" :min="1" :max="65535" controls-position="right" style="width: 100%" />
        </el-form-item>
        <el-form-item label="用户名">
          <el-input v-model="form.username" placeholder="默认当前系统用户" />
        </el-form-item>
      </div>

      <el-divider content-position="left">认证</el-divider>
      <el-form-item label="认证方式">
        <el-radio-group v-model="form.authType">
          <el-radio-button value="password">密码</el-radio-button>
          <el-radio-button value="publicKey">公钥</el-radio-button>
          <el-radio-button value="keyboardInteractive">键盘交互</el-radio-button>
        </el-radio-group>
      </el-form-item>

      <template v-if="form.authType === 'password'">
        <el-form-item label="密码">
          <div class="inline-row">
            <el-input
              v-model="form.password"
              type="password"
              show-password
              :disabled="form.clearPassword"
              :placeholder="hasSavedPassword ? '已保存（留空保持不变）' : '输入登录密码'"
            />
            <el-checkbox v-if="hasSavedPassword" v-model="form.clearPassword">清除已保存密码</el-checkbox>
          </div>
        </el-form-item>
      </template>

      <template v-else-if="form.authType === 'publicKey'">
        <el-form-item label="私钥文件">
          <div class="inline-row">
            <el-input v-model="form.keyPath" placeholder="例如 C:\Users\you\.ssh\id_ed25519" />
            <el-button :loading="picking" @click="pickKeyFile">选择文件</el-button>
          </div>
        </el-form-item>
        <el-form-item label="私钥口令">
          <div class="inline-row">
            <el-input
              v-model="form.passphrase"
              type="password"
              show-password
              :disabled="form.clearPassphrase"
              :placeholder="hasSavedPassphrase ? '已保存（留空保持不变）' : '私钥无口令则留空'"
            />
            <el-checkbox v-if="hasSavedPassphrase" v-model="form.clearPassphrase">清除已保存口令</el-checkbox>
          </div>
        </el-form-item>
      </template>

      <template v-else>
        <div class="hint">登录时会在终端弹窗中依次提示输入验证码 / 密码。</div>
      </template>

      <el-collapse class="advanced">
        <el-collapse-item title="代理 / 跳板机" name="network">
          <div class="grid-3">
            <el-form-item label="代理类型">
              <el-select v-model="form.proxyType" style="width: 100%">
                <el-option label="不使用代理" value="none" />
                <el-option label="SOCKS5" value="socks5" />
                <el-option label="SOCKS4" value="socks4" />
                <el-option label="HTTP CONNECT" value="http" />
              </el-select>
            </el-form-item>
            <el-form-item v-if="form.proxyType !== 'none'" label="代理主机">
              <el-input v-model="form.proxyHost" placeholder="127.0.0.1" />
            </el-form-item>
            <el-form-item v-if="form.proxyType !== 'none'" label="代理端口">
              <el-input-number v-model="form.proxyPort" :min="1" :max="65535" controls-position="right" style="width: 100%" />
            </el-form-item>
          </div>
          <el-form-item label="跳板机（按顺序逐跳连接）">
            <el-select v-model="form.jumpHosts" multiple placeholder="不经过跳板机" style="width: 100%">
              <el-option
                v-for="candidate in jumpCandidates"
                :key="candidate.id"
                :label="`${candidate.name} (${candidate.username}@${candidate.host})`"
                :value="candidate.id"
              />
            </el-select>
          </el-form-item>
        </el-collapse-item>

        <el-collapse-item title="终端与连接" name="terminal">
          <div class="grid-3">
            <el-form-item label="终端类型">
              <el-select v-model="form.terminalType" style="width: 100%">
                <el-option v-for="t in terminalTypes" :key="t" :label="t" :value="t" />
              </el-select>
            </el-form-item>
            <el-form-item label="字符编码">
              <el-select v-model="form.encoding" style="width: 100%">
                <el-option v-for="e in encodings" :key="e.value" :label="e.label" :value="e.value" />
              </el-select>
            </el-form-item>
            <el-form-item label="心跳间隔（秒）">
              <el-input-number
                v-model="form.keepAliveInterval"
                :min="5"
                :max="3600"
                :disabled="!form.keepAliveEnabled"
                controls-position="right"
                style="width: 100%"
              />
            </el-form-item>
          </div>
          <el-form-item>
            <el-checkbox v-model="form.keepAliveEnabled">启用心跳保活</el-checkbox>
          </el-form-item>
          <el-form-item label="登录后执行命令">
            <el-input v-model="form.startupCommand" placeholder="可选，连接成功后自动输入" />
          </el-form-item>
          <el-form-item label="备注">
            <el-input v-model="form.notes" type="textarea" :rows="2" placeholder="可选" />
          </el-form-item>
        </el-collapse-item>
      </el-collapse>
    </el-form>

    <template #footer>
      <el-button @click="close">取消</el-button>
      <el-button :loading="saving" @click="save(false)">保存</el-button>
      <el-button type="primary" :loading="saving" @click="save(true)">保存并连接</el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.session-form :deep(.el-form-item) {
  margin-bottom: 12px;
}
.grid-2 {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 12px;
}
.grid-host {
  display: grid;
  grid-template-columns: 1fr 120px 180px;
  gap: 12px;
}
.grid-3 {
  display: grid;
  grid-template-columns: repeat(3, 1fr);
  gap: 12px;
}
.inline-row {
  display: flex;
  align-items: center;
  gap: 10px;
  width: 100%;
}
.inline-row :deep(.el-input) {
  flex: 1;
}
.inline-row :deep(.el-checkbox) {
  flex-shrink: 0;
}
.hint {
  font-size: 12px;
  color: var(--text-muted);
  margin-bottom: 10px;
}
.advanced {
  margin-top: 4px;
}
</style>
