export type ContentMode = 'text' | 'code' | 'media';
export interface ContentPayload {
  name: string;
  path: string;
  content_base64: string;
}
/**
 * An upload as the substrate holds it: the file [metadata, content], the witness trunk [participant, file] that
 * holds it (source_id), the participant (source), the relative path it is named by, and its bytes.
 */
export interface ContentReceipt {
  sha256?: string;
  file_decomposition?: string;
  file_id: string; content_id: string; metadata_id: string;
  source_id: string; source: string; path: string; bytes: number;
}
/** A participant's file read back: its parts, the witness trunk that holds it, and its content. */
export interface ContentReadback {
  file_id: string; content_id: string; metadata_id: string; source_id: string; source: string;
  receipt?: ContentReceipt; preview_truncated?: boolean;
  content_base64: string; text: string | null; bytes: number;
}
export function encodeContent(bytes: Uint8Array): string {
  // Chunks are a multiple of three: base64 padding occurs only in the last chunk.
  const encoded: string[] = [];
  for (let offset = 0; offset < bytes.length; offset += 24576)
    encoded.push(btoa(String.fromCharCode(...bytes.subarray(offset, offset + 24576))));
  return encoded.join('');
}
export function decodeContent(base64: string): Uint8Array<ArrayBuffer> {
  const binary = atob(base64);
  const bytes = new Uint8Array(binary.length);
  for (let index = 0; index < binary.length; index++) bytes[index] = binary.charCodeAt(index);
  return bytes;
}
export function contentPayload(name: string, path: string, bytes: Uint8Array): ContentPayload {
  if (!name.trim()) throw new Error('Give the artifact a name.');
  const normalized = path.replace(/\\/g, '/');
  if (!normalized || normalized.startsWith('/') || /^[a-z]:/i.test(normalized) || normalized.split('/').some((part) => part === '..' || part === ''))
    throw new Error('Use a relative artifact path with no empty or parent-directory segments.');
  if (bytes.length === 0) throw new Error('This content endpoint does not accept an empty artifact.');
  new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(bytes);
  return { name, path, content_base64: encodeContent(bytes) };
}
export function textBytes(text: string): Uint8Array<ArrayBuffer> {
  const bytes = new TextEncoder().encode(text);
  if (new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(bytes) !== text)
    throw new Error('The text contains an unpaired Unicode surrogate. Correct it before admission.');
  return bytes;
}
export function contentReceipt(value: unknown): ContentReceipt {
  if (!value || typeof value !== 'object') throw new Error('The server returned no admission receipt.');
  const row = value as Record<string, unknown>;
  for (const field of ['file_id', 'content_id', 'metadata_id', 'source_id'])
    if (typeof row[field] !== 'string' || !/^[0-9a-f]{32}$/i.test(row[field] as string))
      throw new Error(`The admission response did not contain a valid ${field}.`);
  if (typeof row.source !== 'string' || typeof row.path !== 'string' || typeof row.bytes !== 'number' || !Number.isSafeInteger(row.bytes) || row.bytes < 0)
    throw new Error('The server returned an incomplete admission receipt.');
  return value as ContentReceipt;
}

export function supportedReceipt(receipt: Partial<ContentReceipt>) {
  return (receipt.file_decomposition === 'native-metadata-content-v1' || receipt.file_decomposition === 'content-path-v1') &&
    !!receipt.sha256 && /^[a-f0-9]{64}$/.test(receipt.sha256) && !!receipt.metadata_id;
}

/** Check the independent admission digest against the complete raw response. */
export async function verifyReadback(
  receipt: Pick<ContentReceipt, 'file_id' | 'content_id' | 'source_id' | 'bytes' | 'sha256' | 'file_decomposition'> & { metadata_id?: string },
  content: ContentReadback, bytes: ArrayBuffer,
) {
  if (!supportedReceipt(receipt))
    throw new Error('Unsupported or incomplete file receipt.');
  if (content.receipt && (!supportedReceipt(content.receipt) ||
      content.receipt.file_decomposition !== receipt.file_decomposition || content.receipt.sha256 !== receipt.sha256 ||
      content.receipt.file_id !== receipt.file_id || content.receipt.source_id !== receipt.source_id ||
      content.receipt.content_id !== receipt.content_id || content.receipt.metadata_id !== receipt.metadata_id ||
      content.receipt.bytes !== receipt.bytes))
    throw new Error('Server and admission receipts disagree. Verification stopped.');
  if (receipt.file_id !== content.file_id || receipt.content_id !== content.content_id ||
      receipt.metadata_id !== content.metadata_id || receipt.source_id !== content.source_id ||
      !bytes.byteLength || receipt.bytes !== bytes.byteLength || content.bytes !== bytes.byteLength)
    throw new Error('Readback IDs or byte length differ from the admission receipt.');
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
  if (Array.from(digest, b => b.toString(16).padStart(2, '0')).join('') !== receipt.sha256)
    throw new Error('Raw bytes differ from the admission digest. Download stopped.');
}


/** Byte-for-byte local comparison. Keep at most one additional chunk in memory. */
export async function firstDifference(original: Blob, recovered: ArrayBuffer, signal: AbortSignal) {
  const bytes = new Uint8Array(recovered);
  const shared = Math.min(original.size, bytes.length);
  const chunk = 256 * 1024;
  for (let offset = 0; offset < shared; offset += chunk) {
    signal.throwIfAborted();
    const part = new Uint8Array(await original.slice(offset, Math.min(offset + chunk, shared)).arrayBuffer());
    signal.throwIfAborted();
    if (part.length !== Math.min(chunk, shared - offset)) throw new Error('Local file read was incomplete.');
    for (let i = 0; i < part.length; i++) if (part[i] !== bytes[offset + i]) return offset + i;
  }
  return original.size === bytes.length ? null : shared;
}
