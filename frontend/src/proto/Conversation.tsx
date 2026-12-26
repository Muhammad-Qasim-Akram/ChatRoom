import React, { useCallback, useEffect, useRef, useState } from 'react';
import { refreshAccessToken } from '../auth/session';
import { tokenStore } from '../auth/tokenStore';
import { deleteMessage, getMessages, getRoom, markRead, translateMessage } from '../api/chat';
import { isWsTicketAuthenticationFailure, requestWsTicket } from '../api/wsTicket';
import { compressImage, compressVideo, fetchDownloadBlob, getDownloadUrl, getThumbnailUrl, saveBlobAs, saveBlobWithPicker, uploadFile } from '../api/files';
import { parseUtc } from '../utils/time';
import { emojiOnlyGraphemes, splitEmojiRuns } from '../utils/emoji';
import { Avatar } from './Avatar';
import type { AttachmentDto, MessageDto, RoomMemberDto } from '../types';
import { isAssistantUsername, onlineBadge } from './assistantIdentity';
import { MarkdownBody, toPlainText } from './AiMessage';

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
  seen?: boolean;
  reactions: { emoji: string; username: string }[];
  attachments: VMAttachment[];
  reply_to_id?: number | null;
  reply_to_sender?: string | null;
  reply_to_content?: string | null;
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
  previewUrl?: string;
}

interface FlySpec {
  rect: DOMRect;
  node?: HTMLElement;
  text?: string;
  delay: number;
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

const REC_BARS = 36;
const REC_PEAKS: number[] = Array.from({ length: REC_BARS }, (_, i) => {
  const v = (0.35 + 0.65 * Math.abs(Math.sin(i * 1.7))) * (0.6 + 0.4 * Math.sin(i * 0.31));
  return Math.max(14, Math.round(Math.min(1, v) * 100));
});

function uploadIcon(mime: string | undefined) {
  if (mime?.startsWith('image/')) {
    return (
      <svg viewBox="0 0 24 24" aria-hidden="true">
        <rect x="3" y="5" width="18" height="14" rx="2" />
        <circle cx="8.5" cy="10" r="1.6" />
        <path d="M4 18l5-5 3 3 3-3 5 5" />
      </svg>
    );
  }
  if (mime?.startsWith('video/')) {
    return (
      <svg viewBox="0 0 24 24" aria-hidden="true">
        <rect x="3" y="5" width="18" height="14" rx="3" />
        <path d="M10 9.5v5l4.5-2.5z" />
      </svg>
    );
  }
  if (mime?.startsWith('audio/')) {
    return (
      <svg viewBox="0 0 24 24" aria-hidden="true">
        <path d="M9 18V6l10-2v11" />
        <circle cx="6.5" cy="18" r="2.5" />
        <circle cx="16.5" cy="15" r="2.5" />
      </svg>
    );
  }
  return (
    <svg viewBox="0 0 24 24" aria-hidden="true">
      <path d="M7 3h7l4 4v14H7z" />
      <path d="M14 3v4h4" />
    </svg>
  );
}

function compWaveHeights(name: string): number[] {
  let seed = 0;
  for (let i = 0; i < name.length; i += 1) seed += name.charCodeAt(i) * (i + 3);
  return Array.from({ length: 28 }, (_, i) => {
    const v = (0.3 + 0.7 * Math.abs(Math.sin(i * 1.7 + seed * 0.37))) * (0.55 + 0.45 * Math.sin(i * 0.31 + seed));
    return Math.round(Math.max(0.18, Math.min(1, v)) * 100);
  });
}

interface ConversationProps {
  slug: string | null;
  roomId: number | null;
  roomName: string;
  meUsername: string;
  onToast: (text: string) => void;
  onReadUpTo: (slug: string, upToId: number) => void;
  onProfileClick?: (username: string) => void;
  autoDownloadMedia?: boolean;
  blockedUsers?: string[];
  peerUsername?: string | null;
  members?: RoomMemberDto[];
}

function fmtTime(ts: string): string {
  const d = parseUtc(ts);
  return d ? d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' }) : '';
}

function dayKeyOf(ts: string): string {
  const d = parseUtc(ts);
  if (!d) return '';
  return `${d.getFullYear()}-${d.getMonth()}-${d.getDate()}`;
}

function dayLabelOf(ts: string): string {
  const d = parseUtc(ts);
  if (!d) return '';
  const startOf = (x: Date) => new Date(x.getFullYear(), x.getMonth(), x.getDate());
  const today = startOf(new Date()).getTime();
  const day = startOf(d).getTime();
  if (day === today) return 'Today';
  if (day === today - 86400000) return 'Yesterday';
  return d.toLocaleDateString([], {
    month: 'short',
    day: 'numeric',
    year: d.getFullYear() === new Date().getFullYear() ? undefined : 'numeric',
  });
}

function renderContent(text: string) {
  return splitEmojiRuns(text).map((run, i) =>
    run.emoji ? (
      <span key={i} className="em">
        {run.text}
      </span>
    ) : (
      <React.Fragment key={i}>{run.text}</React.Fragment>
    )
  );
}

const REACT_EMOJIS = ['❤️', '👍', '😂', '😮', '😢', '🙏'];

const TRANSLATE_LANGS = ['ur', 'hi', 'pa'] as const;
type TranslateLang = (typeof TRANSLATE_LANGS)[number];
const TRANSLATE_LABELS: Record<TranslateLang, string> = { ur: 'Urdu', hi: 'Hindi', pa: 'Punjabi' };

interface TranslationVM {
  texts: Partial<Record<TranslateLang, string>>;
  lang: TranslateLang | null;
  loading: TranslateLang | null;
  error: string | null;
}

// One message can be read aloud at a time using the browser speech synthesis.
function useSpeech() {
  const [speakingId, setSpeakingId] = useState<number | null>(null);
  useEffect(() => () => window.speechSynthesis?.cancel(), []);
  const toggle = (id: number, text: string) => {
    const ss = window.speechSynthesis;
    if (!ss) return false;
    if (speakingId === id) {
      ss.cancel();
      setSpeakingId(null);
      return true;
    }
    ss.cancel();
    setSpeakingId(id);
    const u = new SpeechSynthesisUtterance(toPlainText(text));
    const done = () => setSpeakingId((cur) => (cur === id ? null : cur));
    u.onend = done;
    u.onerror = done;
    ss.speak(u);
    return true;
  };
  return { speakingId, toggle };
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
    sender_avatar_url: m.sender_avatar_url ?? '',
    content: m.content ?? '',
    timestamp: m.timestamp,
    seen: !!m.seen,
    reactions: (m.reactions ?? []).map((r) => ({ emoji: r.emoji, username: r.username })),
    attachments: (m.attachments ?? []).map((a) => ({ ...a })),
    reply_to_id: m.reply_to_id ?? null,
    reply_to_sender: m.reply_to_sender ?? null,
    reply_to_content: m.reply_to_content ?? null,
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

const VOICE_SPEEDS = [1, 1.5, 2];
const VOICE_RING_C = 2 * Math.PI * 21;
const VOICE_CALM =
  typeof window !== 'undefined' && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
let activeVoice: { pause: () => void } | null = null;

function VoiceNote({ attachment, autoDownload = true, clockLabel, seenWord }: { attachment: VMAttachment; autoDownload?: boolean; clockLabel?: string; seenWord?: boolean }) {
  const noun = attachment.kind === 'voice' ? 'voice message' : 'audio file';
  const peaks = React.useMemo<number[]>(() => {
    const wave = (attachment.meta?.waveform ?? []).filter((v) => Number.isFinite(v));
    const bars = 40;
    if (wave.length >= 8) {
      return Array.from({ length: bars }, (_, i) => {
        const s = Math.floor((i * wave.length) / bars);
        const e = Math.max(s + 1, Math.floor(((i + 1) * wave.length) / bars));
        let sum = 0;
        for (let j = s; j < e; j += 1) sum += wave[j];
        return Math.max(0, Math.min(255, Math.round(sum / (e - s))));
      });
    }
    return Array.from({ length: bars }, (_, i) => {
      const v =
        (0.3 + 0.7 * Math.abs(Math.sin(i * 1.7 + attachment.id * 0.37))) *
        (0.55 + 0.45 * Math.sin(i * 0.31 + attachment.id));
      return Math.round(Math.max(0.06, Math.min(1, v)) * 255);
    });
  }, [attachment.id, attachment.meta]);

  const audioRef = useRef<HTMLAudioElement | null>(null);
  const urlRef = useRef<string | null>(null);
  const abortRef = useRef<AbortController | null>(null);
  const waveElRef = useRef<HTMLDivElement | null>(null);
  const barRefs = useRef<(HTMLElement | null)[]>([]);
  const ctxRef = useRef<AudioContext | null>(null);
  const anRef = useRef<AnalyserNode | null>(null);
  const ampBufRef = useRef<Uint8Array<ArrayBuffer> | null>(null);
  const boundRef = useRef<HTMLAudioElement | null>(null);
  const rafRef = useRef(0);
  const pulseRef = useRef(-1);
  const apiRef = useRef<{ pause: () => void }>({ pause: () => undefined });
  const posRef = useRef(0);
  const dlRef = useRef(0);
  const durationRef = useRef(attachment.meta?.duration_ms ? attachment.meta.duration_ms / 1000 : 0);
  const playingRef = useRef(false);
  const scrubRef = useRef(false);
  const wantPlayRef = useRef(false);
  const speedIdxRef = useRef(0);
  const peaksRef = useRef(peaks);
  peaksRef.current = peaks;

  const [dl, setDl] = useState(0);
  const [pos, setPos] = useState(0);
  const [done, setDone] = useState(false);
  const [failed, setFailed] = useState(false);
  const [playing, setPlaying] = useState(false);
  const [scrub, setScrub] = useState(false);
  const [wantPlay, setWantPlay] = useState(false);
  const [speedIdx, setSpeedIdx] = useState(0);
  const [duration, setDuration] = useState(durationRef.current);
  const [tipFrac, setTipFrac] = useState(0);
  const [srText, setSrText] = useState('');

  const setPosBoth = (f: number) => {
    posRef.current = f;
    setPos(f);
  };
  const setDlBoth = (f: number) => {
    dlRef.current = f;
    setDl(f);
  };
  const setDurationBoth = (d: number) => {
    durationRef.current = d;
    setDuration(d);
  };
  const setPlayingBoth = (v: boolean) => {
    playingRef.current = v;
    setPlaying(v);
  };
  const setScrubBoth = (v: boolean) => {
    scrubRef.current = v;
    setScrub(v);
  };
  const setWantPlayBoth = (v: boolean) => {
    wantPlayRef.current = v;
    setWantPlay(v);
  };

  function pauseInternal() {
    audioRef.current?.pause();
    setPlayingBoth(false);
    cancelAnimationFrame(rafRef.current);
    if (pulseRef.current >= 0) {
      const prev = barRefs.current[pulseRef.current];
      if (prev) prev.style.transform = '';
      pulseRef.current = -1;
    }
  }
  apiRef.current.pause = pauseInternal;

  function ensureElement(): HTMLAudioElement {
    if (!audioRef.current) {
      const a = new Audio();
      a.preload = 'auto';
      a.onended = () => {
        pauseInternal();
        setPosBoth(0);
        a.currentTime = 0;
      };
      a.onloadedmetadata = () => {
        if (Number.isFinite(a.duration) && a.duration > 0) {
          setDurationBoth(a.duration);
        } else {
          // MediaRecorder webm reports Infinity until the real end is
          // seeked to; jumping far past it forces durationchange.
          a.currentTime = 1e7;
        }
      };
      a.ondurationchange = () => {
        if (Number.isFinite(a.duration) && a.duration > 0) setDurationBoth(a.duration);
      };
      a.onerror = () => {
        if (urlRef.current) setFailed(true);
      };
      audioRef.current = a;
    }
    return audioRef.current;
  }

  function startLoop() {
    cancelAnimationFrame(rafRef.current);
    const tick = () => {
      rafRef.current = requestAnimationFrame(tick);
      const audio = audioRef.current;
      if (!audio || !playingRef.current) return;
      if (!scrubRef.current && Number.isFinite(audio.duration) && audio.duration > 0) {
        setPosBoth(Math.min(1, audio.currentTime / audio.duration));
      }
      const an = anRef.current;
      if (an && !VOICE_CALM) {
        if (!ampBufRef.current) ampBufRef.current = new Uint8Array(an.fftSize);
        const buf = ampBufRef.current;
        an.getByteTimeDomainData(buf);
        let s = 0;
        for (let j = 0; j < buf.length; j += 1) {
          const dv = (buf[j] - 128) / 128;
          s += dv * dv;
        }
        const amp = Math.sqrt(s / buf.length);
        const idx = Math.floor(posRef.current * peaksRef.current.length);
        if (pulseRef.current >= 0 && pulseRef.current !== idx) {
          const prev = barRefs.current[pulseRef.current];
          if (prev) prev.style.transform = '';
        }
        const bar = barRefs.current[idx];
        if (bar) {
          bar.style.transform = `scaleY(${1 + Math.min(1, amp * 3) * 0.7})`;
          pulseRef.current = idx;
        }
      }
    };
    rafRef.current = requestAnimationFrame(tick);
  }

  async function playInternal() {
    const audio = ensureElement();
    if (activeVoice && activeVoice !== apiRef.current) activeVoice.pause();
    activeVoice = apiRef.current;
    try {
      if (!ctxRef.current) {
        const AC =
          window.AudioContext ||
          (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
        if (AC) {
          ctxRef.current = new AC();
          anRef.current = ctxRef.current.createAnalyser();
          anRef.current.fftSize = 256;
          anRef.current.connect(ctxRef.current.destination);
        }
      }
      if (ctxRef.current && anRef.current && boundRef.current !== audio) {
        const src = ctxRef.current.createMediaElementSource(audio);
        src.connect(anRef.current);
        boundRef.current = audio;
      }
      await ctxRef.current?.resume();
    } catch {
      // Play without the analyser if WebAudio is unavailable.
    }
    audio.playbackRate = VOICE_SPEEDS[speedIdxRef.current];
    if (posRef.current >= 0.999) setPosBoth(0);
    const d = Number.isFinite(audio.duration) && audio.duration > 0 ? audio.duration : durationRef.current;
    audio.currentTime = posRef.current * d;
    try {
      await audio.play();
    } catch {
      setPlayingBoth(false);
      return;
    }
    setPlayingBoth(true);
    startLoop();
  }

  function startDownload() {
    abortRef.current?.abort();
    const ctrl = new AbortController();
    abortRef.current = ctrl;
    setFailed(false);
    setDone(false);
    setDlBoth(0);
    setPosBoth(0);
    audioRef.current?.pause();
    setPlayingBoth(false);
    void (async () => {
      try {
        const res = await getDownloadUrl(attachment.id);
        const resp = await fetch(res.url, { signal: ctrl.signal });
        if (!resp.ok || !resp.body) throw new Error(`Download failed (${resp.status})`);
        const total = Number(resp.headers.get('Content-Length') ?? attachment.size ?? 0);
        const reader = resp.body.getReader();
        const chunks: Uint8Array<ArrayBuffer>[] = [];
        let received = 0;
        let saidQ = 0;
        for (;;) {
          const { done: end, value } = await reader.read();
          if (end) break;
          const copy = new Uint8Array(value.length);
          copy.set(value);
          chunks.push(copy);
          received += value.length;
          if (total > 0) {
            const f = Math.min(1, received / total);
            setDlBoth(f);
            const q = Math.floor(f * 4);
            if (q > saidQ) {
              saidQ = q;
              setSrText(q < 4 ? `Downloading ${q * 25}%` : `${noun} ready`);
            }
          } else {
            setDlBoth(0.5);
          }
        }
        const blob = new Blob(chunks, { type: attachment.mime || 'audio/webm' });
        if (urlRef.current) URL.revokeObjectURL(urlRef.current);
        urlRef.current = URL.createObjectURL(blob);
        ensureElement().src = urlRef.current;
        setDlBoth(1);
        setDone(true);
        setSrText(`${noun} ready`);
        if (wantPlayRef.current) {
          setWantPlayBoth(false);
          void playInternal();
        }
      } catch {
        if (ctrl.signal.aborted) return;
        setFailed(true);
      }
    })();
  }

  const seekTo = (fraction: number) => {
    const clamped = Math.max(0, Math.min(fraction, dlRef.current));
    setPosBoth(clamped);
    const audio = audioRef.current;
    const d =
      audio && Number.isFinite(audio.duration) && audio.duration > 0
        ? audio.duration
        : durationRef.current;
    if (audio && d > 0) audio.currentTime = clamped * d;
  };

  const seekFromClientX = (clientX: number) => {
    const el = waveElRef.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    if (rect.width <= 0) return;
    const f = Math.max(0, Math.min((clientX - rect.left) / rect.width, dlRef.current));
    setTipFrac(f);
    seekTo(f);
  };

  const onPlayButton = () => {
    if (attachment.id <= 0) return;
    if (failed) {
      startDownload();
      return;
    }
    if (!done) {
      const v = !wantPlayRef.current;
      setWantPlayBoth(v);
      if (v && dlRef.current <= 0) startDownload();
      return;
    }
    if (playingRef.current) pauseInternal();
    else void playInternal();
  };

  const onWaveKeyDown = (e: React.KeyboardEvent) => {
    const d = durationRef.current;
    let f: number | null = null;
    if (e.key === 'ArrowRight') f = posRef.current + (d > 0 ? 5 / d : 0.05);
    else if (e.key === 'ArrowLeft') f = posRef.current - (d > 0 ? 5 / d : 0.05);
    else if (e.key === 'Home') f = 0;
    else if (e.key === 'End') f = dlRef.current;
    else if (e.key === ' ' || e.key === 'Enter') {
      e.preventDefault();
      onPlayButton();
      return;
    }
    if (f === null) return;
    e.preventDefault();
    seekTo(f);
  };

  const onSpeedClick = (e: React.MouseEvent) => {
    e.stopPropagation();
    const next = (speedIdxRef.current + 1) % VOICE_SPEEDS.length;
    speedIdxRef.current = next;
    setSpeedIdx(next);
    if (audioRef.current) audioRef.current.playbackRate = VOICE_SPEEDS[next];
  };

  useEffect(() => {
    if (autoDownload && attachment.id > 0) startDownload();
  }, [autoDownload, attachment.id]);

  useEffect(
    () => () => {
      abortRef.current?.abort();
      cancelAnimationFrame(rafRef.current);
      audioRef.current?.pause();
      if (urlRef.current) URL.revokeObjectURL(urlRef.current);
      if (activeVoice === apiRef.current) activeVoice = null;
    },
    []
  );

  const rootLabel =
    failed ? 'Download failed. Retry' : playing ? `Pause ${noun}` : `Play ${noun}, ${fmtDuration(duration)}`;
  const timeLabel = fmtDuration((1 - pos) * duration);
  const barCount = peaks.length;

  return (
    <div
      className={`vn${done && !failed ? ' done' : ''}${failed ? ' err' : ''}${scrub ? ' scrub' : ''}${
        wantPlay && !done ? ' queued' : ''
      }`}
      role="group"
      aria-label={`${noun[0].toUpperCase()}${noun.slice(1)}, ${fmtDuration(duration)}`}
    >
      <div className="rw">
        <svg className="ring" viewBox="0 0 48 48" aria-hidden="true">
          <circle className="trk" cx="24" cy="24" r="21" />
          <circle
            className="prg"
            cx="24"
            cy="24"
            r="21"
            strokeDasharray={VOICE_RING_C}
            strokeDashoffset={VOICE_RING_C * (1 - dl)}
          />
        </svg>
        <button type="button" className="vb" aria-label={rootLabel} onClick={onPlayButton}>
          <svg viewBox="0 0 24 24" aria-hidden="true">
            {failed ? (
              <path
                d="M20 12a8 8 0 1 1-2.4-5.7M20 4v5h-5"
                fill="none"
                stroke="currentColor"
                strokeWidth="2.2"
                strokeLinecap="round"
                strokeLinejoin="round"
              />
            ) : playing ? (
              <path d="M8 6h3.2v12H8zM12.8 6H16v12h-3.2z" />
            ) : (
              <path d="M9 6.5v11l9-5.5z" />
            )}
          </svg>
        </button>
      </div>
      <div className="mid">
        <div
          ref={waveElRef}
          className="wv"
          role="slider"
          tabIndex={0}
          aria-label={`Seek ${noun}`}
          aria-valuemin={0}
          aria-valuemax={Math.round(duration)}
          aria-valuenow={Math.round(pos * duration)}
          aria-valuetext={`${fmtDuration(pos * duration)} of ${fmtDuration(duration)}`}
          onPointerDown={(e) => {
            setScrubBoth(true);
            e.currentTarget.setPointerCapture(e.pointerId);
            seekFromClientX(e.clientX);
          }}
          onPointerMove={(e) => {
            if (scrubRef.current) seekFromClientX(e.clientX);
          }}
          onPointerUp={() => setScrubBoth(false)}
          onPointerCancel={() => setScrubBoth(false)}
          onKeyDown={onWaveKeyDown}
        >
          {peaks.map((v, i) => {
            const cls = i < Math.floor(pos * barCount) ? 'p' : i < Math.floor(dl * barCount) ? 'd' : '';
            return (
              <i
                key={i}
                ref={(el) => {
                  barRefs.current[i] = el;
                }}
                className={cls}
                style={{ '--h': `${Math.max(12, (v / 255) * 100)}%` } as React.CSSProperties}
              />
            );
          })}
          <span className="head" style={{ left: `${pos * 100}%` }} />
          <span className="tip" style={{ left: `${tipFrac * 100}%` }}>
            {fmtDuration(tipFrac * duration)}
          </span>
        </div>
        <div className="vrow">
          <span className="tm">{timeLabel}</span>
          {seenWord ? <span className="seenword">Seen</span> : null}
          {clockLabel ? <span className="vntime">{clockLabel}</span> : null}
          <button
            type="button"
            className="sp"
            aria-label={`Playback speed ${VOICE_SPEEDS[speedIdx]}×`}
            onClick={onSpeedClick}
          >
            {VOICE_SPEEDS[speedIdx]}×
          </button>
          <span className="sr" aria-live="polite">
            {srText}
          </span>
        </div>
      </div>
    </div>
  );
}

const DownloadIcon = (
  <svg viewBox="0 0 24 24" aria-hidden="true">
    <path d="M12 4v11m0 0l-4-4m4 4l4-4M4.5 19.5h15" />
  </svg>
);
const SaveIcon = (
  <svg viewBox="0 0 24 24" aria-hidden="true">
    <path d="M7 4h10v16l-5-3.6L7 20z" />
  </svg>
);

function FileAttachment({ attachment, autoDownload = true }: { attachment: VMAttachment; autoDownload?: boolean }) {
  const [thumb, setThumb] = useState<string | null>(null);
  const [mediaSrc, setMediaSrc] = useState<string | null>(null);
  const [downloading, setDownloading] = useState(false);
  const srcRetryRef = useRef(false);
  const objectUrlRef = useRef<string | null>(null);
  const mime = attachment.mime ?? '';
  const isImage = attachment.kind === 'image' || mime.startsWith('image/');
  const isVideo = mime.startsWith('video/');
  const isAudio = mime.startsWith('audio/');

  const setRemoteSrc = (url: string) => {
    if (objectUrlRef.current) {
      URL.revokeObjectURL(objectUrlRef.current);
      objectUrlRef.current = null;
    }
    setMediaSrc(url);
  };

  const setBlobSrc = (url: string) => {
    if (objectUrlRef.current && objectUrlRef.current !== url) URL.revokeObjectURL(objectUrlRef.current);
    objectUrlRef.current = url;
    setMediaSrc(url);
  };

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
    if (!autoDownload || (!isVideo && !isAudio) || attachment.id <= 0) return;
    let cancelled = false;
    getDownloadUrl(attachment.id)
      .then((res) => {
        if (!cancelled) setRemoteSrc(res.url);
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [attachment.id, isVideo, isAudio, autoDownload]);

  useEffect(() => {
    return () => {
      const url = objectUrlRef.current;
      if (url) URL.revokeObjectURL(url);
      objectUrlRef.current = null;
    };
  }, []);

  const open = () => {
    if (attachment.id <= 0) return;
    getDownloadUrl(attachment.id)
      .then((res) => window.open(res.url, '_blank', 'noopener'))
      .catch(() => undefined);
  };

  // Presigned URLs expire after a few minutes; refresh the src once on error
  // so long-open rooms keep playing instead of showing a dead player.
  const refreshMediaSrc = () => {
    if (srcRetryRef.current || attachment.id <= 0) return;
    if (mediaSrc && mediaSrc.startsWith('blob:')) return;
    srcRetryRef.current = true;
    getDownloadUrl(attachment.id)
      .then((res) => setMediaSrc(res.url))
      .catch(() => undefined);
  };

  const fetchIntoPlayer = async () => {
    if (attachment.id <= 0 || downloading) return;
    setDownloading(true);
    try {
      const blob = await fetchDownloadBlob(attachment.id);
      saveBlobAs(blob, attachment.name);
      setBlobSrc(URL.createObjectURL(blob));
    } catch {
      try {
        const res = await getDownloadUrl(attachment.id);
        setRemoteSrc(res.url);
      } catch {
        // Best effort only.
      }
    } finally {
      setDownloading(false);
    }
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
        <div className="vidwrap">
          <video
            src={mediaSrc}
            controls
            preload="metadata"
            playsInline
            onClick={(e) => e.stopPropagation()}
            onError={refreshMediaSrc}
          />
          <span className="vidtools">
            <button
              type="button"
              className="vidbtn"
              aria-label="Save video"
              title="Save video"
              disabled={attachment.id <= 0}
              onClick={(e) => {
                e.stopPropagation();
                void saveAttachment(attachment);
              }}
            >
              {SaveIcon}
            </button>
          </span>
        </div>
      ) : null}
      {isVideo && !mediaSrc && !autoDownload ? (
        <div className="vidplaceholder">
          <button
            type="button"
            className="vidbtn big"
            aria-label="Download video"
            title="Download video"
            disabled={downloading || attachment.id <= 0}
            onClick={(e) => {
              e.stopPropagation();
              void fetchIntoPlayer();
            }}
          >
            {DownloadIcon}
          </button>
          <span className="vidnm">{attachment.name}</span>
        </div>
      ) : null}
      {isAudio && mediaSrc ? (
        <audio
          src={mediaSrc}
          controls
          preload="metadata"
          onClick={(e) => e.stopPropagation()}
          onError={refreshMediaSrc}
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
      {!isVideo ? (
        isAudio && !mediaSrc ? (
          <span className="attbtns">
            <button
              type="button"
              className="ib"
              aria-label={downloading ? 'Downloading audio' : 'Download audio'}
              title={downloading ? 'Downloading…' : 'Download'}
              disabled={downloading || attachment.id <= 0}
              onClick={(e) => {
                e.stopPropagation();
                void fetchIntoPlayer();
              }}
            >
              {DownloadIcon}
            </button>
          </span>
        ) : (
          <span className="attbtns">
            <button
              type="button"
              className="ib"
              aria-label={`Download ${attachment.name}`}
              title="Download"
              disabled={attachment.id <= 0}
              onClick={(e) => {
                e.stopPropagation();
                void downloadAttachment(attachment);
              }}
            >
              {DownloadIcon}
            </button>
            <button
              type="button"
              className="ib"
              aria-label={`Save ${attachment.name}`}
              title="Save"
              disabled={attachment.id <= 0}
              onClick={(e) => {
                e.stopPropagation();
                void saveAttachment(attachment);
              }}
            >
              {SaveIcon}
            </button>
          </span>
        )
      ) : null}
    </div>
  );
}

function TranslateButton({ tr, onOpen }: { tr: TranslationVM | undefined; onOpen: (e: React.MouseEvent<HTMLButtonElement>) => void }) {
  const loading = tr?.loading ?? null;
  const active = tr?.lang ?? null;
  return (
    <button
      type="button"
      className={`acticon${active ? ' on' : ''}`}
      aria-label={active ? `Translate: ${TRANSLATE_LABELS[active]}` : 'Translate reply'}
      title={active ? `Translate: ${TRANSLATE_LABELS[active]}` : 'Translate reply'}
      onClick={(e) => {
        e.stopPropagation();
        onOpen(e);
      }}
    >
      {loading ? (
        <span className="eq" aria-hidden="true"><i /><i /><i /></span>
      ) : (
        <svg className="cr-i" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round">
          <circle cx="12" cy="12" r="9" />
          <path d="M3 12h18M12 3c2.5 2.5 3.8 5.6 3.8 9S14.5 18.5 12 21c-2.5-2.5-3.8-5.6-3.8-9S9.5 5.5 12 3z" />
        </svg>
      )}
    </button>
  );
}

export default function Conversation({ slug, roomId, roomName, meUsername, onToast, onReadUpTo, onProfileClick, autoDownloadMedia = true, blockedUsers = [], peerUsername = null, members = [] }: ConversationProps) {
  const [remoteBlocked, setRemoteBlocked] = useState(false);
  const [messages, setMessages] = useState<VM[]>([]);
  const [loading, setLoading] = useState(true);
  const [input, setInput] = useState('');
  const [mentionQuery, setMentionQuery] = useState<string | null>(null);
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
  const [pickerOpen, setPickerOpen] = useState(false);
  const emojiHostRef = useRef<HTMLDivElement | null>(null);
  const pickerLoadedRef = useRef(false);
  const insertEmojiRef = useRef<(emoji: string) => void>(() => undefined);
  const longPressTimerRef = useRef<number | undefined>(undefined);
  const longPressFiredRef = useRef(false);
  const speech = useSpeech();
  const [copiedId, setCopiedId] = useState<number | null>(null);
  const [translations, setTranslations] = useState<Record<number, TranslationVM>>({});
  const [replyTo, setReplyTo] = useState<VM | null>(null);
  // Blocking is enforced "either way" server-side. We know who *I* blocked from
  // blockedUsers; if a send is rejected with `cannot_send` the pair is blocked
  // (possibly they blocked me), so we surface a read-only state either way.
  const blockedByMe = !!peerUsername && blockedUsers.includes(peerUsername);
  const contactBlocked = blockedByMe || remoteBlocked;

  useEffect(() => {
    setRemoteBlocked(false);
  }, [slug, roomId]);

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
  const compRef = useRef<HTMLFormElement | null>(null);
  const taRef = useRef<HTMLTextAreaElement | null>(null);
  const previewUrlRef = useRef<Map<number, string>>(new Map());
  const recBarRefs = useRef<(HTMLElement | null)[]>([]);
  const recRafRef = useRef(0);
  const recCtxRef = useRef<AudioContext | null>(null);
  const recAnRef = useRef<AnalyserNode | null>(null);
  const recFreqRef = useRef<Uint8Array<ArrayBuffer> | null>(null);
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
    setTranslations({});
    setTmenu(null);
    setPickerOpen(false);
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
      previewUrlRef.current.forEach((url) => URL.revokeObjectURL(url));
      previewUrlRef.current.clear();
    };
  }, [slug, scrollBottom]);

  const wsGenRef = useRef(0);
  const wsReconnectTimerRef = useRef<number | undefined>(undefined);
  const wsPingRef = useRef<number | undefined>(undefined);
  const wsConnectPromiseRef = useRef<Promise<boolean> | null>(null);
  const wsResolveRef = useRef<((ok: boolean) => void) | null>(null);
  const wsReauthPendingRef = useRef(false);
  const wsReconnectAttemptsRef = useRef(0);
  const wsAuthBlockedRef = useRef(false);
  const startConnectionRef = useRef<() => Promise<boolean>>(async () => false);

  const scheduleWsReconnect = useCallback(() => {
    if (wsAuthBlockedRef.current) return;
    window.clearTimeout(wsReconnectTimerRef.current);
    const delay = Math.min(30000, 1000 * 2 ** Math.min(wsReconnectAttemptsRef.current, 5));
    wsReconnectAttemptsRef.current += 1;
    const jittered = Math.round(delay * (0.8 + Math.random() * 0.4));
    wsReconnectTimerRef.current = window.setTimeout(() => {
      void startConnectionRef.current();
    }, jittered);
  }, []);

  const startConnection = useCallback((): Promise<boolean> => {
    const existing = wsRef.current;
    if (existing && existing.readyState === WebSocket.OPEN) return Promise.resolve(true);
    if (wsConnectPromiseRef.current) {
      return wsConnectPromiseRef.current;
    }
    if (!slug || wsAuthBlockedRef.current) return Promise.resolve(false);
    const gen = ++wsGenRef.current;
    let settleAttempt!: (ok: boolean) => void;
    const promise = new Promise<boolean>((resolve) => {
      settleAttempt = resolve;
    });
    wsResolveRef.current = settleAttempt;
    wsConnectPromiseRef.current = promise;
    const resolveConnection = (ok: boolean) => {
      settleAttempt(ok);
      if (wsConnectPromiseRef.current === promise) {
        wsResolveRef.current = null;
        wsConnectPromiseRef.current = null;
      }
    };

    void (async () => {
      try {
        const ticket = await requestWsTicket('chat', { roomSlug: slug });
        if (gen !== wsGenRef.current) {
          resolveConnection(false);
          return;
        }
        const wsUrl = process.env.REACT_APP_WS_URL || 'ws://localhost:5086';
        const ws = new WebSocket(`${wsUrl}/ws/chat/${slug}/?ticket=${encodeURIComponent(ticket)}`);
        wsRef.current = ws;
        ws.onopen = () => {
          if (gen === wsGenRef.current) {
            resolveConnection(true);
            wsReconnectAttemptsRef.current = 0;
            wsReauthPendingRef.current = false;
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
        if (wsReauthPendingRef.current) return;
        wsReauthPendingRef.current = true;
        void refreshAccessToken(tokenStore.getAccess())
          .then(() => requestWsTicket('chat', { roomSlug: slug }))
          .then((reauthTicket) => {
            if (gen === wsGenRef.current && ws.readyState === WebSocket.OPEN) {
              ws.send(JSON.stringify({ type: 'reauth', ticket: reauthTicket }));
            }
          })
          .catch((error: unknown) => {
            if (gen === wsGenRef.current && ws === wsRef.current) {
              if (isWsTicketAuthenticationFailure(error) || !tokenStore.getAccess()) {
                wsAuthBlockedRef.current = true;
              }
              ws.close();
            }
          });
        return;
      }
      if (type === 'reauth_ok') {
        wsReauthPendingRef.current = false;
        return;
      }
      if (type === 'reauth_failed') {
        wsAuthBlockedRef.current = true;
        ws.close();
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
          seen: false,
          reactions: [],
          attachments: Array.isArray(data.attachments) ? (data.attachments as VMAttachment[]) : [],
          reply_to_id: typeof data.reply_to_id === 'number' ? data.reply_to_id : null,
          reply_to_sender: typeof data.reply_to_sender === 'string' ? data.reply_to_sender : null,
          reply_to_content: typeof data.reply_to_content === 'string' ? data.reply_to_content : null,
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
      } else if (type === 'messages_read') {
        const reader = typeof data.username === 'string' ? data.username : '';
        const upTo = typeof data.up_to_message_id === 'number' ? data.up_to_message_id : 0;
        if (!reader || reader === meUsername || upTo <= 0) return;
        setMessages((prev) =>
          prev.map((m) =>
            m.sender_username === meUsername && m.id > 0 && m.id <= upTo && !m.seen ? { ...m, seen: true } : m
          )
        );
      } else if (type === 'message_deleted') {
        const messageId = typeof data.message_id === 'number' ? data.message_id : 0;
        setMessages((prev) => prev.filter((m) => m.id !== messageId));
      } else if (type === 'voice_ready') {
        const messageId = typeof data.message_id === 'number' ? data.message_id : 0;
        const attachment = data.attachment as VMAttachment | undefined;
        if (messageId > 0 && attachment) {
          setMessages((prev) =>
            prev.map((m) =>
              m.id === messageId && !m.attachments.some((a) => a.id === attachment.id)
                ? { ...m, attachments: [...m.attachments, attachment] }
                : m
            )
          );
        }
      } else if (type === 'attachment_removed') {
        const attachmentId = typeof data.attachment_id === 'number' ? data.attachment_id : 0;
        setMessages((prev) =>
          prev.map((m) => ({ ...m, attachments: m.attachments.filter((a) => a.id !== attachmentId) }))
        );
      } else if (type === 'message_error') {
        const clientId = typeof data.client_message_id === 'string' ? data.client_message_id : undefined;
        if (data.code === 'cannot_send') {
          setRemoteBlocked(true);
          if (clientId) {
            const failed = sentAttachmentsRef.current[clientId];
            if (failed) {
              setPending((prev) => [...failed, ...prev]);
              delete sentAttachmentsRef.current[clientId];
            }
            setMessages((prev) => prev.filter((m) => m.clientId !== clientId));
          }
          onToast("You can't message this contact — they're blocked (or you blocked them).");
        } else if (clientId) {
          const failed = sentAttachmentsRef.current[clientId];
          if (failed) {
            setPending((prev) => [...failed, ...prev]);
            delete sentAttachmentsRef.current[clientId];
          }
          setMessages((prev) => prev.filter((m) => m.clientId !== clientId));
          onToast(
            data.code === 'too_many_attachments'
              ? 'Too many files in one message.'
              : 'One or more attached files are no longer available. Please attach them again.'
          );
        }
      }
        };
        ws.onerror = () => {
          if (gen === wsGenRef.current) settleAttempt(false);
        };
        ws.onclose = () => {
          window.clearInterval(wsPingRef.current);
          wsReauthPendingRef.current = false;
          if (wsRef.current === ws) wsRef.current = null;
          if (gen === wsGenRef.current) {
            resolveConnection(false);
            scheduleWsReconnect();
          }
        };
      } catch (error: unknown) {
        if (gen === wsGenRef.current) {
          resolveConnection(false);
          if (isWsTicketAuthenticationFailure(error)) {
            wsAuthBlockedRef.current = true;
          } else {
            scheduleWsReconnect();
          }
        }
      }
    })();
    return promise;
  }, [slug, meUsername, onToast, scheduleWsReconnect]);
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
    wsAuthBlockedRef.current = false;
    wsReconnectAttemptsRef.current = 0;
    void startConnection();
    return () => {
      wsGenRef.current += 1;
      wsAuthBlockedRef.current = true;
      window.clearTimeout(wsReconnectTimerRef.current);
      window.clearInterval(wsPingRef.current);
      wsResolveRef.current?.(false);
      wsResolveRef.current = null;
      wsConnectPromiseRef.current = null;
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
  }, [messages.length, typingUsers.length, scrollBottom]);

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
      cancelAnimationFrame(recRafRef.current);
      recAnRef.current = null;
      recFreqRef.current = null;
      const ctx = recCtxRef.current;
      recCtxRef.current = null;
      if (ctx) void ctx.close().catch(() => undefined);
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
    // detect @mention query
    const ta = taRef.current;
    const pos = ta?.selectionStart ?? value.length;
    const before = value.slice(0, pos);
    const m = before.match(/@(\w*)$/);
    setMentionQuery(m ? m[1] : null);
    if (!slug) return;
    const now = Date.now();
    if (value.trim() && now - typingSentRef.current.at > 2000) {
      typingSentRef.current.at = now;
      sendTyping('start');
    }
    window.clearTimeout(typingSentRef.current.timer);
    typingSentRef.current.timer = window.setTimeout(() => sendTyping('stop'), 2500);
  };

  const growTextarea = (el: HTMLTextAreaElement | null) => {
    if (!el) return;
    el.style.height = 'auto';
    const cs = window.getComputedStyle(el);
    const lh = parseFloat(cs.lineHeight) || parseFloat(cs.fontSize) * 1.45;
    const extra =
      parseFloat(cs.paddingTop) +
      parseFloat(cs.paddingBottom) +
      parseFloat(cs.borderTopWidth) +
      parseFloat(cs.borderBottomWidth);
    const lines = Math.max(1, Math.round((el.scrollHeight - extra) / lh));
    const contentH = lines * lh + extra;
    el.style.height = `${Math.min(Math.max(44, contentH), 132)}px`;
    el.style.overflowY = contentH > 132 ? 'auto' : 'hidden';
  };

  useEffect(() => {
    if (input === '') growTextarea(taRef.current);
  }, [input]);

  const insertEmoji = (emoji: string) => {
    const ta = taRef.current;
    if (!ta) {
      handleInput(input + emoji);
      return;
    }
    const start = ta.selectionStart ?? ta.value.length;
    const end = ta.selectionEnd ?? start;
    const next = `${ta.value.slice(0, start)}${emoji}${ta.value.slice(end)}`;
    handleInput(next);
    growTextarea(ta);
    const caret = start + emoji.length;
    requestAnimationFrame(() =>
      requestAnimationFrame(() => {
        ta.focus();
        try {
          ta.setSelectionRange(caret, caret);
        } catch {
          // Textarea may be unmounted while recording; ignore.
        }
      })
    );
  };
  insertEmojiRef.current = insertEmoji;

  useEffect(() => {
    if (recording) setPickerOpen(false);
  }, [recording]);

  useEffect(() => {
    if (!pickerOpen) return;
    let cancelled = false;
    let el: HTMLElement | null = null;
    const onEmoji = (e: Event) => {
      const unicode = (e as CustomEvent<{ unicode?: string }>).detail?.unicode;
      if (unicode) insertEmojiRef.current(unicode);
    };
    const mount = async () => {
      if (!pickerLoadedRef.current) {
        await import('emoji-picker-element');
        pickerLoadedRef.current = true;
      }
      if (cancelled || !emojiHostRef.current) return;
      el = document.createElement('emoji-picker');
      el.setAttribute('data-source', '/emoji-data.json');
      el.setAttribute('locale', 'en');
      el.addEventListener('emoji-click', onEmoji);
      emojiHostRef.current.replaceChildren(el);
    };
    void mount().catch(() => undefined);
    return () => {
      cancelled = true;
      el?.removeEventListener('emoji-click', onEmoji);
      el?.remove();
      el = null;
    };
  }, [pickerOpen]);

  useEffect(() => {
    if (!pickerOpen) return;
    const onDown = (e: PointerEvent) => {
      const t = e.target as HTMLElement | null;
      if (t?.closest('.emojipop') || t?.closest('[data-emoji-btn]')) return;
      setPickerOpen(false);
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'Escape') return;
      setPickerOpen(false);
      taRef.current?.focus();
    };
    window.addEventListener('pointerdown', onDown);
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('pointerdown', onDown);
      window.removeEventListener('keydown', onKey);
    };
  }, [pickerOpen]);

  const releasePreview = (key: number) => {
    const url = previewUrlRef.current.get(key);
    if (url) {
      URL.revokeObjectURL(url);
      previewUrlRef.current.delete(key);
    }
  };

  const spawnFlyToChat = (specs: FlySpec[]) => {
    if (specs.length === 0 || VOICE_CALM) return;
    requestAnimationFrame(() =>
      requestAnimationFrame(() => {
        const msgs = msgsRef.current;
        if (msgs) msgs.scrollTop = msgs.scrollHeight;
        const mine = msgs?.querySelectorAll('.m.me');
        const last = mine && mine.length > 0 ? mine[mine.length - 1] : null;
        if (!last) return;
        const inner = last.querySelector<HTMLElement>('.vn, .b') ?? last;
        const target = inner.getBoundingClientRect();
        specs.forEach((spec) => {
          let node: HTMLElement | null = null;
          if (spec.node) {
            node = spec.node;
          } else {
            node = document.createElement('div');
            node.className = 'flytext';
            node.textContent = spec.text ?? '';
          }
          if (!node) return;
          const r = spec.rect;
          node.style.cssText += `position:fixed;left:${r.left}px;top:${r.top}px;width:${r.width}px;${
            spec.node ? `height:${r.height}px;` : ''
          }margin:0;z-index:90;pointer-events:none;overflow:hidden;box-sizing:border-box;`;
          document.body.appendChild(node);
          const dx = target.left - r.left;
          const dy = target.top - r.top;
          const sx = Math.max(0.18, Math.min(1, target.width / Math.max(1, r.width)));
          const sy = Math.max(0.18, Math.min(1, target.height / Math.max(1, r.height)));
          const anim = node.animate(
            [
              { transform: 'translate(0px, 0px) scale(1, 1)', opacity: 1 },
              {
                transform: `translate(${dx * 1.04}px, ${dy * 1.04}px) scale(${sx * 1.06}, ${sy * 1.06})`,
                opacity: 1,
                offset: 0.72,
              },
              { transform: `translate(${dx}px, ${dy}px) scale(${sx}, ${sy})`, opacity: 0 },
            ],
            { duration: 540, delay: spec.delay, easing: 'cubic-bezier(.22, .9, .3, 1.15)', fill: 'backwards' }
          );
          const cleanup = () => node?.remove();
          anim.finished.then(cleanup).catch(cleanup);
          window.setTimeout(cleanup, 1400 + spec.delay);
        });
      })
    );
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
    releasePreview(key);
    choiceFilesRef.current.delete(key);
    setUploads((prev) => prev.filter((u) => u.key !== key));
  };

  const removeUpload = (u: UploadVM) => {
    if (u.awaitingChoice) {
      cancelChoice(u.key);
      return;
    }
    releasePreview(u.key);
    setUploads((prev) => prev.filter((x) => x.key !== u.key));
    if (u.uploadId !== undefined) {
      setPending((prev) => prev.filter((a) => a.upload_id !== u.uploadId));
    }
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
      if (f.type.startsWith('image/')) previewUrlRef.current.set(key, URL.createObjectURL(f));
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
          previewUrl: previewUrlRef.current.get(key),
        },
      ]);
    });
  };

  type PendingAtt = { upload_id: number; name: string; mime: string; kind: 'file' | 'image' };

  const deliver = async (text: string, attachments: PendingAtt[], replyToId?: number | null): Promise<boolean> => {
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
        reply_to_id: replyToId ?? null,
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
          reply_to_id: replyToId ?? null,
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
    const specs: FlySpec[] = [];
    const previewEls = compRef.current
      ? Array.from(compRef.current.querySelectorAll<HTMLElement>('[data-upload-key]'))
      : [];
    previewEls.slice(0, 3).forEach((el, i) => {
      const node = el.cloneNode(true) as HTMLElement;
      node.removeAttribute('id');
      specs.push({ rect: el.getBoundingClientRect(), node, delay: i * 45 });
    });
    if (specs.length === 0 && text) {
      const box = compRef.current?.querySelector<HTMLElement>('.compbox');
      const rect = taRef.current?.getBoundingClientRect() ?? box?.getBoundingClientRect();
      if (rect) specs.push({ rect, text, delay: 0 });
    }
    const replyId = replyTo?.id ?? null;
    if (!(await deliver(text, attachments, replyId))) return;
    const sentUploadIds = new Set(attachments.map((a) => a.upload_id));
    const sentKeys = uploads
      .filter((u) => u.uploadId !== undefined && sentUploadIds.has(u.uploadId))
      .map((u) => u.key);
    setPending([]);
    setUploads((prev) => prev.filter((u) => !(u.done && u.uploadId !== undefined && sentUploadIds.has(u.uploadId))));
    setInput('');
    setReplyTo(null);
    spawnFlyToChat(specs);
    if (sentKeys.length > 0) {
      window.setTimeout(() => sentKeys.forEach((k) => releasePreview(k)), 700);
    }
  };

  const stopStream = () => {
    window.clearInterval(recTimerRef.current);
    cancelAnimationFrame(recRafRef.current);
    recAnRef.current = null;
    recFreqRef.current = null;
    const ctx = recCtxRef.current;
    recCtxRef.current = null;
    if (ctx) void ctx.close().catch(() => undefined);
    recBarRefs.current.forEach((b) => {
      if (b) b.style.transform = '';
    });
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
      if (!VOICE_CALM) {
        try {
          const AC =
            window.AudioContext ||
            (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
          if (AC) {
            const ctx = new AC();
            const src = ctx.createMediaStreamSource(stream);
            const an = ctx.createAnalyser();
            an.fftSize = 256;
            an.smoothingTimeConstant = 0.72;
            src.connect(an);
            recCtxRef.current = ctx;
            recAnRef.current = an;
            recFreqRef.current = new Uint8Array(an.frequencyBinCount);
            cancelAnimationFrame(recRafRef.current);
            const loop = () => {
              recRafRef.current = requestAnimationFrame(loop);
              const analyser = recAnRef.current;
              const buf = recFreqRef.current;
              if (!analyser || !buf) return;
              analyser.getByteFrequencyData(buf);
              for (let i = 0; i < REC_BARS; i += 1) {
                const bar = recBarRefs.current[i];
                if (!bar) continue;
                const v = buf[Math.floor((i / REC_BARS) * buf.length * 0.8)] / 255;
                bar.style.transform = `scaleY(${0.3 + v * 1.3})`;
                bar.style.opacity = `${0.55 + v * 0.45}`;
              }
            };
            recRafRef.current = requestAnimationFrame(loop);
          }
        } catch {
          recAnRef.current = null;
          recFreqRef.current = null;
        }
      }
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

  const handleDeleteMessage = async (m: VM, forEveryone = false) => {
    if (m.id <= 0) return;
    const snapshot = messages;
    setMessages((prev) => prev.filter((x) => x.id !== m.id));
    try {
      await deleteMessage(m.id, forEveryone);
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
        await deleteMessage(m.id, true);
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
      await navigator.clipboard.writeText(toPlainText(m.content));
      setCopiedId(m.id);
      onToast('Copied');
      window.setTimeout(() => setCopiedId((cur) => (cur === m.id ? null : cur)), 1800);
    } catch {
      onToast('Could not copy this message.');
    }
  };

  // Translate dropdown: pick Urdu / Hindi / Punjabi to show that translation inline.
  // Translations are fetched on demand and cached per message per language.
  const [tmenu, setTmenu] = useState<{ x: number; y: number; id: number } | null>(null);

  const openTranslateMenu = (m: VM, e: React.MouseEvent<HTMLButtonElement>) => {
    e.stopPropagation();
    if (tmenu?.id === m.id) {
      setTmenu(null);
      return;
    }
    const el = e.currentTarget;
    const r = el.getBoundingClientRect();
    const width = 176;
    const x = Math.max(8, Math.min(r.left, window.innerWidth - width - 8));
    const dropBelow = r.bottom + 6 < window.innerHeight - 160;
    const y = dropBelow ? r.bottom + 6 : Math.max(8, r.top - 160);
    setTmenu({ x, y, id: m.id });
  };

  const pickTranslation = async (m: VM, lang: TranslateLang) => {
    setTmenu(null);
    setTranslations((prev) => {
      const cur2 = prev[m.id];
      if (cur2?.texts[lang]) {
        return { ...prev, [m.id]: { ...cur2, lang, loading: null, error: null } };
      }
      return { ...prev, [m.id]: { texts: cur2?.texts ?? {}, lang, loading: lang, error: null } };
    });
    try {
      const res = await translateMessage(m.id, lang);
      setTranslations((prev) => ({
        ...prev,
        [m.id]: {
          texts: { ...(prev[m.id]?.texts ?? {}), [lang]: res.data.text },
          lang,
          loading: null,
          error: null,
        },
      }));
    } catch {
      setTranslations((prev) => ({
        ...prev,
        [m.id]: {
          texts: prev[m.id]?.texts ?? {},
          lang: prev[m.id]?.lang ?? null,
          loading: null,
          error: 'Translation unavailable',
        },
      }));
      onToast('Translation unavailable');
    }
  };

  useEffect(() => {
    if (!ctx && !selectionMode && !tmenu) return;
    const onDown = (e: PointerEvent) => {
      if (tmenu && !(e.target as HTMLElement | null)?.closest('.tdrop')) {
        setTmenu(null);
      }
      if (ctx && !(e.target as HTMLElement | null)?.closest('.ctxmenu')) {
        setCtx(null);
        setMenuConfirm(false);
      }
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'Escape') return;
      if (tmenu) setTmenu(null);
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
  }, [ctx, selectionMode, tmenu]);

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

  const renderMessage = (m: VM, opts: { groupStart: boolean }) => {
    const mine = m.sender_username === meUsername;
    const voiceAtts = m.attachments.filter(
      (a) => a.kind === 'voice' || (a.mime ?? '').startsWith('audio/')
    );
    const otherAtts = m.attachments.filter(
      (a) => a.kind !== 'voice' && !(a.mime ?? '').startsWith('audio/')
    );
    const time = fmtTime(m.timestamp);
    const emojiOnly =
      m.content && otherAtts.length === 0 && voiceAtts.length === 0
        ? emojiOnlyGraphemes(m.content)
        : null;
    const hasVoice = voiceAtts.length > 0;
    const simpleText = !!m.content && otherAtts.length === 0 && !hasVoice;
    const bubbleClock = !simpleText && !hasVoice;
    const isSeenBoundary = mine && !m.pending && !!m.seen && lastSeenId > 0 && m.id === lastSeenId;
    const bubbleTime = m.pending ? 'Sending…' : time;
    const groups: { emoji: string; users: string[] }[] = [];
    for (const r of m.reactions) {
      const g = groups.find((x) => x.emoji === r.emoji);
      if (g) {
        if (!g.users.includes(r.username)) g.users.push(r.username);
      } else {
        groups.push({ emoji: r.emoji, users: [r.username] });
      }
    }

    const isRobot = !mine && isAssistantUsername(m.sender_username);
    const botBubble = isRobot ? ' b md' : '';
    const tr = translations[m.id];
    const transText = tr?.lang ? tr.texts[tr.lang] : null;
    return (
      <div
        key={`${m.id}-${m.clientId ?? ''}`}
        className={`m${mine ? ' me' : ''}${isRobot ? ' bot' : ''}${opts.groupStart ? ' gs' : ''}${selectedIds.includes(m.id) ? ' sel' : ''}`}
        onContextMenu={(e) => {
          if (m.id <= 0) return;
          e.preventDefault();
          if (selectionMode) return;
          setMenuConfirm(false);
          setCtx({
            x: Math.max(8, Math.min(e.clientX, window.innerWidth - 256)),
            y: Math.max(8, Math.min(e.clientY, window.innerHeight - 264)),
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
                  <span className="em" aria-hidden="true">{e}</span>
                </button>
              );
            })}
          </span>
        ) : null}
        {m.reply_to_id ? (
          <div className="reply-quote">
            <div className="reply-quote-meta">Replying to {m.reply_to_sender ?? 'unknown'}</div>
            <div className="reply-quote-text">{m.reply_to_content ?? ''}</div>
          </div>
        ) : null}
        {m.content ? (
          <>
            <div
              className={emojiOnly ? 'b emoji-only' : `b${botBubble}`}
              onClick={(e) => {
                if ((e.target as HTMLElement | null)?.closest('.acticon-tray')) return;
                if (longPressFiredRef.current) {
                  longPressFiredRef.current = false;
                  return;
                }
                toggleReaction(m);
              }}
              onPointerDown={(e) => {
                if ((e.target as HTMLElement | null)?.closest('.acticon-tray')) e.stopPropagation();
              }}
            >
              <span className="bbody">
                {emojiOnly
                  ? emojiOnly.map((g, i) => (
                      <span key={i} className="em">
                        {g}
                      </span>
                    ))
                  : isRobot
                    ? <MarkdownBody text={m.content} />
                    : renderContent(m.content)}
                <span className="attlist">
                  {otherAtts.map((a) => (
                    <FileAttachment key={a.id} attachment={a} autoDownload={autoDownloadMedia} />
                  ))}
                </span>
                {isRobot && !hasVoice ? (
                  <span
                  className="acticon-tray"
                  onClick={(e) => e.stopPropagation()}
                  onPointerDown={(e) => e.stopPropagation()}
                >
                    <button
                      type="button"
                      className={`acticon${speech.speakingId === m.id ? ' on' : ''}`}
                      aria-pressed={speech.speakingId === m.id}
                      aria-label={speech.speakingId === m.id ? 'Stop reading' : 'Read aloud'}
                      onClick={(e) => {
                        e.stopPropagation();
                        if (!speech.toggle(m.id, m.content)) onToast('Read aloud isn’t available in this browser');
                      }}
                    >
                      {speech.speakingId === m.id ? (
                        <span className="eq" aria-hidden="true"><i /><i /><i /></span>
                      ) : (
                        <svg className="cr-i" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round">
                          <path d="M4 9.5h3l4.5-3.5v12L7 14.5H4z" />
                          <path d="M15 9.5a3.5 3.5 0 010 5M17.8 7a7 7 0 010 10" />
                        </svg>
                      )}
                    </button>
                    <TranslateButton tr={translations[m.id]} onOpen={(e) => openTranslateMenu(m, e)} />
                    <button
                      type="button"
                      className="acticon"
                      aria-label={copiedId === m.id ? 'Copied' : 'Copy reply'}
                      title="Copy reply"
                      onClick={(e) => {
                        e.stopPropagation();
                        void copyMessageText(m);
                      }}
                    >
                      <svg className="cr-i" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round">
                        <rect x="8" y="8" width="11" height="12" rx="3" />
                        <path d="M16 8V6a2 2 0 00-2-2H7a2 2 0 00-2 2v9a2 2 0 002 2h1" />
                      </svg>
                    </button>
                  </span>
                ) : null}
              </span>
              {(bubbleClock || isRobot) ? <span className="btime">{isSeenBoundary ? <span className="seenword">Seen · </span> : null}{bubbleTime}</span> : null}
            </div>
            {tr && tr.lang ? (
              <div className="transblock" onClick={(e) => e.stopPropagation()}>
                <span className="translang">Translation to {TRANSLATE_LABELS[tr.lang]}</span>
                {tr.loading ? (
                  <span className="transloading"><span className="eq"><i /><i /><i /></span> Translating…</span>
                ) : transText ? (
                  <MarkdownBody text={transText} />
                ) : tr.error ? (
                  <span className="transerr">{tr.error}</span>
                ) : null}
              </div>
            ) : null}
          </>
        ) : otherAtts.length > 0 ? (
          <div className="b">
            <span className="bbody">
              {otherAtts.map((a) => (
                <FileAttachment key={a.id} attachment={a} autoDownload={autoDownloadMedia} />
              ))}
            </span>
            {bubbleClock ? <span className="btime">{isSeenBoundary ? <span className="seenword">Seen · </span> : null}{bubbleTime}</span> : null}
          </div>
        ) : null}
        {voiceAtts.map((a) => (
          <React.Fragment key={a.id}>
            <VoiceNote key={a.id} attachment={a} autoDownload={autoDownloadMedia} clockLabel={bubbleTime} seenWord={isSeenBoundary} />
          </React.Fragment>
        ))}
        {groups.length > 0 ? (
          <span className="rxs">
            {groups.slice(0, 5).map((g) => {
              const mineOn = g.users.includes(meUsername);
              return (
                <button
                  key={g.emoji}
                  type="button"
                  className={`rx${mineOn ? ' mine' : ''}`}
                  aria-pressed={mineOn}
                  aria-label={`${g.emoji} from ${g.users.join(', ')}${mineOn ? ', your reaction' : ''}. Activate to ${mineOn ? 'remove' : 'add'} your reaction.`}
                  onClick={(e) => {
                    e.stopPropagation();
                    toggleReaction(m, g.emoji);
                  }}
                >
                  <span className="em" aria-hidden="true">{g.emoji}</span>
                  {g.users.length > 1 ? ` ${g.users.length}` : ''}
                  <span className="rxtip" role="tooltip">
                    {g.emoji} {g.users.join(', ')}
                  </span>
                </button>
              );
            })}
          </span>
        ) : null}
        {simpleText && !isRobot && (mine || !opts.groupStart) ? (
          <div className="ttime">{isSeenBoundary ? <span className="seenword">Seen · </span> : null}{bubbleTime}</div>
        ) : null}
        {opts.groupStart && !mine ? (
          <div className="t">
            <span className="trow">
              <Avatar
                name={isAssistantUsername(m.sender_username) ? 'Robot' : m.sender_username}
                imageUrl={m.sender_avatar_url}
                className="sm"
                online={onlineBadge(m.sender_username, undefined)}
                onClick={() => onProfileClick?.(m.sender_username)}
              />
              <button
                type="button"
                className="senderbtn"
                aria-label={`View ${isAssistantUsername(m.sender_username) ? 'Robot' : m.sender_username} profile`}
                onClick={() => onProfileClick?.(m.sender_username)}
              >
                {isAssistantUsername(m.sender_username) ? 'Robot' : m.sender_username}
              </button>
            </span>
          </div>
        ) : null}
      </div>
    );
  };

  const typingLabel = typingUsers[0];
  const lastSeenId = messages.reduce(
    (acc, m) => (m.sender_username === meUsername && m.seen && m.id > acc ? m.id : acc),
    0
  );
  const canSend = input.trim().length > 0 || pending.length > 0;
  const ownSelectedCount = messages.filter(
    (m) => selectedIds.includes(m.id) && m.sender_username === meUsername
  ).length;
  const skippedSelectedCount = selectedIds.length - ownSelectedCount;
  const ctxMessage = ctx ? messages.find((m) => m.id === ctx.id) : undefined;
  const ctxSaveAtt = ctxMessage
    ? ctxMessage.attachments.find((a) => a.kind === 'voice') ?? ctxMessage.attachments[0]
    : undefined;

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
        ) : messages.length === 0 ? (
          <div className="idle">
            <h3>Say hello to {roomName}</h3>
            <p>Messages you send here show up for everyone in the room.</p>
          </div>
        ) : (
          <>
            {messages.map((m, i) => {
              const prev = messages[i - 1];
              const showDay = !prev || dayKeyOf(prev.timestamp) !== dayKeyOf(m.timestamp);
              const groupStart = showDay || !prev || prev.sender_username !== m.sender_username;
              return (
                <React.Fragment key={`row-${m.id}-${m.clientId ?? ''}`}>
                  {showDay ? (
                    <div className="daysep">
                      <span>{dayLabelOf(m.timestamp)}</span>
                    </div>
                  ) : null}
                  {renderMessage(m, { groupStart })}
                </React.Fragment>
              );
            })}
            {typingLabel ? (
              <div className="m gs">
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
      {contactBlocked ? (
        <div className="blockedbar" role="status">
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <circle cx="12" cy="12" r="9" />
            <path d="M12 7.5v6M12 16.2v.1" />
          </svg>
          <span>
            {blockedByMe
              ? `You blocked ${peerUsername}. You can’t send or receive messages with them.`
              : "You can’t send or receive messages with this contact — one of you has blocked the other."}
          </span>
        </div>
      ) : null}
      <form
        className={`comp${contactBlocked ? ' blocked' : ''}`}
        id="form"
        ref={compRef}
        onPaste={(e) => {
          const files = e.clipboardData?.files;
          if (files && files.length > 0) {
            e.preventDefault();
            onFiles(files);
          }
        }}
        onSubmit={(e) => {
          e.preventDefault();
          if (contactBlocked) return;
          void sendMessage();
        }}
      >
        {replyTo ? (
          <div className="replybar" role="status">
            <span className="replybar-ic" aria-hidden="true">
              <svg viewBox="0 0 24 24">
                <path d="M9 14L4 9l5-5M4 9h10a8 8 0 018 8v1" />
                <path d="M15 19l5-5-5-5" />
              </svg>
            </span>
            <div className="replybar-main">
              <div className="replybar-to">Replying to {replyTo.reply_to_sender ?? replyTo.sender_username}</div>
              <div className="replybar-preview">{toPlainText(replyTo.content).slice(0, 120)}</div>
            </div>
            <button
              type="button"
              className="replybar-x"
              aria-label="Cancel reply"
              onClick={() => setReplyTo(null)}
            >
              <svg viewBox="0 0 24 24">
                <path d="M6 6l12 12M18 6L6 18" />
              </svg>
            </button>
          </div>
        ) : null}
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
        <div className="compbox">
          {uploads.length > 0 ? (
            <div className="compatts">
              {uploads.map((u) => (
                <div key={u.key} className="compatt" data-upload-key={u.key}>
                  <div className="compatt-ic">
                    {u.previewUrl ? <img src={u.previewUrl} alt="" /> : uploadIcon(u.mime)}
                  </div>
                  <div className="compatt-main">
                    <div className="compatt-name">
                      {u.name} · {fmtBytes(u.size)}
                    </div>
                    {u.mime?.startsWith('audio/') ? (
                      <div className="compwave" aria-hidden="true">
                        {compWaveHeights(u.name).map((h, i) => (
                          <i key={i} style={{ '--h': `${h}%` } as React.CSSProperties} />
                        ))}
                      </div>
                    ) : null}
                    {!u.done && !u.awaitingChoice ? (
                      <div
                        className="bar"
                        role="progressbar"
                        aria-valuemin={0}
                        aria-valuemax={100}
                        aria-valuenow={Math.round(u.progress * 100)}
                        aria-label={`Uploading ${u.name}`}
                      >
                        <i style={{ width: `${Math.round(u.progress * 100)}%` }} />
                      </div>
                    ) : null}
                    <div className="compatt-note">
                      {!u.done && !u.awaitingChoice ? `${Math.round(u.progress * 100)}% · ` : ''}
                      {u.note}
                    </div>
                    {u.awaitingChoice ? (
                      <div className="compatt-acts">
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
                        {canCompressMime(u.mime) ? (
                          <button
                            type="button"
                            className="btn"
                            style={{ padding: '8px 14px' }}
                            onClick={() => void chooseOriginal(u.key)}
                          >
                            Original
                          </button>
                        ) : null}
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
                  {u.done || u.failed ? (
                    <button
                      type="button"
                      className="compatt-x"
                      aria-label={`Remove ${u.name}`}
                      onClick={() => removeUpload(u)}
                    >
                      <svg viewBox="0 0 24 24" aria-hidden="true">
                        <path d="M6 6l12 12M18 6L6 18" />
                      </svg>
                    </button>
                  ) : null}
                </div>
              ))}
            </div>
          ) : null}
        {recording ? (
          <>
            <div className="recbar" aria-live="polite">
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
              <span className="recdot" aria-hidden="true" />
              <div className="recwv" aria-hidden="true">
                {REC_PEAKS.map((h, i) => (
                  <i
                    key={i}
                    ref={(el) => {
                      recBarRefs.current[i] = el;
                    }}
                    style={{ '--h': `${h}%` } as React.CSSProperties}
                  />
                ))}
              </div>
              <span className="rectime">{fmtDuration(recSeconds)}</span>
              <span className="mu rechint">Tap send when you’re done</span>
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
            </div>
          </>
        ) : (
          <div className="comprow">
            <div className="emojibtn-wrap">
              <button
                type="button"
                className="ib"
                data-emoji-btn
                aria-label="Insert emoji"
                aria-haspopup="true"
                aria-expanded={pickerOpen}
                onClick={() => setPickerOpen((v) => !v)}
              >
                <svg viewBox="0 0 24 24" aria-hidden="true">
                  <circle cx="12" cy="12" r="9" />
                  <path d="M8.2 14.2c.8 1.4 2.1 2.3 3.8 2.3s3-0.9 3.8-2.3" />
                  <path d="M9 9.4h.01M15 9.4h.01" />
                </svg>
              </button>
              {pickerOpen ? (
                <div className="emojipop" onPointerDown={(e) => e.stopPropagation()}>
                  <div ref={emojiHostRef} aria-label="Emoji picker" />
                </div>
              ) : null}
            </div>
            <div style={{ position: 'relative', flex: 1, minWidth: 0 }}>
            {mentionQuery !== null ? (
              <div className="mentdrop" style={{ position: 'absolute', bottom: '100%', left: 0, background: 'var(--card)', border: '1px solid var(--ln)', borderRadius: 8, maxHeight: 180, overflow: 'auto', zIndex: 10, width: 220 }}>
                {members.length === 0 ? <div className="mu" style={{ padding: 8 }}>No members</div> : null}
                {members
                  .filter((m) => m.username.toLowerCase().includes((mentionQuery || '').toLowerCase()))
                  .slice(0, 8)
                  .map((m) => (
                    <button key={m.username} type="button" className="ctxitem" onClick={() => {
                      const ta = taRef.current;
                      const pos = ta?.selectionStart ?? input.length;
                      const before = input.slice(0, pos);
                      const after = input.slice(pos);
                      const replaced = before.replace(/@\w*$/, `@${m.username} `) + after;
                      handleInput(replaced);
                      setMentionQuery(null);
                      requestAnimationFrame(() => { ta?.focus(); });
                    }}>
                      <Avatar name={m.display_name || m.username} imageUrl={m.avatar_url} />
                      <span style={{ display:'flex', flexDirection:'column' }}>
                        <b style={{ fontSize:13 }}>{m.display_name || m.username}</b>
                        <small style={{ fontSize:11, opacity:0.7 }}>@{m.username}</small>
                      </span>
                    </button>
                  ))}
              </div>
            ) : null}
            <textarea
              id="inp"
              ref={taRef}
              placeholder={contactBlocked ? 'You can’t message this contact' : 'Type your message…'}
              aria-label="Message"
              autoComplete="off"
              rows={1}
              value={input}
              readOnly={contactBlocked}
               onChange={(e) => {
                 if (contactBlocked) return;
                 handleInput(e.target.value);
                 growTextarea(e.currentTarget);
               }}
               onKeyDown={(e) => {
                 if (contactBlocked) return;
                 if (e.key === 'Enter' && !e.shiftKey) {
                   e.preventDefault();
                   e.currentTarget.form?.requestSubmit();
                 }
               }}
             />
             </div>
            <button
              type="button"
              className="ib"
              aria-label="Record voice note"
              disabled={sendingVoice || contactBlocked}
              onClick={() => void startRecording()}
            >
              <svg viewBox="0 0 24 24" aria-hidden="true">
                <path d="M12 2a3 3 0 013 3v6a3 3 0 01-6 0V5a3 3 0 013-3zM5 11a7 7 0 0014 0M12 18v3" />
              </svg>
            </button>
            <button className="send" aria-label="Send message" type="submit" disabled={!canSend || contactBlocked}>
              <svg className="ico" viewBox="0 0 24 24">
                <path d="M21 3L10 14M21 3l-7 18-4-7-7-4z" />
              </svg>
            </button>
          </div>
        )}
        </div>
      </form>
      {tmenu && messages.some((m) => m.id === tmenu.id) ? (
        <div
          className="tdrop"
          style={{ left: tmenu.x, top: tmenu.y }}
          role="menu"
          aria-label="Translate reply"
          onPointerDown={(e) => e.stopPropagation()}
        >
          <p className="tdrop-q">Translate reply</p>
          {TRANSLATE_LANGS.map((lang) => {
            const active = translations[tmenu.id]?.lang === lang;
            return (
              <button
                key={lang}
                type="button"
                role="menuitemradio"
                aria-checked={active}
                className="ctxitem"
                onClick={() => {
                  const tm = messages.find((m) => m.id === tmenu.id);
                  if (tm) void pickTranslation(tm, lang);
                }}
              >
                <span>{TRANSLATE_LABELS[lang]}</span>
              </button>
            );
          })}
        </div>
      ) : null}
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
                    void handleDeleteMessage(t, true);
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
                      <span className="em" aria-hidden="true">{e}</span>
                    </button>
                  );
                })}
              </div>
              <span className="ctxdiv" />
              <button
                type="button"
                className="ctxitem"
                role="menuitem"
                onClick={() => {
                  const t = ctxMessage;
                  setCtx(null);
                  void handleDeleteMessage(t, false);
                }}
              >
                <svg viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M4 7h16M10 7V5a1 1 0 011-1h4a1 1 0 011 1v2m3 0l-1 13a2 2 0 01-2 2H8a2 2 0 01-2-2L5 7M10 11v6M14 11v6" />
                </svg>
                Hide for me
              </button>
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
<button
                type="button"
                className="ctxitem"
                role="menuitem"
                onClick={() => {
                  const t = ctxMessage;
                  setCtx(null);
                  setReplyTo(t);
                }}
              >
                <svg viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M9 14L4 9l5-5M4 9h10a8 8 0 018 8v1" />
                  <path d="M15 19l5-5-5-5" />
                </svg>
                Reply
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
              {ctxSaveAtt ? (
                <button
                  type="button"
                  className="ctxitem"
                  role="menuitem"
                  onClick={() => {
                    const att = ctxSaveAtt;
                    setCtx(null);
                    void saveAttachment(att);
                  }}
                >
                  <svg viewBox="0 0 24 24" aria-hidden="true">
                    <path d="M12 4v11m0 0l-4-4m4 4l4-4M4.5 19.5h15" />
                  </svg>
                  {ctxSaveAtt.kind === 'voice' ? 'Save voice note' : 'Save attachment'}
                </button>
              ) : null}
              {ctxMessage.sender_username === meUsername ? (
                <button
                  type="button"
                  className="ctxitem danger"
                  role="menuitem"
                  onClick={() => {
                    const t = ctxMessage;
                    setCtx(null);
                    void handleDeleteMessage(t, true);
                  }}
                >
                  <svg viewBox="0 0 24 24" aria-hidden="true">
                    <path d="M4 7h16M10 7V5a1 1 0 011-1h4a1 1 0 011 1v2m3 0l-1 13a2 2 0 01-2 2H8a2 2 0 01-2-2L5 7M10 11v6M14 11v6" />
                  </svg>
                  Delete for everyone
                </button>
              ) : null}
            </>
          )}
        </div>
      ) : null}
    </>
  );
}
