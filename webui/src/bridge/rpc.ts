import type { EventMap, Method, Params, Result } from './contracts'
import { createTransport, type Transport } from './transport'

interface RpcResponse {
  id?: number
  result?: unknown
  error?: { code?: string; message?: string }
  event?: string
  payload?: unknown
}

export class RpcError extends Error {
  readonly code: string

  constructor(code: string, message: string) {
    super(message)
    this.name = 'RpcError'
    this.code = code
  }
}

class RpcClient {
  private nextId = 1
  private readonly pending = new Map<
    number,
    { resolve: (value: unknown) => void; reject: (reason: unknown) => void; timer: number }
  >()
  private readonly handlers = new Map<string, Set<(payload: unknown) => void>>()

  constructor(private readonly transport: Transport) {
    this.transport.onMessage((data) => this.handle(data))
  }

  /** timeoutMs <= 0 表示不设超时（用于等待用户交互的阻塞调用）。 */
  invoke<M extends Method>(
    method: M,
    params?: Params<M>,
    options?: { timeoutMs?: number },
  ): Promise<Result<M>> {
    return this.invokeAny(method, params, options?.timeoutMs) as Promise<Result<M>>
  }

  invokeAny(method: string, params?: unknown, timeoutMs = 30000): Promise<unknown> {
    const id = this.nextId++
    const message = { id, method, params }

    return new Promise<unknown>((resolve, reject) => {
      const timer =
        timeoutMs > 0
          ? window.setTimeout(() => {
              this.pending.delete(id)
              reject(new RpcError('E_TIMEOUT', `调用 ${method} 超时`))
            }, timeoutMs)
          : 0

      this.pending.set(id, { resolve, reject, timer })

      try {
        this.transport.send(message)
      } catch (error) {
        window.clearTimeout(timer)
        this.pending.delete(id)
        reject(error)
      }
    })
  }

  on<E extends keyof EventMap>(event: E, handler: (payload: EventMap[E]) => void): () => void {
    let set = this.handlers.get(event)
    if (!set) {
      set = new Set()
      this.handlers.set(event, set)
    }
    set.add(handler as (payload: unknown) => void)
    return () => set?.delete(handler as (payload: unknown) => void)
  }

  private handle(raw: unknown) {
    let data: unknown = raw
    if (typeof raw === 'string') {
      try {
        data = JSON.parse(raw)
      } catch {
        return
      }
    }
    if (!data || typeof data !== 'object') return

    const message = data as RpcResponse
    if (typeof message.event === 'string') {
      this.emit(message.event, message.payload)
      return
    }
    if (typeof message.id !== 'number') return
    const pending = this.pending.get(message.id)
    if (!pending) return
    this.pending.delete(message.id)
    window.clearTimeout(pending.timer)

    if (message.error) {
      pending.reject(
        new RpcError(message.error.code ?? 'E_BRIDGE', message.error.message ?? '桥接调用失败'),
      )
      return
    }
    pending.resolve(message.result)
  }

  private emit(event: string, payload: unknown) {
    const set = this.handlers.get(event)
    if (!set) return
    for (const handler of set) {
      try {
        handler(payload)
      } catch (error) {
        console.error(`[webui] 事件处理器失败: ${event}`, error)
      }
    }
  }
}

export const rpc = new RpcClient(createTransport())
