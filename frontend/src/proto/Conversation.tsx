import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useAuth } from '../context/AuthContext';
import { tokenStore } from '../auth/tokenStore';
import { refreshAccessToken } from '../auth/session';
import { deleteMessage, getMessages, getRoom, markRead } from '../api/chat';
import { compressImage, compressVideo, fetchDownloadBlob, getDownloadUrl, getThumbnailUrl, saveBlobAs, saveBlobWithPicker, uploadFile } from '../api/files';
import { parseUtc } from '../utils/time';
import type { AttachmentDto, MessageDto } from '../types';
import { Avatar } from './Avatar';

interface VMAttachment extends AttachmentDto {
  upload_id?: number;
}

interface VM {
  id: number;
  clientId?: string;
  sender_username: string;
  sender_avatar_url?: string;
  content: string;
  timestamp: string;
  pending?: boolean;
  reactions: { emoji: string; username: string }[];
  attachments: VMAttachment[];
}

interface UploadVM {
  key: number;
  name: string;
  mime?: string;
  size: number;
  progress: number;
  note: string;
  done: boolean;
  failed: boolean;
  awaitingChoice?: boolean;
  uploadId?: number;
}

function fmtBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(0)} KB`;
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  return `${(bytes / (1024 * 1024 * 1024)).toFixed(2)} GB`;
}

function canCompressMime(mime: string | undefined): boolean {
  return (
    !!mime &&
    ((mime.startsWith('image/') && mime !== 'image/gif') || mime.startsWith('video/'))
  );
}

function choiceNoteFor(file: File): string {
  const size = fmtBytes(file.size);
  if (file.type.startsWith('image/')) {
    return file.type === 'image/gif'
      ? `GIF · ${size} — send as attachment?`
      : `Photo · ${size} — compress before sending?`;
  }
  if (file.type.startsWith('video/')) return `Video · ${size} — compress before sending?`;
  if (file.type.startsWith('audio/')) return `Audio · ${size} — send this file?`;
  return `File · ${size} — send this attachment?`;
}

interface ConversationProps {
  slug: string | null;
  roomId: number | null;
  roomName: string;
  meUsername: string;
  onToast: (text: string) => void;
  onReadUpTo: (slug: string, upToId: number) => void;
  onProfileClick?: (username: string) => void;
}

function fmtTime(ts: string): string {
  const d = parseUtc(ts);
  return d ? d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' }) : '';
}

const REACT_EMOJIS = ['❤️', '👍', '😂', '😮', '😢', '🙏'];

function fmtDuration(sec: number): string {
  if (!Number.isFinite(sec) || sec <= 0) return '0:00';
  const m = Math.floor(sec / 60);
  const s = Math.floor(sec % 60);
  return `${m}:${String(s).padStart(2, '0')}`;
}

function toVM(m: MessageDto): VM {
  return {
    id: m.id,
    sender_username: m.sender_username,
    sender_avatar_url: m.sender_avatar_url ?? '',
    content: m.content ?? '',
    timestamp: m.timestamp,
    reactions: (m.reactions ?? []).map((r) => ({ emoji: r.emoji, username: r.username })),
    attachments: (m.attachments ?? []).map((a) => ({ ...a })),
  };
}

async function downloadAttachment(attachment: VMAttachment): Promise<void> {
  if (attachment.id <= 0) return;
  try {
    saveBlobAs(await fetchDownloadBlob(attachment.id), attachment.name);
  } catch {
    try {
      const res = await getDownloadUrl(attachment.id);
      window.open(res.url, '_blank', 'noopener');
    } catch {
      // Best effort only.
    }
  }
}

async function saveAttachment(attachment: VMAttachment): Promise<void> {
  if (attachment.id <= 0) return;
  try {
    const blob = await fetchDownloadBlob(attachment.id);
    const saved = await saveBlobWithPicker(blob, attachment.name);
    if (!saved) saveBlobAs(blob, attachment.name);
  } catch (err) {
    if (err instanceof DOMException && err.name === 'AbortError') return;
    try {
      const res = await getDownloadUrl(attachment.id);
      window.open(res.url, '_blank', 'noopener');
    } catch {
      // Best effort only.
    }
  }
}

function VoiceNote({ attachment }: { attachment: VMAttachment }) {
  const audioRef = useRef<HTMLAudioElement | null>(null);
  const waveRef = useRef<HTMLSpanElement | null>(null);
  const seekingRef = useRef(false);
  const [playing, setPlaying] = useState(false);
  const [duration, setDuration] = useState(0);
  const [currentTime, setCurrentTime] = useState(0);
  const bars = React.useMemo(
    () =>
      Array.from(
        {
          length:
            typeof window !== 'undefined' && window.matchMedia('(max-width: 480px)').matches ? 22 : 34,
        },
        (_, i) => ({
          h: 6 + Math.abs(Math.sin(i * 1.7 + attachment.id)) * 20,
          i,
        })
      ),
    [attachment.id]
  );
  const progress = duration > 0 ? Math.min(1, currentTime / duration) : 0;

  useEffect(() => {
    let cancelled = false;
    let audio: HTMLAudioElement | null = null;
    if (attachment.id > 0) {
      getDownloadUrl(attachment.id)
        .then((res) => {
          if (cancelled) return;
          audio = new Audio(res.url);
          audio.preload = 'metadata';
          let fixingDuration = false;
          audio.onloadedmetadata = () => {
            if (!audio) return;
            if (Number.isFinite(audio.duration)) {
              setDuration(audio.duration);
              setCurrentTime(audio.currentTime ?? 0);
            } else {
              // MediaRecorder webm in Chrome reports Infinity until the real
              // end is seeked to; jumping far past the end forces the browser
              // to reveal the true duration via durationchange.
              fixingDuration = true;
              audio.currentTime = 1e7;
            }
          };
          audio.ondurationchange = () => {
            if (!audio || !Number.isFinite(audio.duration) || audio.duration <= 0) return;
            setDuration(audio.duration);
            if (fixingDuration) {
              fixingDuration = false;
              audio.currentTime = 0;
              setCurrentTime(0);
            }
          };
          audio.ontimeupdate = () => {
            if (!seekingRef.current) setCurrentTime(audio?.currentTime ?? 0);
          };
          audio.onplay = () => setPlaying(true);
          audio.onpause = () => setPlaying(false);
          audio.onended = () => {
            setPlaying(false);
            setCurrentTime((prev) => {
              const d = audio?.duration ?? 0;
              return Number.isFinite(d) && d > 0 ? d : prev;
            });
          };
          audioRef.current = audio;
        })
        .catch(() => undefined);
    }
    return () => {
      cancelled = true;
      audio?.pause();
      if (audioRef.current === audio) audioRef.current = null;
    };
  }, [attachment.id]);

  // Keep the playhead and elapsed label locked to the audio clock while playing.
  useEffect(() => {
    if (!playing) return;
    let raf = 0;
    const tick = () => {
      const a = audioRef.current;
      if (a && !seekingRef.current) setCurrentTime(a.currentTime);
      raf = requestAnimationFrame(tick);
    };
    raf = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(raf);
  }, [playing]);

  const toggle = () => {
    const audio = audioRef.current;
    if (!audio) return;
    if (playing) {
      audio.pause();
      setPlaying(false);
    } else {
      setPlaying(true);
      void audio.play().catch(() => setPlaying(false));
    }
  };

  const seekToFraction = (fraction: number) => {
    const audio = audioRef.current;
    if (!audio || !Number.isFinite(audio.duration) || audio.duration <= 0) return;
    const clamped = Math.max(0, Math.min(1, fraction));
    const t = clamped * audio.duration;
    audio.currentTime = t;
    setCurrentTime(t);
  };

  const seekFromClientX = (clientX: number) => {
    const el = waveRef.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    if (rect.width <= 0) return;
    seekToFraction((clientX - rect.left) / rect.width);
  };

  return (
    <div className={`vn${playing ? ' go' : ''}`} role="group" aria-label="Voice note">
      <span
        className="pl"
        role="button"
        tabIndex={0}
        aria-label={playing ? 'Pause voice note' : 'Play voice note'}
        onClick={toggle}
        onKeyDown={(e) => {
          if (e.key === 'Enter' || e.key === ' ') {
            e.preventDefault();
            toggle();
          }
        }}
      >
        <svg className="ico" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
          {playing ? (
            <path d="M7 5h3.5v14H7zM13.5 5H17v14h-3.5z" />
          ) : (
            <path d="M8 5v14l11-7z" />
          )}
        </svg>
      </span>
      <span
        ref={waveRef}
        className="wv"
        role="slider"
        tabIndex={0}
        aria-label="Seek voice note"
        aria-valuemin={0}
        aria-valuemax={Math.round(duration)}
        aria-valuenow={Math.round(currentTime)}
        aria-valuetext={`${fmtDuration(currentTime)} of ${fmtDuration(duration)}`}
        style={{ cursor: 'pointer', touchAction: 'none' }}
        onPointerDown={(e) => {
          seekingRef.current = true;
          e.currentTarget.setPointerCapture(e.pointerId);
          seekFromClientX(e.clientX);
        }}
        onPointerMove={(e) => {
          if (seekingRef.current) seekFromClientX(e.clientX);
        }}
        onPointerUp={() => {
          seekingRef.current = false;
        }}
        onPointerCancel={() => {
          seekingRef.current = false;
        }}
        onKeyDown={(e) => {
          const audio = audioRef.current;
          if (!audio) return;
          if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') {
            e.preventDefault();
            const delta = e.key === 'ArrowRight' ? 5 : -5;
            const t = Math.max(0, Math.min(audio.duration || 0, audio.currentTime + delta));
            audio.currentTime = t;
            setCurrentTime(t);
          }
        }}
      >
        {bars.map((b) => {
          const played = progress > 0 && (b.i + 1) / bars.length <= progress;
          const atPlayhead = playing && Math.abs((b.i + 0.5) / bars.length - progress) < 0.5 / bars.length;
          return (
            <i
              key={b.i}
              className={`${played ? 'played' : ''}${atPlayhead ? ' at' : ''}`}
              style={{ '--h': `${b.h}px`, '--i': b.i } as React.CSSProperties}
            />
          );
        })}
      </span>
      <span className="tm">
        {fmtDuration(currentTime)} / {fmtDuration(duration)}
      </span>
      <span className="attbtns vnbtns">
        <button
          type="button"
          className="attbtn"
          aria-label="Download voice note"
          disabled={attachment.id <= 0}
          onClick={(e) => {
            e.stopPropagation();
            void downloadAttachment(attachment);
          }}
        >
          Download
        </button>
        <button
          type="button"
          className="attbtn"
          aria-label="Save voice note"
          disabled={attachment.id <= 0}
          onClick={(e) => {
            e.stopPropagation();
            void saveAttachment(attachment);
          }}
        >
          Save
        </button>
      </span>
    </div>
  );
}

function FileAttachment({ attachment }: { attachment: VMAttachment }) {
  const [thumb, setThumb] = useState<string | null>(null);
  const [mediaSrc, setMediaSrc] = useState<string | null>(null);
  const mime = attachment.mime ?? '';
  const isImage = attachment.kind === 'image' || mime.startsWith('image/');
  const isVideo = mime.startsWith('video/');
  const isAudio = mime.startsWith('audio/');

  useEffect(() => {
    if (!isImage || attachment.id <= 0) return;
    let cancelled = false;
    getThumbnailUrl(attachment.id)
      .then((res) => {
        if (!cancelled) setThumb(res.url);
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [attachment.id, isImage]);

  useEffect(() => {
    if ((!isVideo && !isAudio) || attachment.id <= 0) return;
    let cancelled = false;
    getDownloadUrl(attachment.id)
      .then((res) => {
        if (!cancelled) setMediaSrc(res.url);
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [attachment.id, isVideo, isAudio]);

  const open = () => {
    if (attachment.id <= 0) return;
    getDownloadUrl(attachment.id)
      .then((res) => window.open(res.url, '_blank', 'noopener'))
      .catch(() => undefined);
  };

  return (
    <div className="att">
      {isImage && thumb ? (
        <img
          src={thumb}
          alt={attachment.name}
          style={{ maxWidth: '100%', borderRadius: 12, display: 'block', cursor: 'pointer' }}
          onClick={open}
        />
      ) : null}
      {isVideo && mediaSrc ? (
        <video
          src={mediaSrc}
          controls
          preload="metadata"
          playsInline
          onClick={(e) => e.stopPropagation()}
        />
      ) : null}
      {isAudio && mediaSrc ? (
        <audio
          src={mediaSrc}
          controls
          preload="metadata"
          onClick={(e) => e.stopPropagation()}
        />
      ) : null}
      <button
        type="button"
        className="lk"
        onClick={(e) => {
          e.stopPropagation();
          open();
        }}
        style={{ fontSize: 13 }}
      >
        {attachment.name}
        {attachment.size ? ` · ${Math.max(1, Math.round(attachment.size / 1024))} KB` : ''}
      </button>
      <span className="attbtns">
        <button
          type="button"
          className="attbtn"
          disabled={attachment.id <= 0}
          onClick={(e) => {
            e.stopPropagation();
            void downloadAttachment(attachment);
          }}
        >
          Download
        </button>
        <button
          type="button"
          className="attbtn"
          disabled={attachment.id <= 0}
          onClick={(e) => {
            e.stopPropagation();
            void saveAttachment(attachment);
          }}
        >
          Save
        </button>
      </span>
    </div>
  );
}

export default function Conversation({ slug, roomId, roomName, meUsername, onToast, onReadUpTo, onProfileClick }: ConversationProps) {
  const { accessToken } = useAuth();
  const [messages, setMessages] = useState<VM[]>([]);
  const [loading, setLoading] = useState(true);
  const [input, setInput] = useState('');
  const [uploads, setUploads] = useState<UploadVM[]>([]);
  const [pending, setPending] = useState<{ upload_id: number; name: string; mime: string; kind: 'file' | 'image' }[]>([]);
  const [recording, setRecording] = useState(false);
  const [recSeconds, setRecSeconds] = useState(0);
  const [sendingVoice, setSendingVoice] = useState(false);
  const [dragOver, setDragOver] = useState(false);
  const [typingUsers, setTypingUsers] = useState<string[]>([]);
  const [ctx, setCtx] = useState<{ x: number; y: number; id: number } | null>(null);
  const [openBarId, setOpenBarId] = useState<number | null>(null);
  const [menuConfirm, setMenuConfirm] = useState(false);
  const [selectionMode, setSelectionMode] = useState(false);
  const [selectedIds, setSelectedIds] = useState<number[]>([]);
  const [confirmBulk, setConfirmBulk] = useState(false);
  const longPressTimerRef = useRef<number | undefined>(undefined);
  const longPressFiredRef = useRef(false);

  const msgsRef = useRef<HTMLDivElement | null>(null);
  const fileRef = useRef<HTMLInputElement | null>(null);
  const wsRef = useRef<WebSocket | null>(null);
  const uploadKeyRef = useRef(0);
  const choiceFilesRef = useRef<Map<number, File>>(new Map());
  const tempIdRef = useRef(0);
  const sentAttachmentsRef = useRef<Record<string, { upload_id: number; name: string; mime: string; kind: 'file' | 'image' }[]>>({});
  const typingTimersRef = useRef<Record<string, number>>({});
  const typingSentRef = useRef<{ at: number; timer: number | undefined }>({ at: 0, timer: undefined });
  const pendingRef = useRef(pending);
  pendingRef.current = pending;
  const mediaRef = useRef<MediaRecorder | null>(null);
  const streamRef = useRef<MediaStream | null>(null);
  const chunksRef = useRef<Blob[]>([]);
  const recTimerRef = useRef<number | undefined>(undefined);
  const recMimeRef = useRef('');
  const slugRef = useRef(slug);
  slugRef.current = slug;
  const lastReadRef = useRef(0);
  const loadingOlderRef = useRef(false);

  const scrollBottom = useCallback(() => {
    const el = msgsRef.current;
    if (el) el.scrollTop = el.scrollHeight;
  }, []);

  useEffect(() => {
    if (!slug) {
      setMessages([]);
      setLoading(false);
      return;
    }
    let cancelled = false;
    setLoading(true);
    setMessages([]);
    setUploads([]);
    choiceFilesRef.current.clear();
    setPending([]);
    setTypingUsers([]);
    lastReadRef.current = 0;
    getRoom(slug)
      .then((res) => {
        if (cancelled) return;
        const list = (res.data.recent_messages ?? []).map(toVM);
        setMessages(list);
        setLoading(false);
        requestAnimationFrame(scrollBottom);
      })
      .catch(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [slug, scrollBottom]);

  const wsGenRef = useRef(0);
  const wsReconnectTimerRef = useRef<number | undefined>(undefined);
  const wsPingRef = useRef<number | undefined>(undefined);
  const wsConnectPromiseRef = useRef<Promise<boolean> | null>(null);
  const wsResolveRef = useRef<((ok: boolean) => void) | null>(null);
  const startConnectionRef = useRef<() => Promise<boolean>>(async () => false);

  const startConnection = useCallback((): Promise<boolean> => {
    const existing = wsRef.current;
    if (existing && existing.readyState === WebSocket.OPEN) return Promise.resolve(true);
    if (
      existing &&
      existing.readyState === WebSocket.CONNECTING &&
      wsConnectPromiseRef.current
    ) {
      return wsConnectPromiseRef.current;
    }
    if (!slug) return Promise.resolve(false);
    const token = tokenStore.getAccess() ?? accessToken;
    if (!token) return Promise.resolve(false);
    const gen = ++wsGenRef.current;
    const wsUrl = process.env.REACT_APP_WS_URL || 'ws://localhost:5086';
    const ws = new WebSocket(`${wsUrl}/ws/chat/${slug}/?token=${encodeURIComponent(token)}`);
    wsRef.current = ws;
    const promise = new Promise<boolean>((resolve) => {
      wsResolveRef.current = resolve;
    });
    wsConnectPromiseRef.current = promise;
    ws.onopen = () => {
      if (gen === wsGenRef.current) {
        wsResolveRef.current?.(true);
        window.clearInterval(wsPingRef.current);
        wsPingRef.current = window.setInterval(() => {
          if (ws.readyState === WebSocket.OPEN) {
            try {
              ws.send(JSON.stringify({ type: 'ping' }));
            } catch {
              // ignore
            }
          }
        }, 20000);
      }
    };

    ws.onmessage = (event) => {
      let data: Record<string, unknown>;
      try {
        data = JSON.parse(event.data as string) as Record<string, unknown>;
      } catch {
        return;
      }
      const type = typeof data.type === 'string' ? data.type : '';
      if (type === 'auth_expiring') {
        void refreshAccessToken(tokenStore.getAccess()).catch(() => undefined);
        return;
      }
      if (type === 'message') {
        const clientId = typeof data.client_message_id === 'string' ? data.client_message_id : undefined;
        if (clientId) delete sentAttachmentsRef.current[clientId];
        const vm: VM = {
          id: typeof data.message_id === 'number' ? data.message_id : -Date.now(),
          clientId,
          sender_username: typeof data.username === 'string' ? data.username : '',
          sender_avatar_url: typeof data.avatar_url === 'string' ? data.avatar_url : '',
          content: typeof data.message === 'string' ? data.message : '',
          timestamp: typeof data.timestamp === 'string' ? data.timestamp : new Date().toISOString(),
          reactions: [],
          attachments: Array.isArray(data.attachments) ? (data.attachments as VMAttachment[]) : [],
        };
        setMessages((prev) => {
          const byClient = clientId ? prev.findIndex((m) => m.clientId === clientId) : -1;
          if (byClient >= 0) {
            const next = [...prev];
            next[byClient] = vm;
            return next;
          }
          if (vm.id > 0 && prev.some((m) => m.id === vm.id)) return prev;
          return [...prev, vm];
        });
      } else if (type === 'reaction') {
        const messageId = typeof data.message_id === 'number' ? data.message_id : 0;
        const emoji = typeof data.emoji === 'string' ? data.emoji : '';
        const username = typeof data.username === 'string' ? data.username : '';
        if (data.action === 'error') return;
        setMessages((prev) =>
          prev.map((m) => {
            if (m.id !== messageId) return m;
            if (data.action === 'added') {
              if (m.reactions.some((r) => r.username === username && r.emoji === emoji)) return m;
              return { ...m, reactions: [...m.reactions, { emoji, username }] };
            }
            return { ...m, reactions: m.reactions.filter((r) => !(r.username === username && r.emoji === emoji)) };
          })
        );
      } else if (type === 'typing') {
        const username = typeof data.username === 'string' ? data.username : '';
        if (!username || username === meUsername) return;
        if (data.state === 'start') {
          setTypingUsers((prev) => (prev.includes(username) ? prev : [...prev, username]));
          window.clearTimeout(typingTimersRef.current[username]);
          typingTimersRef.current[username] = window.setTimeout(() => {
            setTypingUsers((prev) => prev.filter((u) => u !== username));
          }, 2500);
        } else if (data.state === 'stop') {
          setTypingUsers((prev) => prev.filter((u) => u !== username));
        }
      } else if (type === 'message_deleted') {
        const messageId = typeof data.message_id === 'number' ? data.message_id : 0;
        setMessages((prev) => prev.filter((m) => m.id !== messageId));
      } else if (type === 'attachment_removed') {
        const attachmentId = typeof data.attachment_id === 'number' ? data.attachment_id : 0;
        setMessages((prev) =>
          prev.map((m) => ({ ...m, attachments: m.attachments.filter((a) => a.id !== attachmentId) }))
        );
      } else if (type === 'message_error') {
        const clientId = typeof data.client_message_id === 'string' ? data.client_message_id : undefined;
        if (clientId) {
          const failed = sentAttachmentsRef.current[clientId];
          if (failed) {
            setPending((prev) => [...failed, ...prev]);
            delete sentAttachmentsRef.current[clientId];
          }
          setMessages((prev) => prev.filter((m) => m.clientId !== clientId));
        }
        onToast(
          data.code === 'too_many_attachments'
            ? 'Too many files in one message.'
            : 'One or more attached files are no longer available. Please attach them again.'
        );
      }
    };
    ws.onerror = () => {
      if (gen === wsGenRef.current) wsResolveRef.current?.(false);
    };
    ws.onclose = () => {
      window.clearInterval(wsPingRef.current);
      if (wsRef.current === ws) wsRef.current = null;
      if (gen === wsGenRef.current) {
        wsResolveRef.current?.(false);
        window.clearTimeout(wsReconnectTimerRef.current);
        wsReconnectTimerRef.current = window.setTimeout(() => {
          if (gen === wsGenRef.current) void startConnectionRef.current();
        }, 1200);
      }
    };
    return promise;
  }, [slug, accessToken, meUsername, onToast]);
  startConnectionRef.current = startConnection;

  const ensureConnected = useCallback(async (): Promise<boolean> => {
    const deadline = Date.now() + 8000;
    while (Date.now() < deadline) {
      if (wsRef.current?.readyState === WebSocket.OPEN) return true;
      const attempt = startConnection();
      const ok = await Promise.race([
        attempt,
        new Promise<boolean>((r) => window.setTimeout(() => r(false), 2500)),
      ]);
      if (ok && wsRef.current?.readyState === WebSocket.OPEN) return true;
      await new Promise((r) => window.setTimeout(r, 250));
    }
    return wsRef.current?.readyState === WebSocket.OPEN;
  }, [startConnection]);

  useEffect(() => {
    void startConnection();
    return () => {
      wsGenRef.current += 1;
      window.clearTimeout(wsReconnectTimerRef.current);
      window.clearInterval(wsPingRef.current);
      wsResolveRef.current?.(false);
      const ws = wsRef.current;
      wsRef.current = null;
      wsConnectPromiseRef.current = null;
      try {
        ws?.close();
      } catch {
        // ignore
      }
    };
  }, [startConnection]);

  useEffect(() => {
    scrollBottom();
  }, [messages.length, uploads.length, typingUsers.length, scrollBottom]);

  useEffect(() => {
    if (!slug) return;
    const maxId = messages.reduce((max, m) => (m.id > max ? m.id : max), 0);
    if (maxId <= lastReadRef.current) return;
    lastReadRef.current = maxId;
    const timer = window.setTimeout(() => {
      markRead(slug, maxId).catch(() => undefined);
      onReadUpTo(slug, maxId);
    }, 400);
    return () => window.clearTimeout(timer);
  }, [messages, slug, onReadUpTo]);

  useEffect(
    () => () => {
      Object.values(typingTimersRef.current).forEach((t) => window.clearTimeout(t));
      window.clearTimeout(typingSentRef.current.timer);
    },
    []
  );

  useEffect(
    () => () => {
      window.clearInterval(recTimerRef.current);
      streamRef.current?.getTracks().forEach((t) => t.stop());
      streamRef.current = null;
      mediaRef.current = null;
    },
    [slug]
  );

  const sendTyping = (state: 'start' | 'stop') => {
    const ws = wsRef.current;
    if (!ws || ws.readyState !== WebSocket.OPEN) return;
    ws.send(JSON.stringify({ type: 'typing', state }));
  };

  const handleInput = (value: string) => {
    setInput(value);
    if (!slug) return;
    const now = Date.now();
    if (value.trim() && now - typingSentRef.current.at > 2000) {
      typingSentRef.current.at = now;
      sendTyping('start');
    }
    window.clearTimeout(typingSentRef.current.timer);
    typingSentRef.current.timer = window.setTimeout(() => sendTyping('stop'), 2500);
  };

  const startUpload = async (
    file: File,
    opts?: { reuseKey?: number; doneNote?: string }
  ): Promise<number | null> => {
    if (!roomId || !slug) {
      onToast('Open a room before attaching files.');
      return null;
    }
    const key = opts?.reuseKey ?? ++uploadKeyRef.current;
    const isImage = file.type.startsWith('image/');
    if (opts?.reuseKey !== undefined) {
      setUploads((prev) =>
        prev.map((u) =>
          u.key === key
            ? { ...u, name: file.name, mime: file.type, size: file.size, progress: 0, note: 'Hashing file…', failed: false, awaitingChoice: false }
            : u
        )
      );
    } else {
      setUploads((prev) => [
        ...prev,
        { key, name: file.name, mime: file.type, size: file.size, progress: 0, note: 'Hashing file…', done: false, failed: false },
      ]);
    }
    try {
      const res = await uploadFile(file, roomId, {
        onChecking: (f) =>
          setUploads((prev) =>
            prev.map((u) => (u.key === key ? { ...u, progress: f, note: 'Hashing file…' } : u))
          ),
        onUploadSession: () =>
          setUploads((prev) =>
            prev.map((u) => (u.key === key ? { ...u, note: 'Uploading…' } : u))
          ),
        onProgress: (f) =>
          setUploads((prev) =>
            prev.map((u) => (u.key === key ? { ...u, progress: f, note: 'Uploading…' } : u))
          ),
      });
      const doneNote = opts?.doneNote
        ? `${opts.doneNote} · Uploaded`
        : res.dedup
          ? 'Already stored. Attached without re-uploading'
          : 'Uploaded';
      setUploads((prev) =>
        prev.map((u) =>
          u.key === key
            ? { ...u, progress: 1, done: true, uploadId: res.uploadId, note: doneNote }
            : u
        )
      );
      setPending((prev) => [
        ...prev,
        { upload_id: res.uploadId, name: file.name, mime: file.type, kind: isImage ? 'image' : 'file' },
      ]);
      return res.uploadId;
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Upload failed.';
      setUploads((prev) => prev.map((u) => (u.key === key ? { ...u, failed: true, note: message } : u)));
      return null;
    }
  };

  const chooseOriginal = async (key: number) => {
    const file = choiceFilesRef.current.get(key);
    if (!file) return;
    choiceFilesRef.current.delete(key);
    await startUpload(file, { reuseKey: key });
  };

  const chooseCompress = async (key: number) => {
    const file = choiceFilesRef.current.get(key);
    if (!file) return;
    setUploads((prev) =>
      prev.map((u) => (u.key === key ? { ...u, awaitingChoice: false, note: 'Compressing…' } : u))
    );
    try {
      const res = file.type.startsWith('video/')
        ? await compressVideo(file, (p) =>
            setUploads((prev) =>
              prev.map((u) =>
                u.key === key ? { ...u, progress: p, note: `Compressing video… ${Math.round(p * 100)}%` } : u
              )
            )
          )
        : await compressImage(file);
      choiceFilesRef.current.delete(key);
      const out = res.changed ? res.file : file;
      await startUpload(out, {
        reuseKey: key,
        doneNote: res.changed
          ? `Compressed ${fmtBytes(res.origSize ?? file.size)} → ${fmtBytes(res.finalSize ?? out.size)}`
          : 'Kept original size',
      });
    } catch {
      setUploads((prev) =>
        prev.map((u) =>
          u.key === key
            ? { ...u, awaitingChoice: true, note: 'Compression failed. You can send the original instead.' }
            : u
        )
      );
    }
  };

  const cancelChoice = (key: number) => {
    choiceFilesRef.current.delete(key);
    setUploads((prev) => prev.filter((u) => u.key !== key));
  };

  const onFiles = (list: FileList | null) => {
    const files = Array.from(list ?? []);
    if (files.length === 0) return;
    if (!roomId || !slug) {
      onToast('Open a room before attaching files.');
      return;
    }
    files.forEach((f) => {
      const key = ++uploadKeyRef.current;
      choiceFilesRef.current.set(key, f);
      setUploads((prev) => [
        ...prev,
        {
          key,
          name: f.name,
          mime: f.type,
          size: f.size,
          progress: 0,
          note: choiceNoteFor(f),
          done: false,
          failed: false,
          awaitingChoice: true,
        },
      ]);
    });
  };

  type PendingAtt = { upload_id: number; name: string; mime: string; kind: 'file' | 'image' };

  const deliver = async (text: string, attachments: PendingAtt[]): Promise<boolean> => {
    if (!text && attachments.length === 0) return false;
    let connected = await ensureConnected();
    if (!connected) {
      try {
        await refreshAccessToken(tokenStore.getAccess());
      } catch {
        // fall through to the retry / toast below
      }
      connected = await ensureConnected();
    }
    const ws = wsRef.current;
    if (!connected || !ws || ws.readyState !== WebSocket.OPEN) {
      onToast('Not connected yet. Wait a moment and try again.');
      return false;
    }
    const clientId = window.crypto.randomUUID();
    if (attachments.length > 0) sentAttachmentsRef.current[clientId] = attachments;
    const tempId = --tempIdRef.current;
    setMessages((prev) => [
      ...prev,
      {
        id: tempId,
        clientId,
        sender_username: meUsername,
        content: text,
        timestamp: new Date().toISOString(),
        pending: true,
        reactions: [],
        attachments: attachments.map((a) => ({
          id: -a.upload_id,
          name: a.name,
          size: 0,
          mime: a.mime,
          kind: a.kind,
          upload_id: a.upload_id,
        })),
      },
    ]);
    sendTyping('stop');
    try {
      if (ws.readyState !== WebSocket.OPEN) throw new Error('socket not open');
      ws.send(
        JSON.stringify({
          type: 'message',
          message: text,
          client_message_id: clientId,
          attachments: attachments.map((a) => ({ upload_id: a.upload_id, name: a.name })),
        })
      );
    } catch {
      delete sentAttachmentsRef.current[clientId];
      setMessages((prev) => prev.filter((m) => m.id !== tempId));
      onToast('Not connected yet. Wait a moment and try again.');
      return false;
    }
    return true;
  };

  const sendMessage = async () => {
    const text = input.trim();
    const attachments = pendingRef.current;
    if (!text && attachments.length === 0) return;
    if (!(await deliver(text, attachments))) return;
    const sentUploadIds = new Set(attachments.map((a) => a.upload_id));
    setPending([]);
    setUploads((prev) => prev.filter((u) => !(u.done && u.uploadId !== undefined && sentUploadIds.has(u.uploadId))));
    setInput('');
  };

  const stopStream = () => {
    window.clearInterval(recTimerRef.current);
    streamRef.current?.getTracks().forEach((t) => t.stop());
    streamRef.current = null;
  };

  const finishRecording = async (sendIt: boolean) => {
    const rec = mediaRef.current;
    if (!rec) return;
    setRecording(false);
    window.clearInterval(recTimerRef.current);
    const mime = recMimeRef.current;
    const blobPromise = new Promise<Blob | null>((resolve) => {
      rec.onstop = () => {
        stopStream();
        resolve(
          chunksRef.current.length > 0
            ? new Blob(chunksRef.current, { type: mime.split(';')[0] })
            : null
        );
      };
    });
    mediaRef.current = null;
    try {
      rec.stop();
    } catch {
      stopStream();
    }
    const blob = await blobPromise;
    if (!sendIt) {
      chunksRef.current = [];
      return;
    }
    if (!blob || blob.size === 0) {
      onToast('Nothing was recorded. Try again.');
      return;
    }
    const ext = mime.includes('mp4')
      ? 'm4a'
      : mime.includes('ogg')
        ? 'ogg'
        : mime.includes('mpeg')
          ? 'mp3'
          : 'webm';
    const baseMime = mime.split(';')[0];
    const file = new File([blob], `voice-note.${ext}`, { type: baseMime });
    setSendingVoice(true);
    try {
      const uploadId = await startUpload(file);
      if (uploadId === null) return;
      const att: PendingAtt = { upload_id: uploadId, name: file.name, mime: file.type, kind: 'file' };
      setPending((prev) => prev.filter((a) => a.upload_id !== uploadId));
      setUploads((prev) => prev.filter((u) => u.uploadId !== uploadId));
      if (!(await deliver('', [att]))) {
        setPending((prev) => [...prev, att]);
      }
    } finally {
      setSendingVoice(false);
      chunksRef.current = [];
    }
  };

  const startRecording = async () => {
    if (!roomId || !slug) {
      onToast('Open a room before recording.');
      return;
    }
    if (!navigator.mediaDevices?.getUserMedia || typeof MediaRecorder === 'undefined') {
      onToast('Voice recording is not supported in this browser.');
      return;
    }
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      const candidates = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4', 'audio/ogg;codecs=opus', 'audio/ogg'];
      const mime =
        candidates.find((c) => {
          try {
            return MediaRecorder.isTypeSupported(c);
          } catch {
            return false;
          }
        }) || '';
      const rec = mime ? new MediaRecorder(stream, { mimeType: mime }) : new MediaRecorder(stream);
      recMimeRef.current = mime || rec.mimeType || 'audio/webm';
      chunksRef.current = [];
      rec.ondataavailable = (e) => {
        if (e.data.size > 0) chunksRef.current.push(e.data);
      };
      streamRef.current = stream;
      mediaRef.current = rec;
      rec.start(200);
      setRecSeconds(0);
      setRecording(true);
      sendTyping('stop');
      const startedAt = Date.now();
      window.clearInterval(recTimerRef.current);
      recTimerRef.current = window.setInterval(() => {
        const sec = Math.floor((Date.now() - startedAt) / 1000);
        setRecSeconds(sec);
        if (sec >= 300) void finishRecording(true);
      }, 250);
    } catch {
      stopStream();
      onToast('Microphone access was denied. Allow microphone access and try again.');
    }
  };

  const toggleReaction = (m: VM, emoji = '❤️') => {
    if (m.id <= 0) return;
    const ws = wsRef.current;
    if (!ws || ws.readyState !== WebSocket.OPEN) return;
    const mine = m.reactions.some((r) => r.username === meUsername && r.emoji === emoji);
    setMessages((prev) =>
      prev.map((msg) =>
        msg.id !== m.id
          ? msg
          : {
              ...msg,
              reactions: mine
                ? msg.reactions.filter((r) => !(r.username === meUsername && r.emoji === emoji))
                : [...msg.reactions, { emoji, username: meUsername }],
            }
      )
    );
    ws.send(JSON.stringify({ type: 'reaction', message_id: m.id, emoji }));
  };

  const clearLongPress = () => window.clearTimeout(longPressTimerRef.current);

  const handleDeleteMessage = async (m: VM) => {
    if (m.id <= 0) return;
    const snapshot = messages;
    setMessages((prev) => prev.filter((x) => x.id !== m.id));
    try {
      await deleteMessage(m.id);
    } catch {
      setMessages(snapshot);
      onToast('Could not delete this message.');
    }
  };

  const exitSelection = () => {
    setSelectionMode(false);
    setSelectedIds([]);
    setConfirmBulk(false);
    setOpenBarId(null);
  };

  const toggleSelect = (id: number) => {
    if (selectedIds.includes(id)) {
      const next = selectedIds.filter((x) => x !== id);
      setSelectedIds(next);
      if (next.length === 0) exitSelection();
    } else {
      setSelectedIds([...selectedIds, id]);
    }
  };

  const enterSelect = (id: number, pinReactions = false) => {
    setSelectionMode(true);
    setSelectedIds([id]);
    setConfirmBulk(false);
    setOpenBarId(pinReactions ? id : null);
    setCtx(null);
    setMenuConfirm(false);
  };

  const deleteSelected = async () => {
    const targets = messages.filter((m) => selectedIds.includes(m.id));
    const own = targets.filter((m) => m.sender_username === meUsername);
    const skipped = targets.length - own.length;
    const snapshot = messages;
    const ownIds = new Set(own.map((m) => m.id));
    setMessages((prev) => prev.filter((x) => !ownIds.has(x.id)));
    exitSelection();
    let failed = 0;
    for (const m of own) {
      try {
        await deleteMessage(m.id);
      } catch {
        failed += 1;
      }
    }
    if (failed > 0) {
      setMessages(snapshot);
      onToast(`Could not delete ${failed} message${failed === 1 ? '' : 's'}.`);
    } else {
      onToast(
        `Deleted ${own.length} message${own.length === 1 ? '' : 's'}` +
          (skipped > 0 ? ` · ${skipped} not yours were kept` : '')
      );
    }
  };

  const copyMessageText = async (m: VM) => {
    setCtx(null);
    try {
      await navigator.clipboard.writeText(m.content);
      onToast('Copied');
    } catch {
      onToast('Could not copy this message.');
    }
  };

  useEffect(() => {
    if (!ctx && !selectionMode) return;
    const onDown = (e: PointerEvent) => {
      if (ctx && !(e.target as HTMLElement | null)?.closest('.ctxmenu')) {
        setCtx(null);
        setMenuConfirm(false);
      }
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'Escape') return;
      if (ctx) {
        setCtx(null);
        setMenuConfirm(false);
      } else if (selectionMode) {
        exitSelection();
      }
    };
    window.addEventListener('pointerdown', onDown);
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('pointerdown', onDown);
      window.removeEventListener('keydown', onKey);
    };
  }, [ctx, selectionMode]);

  const loadOlder = async () => {
    const el = msgsRef.current;
    if (!el || !slug || loadingOlderRef.current || loading) return;
    if (el.scrollTop > 40) return;
    const oldest = messages.find((m) => m.id > 0);
    if (!oldest) return;
    loadingOlderRef.current = true;
    const prevHeight = el.scrollHeight;
    try {
      const res = await getMessages(slug, oldest.id);
      const list = (res.data as MessageDto[]).map(toVM).filter((m) => !messages.some((x) => x.id === m.id));
      if (list.length > 0) {
        setMessages((prev) => [...list, ...prev]);
        requestAnimationFrame(() => {
          if (msgsRef.current) msgsRef.current.scrollTop = msgsRef.current.scrollHeight - prevHeight;
        });
      }
    } catch {
      // Best-effort history paging.
    } finally {
      loadingOlderRef.current = false;
    }
  };

  const renderMessage = (m: VM) => {
    const mine = m.sender_username === meUsername;
    const voiceAtts = m.attachments.filter((a) => a.kind === 'voice');
    const otherAtts = m.attachments.filter((a) => a.kind !== 'voice');
    const time = fmtTime(m.timestamp);
    const label = mine ? (m.pending ? 'Sending…' : `Sent · ${time}`) : `${m.sender_username} · ${time}`;
    const groups: { emoji: string; users: string[] }[] = [];
    for (const r of m.reactions) {
      const g = groups.find((x) => x.emoji === r.emoji);
      if (g) {
        if (!g.users.includes(r.username)) g.users.push(r.username);
      } else {
        groups.push({ emoji: r.emoji, users: [r.username] });
      }
    }

    return (
      <div
        key={`${m.id}-${m.clientId ?? ''}`}
        className={`m${mine ? ' me' : ''}${selectedIds.includes(m.id) ? ' sel' : ''}`}
        onContextMenu={(e) => {
          if (m.id <= 0) return;
          e.preventDefault();
          if (selectionMode) return;
          setMenuConfirm(false);
          setCtx({
            x: Math.min(e.clientX, window.innerWidth - 256),
            y: Math.min(e.clientY, window.innerHeight - 218),
            id: m.id,
          });
        }}
        onClickCapture={(e) => {
          if (!selectionMode || m.id <= 0) return;
          e.preventDefault();
          e.stopPropagation();
          toggleSelect(m.id);
        }}
        onPointerDown={(e) => {
          if (e.pointerType !== 'touch' || m.id <= 0) return;
          longPressFiredRef.current = false;
          clearLongPress();
          longPressTimerRef.current = window.setTimeout(() => {
            longPressFiredRef.current = true;
            enterSelect(m.id, true);
            try {
              navigator.vibrate?.(10);
            } catch {
              // ignore
            }
          }, 450);
        }}
        onPointerUp={() => clearLongPress()}
        onPointerCancel={() => clearLongPress()}
        onPointerLeave={() => clearLongPress()}
      >
        {selectionMode ? (
          <span className={`selcheck${selectedIds.includes(m.id) ? '' : ' off'}`} aria-hidden="true">
            {selectedIds.includes(m.id) ? (
              <svg viewBox="0 0 24 24">
                <path d="M20 6L9 17l-5-5" />
              </svg>
            ) : null}
          </span>
        ) : null}
        {m.id > 0 ? (
          <span className={`rbar${openBarId === m.id ? ' open' : ''}`} role="group" aria-label="React to message">
            {REACT_EMOJIS.map((e) => {
              const mineOn = m.reactions.some((r) => r.username === meUsername && r.emoji === e);
              return (
                <button
                  key={e}
                  type="button"
                  className={mineOn ? 'on' : ''}
                  aria-label={`React with ${e}`}
                  aria-pressed={mineOn}
                  onClick={() => toggleReaction(m, e)}
                >
                  {e}
                </button>
              );
            })}
          </span>
        ) : null}
        {m.content ? (
          <>
            <div
              className="b"
              onClick={() => {
                if (longPressFiredRef.current) {
                  longPressFiredRef.current = false;
                  return;
                }
                toggleReaction(m);
              }}
            >
              {m.content}
              <span className="attlist">
                {otherAtts.map((a) => (
                  <FileAttachment key={a.id} attachment={a} />
                ))}
              </span>
            </div>
          </>
        ) : otherAtts.length > 0 ? (
          <div className="b">
            {otherAtts.map((a) => (
              <FileAttachment key={a.id} attachment={a} />
            ))}
          </div>
        ) : null}
        {voiceAtts.map((a) => (
          <React.Fragment key={a.id}>
            <VoiceNote attachment={a} />
          </React.Fragment>
        ))}
        {groups.length > 0 ? (
          <span className="rxs">
            {groups.map((g) => (
              <span
                key={g.emoji}
                className="rx"
                tabIndex={0}
                aria-label={`${g.emoji} from ${g.users.join(', ')}`}
              >
                {g.emoji}
                {g.users.length > 1 ? ` ${g.users.length}` : ''}
                <span className="rxtip" role="tooltip">
                  {g.emoji} {g.users.join(', ')}
                </span>
              </span>
            ))}
          </span>
        ) : null}
        <div className="t">
          {mine ? (
            label
          ) : (
            <span className="trow">
              <Avatar
                name={m.sender_username}
                imageUrl={m.sender_avatar_url}
                className="sm"
                onClick={() => onProfileClick?.(m.sender_username)}
              />
              <button
                type="button"
                className="senderbtn"
                aria-label={`View ${m.sender_username} profile`}
                onClick={() => onProfileClick?.(m.sender_username)}
              >
                {m.sender_username}
              </button>
              {` · ${time}`}
            </span>
          )}
        </div>
      </div>
    );
  };

  const typingLabel = typingUsers[0];
  const ownSelectedCount = messages.filter(
    (m) => selectedIds.includes(m.id) && m.sender_username === meUsername
  ).length;
  const skippedSelectedCount = selectedIds.length - ownSelectedCount;
  const ctxMessage = ctx ? messages.find((m) => m.id === ctx.id) : undefined;

  return (
    <>
      {selectionMode ? (
        <div className="selbar" role="toolbar" aria-label="Selected messages">
          {confirmBulk ? (
            <>
              <span className="selq">
                Delete {ownSelectedCount} message{ownSelectedCount === 1 ? '' : 's'} for everyone?
                {skippedSelectedCount > 0 ? ` ${skippedSelectedCount} not yours will stay.` : ''}
              </span>
              <button type="button" className="selbtn" onClick={() => setConfirmBulk(false)}>
                Cancel
              </button>
              <button type="button" className="selbtn danger" onClick={() => void deleteSelected()}>
                Delete
              </button>
            </>
          ) : (
            <>
              <button type="button" className="ib" aria-label="Exit selection" onClick={exitSelection}>
                <svg viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M18 6 6 18M6 6l12 12" />
                </svg>
              </button>
              <b>{selectedIds.length} selected</b>
              {skippedSelectedCount > 0 ? <span className="mu">{skippedSelectedCount} not yours</span> : null}
              <span style={{ flex: 1 }} />
              <button
                type="button"
                className="ib del"
                aria-label="Delete selected messages"
                disabled={ownSelectedCount === 0}
                onClick={() => setConfirmBulk(true)}
              >
                <svg viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M4 7h16M10 7V5a1 1 0 011-1h4a1 1 0 011 1v2m3 0l-1 13a2 2 0 01-2 2H8a2 2 0 01-2-2L5 7M10 11v6M14 11v6" />
                </svg>
              </button>
            </>
          )}
        </div>
      ) : null}
      {dragOver ? <div className="dropzone">Drop files to attach — choose Compress or Send original</div> : null}
      <div
        className={`msgs${selectionMode ? ' selmode' : ''}`}
        id="msgs"
        aria-live="polite"
        ref={msgsRef}
        onDragOver={(e) => {
          if (e.dataTransfer.types.includes('Files')) {
            e.preventDefault();
            setDragOver(true);
          }
        }}
        onDragLeave={(e) => {
          if (!e.currentTarget.contains(e.relatedTarget as Node | null)) setDragOver(false);
        }}
        onDrop={(e) => {
          e.preventDefault();
          setDragOver(false);
          if (e.dataTransfer.files.length > 0) onFiles(e.dataTransfer.files);
        }}
        onScroll={() => {
          setCtx(null);
          setMenuConfirm(false);
          void loadOlder();
        }}
      >
        {loading ? (
          <>
            <div className="sk" style={{ width: '60%' }} />
            <div className="sk" style={{ width: '45%', alignSelf: 'flex-end' }} />
            <div className="sk" style={{ width: '55%' }} />
          </>
        ) : !slug ? (
          <div className="idle">
            <h3>No rooms yet</h3>
            <p>Create a room or join one from Discover.</p>
          </div>
        ) : messages.length === 0 && uploads.length === 0 ? (
          <div className="idle">
            <h3>Say hello to {roomName}</h3>
            <p>Messages you send here show up for everyone in the room.</p>
          </div>
        ) : (
          <>
            {messages.map(renderMessage)}
            {uploads.map((u) => (
              <div key={u.key} className="m me">
                <div className="up">
                  <div className="r">
                    <span>
                      {u.name} · {fmtBytes(u.size)}
                    </span>
                    <span className="pc">{Math.round(u.progress * 100)}%</span>
                  </div>
                  <div className="bar">
                    <i style={{ width: `${Math.round(u.progress * 100)}%` }} />
                  </div>
                  <div className="mu nt" style={{ marginTop: 7 }}>
                    {u.note}
                  </div>
                  {u.awaitingChoice ? (
                    <div style={{ display: 'flex', gap: 8, marginTop: 10, flexWrap: 'wrap' }}>
                      {canCompressMime(u.mime) ? (
                        <button
                          type="button"
                          className="btn"
                          style={{ padding: '8px 14px' }}
                          onClick={() => void chooseCompress(u.key)}
                        >
                          Compress
                        </button>
                      ) : null}
                      <button
                        type="button"
                        className="btn g"
                        style={{ padding: '8px 14px' }}
                        onClick={() => void chooseOriginal(u.key)}
                      >
                        Send original
                      </button>
                      <button
                        type="button"
                        className="btn g"
                        style={{ padding: '8px 14px' }}
                        onClick={() => cancelChoice(u.key)}
                      >
                        Cancel
                      </button>
                    </div>
                  ) : null}
                </div>
              </div>
            ))}
            {typingLabel ? (
              <div className="m">
                <div className="b typing" aria-label={`${typingLabel} is typing`}>
                  <i />
                  <i />
                  <i />
                </div>
              </div>
            ) : null}
          </>
        )}
      </div>
      <form
        className="comp"
        id="form"
        onPaste={(e) => {
          const files = e.clipboardData?.files;
          if (files && files.length > 0) {
            e.preventDefault();
            onFiles(files);
          }
        }}
        onSubmit={(e) => {
          e.preventDefault();
          void sendMessage();
        }}
      >
        <button type="button" className="ib" id="att" aria-label="Attach file" onClick={() => fileRef.current?.click()}>
          <svg viewBox="0 0 24 24">
            <path d="M12 5v14M5 12h14" />
          </svg>
        </button>
        <input
          ref={fileRef}
          type="file"
          multiple
          hidden
          aria-hidden="true"
          tabIndex={-1}
          onChange={(e) => {
            onFiles(e.target.files);
            e.target.value = '';
          }}
        />
        {recording ? (
          <>
            <button
              type="button"
              className="ib"
              aria-label="Cancel recording"
              onClick={() => void finishRecording(false)}
            >
              <svg viewBox="0 0 24 24">
                <path d="M6 6l12 12M18 6L6 18" />
              </svg>
            </button>
            <div
              style={{
                flex: 1,
                height: 48,
                borderRadius: 24,
                border: '1px solid var(--ln)',
                background: 'var(--card)',
                padding: '0 18px',
                minWidth: 0,
                display: 'flex',
                alignItems: 'center',
                gap: 10,
              }}
              aria-live="polite"
            >
              <span className="on" style={{ background: '#c4452f', width: 10, height: 10 }} aria-hidden="true" />
              <span style={{ fontWeight: 600 }}>Recording</span>
              <span className="tm">{fmtDuration(recSeconds)}</span>
              <span className="mu rechint" style={{ marginLeft: 'auto' }}>
                Tap send when you’re done
              </span>
            </div>
            <button
              className="send"
              aria-label="Send voice note"
              type="button"
              onClick={() => void finishRecording(true)}
            >
              <svg className="ico" viewBox="0 0 24 24">
                <path d="M21 3L10 14M21 3l-7 18-4-7-7-4z" />
              </svg>
            </button>
          </>
        ) : (
          <>
            <input
              id="inp"
              placeholder="Type your message…"
              aria-label="Message"
              autoComplete="off"
              value={input}
              onChange={(e) => handleInput(e.target.value)}
            />
            <button
              type="button"
              className="ib"
              aria-label="Record voice note"
              disabled={sendingVoice}
              onClick={() => void startRecording()}
            >
              <svg viewBox="0 0 24 24" aria-hidden="true">
                <path d="M12 2a3 3 0 013 3v6a3 3 0 01-6 0V5a3 3 0 013-3zM5 11a7 7 0 0014 0M12 18v3" />
              </svg>
            </button>
            <button className="send" aria-label="Send message" type="submit">
              <svg className="ico" viewBox="0 0 24 24">
                <path d="M21 3L10 14M21 3l-7 18-4-7-7-4z" />
              </svg>
            </button>
          </>
        )}
      </form>
      {ctx && ctxMessage ? (
        <div
          className="ctxmenu"
          style={{ left: ctx.x, top: ctx.y }}
          role="menu"
          aria-label="Message actions"
          onPointerDown={(e) => e.stopPropagation()}
        >
          {menuConfirm ? (
            <>
              <p className="ctxq">Delete this message for everyone?</p>
              <div className="ctxrow">
                <button type="button" className="ctxbtn" onClick={() => setMenuConfirm(false)}>
                  Cancel
                </button>
                <button
                  type="button"
                  className="ctxbtn danger"
                  onClick={() => {
                    const t = ctxMessage;
                    setCtx(null);
                    setMenuConfirm(false);
                    void handleDeleteMessage(t);
                  }}
                >
                  Delete
                </button>
              </div>
            </>
          ) : (
            <>
              <div className="ctxreact" role="group" aria-label="React">
                {REACT_EMOJIS.map((e) => {
                  const mineOn = ctxMessage.reactions.some(
                    (r) => r.username === meUsername && r.emoji === e
                  );
                  return (
                    <button
                      key={e}
                      type="button"
                      className={mineOn ? 'on' : ''}
                      aria-label={`React with ${e}`}
                      aria-pressed={mineOn}
                      onClick={() => {
                        toggleReaction(ctxMessage, e);
                        setCtx(null);
                      }}
                    >
                      {e}
                    </button>
                  );
                })}
              </div>
              <span className="ctxdiv" />
              <button
                type="button"
                className="ctxitem"
                role="menuitem"
                onClick={() => enterSelect(ctxMessage.id)}
              >
                <svg viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M9 11l3 3L22 4M21 15v4a2 2 0 01-2 2H5a2 2 0 01-2-2V5a2 2 0 012-2h9" />
                </svg>
                Select
              </button>
              {ctxMessage.content ? (
                <button
                  type="button"
                  className="ctxitem"
                  role="menuitem"
                  onClick={() => void copyMessageText(ctxMessage)}
                >
                  <svg viewBox="0 0 24 24" aria-hidden="true">
                    <rect x="9" y="9" width="13" height="13" rx="2" />
                    <path d="M5 15H4a2 2 0 01-2-2V4a2 2 0 012-2h9a2 2 0 012 2v1" />
                  </svg>
                  Copy text
                </button>
              ) : null}
              {ctxMessage.sender_username === meUsername ? (
                <button
                  type="button"
                  className="ctxitem danger"
                  role="menuitem"
                  onClick={() => setMenuConfirm(true)}
                >
                  <svg viewBox="0 0 24 24" aria-hidden="true">
                    <path d="M4 7h16M10 7V5a1 1 0 011-1h4a1 1 0 011 1v2m3 0l-1 13a2 2 0 01-2 2H8a2 2 0 01-2-2L5 7M10 11v6M14 11v6" />
                  </svg>
                  Delete
                </button>
              ) : null}
            </>
          )}
        </div>
      ) : null}
    </>
  );
}
