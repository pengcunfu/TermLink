<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useTerminalsStore } from '@/stores/terminals'

const terminals = useTerminalsStore()
const prompt = computed(() => terminals.authPrompt)
const responses = ref<string[]>([])

watch(
  prompt,
  (value) => {
    responses.value = value ? value.prompts.map(() => '') : []
  },
  { immediate: true },
)

function cancel() {
  void terminals.respondAuth(null)
}

function submit() {
  void terminals.respondAuth([...responses.value])
}
</script>

<template>
  <el-dialog
    :model-value="!!prompt"
    title="身份验证"
    width="440px"
    :close-on-click-modal="false"
    :close-on-press-escape="false"
    :show-close="false"
    append-to-body
    @update:model-value="(v: boolean) => !v && cancel()"
  >
    <template v-if="prompt">
      <p v-if="prompt.instruction" class="instruction">{{ prompt.instruction }}</p>
      <div v-for="(item, index) in prompt.prompts" :key="index" class="prompt-row">
        <label class="prompt-label">{{ item.prompt || '请输入' }}</label>
        <el-input
          v-model="responses[index]"
          :type="item.echo ? 'text' : 'password'"
          :autofocus="index === 0"
          show-password
          @keydown.enter="submit"
        />
      </div>
    </template>
    <template #footer>
      <el-button @click="cancel">取消</el-button>
      <el-button type="primary" @click="submit">确定</el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.instruction {
  margin: 0 0 12px;
  font-size: 12.5px;
  color: var(--text-dim);
  line-height: 1.6;
}
.prompt-row {
  margin-bottom: 12px;
}
.prompt-label {
  display: block;
  margin-bottom: 5px;
  font-size: 12.5px;
  color: var(--text-dim);
  word-break: break-word;
}
</style>
