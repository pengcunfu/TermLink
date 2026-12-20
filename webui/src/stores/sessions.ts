import { defineStore } from 'pinia'
import { rpc } from '@/bridge/rpc'
import type { ImportSshConfigResult, Session, SessionGroup, SessionSecrets } from '@/bridge/contracts'

export const useSessionsStore = defineStore('sessions', {
  state: () => ({
    groups: [] as SessionGroup[],
    sessions: [] as Session[],
    loaded: false,
  }),

  getters: {
    sessionsInGroup: (state) => (groupId: string | null) =>
      state.sessions.filter((s) => (s.groupId ?? null) === groupId),
    groupById: (state) => (id: string | null | undefined) =>
      id ? state.groups.find((g) => g.id === id) : undefined,
  },

  actions: {
    async load() {
      const res = await rpc.invoke('session.tree')
      this.groups = res.groups
      this.sessions = res.sessions
      this.loaded = true
    },

    async save(session: Session, secrets?: SessionSecrets): Promise<Session> {
      const res = await rpc.invoke('session.save', { session, secrets })
      const index = this.sessions.findIndex((s) => s.id === res.session.id)
      if (index >= 0) this.sessions[index] = res.session
      else this.sessions.push(res.session)
      return res.session
    },

    async remove(id: string) {
      await rpc.invoke('session.delete', { id })
      this.sessions = this.sessions.filter((s) => s.id !== id)
    },

    async duplicate(id: string) {
      const res = await rpc.invoke('session.duplicate', { id })
      this.sessions.push(res.session)
      return res.session
    },

    async move(id: string, groupId: string | null, index = -1) {
      await rpc.invoke('session.move', { id, groupId, index })
      const session = this.sessions.find((s) => s.id === id)
      if (session) session.groupId = groupId
    },

    async saveGroup(group: SessionGroup): Promise<SessionGroup> {
      const res = await rpc.invoke('group.save', { group })
      const index = this.groups.findIndex((g) => g.id === res.group.id)
      if (index >= 0) this.groups[index] = res.group
      else this.groups.push(res.group)
      return res.group
    },

    async deleteGroup(id: string) {
      await rpc.invoke('group.delete', { id })
      await this.load()
    },

    async importSshConfig(): Promise<ImportSshConfigResult> {
      const res = await rpc.invoke('session.importSshConfig', {})
      await this.load()
      return res
    },
  },
})
