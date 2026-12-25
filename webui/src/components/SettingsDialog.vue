<script setup lang="ts">
import { reactive, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { rpc } from '@/bridge/rpc'
import type { AppSettings, KnownHost } from '@/bridge/contracts'
import { errorMessage, useAppStore } from '@/stores/app'

const props = defineProps<{ modelValue: boolean }>()
const emit = defineEmits<{ 'update:modelValue': [value: boolean] }>()

const app = useAppStore()
const activeTab = ref('appearance')
const draft = reactive<AppSettings>(JSON.parse(JSON.stringify(app.settings)) as AppSettings)
const saving = ref(false)

const vaultPassword = ref('')
const newMasterPassword = ref('')
const confirmMasterPassword = ref('')
const knownHosts = ref<KnownHost[]>([])
const hostsLoading = ref(false)

watch(
  () => props.modelValue,
  (open) => {
    if (!open) return
    Object.assign(draft, JSON.parse(JSON.stringify(app.settings)) as AppSettings)
    vaultPassword.value = ''
    newMasterPassword.value = ''
    confirmMasterPassword.value = ''
    void app.refreshVault().catch(() => {})
    void loadKnownHosts()
  },
)

async function loadKnownHosts() {
  hostsLoading.value = true
  try {
    const res = await rpc.invoke('knownHosts.list')
    knownHosts.value = res.hosts
  } catch (error) {
    ElMessage.error(errorMessage(error))
  } finally {
    hostsLoading.value = false
  }
}

async function save() {
  saving.value = true
  try {
    await app.saveSettings(JSON.parse(JSON.stringify(draft)) as AppSettings)
    ElMessage.success('设置已保存')
    emit('update:modelValue', false)
  } catch (error) {
    ElMessage.error(errorMessage(error))
  } finally {
    saving.value = false
  }
}

async function reset() {
  try {
    await ElMessageBox.confirm('恢复所有设置为默认值？', '恢复默认设置', {
      confirmButtonText: '恢复默认',
      cancelButtonText: '取消',
      type: 'warning',
    })
    await app.resetSettings()
    Object.assign(draft, JSON.parse(JSON.stringify(app.settings)) as AppSettings)
    ElMessage.success('已恢复默认设置')
  } catch (error) {
    if (error !== 'cancel' && error !== 'close') ElMessage.error(errorMessage(error))
  }
}

async function unlockVault() {
  const ok = await app.unlockVault(vaultPassword.value)
  if (ok) {
    vaultPassword.value = ''
    ElMessage.success('保险箱已解锁')
  }
}

async function setMasterPassword() {
  if (newMasterPassword.value.length < 6) {
    ElMessage.warning('主密码至少 6 位')
    return
  }
  if (newMasterPassword.value !== confirmMasterPassword.value) {
    ElMessage.warning('两次输入的主密码不一致')
    return
  }
  const ok = await app.setMasterPassword(newMasterPassword.value)
  if (ok) {
    newMasterPassword.value = ''
    confirmMasterPassword.value = ''
  }
}

async function removeMasterPassword() {
  try {
    await ElMessageBox.confirm('移除主密码后，凭据将改由 Windows 系统凭据（当前用户）保护，启动时自动解锁。', '移除主密码', {
      confirmButtonText: '移除',
      cancelButtonText: '取消',
      type: 'warning',
    })
    await app.removeMasterPassword()
  } catch (error) {
    if (error !== 'cancel' && error !== 'close') ElMessage.error(errorMessage(error))
  }
}

async function lockVault() {
  try {
    await app.lockVault()
    ElMessage.success('保险箱已锁定')
  } catch (error) {
    ElMessage.error(errorMessage(error))
  }
}

async function removeKnownHost(host: KnownHost) {
  try {
    await ElMessageBox.confirm(`删除 ${host.host}:${host.port} 的指纹记录？下次连接会重新要求确认。`, '删除主机指纹', {
      confirmButtonText: '删除',
      cancelButtonText: '取消',
      type: 'warning',
    })
    await rpc.invoke('knownHosts.remove', { host: host.host, port: host.port, keyType: host.keyType })
    await loadKnownHosts()
  } catch (error) {
    if (error !== 'cancel' && error !== 'close') ElMessage.error(errorMessage(error))
  }
}
</script>

<template>
  <el-dialog
    :model-value="modelValue"
    title="设置"
    width="760px"
    top="6vh"
    append-to-body
    @update:model-value="(v: boolean) => emit('update:modelValue', v)"
  >
    <el-tabs v-model="activeTab" class="settings-tabs">
      <el-tab-pane label="外观" name="appearance">
        <el-form label-position="top" size="small">
          <el-form-item label="界面主题">
            <el-radio-group v-model="draft.theme">
              <el-radio-button value="dark">深色</el-radio-button>
              <el-radio-button value="light">浅色</el-radio-button>
            </el-radio-group>
          </el-form-item>
        </el-form>
      </el-tab-pane>

      <el-tab-pane label="终端" name="terminal">
        <el-form label-position="top" size="small">
          <div class="grid-2">
            <el-form-item label="字体大小">
              <el-input-number v-model="draft.terminal.fontSize" :min="8" :max="40" :step="1" controls-position="right" style="width: 100%" />
            </el-form-item>
            <el-form-item label="行高">
              <el-input-number v-model="draft.terminal.lineHeight" :min="1" :max="2" :step="0.05" controls-position="right" style="width: 100%" />
            </el-form-item>
          </div>
          <el-form-item label="字体族">
            <el-input v-model="draft.terminal.fontFamily" />
          </el-form-item>
          <div class="grid-2">
            <el-form-item label="回滚缓冲行数">
              <el-input-number v-model="draft.terminal.scrollback" :min="1000" :max="500000" :step="1000" controls-position="right" style="width: 100%" />
            </el-form-item>
            <el-form-item label="光标">
              <el-checkbox v-model="draft.terminal.cursorBlink">光标闪烁</el-checkbox>
            </el-form-item>
          </div>
        </el-form>
      </el-tab-pane>

      <el-tab-pane label="行为" name="behavior">
        <el-form label-position="left" size="small" label-width="220px">
          <el-form-item label="选中文本后自动复制">
            <el-switch v-model="draft.behavior.copyOnSelect" />
          </el-form-item>
          <el-form-item label="鼠标右键">
            <el-radio-group v-model="draft.behavior.rightClickMode">
              <el-radio-button value="menu">弹出菜单</el-radio-button>
              <el-radio-button value="paste">直接粘贴（Shift+右键弹菜单）</el-radio-button>
            </el-radio-group>
          </el-form-item>
          <el-form-item label="多行粘贴前确认">
            <el-switch v-model="draft.behavior.multiLinePasteConfirm" />
          </el-form-item>
          <el-form-item label="断开后自动重连（按会话设置）">
            <el-switch v-model="draft.behavior.autoReconnect" />
          </el-form-item>
        </el-form>
      </el-tab-pane>

      <el-tab-pane label="AI Agent" name="agent">
        <el-form label-position="top" size="small">
          <el-form-item label="Claude Code CLI 路径（留空时自动从 PATH 查找 claude）">
            <el-input
              v-model="draft.agent.claudePath"
              placeholder="例如 D:\App\AI\claude.exe；留空时自动查找"
            />
          </el-form-item>
          <el-form-item label="启动参数（可选）">
            <el-input v-model="draft.agent.extraArgs" placeholder="例如 --model sonnet" />
          </el-form-item>
          <p class="desc">
            在左侧会话上点击 ✦ 按钮即可启动 AI 运维：TermLink 会为每台服务器在数据目录的
            <span class="mono">agents\&lt;会话ID&gt;</span> 下维护独立工作目录，并在终端标签中启动 Claude Code CLI。
            Claude 通过工作目录内的 <span class="mono">termlink-remote.cmd</span> 复用 TermLink 的 SSH 连接与凭据执行远端命令，
            无需单独配置 SSH 密码或私钥。
          </p>
        </el-form>
      </el-tab-pane>

      <el-tab-pane label="安全" name="security">
        <section class="section">
          <h4>凭据保险箱</h4>
          <p class="desc">
            当前模式：{{ app.vault.hasMasterPassword ? '主密码保护' : 'Windows 系统凭据（DPAPI）保护' }} · 状态：
            <span :class="app.vault.locked ? 'bad' : 'good'">{{ app.vault.locked ? '已锁定' : '已解锁' }}</span>
            <template v-if="!app.vault.locked"> · 已存 {{ app.vault.entryCount }} 条凭据</template>
          </p>

          <template v-if="app.vault.locked">
            <div class="inline">
              <el-input v-model="vaultPassword" type="password" show-password placeholder="输入主密码解锁" @keydown.enter="unlockVault" />
              <el-button type="primary" @click="unlockVault">解锁</el-button>
            </div>
          </template>
          <template v-else>
            <div v-if="app.vault.hasMasterPassword" class="inline">
              <el-button @click="lockVault">立即锁定</el-button>
              <el-button type="danger" plain @click="removeMasterPassword">移除主密码</el-button>
            </div>
            <div v-else class="master-form">
              <p class="desc">可选：设置主密码后，启动时需输入主密码解锁凭据保险箱。</p>
              <div class="grid-2">
                <el-input v-model="newMasterPassword" type="password" show-password placeholder="主密码（至少 6 位）" />
                <el-input v-model="confirmMasterPassword" type="password" show-password placeholder="再次输入主密码" />
              </div>
              <el-button type="primary" @click="setMasterPassword">设置主密码</el-button>
            </div>
          </template>
        </section>

        <section class="section">
          <h4>已知主机指纹（known_hosts）</h4>
          <p class="desc">首次连接确认过的服务器指纹。删除后下次连接会重新要求确认。</p>
          <el-table :data="knownHosts" size="small" max-height="200" v-loading="hostsLoading" empty-text="暂无记录">
            <el-table-column prop="host" label="主机" min-width="150" />
            <el-table-column prop="port" label="端口" width="64" />
            <el-table-column prop="keyType" label="类型" width="120" />
            <el-table-column label="指纹" min-width="220">
              <template #default="{ row }">
                <span class="mono">{{ row.fingerprint }}</span>
              </template>
            </el-table-column>
            <el-table-column label="操作" width="70">
              <template #default="{ row }">
                <el-button link type="danger" size="small" @click="removeKnownHost(row)">删除</el-button>
              </template>
            </el-table-column>
          </el-table>
        </section>
      </el-tab-pane>
    </el-tabs>

    <template #footer>
      <el-button class="reset-btn" @click="reset">恢复默认</el-button>
      <el-button @click="emit('update:modelValue', false)">取消</el-button>
      <el-button type="primary" :loading="saving" @click="save">保存</el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.settings-tabs {
  min-height: 380px;
}
.grid-2 {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 12px;
}
.section {
  margin-bottom: 18px;
}
.section h4 {
  margin: 0 0 6px;
  font-size: 13px;
  color: var(--text);
}
.desc {
  margin: 0 0 10px;
  font-size: 12px;
  color: var(--text-muted);
  line-height: 1.6;
}
.good {
  color: var(--green);
}
.bad {
  color: var(--red-text);
}
.inline {
  display: flex;
  gap: 8px;
  align-items: center;
}
.inline :deep(.el-input) {
  max-width: 260px;
}
.master-form .grid-2 {
  margin-bottom: 10px;
}
.mono {
  font-family: var(--font-mono);
  font-size: 11px;
}
.reset-btn {
  float: left;
}
</style>
