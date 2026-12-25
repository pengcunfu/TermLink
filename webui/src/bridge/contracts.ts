export interface AppInfo {
  name: string
  version: string
  dataDir: string
  devMode: boolean
  platform: string
}

export interface TerminalSettings {
  fontSize: number
  fontFamily: string
  scrollback: number
  cursorBlink: boolean
  lineHeight: number
}

export interface BehaviorSettings {
  copyOnSelect: boolean
  rightClickMode: 'menu' | 'paste'
  multiLinePasteConfirm: boolean
  autoReconnect: boolean
  logSessions: boolean
}

export interface SecuritySettings {
  autoLockMinutes: number
  clearClipboard: boolean
  clipboardClearSeconds: number
}

export interface AgentSettings {
  claudePath: string
  extraArgs: string
}

export interface AppSettings {
  theme: 'dark' | 'light'
  language: string
  terminal: TerminalSettings
  behavior: BehaviorSettings
  security: SecuritySettings
  agent: AgentSettings
}

export interface AuthConfig {
  type: 'password' | 'publicKey' | 'keyboardInteractive'
  passwordRef?: string | null
  keyId?: string | null
  keyPath?: string | null
  passphraseRef?: string | null
}

export interface ProxyConfig {
  type: 'none' | 'socks4' | 'socks5' | 'http'
  host: string
  port: number
  usernameRef?: string | null
  passwordRef?: string | null
}

export interface TerminalOptions {
  type: string
  encoding: string
  cols: number
  rows: number
}

export interface KeepAliveOptions {
  enabled: boolean
  intervalSec: number
}

export interface ForwardRule {
  id: string
  type: 'local' | 'remote' | 'dynamic'
  bindHost: string
  bindPort: number
  targetHost: string
  targetPort: number
  autoStart: boolean
}

export interface SessionOptions {
  compression: boolean
  legacyAlgorithms: boolean
  autoReconnect: boolean
}

export interface Session {
  id: string
  name: string
  groupId?: string | null
  protocol: string
  host: string
  port: number
  username: string
  auth: AuthConfig
  proxy: ProxyConfig
  jumpHosts: string[]
  terminal: TerminalOptions
  keepAlive: KeepAliveOptions
  forwarding: ForwardRule[]
  startupCommand: string
  options: SessionOptions
  notes: string
  createdAt?: number
  updatedAt?: number
}

export interface SessionGroup {
  id: string
  name: string
  parentId?: string | null
  order: number
  expanded: boolean
}

export interface SessionSecrets {
  password?: string
  passphrase?: string
  proxyPassword?: string
  privateKeyContent?: string
}

export interface ImportSshConfigResult {
  imported: number
  skipped: number
  sessions: Session[]
}

export interface KnownHost {
  host: string
  port: number
  keyType: string
  fingerprint: string
  publicKey?: string
  firstSeenAt: string
  lastSeenAt: string
}

export interface VaultStatus {
  initialized: boolean
  locked: boolean
  hasMasterPassword: boolean
  mode: string
  entryCount: number
}

export interface HostKeyPrompt {
  promptId: string
  connectionId: string
  host: string
  port: number
  keyType: string
  fingerprint: string
  verdict: 'unknown' | 'changed'
  existingFingerprint?: string
}

export interface AuthPromptItem {
  prompt: string
  echo: boolean
}

export interface AuthPrompt {
  promptId: string
  connectionId: string
  instruction?: string
  prompts: AuthPromptItem[]
}

export interface AgentCommandRecord {
  id: string
  sessionId: string
  action: 'exec' | 'upload' | 'download'
  time: number
  durationMs: number
  command?: string | null
  localPath?: string | null
  remotePath?: string | null
  exitCode?: number | null
  ok: boolean
  stdout?: string | null
  stderr?: string | null
  error?: string | null
}

export interface AgentWorkspaceEntry {
  name: string
  path: string
  isDirectory: boolean
  size: number
  modified: number
}

export interface AgentWorkspaceListing {
  workspaceDir: string
  path: string
  exists: boolean
  entries: AgentWorkspaceEntry[]
}

export interface AgentWorkspaceImage {
  path: string
  mime: string
  size: number
  base64: string
}

export interface AgentWorkspaceFile {
  path: string
  fullPath: string
  size: number
  modified: number
  binary: boolean
  truncated: boolean
  content: string
}

export interface ServerMetrics {
  hostName: string
  os: string
  kernel: string
  cpuCores: number
  uptimeSeconds: number
  load1: number
  load5: number
  load15: number
  cpuUsagePercent: number
  memTotalBytes: number
  memAvailableBytes: number
  memUsedBytes: number
  swapTotalBytes: number
  swapUsedBytes: number
  disks: ServerDiskUsage[]
  netRxBytes: number
  netTxBytes: number
  netRxBps: number
  netTxBps: number
  processCount: number
  processes: ServerProcessInfo[]
  collectedAt: number
}

export interface ServerDiskUsage {
  fileSystem: string
  mountPoint: string
  totalBytes: number
  usedBytes: number
  usagePercent: number
}

export interface ServerProcessInfo {
  pid: number
  user: string
  cpuPercent: number
  memPercent: number
  rssBytes: number
  command: string
  args: string
}

export interface SftpEntry {
  name: string
  path: string
  isDirectory: boolean
  isSymlink: boolean
  size: number
  modified: number
  permissions: string
}

export interface SftpListResult {
  path: string
  entries: SftpEntry[]
}

export interface SftpRemoveFailure {
  path: string
  error: string
}

export interface SftpRemoveResult {
  removed: number
  failed: SftpRemoveFailure[]
}

export interface SftpTransfer {
  transferId: string
  connectionId: string
  direction: 'upload' | 'download'
  fileName: string
  localPath: string
  remotePath: string
  state: 'queued' | 'transferring' | 'done' | 'failed' | 'canceled'
  transferredBytes: number
  totalBytes: number
  error?: string
  createdAt: number
}

export interface MethodMap {
  'app.ready': { params: undefined; result: { ok: boolean } }
  'app.info': { params: undefined; result: AppInfo }
  'log.error': { params: { message: string; stack?: string; source?: string }; result: { ok: boolean } }
  'window.minimize': { params: undefined; result: { ok: boolean } }
  'window.maximize': { params: undefined; result: { maximized: boolean } }
  'window.close': { params: { force?: boolean }; result: { ok: boolean } }
  'window.drag': { params: undefined; result: { ok: boolean } }
  'window.resize': { params: { edge: string }; result: { ok: boolean } }
  'settings.get': { params: undefined; result: { settings: AppSettings } }
  'settings.set': { params: { settings: AppSettings }; result: { settings: AppSettings } }
  'settings.reset': { params: undefined; result: { settings: AppSettings } }
  'session.tree': { params: undefined; result: { groups: SessionGroup[]; sessions: Session[] } }
  'session.save': { params: { session: Session; secrets?: SessionSecrets }; result: { session: Session } }
  'session.delete': { params: { id: string }; result: { ok: boolean } }
  'session.duplicate': { params: { id: string }; result: { session: Session } }
  'session.move': { params: { id: string; groupId?: string | null; index?: number }; result: { ok: boolean } }
  'group.save': { params: { group: SessionGroup }; result: { group: SessionGroup } }
  'group.delete': { params: { id: string }; result: { ok: boolean } }
  'session.importSshConfig': { params: { content?: string; path?: string }; result: ImportSshConfigResult }
  'agent.open': {
    params: { sessionId: string; cols?: number; rows?: number }
    result: { connectionId: string; workspaceDir: string; title: string }
  }
  'agent.history': { params: { sessionId: string; limit?: number }; result: { records: AgentCommandRecord[] } }
  'agent.clearHistory': { params: { sessionId: string }; result: { ok: boolean } }
  'agent.workspaceList': { params: { sessionId: string; path?: string }; result: AgentWorkspaceListing }
  'agent.workspaceRead': { params: { sessionId: string; path: string }; result: AgentWorkspaceFile }
  'agent.workspaceImage': { params: { sessionId: string; path: string }; result: AgentWorkspaceImage }
  'agent.revealWorkspace': { params: { sessionId: string }; result: { ok: boolean } }
  'agent.openWorkspaceFile': { params: { sessionId: string; path: string }; result: { ok: boolean } }
  'monitor.collect': { params: { sessionId: string }; result: ServerMetrics }
  'ssh.connect': { params: { sessionId: string; cols?: number; rows?: number }; result: { connectionId: string } }
  'ssh.write': {
    params: { connectionId: string; text?: string; data?: string; encoding?: string }
    result: { ok: boolean }
  }
  'ssh.resize': { params: { connectionId: string; cols: number; rows: number }; result: { ok: boolean } }
  'ssh.ack': { params: { connectionId: string; bytes: number }; result: { ok: boolean } }
  'ssh.disconnect': { params: { connectionId: string }; result: { ok: boolean } }
  'ssh.hostKeyDecision': { params: { promptId: string; accept: boolean }; result: { ok: boolean } }
  'ssh.authRespond': { params: { promptId: string; responses: string[] | null }; result: { ok: boolean } }
  'vault.status': { params: undefined; result: VaultStatus }
  'vault.unlock': { params: { password?: string }; result: VaultStatus }
  'vault.lock': { params: undefined; result: VaultStatus }
  'vault.setMasterPassword': { params: { password: string }; result: VaultStatus }
  'vault.removeMasterPassword': { params: undefined; result: VaultStatus }
  'knownHosts.list': { params: undefined; result: { hosts: KnownHost[] } }
  'knownHosts.remove': { params: { host: string; port: number; keyType?: string }; result: { ok: boolean } }
  'knownHosts.import': { params: { content: string }; result: { count: number } }
  'app.pickFile': { params: { title?: string; filter?: string }; result: { path?: string | null } }
  'app.pickFiles': { params: { title?: string; filter?: string }; result: { paths: string[] } }
  'app.pickSaveFile': {
    params: { title?: string; defaultName?: string; filter?: string }
    result: { path?: string | null }
  }
  'app.openExternal': { params: { url: string }; result: { ok: boolean } }
  'sftp.open': { params: { connectionId: string }; result: { homePath: string } }
  'sftp.close': { params: { connectionId: string }; result: { ok: boolean } }
  'sftp.list': { params: { connectionId: string; path: string }; result: SftpListResult }
  'sftp.mkdir': { params: { connectionId: string; path: string }; result: { ok: boolean } }
  'sftp.rename': { params: { connectionId: string; path: string; newPath: string }; result: { ok: boolean } }
  'sftp.remove': {
    params: { connectionId: string; paths: string[]; recursive?: boolean }
    result: SftpRemoveResult
  }
  'sftp.upload': {
    params: { connectionId: string; localPath: string; remotePath: string; overwrite?: boolean }
    result: { transferId: string }
  }
  'sftp.download': {
    params: { connectionId: string; remotePath: string; localPath: string }
    result: { transferId: string }
  }
  'sftp.cancelTransfer': { params: { transferId: string }; result: { ok: boolean } }
  'sftp.transfers': { params: { connectionId?: string }; result: { transfers: SftpTransfer[] } }
}

export type Method = keyof MethodMap
export type Params<M extends Method> = MethodMap[M]['params']
export type Result<M extends Method> = MethodMap[M]['result']

export interface EventMap {
  'ssh.data': { connectionId: string; data: string }
  'ssh.state': {
    connectionId: string
    sessionId: string
    state: 'connecting' | 'connected' | 'disconnected' | 'failed'
    message?: string
  }
  'ssh.hostKeyPrompt': HostKeyPrompt
  'ssh.authPrompt': AuthPrompt
  'window.stateChanged': { state: 'normal' | 'maximized' | 'minimized'; maximized: boolean }
  'window.closeRequested': { activeCount: number }
  'sftp.progress': SftpTransfer
  'sftp.transferDone': SftpTransfer
  'agent.command': AgentCommandRecord
}
