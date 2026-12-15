import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useAuth } from '../context/AuthContext';
import { getMessages, getRoom, markRead } from '../api/chat';
import { getDownloadUrl, getThumbnailUrl, uploadFile } from '../api/files';
import { parseUtc } from '../utils/time';
import type { AttachmentDto, MessageDto } from '../types';

interface VMAttachment extends AttachmentDto {
  upload_id?: number;
}

interface VM {
  id: number;
  clientId?: string;
  sender_username: string;
  content: string;
  timestamp: string;
  pending?: boolean;
  reactions: { emoji: string; username: string }[];
  attachments: VMAttachment[];
}

interface UploadVM {
  key: number;
  name: string;
  progress: number;
  note: string;
  done: boolean;
  failed: boolean;
  uploadId?: number;
}

interface ConversationProps {
  slug: string | null;
  roomId: number | null;
  roomName: string;
  meUsername: string;
  onToast: (text: string) => void;
  onReadUpTo: (slug: string, upToId: number) => void;
}

function fmtTime(ts: string): string {
  const d = parseUtc(ts);
  return d ? d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' }) : '';
}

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
    content: m.content ?? '',
    timestamp: m.timestamp,
    reactions: (m.reactions ?? []).map((r) => ({ emoji: r.emoji, username: r.username })),
    attachments: (m.attachments ?? []).map((a) => ({ ...a })),
  };
}

function VoiceNote({ attachment }: { attachment: VMAttachment }) {
  const audioRef = useRef<HTMLAudioElement | null>(null);
  const [playing, setPlaying] = useState(false);
  const [duration, setDuration] = useState(0);
  const bars = React.useMemo(
    () =>
      Array.from({ length: 34 }, (_, i) => ({
        h: 6 + Math.abs(Math.sin(i * 1.7 + attachment.id)) * 20,
        i,
      })),
    [attachment.id]
  );

  useEffect(() => {
    let cancelled = false;
    let audio: HTMLAudioElement | null = null;
    if (attachment.id > 0) {
      getDownloadUrl(attachment.id)
        .then((res) => {
          if (cancelled) return;
          audio = new Audio(res.url);
          audio.preload = 'metadata';
          audio.onloadedmetadata = () => setDuration(audio?.duration ?? 0);
          audio.onended = () => setPlaying(false);
          audioRef.current = audio;
        })
        .catch(() => undefined);
    }
    return () => {
      cancelled = true;
      audio?.pause();
    };
  }, [attachment.id]);

  const toggle = () => {
    const audio = audioRef.current;
    if (!audio) return;
    if (playing) {
      audio.pause();
      setPlaying(false);
    } else {
      void audio.play().then(() => setPlaying(true)).catch(() => undefined);
    }
  };

  return (
    <div
      className={`vn${playing ? ' go' : ''}`}
      role="button"
      tabIndex={0}
      aria-label="Play voice note"
      onClick={toggle}
      onKeyDown={(e) => {
        if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          toggle();
        }
      }}
    >
      <span className="pl">
        <svg className="ico" viewBox="0 0 24 24" fill="currentColor">
          <path d="M8 5v14l11-7z" />
        </svg>
      </span>
      <span className="wv" aria-hidden="true">
        {bars.map((b) => (
          <i key={b.i} style={{ '--h': `${b.h}px`, '--i': b.i } as React.CSSProperties} />
        ))}
      </span>
      <span className="tm">{fmtDuration(duration)}</span>
    </div>
  );
}

function FileAttachment({ attachment }: { attachment: VMAttachment }) {
  const [thumb, setThumb] = useState<string | null>(null);
  const isImage = attachment.kind === 'image' || (attachment.mime ?? '').startsWith('image/');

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

  const open = () => {
    if (attachment.id <= 0) return;
    getDownloadUrl(attachment.id)
      .then((res) => window.open(res.url, '_blank', 'noopener'))
      .catch(() => undefined);
  };

  return (
    <div style={{ marginTop: 6 }}>
      {isImage && thumb ? (
        <img
          src={thumb}
          alt={attachment.name}
          style={{ maxWidth: '100%', borderRadius: 12, display: 'block', cursor: 'pointer' }}
          onClick={open}
        />
      ) : null}
      <button type="button" className="lk" onClick={open} style={{ fontSize: 13 }}>
        {attachment.name}
        {attachment.size ? ` · ${Math.max(1, Math.round(attachment.size / 1024))} KB` : ''}
      </button>
    </div>
  );
}

export default function Conversation({ slug, roomId, roomName, meUsername, onToast, onReadUpTo }: ConversationProps) {
  const { accessToken } = useAuth();
  const [messages, setMessages] = useState<VM[]>([]);
  const [loading, setLoading] = useState(true);
  const [input, setInput] = useState('');
  const [uploads, setUploads] = useState<UploadVM[]>([]);
  const [pending, setPending] = useState<{ upload_id: number; name: string; mime: string; kind: 'file' | 'image' }[]>([]);
  const [recording, setRecording] = useState(false);
  const [recSeconds, setRecSeconds] = useState(0);
  const [sendingVoice, setSendingVoice] = useState(false);
  const [typingUsers, setTypingUsers] = useState<string[]>([]);

  const msgsRef = useRef<HTMLDivElement | null>(null);
  const fileRef = useRef<HTMLInputElement | null>(null);
  const wsRef = useRef<WebSocket | null>(null);
  const uploadKeyRef = useRef(0);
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

  useEffect(() => {
    if (!slug || !accessToken) return;
    const wsUrl = process.env.REACT_APP_WS_URL || 'ws://localhost:5086';
    const ws = new WebSocket(`${wsUrl}/ws/chat/${slug}/?token=${encodeURIComponent(accessToken)}`);
    wsRef.current = ws;

    ws.onmessage = (event) => {
      let data: Record<string, unknown>;
      try {
        data = JSON.parse(event.data as string) as Record<string, unknown>;
      } catch {
        return;
      }
      const type = typeof data.type === 'string' ? data.type : '';
      if (type === 'message') {
        const clientId = typeof data.client_message_id === 'string' ? data.client_message_id : undefined;
        if (clientId) delete sentAttachmentsRef.current[clientId];
        const vm: VM = {
          id: typeof data.message_id === 'number' ? data.message_id : -Date.now(),
          clientId,
          sender_username: typeof data.username === 'string' ? data.username : '',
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
    ws.onclose = () => {
      if (wsRef.current === ws) wsRef.current = null;
    };
    return () => {
      ws.close();
      if (wsRef.current === ws) wsRef.current = null;
    };
  }, [slug, accessToken, meUsername, onToast]);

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

  const startUpload = async (file: File) => {
    if (!roomId || !slug) {
      onToast('Open a room before attaching files.');
      return null;
    }
    const key = ++uploadKeyRef.current;
    const isImage = file.type.startsWith('image/');
    setUploads((prev) => [...prev, { key, name: file.name, progress: 0, note: 'Hashing file…', done: false, failed: false }]);
    try {
      const res = await uploadFile(file, roomId, {
        onChecking: (f) =>
          setUploads((prev) =>
            prev.map((u) => (u.key === key ? { ...u, progress: f, note: 'Hashing file…' } : u))
          ),
        onUploadSession: ({ partSize }) =>
          setUploads((prev) =>
            prev.map((u) =>
              u.key === key
                ? { ...u, note: `Uploading in ${Math.max(1, Math.round(partSize / 1024 / 1024))} MB parts…` }
                : u
            )
          ),
        onProgress: (f) =>
          setUploads((prev) => prev.map((u) => (u.key === key ? { ...u, progress: f } : u))),
      });
      setUploads((prev) =>
        prev.map((u) =>
          u.key === key
            ? {
                ...u,
                progress: 1,
                done: true,
                uploadId: res.uploadId,
                note: res.dedup ? 'Already stored. Attached without re-uploading' : 'Uploaded',
              }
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

  const onFiles = (list: FileList | null) => {
    Array.from(list ?? []).forEach((f) => void startUpload(f));
  };

  type PendingAtt = { upload_id: number; name: string; mime: string; kind: 'file' | 'image' };

  const deliver = (text: string, attachments: PendingAtt[]): boolean => {
    if (!text && attachments.length === 0) return false;
    const ws = wsRef.current;
    if (!ws || ws.readyState !== WebSocket.OPEN) {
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
    ws.send(
      JSON.stringify({
        type: 'message',
        message: text,
        client_message_id: clientId,
        attachments: attachments.map((a) => ({ upload_id: a.upload_id, name: a.name })),
      })
    );
    return true;
  };

  const sendMessage = () => {
    const text = input.trim();
    const attachments = pendingRef.current;
    if (!text && attachments.length === 0) return;
    if (!deliver(text, attachments)) return;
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
      if (!deliver('', [att])) {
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

  const toggleReaction = (m: VM) => {
    if (m.id <= 0) return;
    const ws = wsRef.current;
    if (!ws || ws.readyState !== WebSocket.OPEN) return;
    const mine = m.reactions.some((r) => r.username === meUsername && r.emoji === '❤️');
    setMessages((prev) =>
      prev.map((msg) =>
        msg.id !== m.id
          ? msg
          : {
              ...msg,
              reactions: mine
                ? msg.reactions.filter((r) => !(r.username === meUsername && r.emoji === '❤️'))
                : [...msg.reactions, { emoji: '❤️', username: meUsername }],
            }
      )
    );
    ws.send(JSON.stringify({ type: 'reaction', message_id: m.id, emoji: '❤️' }));
  };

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
    const audioAtts = m.attachments.filter((a) => (a.mime ?? '').startsWith('audio/'));
    const otherAtts = m.attachments.filter((a) => !(a.mime ?? '').startsWith('audio/'));
    const time = fmtTime(m.timestamp);
    const label = mine ? (m.pending ? 'Sending…' : `Sent · ${time}`) : `${m.sender_username} · ${time}`;
    const badge = m.reactions.length > 0 ? m.reactions[0].emoji : null;

    return (
      <div key={`${m.id}-${m.clientId ?? ''}`} className={`m${mine ? ' me' : ''}`}>
        {m.content ? (
          <>
            <div className="b" onClick={() => toggleReaction(m)}>
              {m.content}
              {otherAtts.map((a) => (
                <FileAttachment key={a.id} attachment={a} />
              ))}
            </div>
            {badge ? (
              <span className="rx" aria-label={`Reacted with ${badge}`}>
                {badge}
                {m.reactions.length > 1 ? ` ${m.reactions.length}` : ''}
              </span>
            ) : null}
          </>
        ) : otherAtts.length > 0 ? (
          <div className="b">
            {otherAtts.map((a) => (
              <FileAttachment key={a.id} attachment={a} />
            ))}
          </div>
        ) : null}
        {audioAtts.map((a) => (
          <React.Fragment key={a.id}>
            <VoiceNote attachment={a} />
          </React.Fragment>
        ))}
        <div className="t">{label}</div>
      </div>
    );
  };

  const typingLabel = typingUsers[0];

  return (
    <>
      <div className="msgs" id="msgs" aria-live="polite" ref={msgsRef} onScroll={() => void loadOlder()}>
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
                    <span>{u.name}</span>
                    <span className="pc">{Math.round(u.progress * 100)}%</span>
                  </div>
                  <div className="bar">
                    <i style={{ width: `${Math.round(u.progress * 100)}%` }} />
                  </div>
                  <div className="mu nt" style={{ marginTop: 7 }}>
                    {u.note}
                  </div>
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
        onSubmit={(e) => {
          e.preventDefault();
          sendMessage();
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
              <span className="mu" style={{ marginLeft: 'auto' }}>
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
    </>
  );
}
