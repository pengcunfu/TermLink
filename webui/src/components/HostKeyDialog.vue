<script setup lang="ts">
import { computed } from 'vue'
import { useTerminalsStore } from '@/stores/terminals'

const terminals = useTerminalsStore()
const prompt = computed(() => terminals.hostKeyPrompt)

function cancel() {
  void terminals.respondHostKey(false)
}

function accept() {
  void terminals.respondHostKey(true)
}
</script>

<template>
  <el-dialog
    :model-value="!!prompt"
    :title="prompt?.verdict === 'changed' ? '主机指纹已变化' : '确认主机指纹'"
    width="520px"
    :close-on-click-modal="false"
    :close-on-press-escape="false"
    :show-close="false"
    append-to-body
    @update:model-value="(v: boolean) => !v && cancel()"
  >
    <template v-if="prompt">
      <div v-if="prompt.verdict === 'changed'" class="warn-box">
        该主机的指纹与之前记录的不一致，可能存在中间人攻击或主机被重装。请确认指纹来源可靠后再继续。
      </div>
      <div v-else class="info-box">
        首次连接到该主机，请核对指纹是否与服务器管理员提供的一致。
      </div>

      <dl class="kv">
        <dt>主机</dt>
        <dd class="mono">{{ prompt.host }}:{{ prompt.port }}</dd>
        <dt>密钥类型</dt>
        <dd class="mono">{{ prompt.keyType }}</dd>
        <dt>当前指纹</dt>
        <dd class="mono fingerprint">{{ prompt.fingerprint }}</dd>
        <template v-if="prompt.verdict === 'changed' && prompt.existingFingerprint">
          <dt>已记录指纹</dt>
          <dd class="mono fingerprint old">{{ prompt.existingFingerprint }}</dd>
        </template>
      </dl>
    </template>

    <template #footer>
      <el-button @click="cancel">取消连接</el-button>
      <el-button :type="prompt?.verdict === 'changed' ? 'danger' : 'primary'" @click="accept">
        {{ prompt?.verdict === 'changed' ? '更新指纹并继续' : '信任并继续' }}
      </el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.warn-box {
  padding: 10px 12px;
  border-radius: 6px;
  background: var(--danger-soft);
  color: var(--red-text);
  font-size: 12.5px;
  line-height: 1.6;
  margin-bottom: 14px;
}
.info-box {
  padding: 10px 12px;
  border-radius: 6px;
  background: var(--accent-soft);
  color: var(--accent-text);
  font-size: 12.5px;
  line-height: 1.6;
  margin-bottom: 14px;
}
.kv {
  display: grid;
  grid-template-columns: 88px 1fr;
  gap: 8px 12px;
  margin: 0;
  font-size: 12.5px;
}
.kv dt {
  color: var(--text-muted);
}
.kv dd {
  margin: 0;
  color: var(--text);
  word-break: break-all;
}
.mono {
  font-family: var(--font-mono);
}
.fingerprint {
  font-size: 12px;
  user-select: text;
}
.fingerprint.old {
  color: var(--text-muted);
  text-decoration: line-through;
}
</style>
