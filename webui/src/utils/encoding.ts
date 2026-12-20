/** 会话编码名归一化：宿主与前端共用同一套命名。 */
export function normalizeEncoding(encoding?: string | null): string {
  const value = (encoding ?? '').trim().toLowerCase()
  return value.length > 0 ? value : 'utf-8'
}

export function isUtf8(encoding?: string | null): boolean {
  const value = normalizeEncoding(encoding)
  return value === 'utf-8' || value === 'utf8'
}

/** 创建非 UTF-8 会话的流式输出解码器（UTF-8 返回 null，直接交给 xterm 字节解码）。 */
export function createOutputDecoder(encoding?: string | null): TextDecoder | null {
  if (isUtf8(encoding)) return null
  const label = normalizeEncoding(encoding)
  try {
    return new TextDecoder(label)
  } catch {
    return null
  }
}

/** 把远端输出字节按会话编码解码成字符串（仅非 UTF-8 使用）。 */
export function decodeOutput(bytes: Uint8Array, encoding?: string | null, decoder?: TextDecoder | null): string {
  const active = decoder ?? createOutputDecoder(encoding)
  if (!active) return new TextDecoder('utf-8').decode(bytes)
  return active.decode(bytes, { stream: true })
}
