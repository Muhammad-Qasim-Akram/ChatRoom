import api from './api';
import { createSHA256 } from 'hash-wasm';
import type {
  CompleteFileResponse,
  DownloadResponse,
  InitFileRequest,
  InitFileResponse,
  InterruptedUploadSession,
  PartDto,
  PartsResponse,
  ResumeFileResponse,
} from '../types';

// ---- file upload / download API ----
// The browser uploads each part DIRECTLY to storage (presigned url); the API only
// mints urls and finishes the multipart upload. Files never pass through the API.

export const initFile = (data: InitFileRequest) =>
  api.post<InitFileResponse>('/files/init', data).then((r) => r.data);
export const getFileParts = (id: number) =>
  api.get<PartsResponse>(`/files/${id}/parts`).then((r) => r.data);
export const resumeFile = (id: number) =>
  api.post<ResumeFileResponse>(`/files/${id}/resume`, {}).then((r) => r.data);
export const completeFile = (id: number, parts: PartDto[]) =>
  api.post<CompleteFileResponse>(`/files/${id}/complete`, { parts }).then((r) => r.data);
export const abortFile = (id: number) =>
  api.post(`/files/${id}/abort`, {}).then((r) => r.data);
export const getDownloadUrl = (id: number) =>
  api.get<DownloadResponse>(`/files/${id}/download`).then((r) => r.data);
export const getThumbnailUrl = (id: number) =>
  api.get<{ url: string }>(`/files/${id}/thumbnail`).then((r) => r.data);
export const getAvatarUrl = (id: number) =>
  api.get<DownloadResponse>(`/files/avatars/${id}`).then((r) => r.data);

// Files under this size skip hashing (and are never dedup targets). Keep in sync
// with Storage:Limits:MinHashSkipBytes on the server (default 512 KB).
const MIN_HASH = 512 * 1024;

// Phase 3: client-side "Standard" compression. Resize longest side to <=1600px,
// re-encode WebP q0.8 (JPEG fallback), which also strips EXIF/GPS. Skips animated
// GIF and non-images; keeps the original when re-encoding would not shrink the file.
interface CompressResult {
  file: File;
  changed: boolean;
  origSize?: number;
  finalSize?: number;
}

export async function compressImage(file: File): Promise<CompressResult> {
  if (!file.type || !file.type.startsWith('image/')) return { file, changed: false };
  if (file.type === 'image/gif') return { file, changed: false };

  const bitmap = await createImageBitmap(file);
  const maxSide = 1600;
  const scale = Math.min(1, maxSide / Math.max(bitmap.width, bitmap.height));
  const w = Math.max(1, Math.round(bitmap.width * scale));
  const h = Math.max(1, Math.round(bitmap.height * scale));

  const canvas = document.createElement('canvas');
  canvas.width = w;
  canvas.height = h;
  const ctx = canvas.getContext('2d');
  if (!ctx) return { file, changed: false };
  ctx.drawImage(bitmap, 0, 0, w, h);
  bitmap.close && bitmap.close();

  let blob = await new Promise<Blob | null>((res) => canvas.toBlob(res, 'image/webp', 0.8));
  if (!blob || blob.type !== 'image/webp') {
    blob = await new Promise<Blob | null>((res) => canvas.toBlob(res, 'image/jpeg', 0.8));
  }
  const ext = blob && blob.type === 'image/webp' ? '.webp' : '.jpg';
  const name = file.name.replace(/\.[^.]+$/, '') + ext;
  if (!blob) return { file, changed: false };
  const out = new File([blob], name, { type: (blob && blob.type) || 'image/jpeg' });
  if (out.size >= file.size) return { file, changed: false };
  return { file: out, changed: true, origSize: file.size, finalSize: out.size };
}

// WASM ffmpeg core (single-thread) is fetched from the CDN at runtime so the
// app bundle stays small; compression degrades to "keep original" on failure.
const FFMPEG_CORE_BASE = 'https://cdn.jsdelivr.net/npm/@ffmpeg/core@0.12.6/dist/esm';
const VIDEO_COMPRESS_MAX_BYTES = 300 * 1024 * 1024;

interface FFmpegClient {
  load: (opts: { coreURL: string; wasmURL: string; workerURL?: string }) => Promise<void>;
  writeFile: (name: string, data: Uint8Array) => Promise<void>;
  readFile: (name: string) => Promise<Uint8Array | string>;
  deleteFile: (name: string) => Promise<void>;
  exec: (args: string[]) => Promise<number>;
  on: (event: 'progress', cb: (e: { progress: number }) => void) => void;
  off: (event: 'progress', cb: (e: { progress: number }) => void) => void;
}

let ffmpegClientPromise: Promise<FFmpegClient> | null = null;

function loadFFmpeg(): Promise<FFmpegClient> {
  if (!ffmpegClientPromise) {
    ffmpegClientPromise = (async () => {
      const [ffmpegMod, utilMod] = await Promise.all([
        import('@ffmpeg/ffmpeg'),
        import('@ffmpeg/util'),
      ]);
      const client = new ffmpegMod.FFmpeg() as unknown as FFmpegClient;
      await client.load({
        coreURL: await utilMod.toBlobURL(`${FFMPEG_CORE_BASE}/ffmpeg-core.js`, 'text/javascript'),
        wasmURL: await utilMod.toBlobURL(`${FFMPEG_CORE_BASE}/ffmpeg-core.wasm`, 'application/wasm'),
        workerURL: await utilMod.toBlobURL(`${FFMPEG_CORE_BASE}/ffmpeg-core.worker.js`, 'text/javascript'),
      });
      return client;
    })();
    ffmpegClientPromise.catch(() => {
      ffmpegClientPromise = null;
    });
  }
  return ffmpegClientPromise;
}

export async function compressVideo(
  file: File,
  onProgress?: (progress: number) => void
): Promise<CompressResult> {
  if (!file.type || !file.type.startsWith('video/')) return { file, changed: false };
  if (file.size > VIDEO_COMPRESS_MAX_BYTES) return { file, changed: false };

  const utilMod = await import('@ffmpeg/util');
  const ffmpeg = await loadFFmpeg();
  const extMatch = /\.([a-z0-9]{2,5})$/i.exec(file.name);
  const inName = `input${extMatch ? `.${extMatch[1].toLowerCase()}` : '.mp4'}`;
  const outName = 'compressed.mp4';
  const onProg = (e: { progress: number }) => {
    onProgress?.(Math.min(1, Math.max(0, e.progress)));
  };
  ffmpeg.on('progress', onProg);
  try {
    await ffmpeg.writeFile(inName, await utilMod.fetchFile(file));
    const code = await ffmpeg.exec([
      '-i', inName,
      '-vf', 'scale=1280:720:force_original_aspect_ratio=decrease',
      '-c:v', 'libx264', '-preset', 'veryfast', '-crf', '28',
      '-c:a', 'aac', '-b:a', '96k',
      '-movflags', '+faststart',
      outName,
    ]);
    if (code !== 0) return { file, changed: false };
    const data = await ffmpeg.readFile(outName);
    const bytes = data instanceof Uint8Array ? data : new TextEncoder().encode(data);
    const blob = new Blob([bytes.buffer.slice(0) as ArrayBuffer], { type: 'video/mp4' });
    if (blob.size === 0 || blob.size >= file.size) return { file, changed: false };
    const out = new File([blob], file.name.replace(/\.[^.]+$/, '') + '.mp4', { type: 'video/mp4' });
    return { file: out, changed: true, origSize: file.size, finalSize: out.size };
  } finally {
    ffmpeg.off('progress', onProg);
    await ffmpeg.deleteFile(inName).catch(() => undefined);
    await ffmpeg.deleteFile(outName).catch(() => undefined);
  }
}

export async function fetchDownloadBlob(id: number): Promise<Blob> {
  const res = await getDownloadUrl(id);
  const resp = await fetch(res.url);
  if (!resp.ok) throw new Error(`Download failed (${resp.status})`);
  return resp.blob();
}

export function saveBlobAs(blob: Blob, name: string): void {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}

interface SavePickerHandle {
  createWritable: () => Promise<{
    write: (data: Blob) => Promise<void>;
    close: () => Promise<void>;
  }>;
}

// Uses the File System Access save picker when available (Chromium). Returns
// false when unsupported; rejects with AbortError when the user cancels.
export async function saveBlobWithPicker(blob: Blob, name: string): Promise<boolean> {
  const w = window as unknown as {
    showSaveFilePicker?: (opts?: { suggestedName?: string }) => Promise<SavePickerHandle>;
  };
  if (typeof w.showSaveFilePicker !== 'function') return false;
  const handle = await w.showSaveFilePicker({ suggestedName: name });
  const writable = await handle.createWritable();
  await writable.write(blob);
  await writable.close();
  return true;
}

// SHA-256 of a small blob (used for the possession proof ranges).
async function sha256Hex(blob: Blob): Promise<string> {
  const h = await createSHA256();
  h.init();
  h.update(new Uint8Array(await blob.arrayBuffer()));
  return h.digest('hex');
}

// Stream-hash a file in a Web Worker. onProgress(0..1).
type HashWorkerMessage =
  | { type: 'progress'; progress: number }
  | { type: 'done'; sha256: string }
  | { type: 'error'; error: string };

function hashFile(file: File, onProgress?: (progress: number) => void): Promise<string> {
  return new Promise((resolve, reject) => {
    const worker = new Worker(
      new URL('../workers/hash.worker.ts', import.meta.url)
    );
    worker.onmessage = (e: MessageEvent<HashWorkerMessage>) => {
      const d = e.data;
      if (d.type === 'progress') {
        onProgress?.(d.progress);
      } else if (d.type === 'done') {
        worker.terminate();
        resolve(d.sha256);
      } else if (d.type === 'error') {
        worker.terminate();
        reject(new Error(d.error));
      }
    };
    worker.onerror = () => {
      worker.terminate();
      reject(new Error('hash worker error'));
    };
    worker.postMessage({ file });
  });
}

// PUT one part to a presigned url, retrying up to `attempts` times. Resolves with the ETag.
function putPart(url: string, blob: Blob, attempts = 3, signal?: AbortSignal): Promise<string> {
  return new Promise((resolve, reject) => {
    const tryOnce = (left: number) => {
      if (signal && signal.aborted) {
        reject(new Error('aborted'));
        return;
      }

      const xhr = new XMLHttpRequest();
      let settled = false;
      const cleanup = () => {
        if (signal) signal.removeEventListener('abort', onAbort);
      };
      const finish = (callback: (value: unknown) => void, value: unknown) => {
        if (settled) return;
        settled = true;
        cleanup();
        callback(value);
      };
      const onAbort = () => xhr.abort();

      xhr.open('PUT', url);
      xhr.timeout = 120000;
      xhr.onload = () => {
        const etag = xhr.getResponseHeader('ETag');
        if (xhr.status >= 200 && xhr.status < 300) {
          if (!etag) {
            finish(
              reject,
              new Error('Storage CORS must expose the ETag response header.')
            );
          } else {
            finish((v: unknown) => resolve(v as string), etag);
          }
        } else if (left > 0) {
          cleanup();
          tryOnce(left - 1);
        } else {
          finish(reject, new Error(`part upload failed (${xhr.status})`));
        }
      };
      xhr.onerror = () => {
        if (signal && signal.aborted) {
          finish(reject, new Error('aborted'));
        } else if (left > 0) {
          cleanup();
          tryOnce(left - 1);
        } else {
          finish(reject, new Error('part upload error'));
        }
      };
      xhr.ontimeout = () => {
        if (left > 0) {
          cleanup();
          tryOnce(left - 1);
        } else {
          finish(reject, new Error('part upload timed out'));
        }
      };
      xhr.onabort = () => finish(reject, new Error('aborted'));
      if (signal) signal.addEventListener('abort', onAbort, { once: true });
      xhr.send(blob);
    };
    tryOnce(attempts);
  });
}

// Run `worker` over `items` with at most `concurrency` in flight.
async function runPool<T>(
  items: T[],
  worker: (item: T, index: number) => Promise<unknown>,
  concurrency = 3
): Promise<unknown[]> {
  const results = new Array(items.length);
  let cursor = 0;
  async function next() {
    while (cursor < items.length) {
      const i = cursor++;
      results[i] = await worker(items[i], i);
    }
  }
  await Promise.all(
    Array.from({ length: Math.min(concurrency, items.length) }, next)
  );
  return results;
}

// Upload callbacks for uploadFile.
interface UploadCallbacks {
  onProgress?: (progress: number) => void;
  signal?: AbortSignal;
  onChecking?: (progress: number) => void;
  onUploadId?: (uploadId: number) => void;
  onUploadSession?: (session: { uploadId: number; partSize: number }) => void;
  resumeSession?: InterruptedUploadSession | null;
}

// Upload a file in 8MB parts, with 3 parallel requests and 3 retries per part.
// callbacks.resumeSession supplies persisted metadata to continue an existing upload.
// Returns { uploadId, fileId, dedup, skippedParts }. Throws if aborted or on failure.
export async function uploadFile(
  file: File,
  roomId: number,
  callbacks: UploadCallbacks = {}
): Promise<{
  uploadId: number;
  fileId: number;
  status?: string;
  dedup: boolean;
  skippedParts: number;
}> {
  const {
    onProgress,
    signal,
    onChecking,
    onUploadId,
    onUploadSession,
    resumeSession,
  } = callbacks;
  let uploadId: number;
  let partSize: number;
  const urlByPart: Record<number, string> = {};
  const etags: Record<number, string> = {};
  let loaded = 0;
  let skippedParts = 0;

  if (resumeSession) {
    uploadId = resumeSession.uploadId;
    if (onUploadId) onUploadId(uploadId);
    const resumed = await resumeFile(uploadId);
    if (
      resumed.file_name !== file.name ||
      resumed.size !== file.size ||
      resumed.part_size !== resumeSession.partSize
    ) {
      const error = new Error('Selected file does not match the saved upload.');
      (error as { code?: string }).code = 'resume-mismatch';
      throw error;
    }

    partSize = resumed.part_size;
    resumed.uploaded_parts.forEach((part) => {
      etags[part.part_number] = part.etag;
    });
    resumed.missing_parts.forEach((part) => {
      urlByPart[part.part_number] = part.url;
    });
    skippedParts = resumed.uploaded_parts.length;
    loaded = resumed.uploaded_parts.reduce((total, part) => {
      const start = (part.part_number - 1) * partSize;
      return total + Math.max(0, Math.min(partSize, file.size - start));
    }, 0);
  } else {
    // Phase 2: hash large files so the server can dedup.
    let sha: string | undefined;
    if (file.size >= MIN_HASH) {
      sha = await hashFile(file, onChecking);
      if (signal && signal.aborted) throw new Error('aborted');
    }

    const init = await initFile({
      name: file.name,
      size: file.size,
      mime: file.type,
      room_id: roomId,
      sha256: sha,
    });
    uploadId = init.upload_id;
    if (onUploadId) onUploadId(uploadId);
    if (signal && signal.aborted) throw new Error('aborted');

    // Dedup hit: prove possession of the challenged ranges, then it's ready to send.
    if (init.dedup) {
      const proofs: { offset: number; length: number; sha256: string }[] = [];
      for (const r of init.ranges) {
        if (signal && signal.aborted) throw new Error('aborted');
        const hex = await sha256Hex(
          file.slice(r.offset, r.offset + r.length)
        );
        proofs.push({ offset: r.offset, length: r.length, sha256: hex });
      }
      if (signal && signal.aborted) throw new Error('aborted');
      await api.post(`/files/${uploadId}/possession`, { proofs });
      if (init.file_id === null) {
        throw new Error('Deduplication response did not include a file id.');
      }
      return { uploadId, fileId: init.file_id, dedup: true, skippedParts: 0 };
    }

    partSize = init.part_size;
    init.parts.forEach((part) => {
      urlByPart[part.part_number] = part.url;
    });
    if (onUploadSession) onUploadSession({ uploadId, partSize });
  }

  if (signal && signal.aborted) throw new Error('aborted');
  const partCount = Math.max(1, Math.ceil(file.size / partSize));
  const missing = Object.keys(urlByPart)
    .map(Number)
    .sort((a, b) => a - b);
  const report = () => onProgress && onProgress(Math.min(1, loaded / file.size));
  report();

  await runPool(missing, async (partNumber: number) => {
    if (signal && signal.aborted) throw new Error('aborted');
    const start = (partNumber - 1) * partSize;
    const blob = file.slice(start, Math.min(start + partSize, file.size));
    const etag = await putPart(urlByPart[partNumber], blob, 3, signal);
    etags[partNumber] = etag;
    loaded += blob.size;
    report();
    if (signal && signal.aborted) throw new Error('aborted');
  }, 3);

  report();
  const parts = Object.keys(etags)
    .map((n) => ({ part_number: Number(n), etag: etags[Number(n)] }))
    .sort((a, b) => a.part_number - b.part_number);
  if (parts.length !== partCount) throw new Error('multipart session is missing parts');

  const doneResp = await completeFile(uploadId, parts);
  return {
    uploadId,
    fileId: doneResp.file_id,
    status: doneResp.status,
    dedup: false,
    skippedParts,
  };
}
