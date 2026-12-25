import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { LiveKitRoom } from '@livekit/components-react';
import { useAuth } from '../context/AuthContext';
import { useUserRealtime } from '../context/UserRealtimeContext';
import { useTheme } from '../theme/ThemeContext';
import { ASSISTANT_LABEL, isAssistantUsername, onlineBadge, presenceLabel } from './assistantIdentity';
import { parseApiError } from '../api/errors';
import {
  acceptMessageRequest,
  blockUser,
  createMessageRequest,
  createRoom,
  createReport,
  declineMessageRequest,
  deleteAvatar,
  deleteRoom,
  discoverRooms,
  addMembers,
  getMyProfile,
  getNotifications,
  getPresence,
  getBlocks,
  getProfileByUsername,
  getRoom,
  getRoomMembers,
  getRoomPreview,
  getSettings,
  getUnreadCount,
  joinRoom,
  leaveRoom,
  listMessageRequests,
  markNotificationRead,
  markNotificationsRead,
  removeMember,
  searchUsers,
  updateMyProfile,
  updateRoom,
  updateSettings,
  unblockUser,
} from '../api/chat';
import {
  answerCall,
  declineCall,
  endCall as endCallApi,
  getCallToken,
  muteCallParticipant,
  startCall as startCallApi,
} from '../api/calls';
import { uploadFile } from '../api/files';
import { Avatar, hueFor, initials, useResolvedAvatar } from './Avatar';
import { LogoMark, Wordmark } from './Brand';
import AddMembersDialog, { UserPlusIcon } from './AddMembersDialog';
import UserProfile from './UserProfile';
import RoomSettings from './RoomSettings';
import { parseUtc } from '../utils/time';
import Conversation from './Conversation';
import { LiveCallStage, RingingGrid } from './CallGrid';
import type {
  AddMemberSkipDto,
  CallDto,
  CallTokenResponse,
  CallType,
  DiscoverRoomDto,
  MessageRequestDto,
  NotificationDto,
  RoomDetailDto,
  RoomListItemDto,
  RoomMemberDto,
  UserCallRinging,
  UserProfileDto,
  UserSearchResultDto,
  UserSettingsDto,
  UpdateProfileRequest,
} from '../types';

type Tab = 'rooms' | 'disc' | 'ppl';
type CallStatus = 'idle' | 'connecting' | 'ringing' | 'live';

const REPORT_REASONS: { value: string; label: string }[] = [
  { value: 'spam', label: 'Spam' },
  { value: 'harassment', label: 'Harassment' },
  { value: 'impersonation', label: 'Impersonation' },
  { value: 'other', label: 'Other' },
];

function addMemberErrorMessage(err: unknown): string {
  const parsed = parseApiError(err, 'Could not add members.');
  if (parsed.status === 403) return 'Only the room creator can add members.';
  if (parsed.status === 404) return 'That room no longer exists.';
  if (parsed.status === 409 && parsed.code === 'room_full') return 'The room is full.';
  if (parsed.status === 400) {
    if (/direct/i.test(parsed.message)) return "You can't add members to a direct message.";
    if (/full/i.test(parsed.message)) return 'The room is full.';
  }
  return parsed.message;
}

interface ContactVM {
  username: string;
  display_name: string;
  avatar_url: string;
  is_online: boolean;
  directSlug: string | null;
}

interface ConfirmSpec {
  title: string;
  body: string;
  ok: string;
  danger?: boolean;
  action: () => void | Promise<void>;
}

function roomDisplayName(item: RoomListItemDto): string {
  if (item.type === 'direct' && item.peer) return item.peer.display_name || item.peer.username;
  return item.name;
}

function fmtClock(sec: number): string {
  const s = Math.max(0, Math.floor(sec));
  const m = Math.floor(s / 60);
  const r = s % 60;
  return `${m}:${String(r).padStart(2, '0')}`;
}

function fmtWhen(ts: string): string {
  const d = parseUtc(ts);
  if (!d) return '';
  const diff = Date.now() - d.getTime();
  if (diff < 60_000) return 'now';
  if (diff < 3_600_000) return `${Math.max(1, Math.floor(diff / 60_000))}m`;
  if (diff < 86_400_000) return d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });
  return d.toLocaleDateString([], { month: 'short', day: 'numeric' });
}

function previewText(item: RoomListItemDto): string {
  const lm = item.last_message;
  if (!lm) return 'No messages yet';
  if (lm.preview) return lm.preview;
  if (lm.kind === 'voice') return 'Voice note';
  if (lm.kind === 'file') return 'File';
  if (lm.kind === 'call_log') return 'Call';
  return 'Message';
}

const Icon = ({ d }: { d: string }) => (
  <svg viewBox="0 0 24 24" aria-hidden="true">
    <path d={d} />
  </svg>
);

export default function ChatRoomApp({ entering = false }: { entering?: boolean }) {
  const navigate = useNavigate();
  const location = useLocation();
  const { user, logout } = useAuth();
  const { resolvedTheme, setChoice } = useTheme();
  const { clientId, frames } = useUserRealtime();
  const meUsername = user?.username ?? '';

  const [tab, setTab] = useState<Tab>('rooms');
  const [query, setQuery] = useState('');
  const [rooms, setRooms] = useState<RoomListItemDto[]>([]);
  const [roomsCursor, setRoomsCursor] = useState<string | null>(null);
  const [discoverItems, setDiscoverItems] = useState<DiscoverRoomDto[]>([]);
  const [discRefresh, setDiscRefresh] = useState(0);
  const [isNarrow, setIsNarrow] = useState(
    () => typeof window !== 'undefined' && window.matchMedia('(max-width: 760px)').matches
  );
  useEffect(() => {
    const mq = window.matchMedia('(max-width: 760px)');
    const onChange = () => setIsNarrow(mq.matches);
    mq.addEventListener('change', onChange);
    return () => mq.removeEventListener('change', onChange);
  }, []);
  const [discoverCursor, setDiscoverCursor] = useState<string | null>(null);
  const [contacts, setContacts] = useState<ContactVM[]>([]);
  const [selectedSlug, setSelectedSlug] = useState<string | null>(() => {
    const m = location.pathname.match(/^\/rooms\/(.+)$/);
    return m ? decodeURIComponent(m[1]) : null;
  });
  const [roomDetail, setRoomDetail] = useState<RoomDetailDto | null>(null);
  const [members, setMembers] = useState<RoomMemberDto[]>([]);
  const [memberCount, setMemberCount] = useState(0);
  const [presence, setPresence] = useState<Record<string, boolean>>({});
  const [notifications, setNotifications] = useState<NotificationDto[]>([]);
  const [requests, setRequests] = useState<MessageRequestDto[]>([]);
  const [unreadCount, setUnreadCount] = useState(0);
  const [badgePop, setBadgePop] = useState(false);
  const [bellOpen, setBellOpen] = useState(false);
  const [collapsed, setCollapsed] = useState(() => {
    try {
      return window.localStorage.getItem('fh-col') === '1';
    } catch {
      return false;
    }
  });
  const [profileTarget, setProfileTarget] = useState<{ username: string; display?: string; avatar_url?: string | null } | null>(null);
  const [profileDetails, setProfileDetails] = useState<UserProfileDto | null>(null);
  const [blockedUsers, setBlockedUsers] = useState<string[]>([]);
  const [reportTarget, setReportTarget] = useState<string | null>(null);
  const [reportReason, setReportReason] = useState('spam');
  const [reportDetails, setReportDetails] = useState('');
  const [leftOpen, setLeftOpen] = useState(false);
  const [rightOpen, setRightOpen] = useState(false);
  const [rightClosed, setRightClosed] = useState(false);
  const [toastText, setToastText] = useState('');
  const [toastOn, setToastOn] = useState(false);
  const [myProfile, setMyProfile] = useState<UserProfileDto | null>(null);
  const [userSettings, setUserSettings] = useState<UserSettingsDto | null>(null);
  const [settingsOpenToken, setSettingsOpenToken] = useState(0);
  const userSettingsRef = useRef<UserSettingsDto | null>(null);
  userSettingsRef.current = userSettings;
  const audioCtxRef = useRef<AudioContext | null>(null);
  const [sentRequests, setSentRequests] = useState<Set<string>>(new Set());

  const [callStatus, setCallStatus] = useState<CallStatus>('idle');
  const [activeCall, setActiveCall] = useState<CallDto | null>(null);
  const [credentials, setCredentials] = useState<CallTokenResponse | null>(null);
  const [incoming, setIncoming] = useState<UserCallRinging | null>(null);
  const [seconds, setSeconds] = useState(0);

  const [confirmSpec, setConfirmSpec] = useState<ConfirmSpec | null>(null);
  const confirmActionRef = useRef<(() => void | Promise<void>) | null>(null);

  const createRef = useRef<HTMLDialogElement | null>(null);
  const confirmRef = useRef<HTMLDialogElement | null>(null);
  const settingsRef = useRef<HTMLDialogElement | null>(null);
  const reportRef = useRef<HTMLDialogElement | null>(null);
  const roomInfoRef = useRef<HTMLDialogElement | null>(null);
  const [roomSettingsOpen, setRoomSettingsOpen] = useState(false);
  const [addMemberOpen, setAddMemberOpen] = useState(false);
  const roomFileRef = useRef<HTMLInputElement | null>(null);
  const [roomAvatarFile, setRoomAvatarFile] = useState<File | null>(null);
  const [roomAvatarPreview, setRoomAvatarPreview] = useState<string | null>(null);
  const [roomAvatarRemoved, setRoomAvatarRemoved] = useState(false);
  const [roomDescDraft, setRoomDescDraft] = useState('');
  const [roomBusy, setRoomBusy] = useState(false);
  const [roomSaveError, setRoomSaveError] = useState('');
  const [addMemberInput, setAddMemberInput] = useState('');
  const [addingMember, setAddingMember] = useState(false);
  const [memberError, setMemberError] = useState('');
  const [memberIssues, setMemberIssues] = useState<AddMemberSkipDto[]>([]);
  const [memberAddedCount, setMemberAddedCount] = useState(0);
  const toastTimer = useRef<number | undefined>(undefined);
  const startedAtRef = useRef<number>(0);
  const secondsRef = useRef(0);
  const lastProcessedRef = useRef(0);
  const selectedSlugRef = useRef<string | null>(selectedSlug);
  selectedSlugRef.current = selectedSlug;
  const activeCallRef = useRef<CallDto | null>(null);
  activeCallRef.current = activeCall;
  const incomingRef = useRef<UserCallRinging | null>(null);
  incomingRef.current = incoming;

  const toast = useCallback((text: string) => {
    setToastText(text);
    setToastOn(true);
    window.clearTimeout(toastTimer.current);
    toastTimer.current = window.setTimeout(() => setToastOn(false), 2600);
  }, []);

  const selectedRoom = useMemo(
    () => rooms.find((r) => r.slug === selectedSlug) ?? null,
    [rooms, selectedSlug]
  );
  const selectedName = roomDetail
    ? roomDetail.type === 'direct'
      ? selectedRoom && selectedRoom.peer
        ? roomDisplayName(selectedRoom)
        : roomDetail.name
      : roomDetail.name
    : selectedRoom
      ? roomDisplayName(selectedRoom)
      : 'ChatRoom';
  const selectedRoomId = roomDetail?.id ?? selectedRoom?.id ?? null;
  const isOwner = !!roomDetail?.created_by && !!user && roomDetail.created_by === user.id;
  const isDirect = roomDetail?.type === 'direct' || selectedRoom?.type === 'direct';
  const headerPeer: { username: string; display_name: string; avatar_url: string; is_online?: boolean | null } | null =
    selectedRoom?.peer ??
    (isDirect ? members.find((m) => m.username !== meUsername) ?? null : null);

  useEffect(() => {
    setRoomDescDraft(roomDetail?.description ?? '');
    setRoomAvatarFile(null);
    setRoomAvatarRemoved(false);
    setRoomSaveError('');
  }, [selectedSlug, roomDetail?.id]);

  useEffect(() => () => {
    if (roomAvatarPreview) URL.revokeObjectURL(roomAvatarPreview);
  }, [roomAvatarPreview]);

  const resolvedRoomAvatar = useResolvedAvatar(
    roomAvatarPreview || (roomAvatarRemoved ? null : roomDetail?.avatar_url)
  );
  const settingsPhotoUrl = useResolvedAvatar(roomDetail?.avatar_url);

  function resetRoomAvatarLocal() {
    if (roomAvatarPreview) URL.revokeObjectURL(roomAvatarPreview);
    setRoomAvatarFile(null);
    setRoomAvatarPreview(null);
    setRoomAvatarRemoved(false);
  }

  function openRoomInfo() {
    if (!selectedSlug || !roomDetail) return;
    if (isOwner) {
      setRoomSettingsOpen(true);
      return;
    }
    setRoomDescDraft(roomDetail.description ?? '');
    resetRoomAvatarLocal();
    setRoomSaveError('');
    if (!roomInfoRef.current?.open) roomInfoRef.current?.showModal();
  }

  async function pickRoomPhoto(file: File | null) {
    if (!file) return;
    try {
      const bitmap = await createImageBitmap(file);
      const size = 256;
      const side = Math.min(bitmap.width, bitmap.height);
      const sx = (bitmap.width - side) / 2;
      const sy = (bitmap.height - side) / 2;
      const canvas = document.createElement('canvas');
      canvas.width = size;
      canvas.height = size;
      const ctx = canvas.getContext('2d');
      if (!ctx) return;
      ctx.drawImage(bitmap, sx, sy, side, side, 0, 0, size, size);
      bitmap.close();
      const blob = await new Promise<Blob | null>((res) => canvas.toBlob(res, 'image/webp', 0.85));
      if (!blob) return;
      const cropped = new File([blob], 'room-avatar.webp', { type: 'image/webp' });
      setRoomAvatarFile(cropped);
      setRoomAvatarRemoved(false);
      if (roomAvatarPreview) URL.revokeObjectURL(roomAvatarPreview);
      setRoomAvatarPreview(URL.createObjectURL(cropped));
    } catch {
      toast('Could not use that photo. Try another image.');
    }
  }

  async function saveRoomInfo() {
    if (!selectedSlug || !roomDetail) return;
    setRoomBusy(true);
    setRoomSaveError('');
    try {
      let avatarFileId: number | undefined;
      if (roomAvatarFile) {
        const up = await uploadFile(roomAvatarFile, selectedRoomId ?? roomDetail.id);
        avatarFileId = up.fileId;
      }
      const payload: {
        description?: string | null;
        avatar_file_id?: number | null;
      } = { description: roomDescDraft.trim() || null };
      if (avatarFileId !== undefined) payload.avatar_file_id = avatarFileId;
      else if (roomAvatarRemoved) payload.avatar_file_id = null;
      const updated = (await updateRoom(selectedSlug, payload)).data;
      setRoomDetail((prev) => (prev ? { ...prev, ...updated, description: updated.description, avatar_url: updated.avatar_url } : prev));
      setRooms((prev) => prev.map((r) => (r.slug === selectedSlug ? { ...r, avatar_url: updated.avatar_url, description: updated.description } : r)));
      resetRoomAvatarLocal();
      roomInfoRef.current?.close();
      toast('Room updated');
    } catch (err) {
      const message = parseApiError(err, 'Could not update room.').message;
      setRoomSaveError(message);
      toast(message);
    } finally {
      setRoomBusy(false);
    }
  }

  async function saveRoomSettings(next: {
    name: string;
    description: string;
    photo: File | null;
    removePhoto: boolean;
  }) {
    if (!selectedSlug || !roomDetail) throw new Error('Room not found');
    let avatarFileId: number | undefined;
    if (next.photo) {
      const up = await uploadFile(next.photo, roomDetail.id);
      avatarFileId = up.fileId;
    }
    const payload: {
      name: string;
      description: string | null;
      avatar_file_id?: number | null;
    } = {
      name: next.name.trim(),
      description: next.description.trim() || null,
    };
    if (avatarFileId !== undefined) payload.avatar_file_id = avatarFileId;
    else if (next.removePhoto) payload.avatar_file_id = null;
    const updated = (await updateRoom(selectedSlug, payload)).data;
    setRoomDetail((prev) =>
      prev
        ? {
            ...prev,
            ...updated,
            name: updated.name,
            description: updated.description,
            avatar_url: updated.avatar_url,
          }
        : prev
    );
    setRooms((prev) =>
      prev.map((r) =>
        r.slug === selectedSlug
          ? {
              ...r,
              name: updated.name,
              avatar_url: updated.avatar_url,
              description: updated.description,
            }
          : r
      )
    );
    toast('Room updated');
  }

  const openRoomBySlug = useCallback(
    (slug: string) => {
      setSelectedSlug(slug);
      setLeftOpen(false);
      if (location.pathname !== `/rooms/${encodeURIComponent(slug)}`) {
        navigate(`/rooms/${encodeURIComponent(slug)}`);
      }
    },
    [location.pathname, navigate]
  );

  useEffect(() => {
    const m = location.pathname.match(/^\/rooms\/(.+)$/);
    const slug = m ? decodeURIComponent(m[1]) : null;
    if (slug && slug !== selectedSlugRef.current) setSelectedSlug(slug);
  }, [location.pathname]);

  const loadPeople = useCallback(
    async (roomList: RoomListItemDto[]) => {
      const byName = new Map<string, ContactVM>();
      roomList.forEach((r) => {
        if (r.type === 'direct' && r.peer && r.peer.username !== meUsername) {
          byName.set(r.peer.username, {
            username: r.peer.username,
            display_name: r.peer.display_name || r.peer.username,
            avatar_url: r.peer.avatar_url ?? '',
            is_online: !!r.peer.is_online,
            directSlug: r.slug,
          });
        }
        (r.member_previews ?? []).forEach((mp) => {
          if (mp.username === meUsername || byName.has(mp.username)) return;
          byName.set(mp.username, {
            username: mp.username,
            display_name: mp.display_name || mp.username,
            avatar_url: mp.avatar_url ?? '',
            is_online: false,
            directSlug: null,
          });
        });
      });
      const enrich = roomList.slice(0, 25);
      for (const r of enrich) {
        let cursor: string | null = null;
        for (let page = 0; page < 3; page += 1) {
          try {
            const res = await getRoomMembers(r.slug, cursor, 100);
            res.data.items.forEach((mem) => {
              if (mem.username === meUsername) return;
              const existing = byName.get(mem.username);
              if (existing) {
                if (r.type === 'direct' && !existing.directSlug) existing.directSlug = r.slug;
                return;
              }
              byName.set(mem.username, {
                username: mem.username,
                display_name: mem.display_name || mem.username,
                avatar_url: mem.avatar_url ?? '',
                is_online: !!mem.is_online,
                directSlug: r.type === 'direct' ? r.slug : null,
              });
            });
            cursor = res.data.next_cursor;
            if (!cursor) break;
          } catch {
            break;
          }
        }
      }
      const list = Array.from(byName.values());
      for (let i = 0; i < list.length; i += 50) {
        const chunk = list.slice(i, i + 50);
        try {
          const res = await getPresence(chunk.map((c) => c.username));
          const map = new Map(res.data.map((p) => [p.username, p.is_online]));
          chunk.forEach((c) => {
            if (map.has(c.username)) c.is_online = !!map.get(c.username);
          });
        } catch {
          // keep peer presence
        }
      }
      list.sort((a, b) => a.display_name.localeCompare(b.display_name));
      setContacts(list);
    },
    [meUsername]
  );

  const refreshBellData = useCallback(async () => {
    const [notifRes, reqRes, countRes] = await Promise.allSettled([
      getNotifications(null, 50, true),
      listMessageRequests('incoming'),
      getUnreadCount(),
    ]);
    if (notifRes.status === 'fulfilled') setNotifications(notifRes.value.data.items ?? []);
    if (reqRes.status === 'fulfilled') setRequests(reqRes.value.data ?? []);
    if (countRes.status === 'fulfilled') setUnreadCount(countRes.value.data.count ?? 0);
  }, []);

  const loadRooms = useCallback(async () => {
    try {
      const res = await getRoomPreview(null, 50);
      const items = res.data.items ?? [];
      setRooms(items);
      setRoomsCursor(res.data.next_cursor ?? null);
      void loadPeople(items);
      return items;
    } catch {
      return [] as RoomListItemDto[];
    }
  }, [loadPeople]);

  useEffect(() => {
    let cancelled = false;
    (async () => {
      const items = await loadRooms();
      if (cancelled) return;
      try {
        const c = await getUnreadCount();
        if (!cancelled) setUnreadCount(c.data.count ?? 0);
      } catch {
        // ignore
      }
      if (!selectedSlugRef.current && items.length > 0) {
        const first = items[0].slug;
        setSelectedSlug(first);
        navigate(`/rooms/${encodeURIComponent(first)}`, { replace: true });
      }
    })();
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    getMyProfile()
      .then((res) => setMyProfile(res.data))
      .catch(() => undefined);
    getSettings()
      .then((res) => setUserSettings(res.data))
      .catch(() => undefined);
  }, []);

  useEffect(() => {
    try {
      window.localStorage.setItem('fh-col', collapsed ? '1' : '');
    } catch {
      // ignore
    }
  }, [collapsed]);

  useEffect(() => {
    if (!selectedSlug) {
      setRoomDetail(null);
      setMembers([]);
      setMemberCount(0);
      return;
    }
    let cancelled = false;
    setRoomDetail(null);
    getRoom(selectedSlug)
      .then(async (res) => {
        if (cancelled) return;
        setRoomDetail(res.data);
        setMemberCount(res.data.members_count || (res.data.members?.length ?? 0));
        const all: RoomMemberDto[] = [];
        let cursor: string | null = null;
        for (let page = 0; page < 5; page += 1) {
          try {
            const mres = await getRoomMembers(selectedSlug, cursor, 100);
            all.push(...(mres.data.items ?? []));
            cursor = mres.data.next_cursor;
            if (!cursor) break;
          } catch {
            break;
          }
        }
        if (cancelled) return;
        if (all.length > 0) {
          setMembers(all);
          setMemberCount((prev) => Math.max(prev, all.length));
        } else if (res.data.members) {
          setMembers(
            res.data.members.map((m) => ({
              username: m.username,
              display_name: m.display_name,
              avatar_url: m.avatar_url,
              role: m.username === meUsername ? 'owner' : 'member',
              joined_at: '',
              is_online: null,
            }))
          );
        }
        const names = all.map((m) => m.username).filter(Boolean);
        for (let i = 0; i < names.length; i += 50) {
          try {
            const pres = await getPresence(names.slice(i, i + 50));
            if (cancelled) return;
            setPresence((prev) => {
              const next = { ...prev };
              pres.data.forEach((p) => {
                next[p.username] = p.is_online;
              });
              return next;
            });
          } catch {
            // ignore
          }
        }
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [selectedSlug, meUsername]);

  const refreshMembers = useCallback(async (slug: string) => {
    const all: RoomMemberDto[] = [];
    let cursor: string | null = null;
    for (let page = 0; page < 5; page += 1) {
      try {
        const mres = await getRoomMembers(slug, cursor, 100);
        all.push(...(mres.data.items ?? []));
        cursor = mres.data.next_cursor;
        if (!cursor) break;
      } catch {
        break;
      }
    }
    setMembers(all);
    setMemberCount((prev) => Math.max(prev, all.length));
    const names = all.map((m) => m.username).filter(Boolean);
    for (let i = 0; i < names.length; i += 50) {
      try {
        const pres = await getPresence(names.slice(i, i + 50));
        setPresence((prev) => {
          const next = { ...prev };
          pres.data.forEach((p) => { next[p.username] = p.is_online; });
          return next;
        });
      } catch {
        // ignore
      }
    }
  }, []);

  async function handleAddMembers(raw: string): Promise<boolean> {
    if (!selectedSlug || !isOwner) return false;
    const names = raw.split(/[\s,]+/).map((s) => s.trim()).filter(Boolean);
    if (names.length === 0) return false;
    setAddingMember(true);
    setMemberError('');
    setMemberIssues([]);
    setMemberAddedCount(0);
    try {
      const res = await addMembers(selectedSlug, names);
      const added = res.data.added ?? [];
      const skipped = res.data.skipped ?? [];
      await refreshMembers(selectedSlug);

      if (skipped.length === 0) {
        if (added.length === 0) {
          setAddMemberInput('');
          setMemberError('No members were added.');
          return false;
        }
        setAddMemberInput('');
        setMemberError('');
        setMemberIssues([]);
        setMemberAddedCount(0);
        setAddMemberOpen(false);
        toast(`Added ${added.length === 1 ? added[0] : `${added.length} people`}`);
        return true;
      }

      setMemberIssues(skipped);
      setMemberAddedCount(added.length);
      if (added.length > 0) setAddMemberInput('');
      return false;
    } catch (err) {
      setMemberIssues([]);
      setMemberAddedCount(0);
      setMemberError(addMemberErrorMessage(err));
      return false;
    } finally {
      setAddingMember(false);
    }
  }

  function closeAddMembers() {
    setAddMemberOpen(false);
    setAddMemberInput('');
    setMemberError('');
    setMemberIssues([]);
    setMemberAddedCount(0);
  }

  function openAddMembers() {
    setAddMemberInput('');
    setMemberError('');
    setMemberIssues([]);
    setMemberAddedCount(0);
    setAddMemberOpen(true);
  }

  useEffect(() => {
    if (tab !== 'disc') return;
    let cancelled = false;
    const t = window.setTimeout(async () => {
      try {
        const res = await discoverRooms(query.trim(), null, 30);
        if (!cancelled) {
          setDiscoverItems(res.data.items ?? []);
          setDiscoverCursor(res.data.next_cursor ?? null);
        }
      } catch {
        // ignore
      }
    }, 300);
    return () => {
      cancelled = true;
      window.clearTimeout(t);
    };
  }, [tab, query, discRefresh]);

  useEffect(() => {
    if (callStatus !== 'live' && callStatus !== 'connecting') return;
    const id = window.setInterval(() => {
      const sec = startedAtRef.current ? Math.floor((Date.now() - startedAtRef.current) / 1000) : 0;
      secondsRef.current = sec;
      setSeconds(sec);
    }, 1000);
    return () => window.clearInterval(id);
  }, [callStatus]);

  const cleanupCall = useCallback(() => {
    setCallStatus('idle');
    setActiveCall(null);
    setCredentials(null);
    setIncoming(null);
    setSeconds(0);
    secondsRef.current = 0;
    startedAtRef.current = 0;
  }, []);

  const playNotifySound = useCallback(() => {
    try {
      if (!audioCtxRef.current) {
        const Ctor = window.AudioContext || (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
        if (!Ctor) return;
        audioCtxRef.current = new Ctor();
      }
      const ctx = audioCtxRef.current;
      if (ctx.state === 'suspended') void ctx.resume();
      const osc = ctx.createOscillator();
      const gain = ctx.createGain();
      osc.type = 'sine';
      osc.frequency.value = 880;
      gain.gain.setValueAtTime(0.12, ctx.currentTime);
      gain.gain.exponentialRampToValueAtTime(0.001, ctx.currentTime + 0.25);
      osc.connect(gain);
      gain.connect(ctx.destination);
      osc.start();
      osc.stop(ctx.currentTime + 0.25);
    } catch {
      // Sound is best-effort.
    }
  }, []);

  useEffect(() => {
    if (lastProcessedRef.current >= frames.length) {
      lastProcessedRef.current = frames.length;
      return;
    }
    const fresh = frames.slice(lastProcessedRef.current);
    lastProcessedRef.current = frames.length;
    fresh.forEach((frame) => {
      if (frame.type === 'notification') {
        setNotifications((prev) => {
          if (prev.some((n) => n.id === frame.notification.id)) return prev;
          return [frame.notification, ...prev];
        });
        setUnreadCount((prev) => prev + 1);
        setBadgePop(true);
        window.setTimeout(() => setBadgePop(false), 400);
        const s = userSettingsRef.current;
        if (s) {
          const mentionsMe = !!meUsername && frame.notification.preview.includes(`@${meUsername}`);
          const allowed = !s.notify_mentions_only || mentionsMe;
          if (allowed && s.notify_sounds) playNotifySound();
          if (
            allowed &&
            s.notify_desktop &&
            document.hidden &&
            typeof Notification !== 'undefined' &&
            Notification.permission === 'granted'
          ) {
            try {
              new Notification('ChatRoom', {
                body: frame.notification.preview || 'New notification',
              });
            } catch {
              // Desktop notifications are best-effort.
            }
          }
        }
      } else if (frame.type === 'presence') {
        setPresence((prev) => ({ ...prev, [frame.username]: frame.is_online }));
        setContacts((prev) =>
          prev.map((c) => (c.username === frame.username ? { ...c, is_online: frame.is_online } : c))
        );
      } else if (frame.type === 'room_activity') {
        setRooms((prev) =>
          prev.map((r) =>
            r.slug === frame.room_slug
              ? { ...r, last_message: frame.last_message, last_message_at: frame.last_message.created_at, unread_count: frame.unread_count }
              : r
          )
        );
        if (frame.room_slug === selectedSlugRef.current) {
          setRooms((prev) => prev.map((r) => (r.slug === frame.room_slug ? { ...r, unread_count: 0 } : r)));
        }
      } else if (frame.type === 'call_ringing') {
        if (activeCallRef.current?.id === frame.call_id) return;
        setIncoming(frame);
        setCallStatus((prev) => (prev === 'live' ? prev : 'ringing'));
        toast(`${frame.caller_username} is calling`);
        openRoomBySlug(frame.room_slug);
        setRightOpen(true);
        setRightClosed(false);
      } else if (frame.type === 'call_in_progress') {
        if (activeCallRef.current?.id === frame.call_id) {
          setActiveCall((prev) => (prev ? { ...prev, participant_count: frame.participant_count } : prev));
        }
      } else if (frame.type === 'call_answered_elsewhere') {
        const matches =
          activeCallRef.current?.id === frame.call_id || incomingRef.current?.call_id === frame.call_id;
        if (matches && frame.answered_by_user_id !== user?.id) {
          cleanupCall();
          toast('Call answered on another device');
        }
      } else if (frame.type === 'call_ended') {
        const wasActive = activeCallRef.current?.id === frame.call_id;
        const wasIncoming = incomingRef.current?.call_id === frame.call_id;
        if (wasActive || wasIncoming) {
          const dur = secondsRef.current;
          cleanupCall();
          if (wasActive && dur > 0) toast(`Call ended · ${fmtClock(dur)}`);
          else if (wasIncoming) toast('Call ended');
        }
      } else if (frame.type === 'call_warning') {
        if (activeCallRef.current?.id === frame.call_id) toast('This call ends in 5 minutes');
      }
    });
  }, [frames, toast, openRoomBySlug, cleanupCall, user?.id, meUsername, playNotifySound]);

  const onReadUpTo = useCallback((slug: string, upToId: number) => {
    void upToId;
    setRooms((prev) => prev.map((r) => (r.slug === slug ? { ...r, unread_count: 0 } : r)));
  }, []);

  const silentlyEndCallForRoom = useCallback(
    async (slug: string) => {
      const call = activeCallRef.current;
      if (call && call.room_slug === slug) {
        try {
          await endCallApi(call.id, call.started_by === user?.id);
        } catch {
          // ignore
        }
        cleanupCall();
      }
    },
    [cleanupCall, user?.id]
  );

  const confirmWith = (spec: ConfirmSpec) => {
    confirmActionRef.current = spec.action;
    setConfirmSpec(spec);
    if (!confirmRef.current?.open) confirmRef.current?.showModal();
  };

  const handleLeave = () => {
    if (!selectedSlug || !roomDetail) return;
    const slug = selectedSlug;
    const name = selectedName;
    confirmWith({
      title: `Leave ${name}?`,
      body: 'You will stop getting messages from this room.',
      ok: 'Leave',
      danger: false,
      action: async () => {
        try {
          await leaveRoom(slug);
        } catch (err) {
          toast(parseApiError(err, 'Could not leave this room.').message);
          return;
        }
        await silentlyEndCallForRoom(slug);
        const items = await loadRooms();
        toast(`Left ${name}`);
        const next = items.find((r) => r.slug !== slug);
        if (next) openRoomBySlug(next.slug);
        else {
          setSelectedSlug(null);
          navigate('/rooms', { replace: true });
        }
      },
    });
  };

  const handleDelete = () => {
    if (!selectedSlug) return;
    const slug = selectedSlug;
    const name = selectedName;
    confirmWith({
      title: `Delete ${name}?`,
      body: 'This removes the room for everyone. This cannot be undone.',
      ok: 'Delete',
      danger: true,
      action: async () => {
        try {
          await deleteRoom(slug);
        } catch (err) {
          toast(parseApiError(err, 'Could not delete this room.').message);
          return;
        }
        await silentlyEndCallForRoom(slug);
        const items = await loadRooms();
        toast(`Deleted ${name}`);
        const next = items.find((r) => r.slug !== slug);
        if (next) openRoomBySlug(next.slug);
        else {
          setSelectedSlug(null);
          navigate('/rooms', { replace: true });
        }
      },
    });
  };

  const handleKickMember = (member: RoomMemberDto) => {
    if (!selectedSlug || !isOwner || isDirect || member.username === meUsername) return;
    const username = member.username;
    const name = member.display_name || username;
    confirmWith({
      title: `Kick ${name}?`,
      body: `${name} will leave this room and stop getting messages. You can re-invite them later.`,
      ok: 'Kick',
      danger: true,
      action: async () => {
        try {
          await removeMember(selectedSlug, username);
          await refreshMembers(selectedSlug);
          toast(`Kicked ${name}`);
        } catch (err) {
          toast(parseApiError(err, 'Could not kick this member.').message);
        }
      },
    });
  };

  const handleJoinDiscover = async (item: DiscoverRoomDto) => {
    try {
      await joinRoom(item.slug);
      const items = await loadRooms();
      setDiscoverItems((prev) => prev.filter((d) => d.slug !== item.slug));
      toast(`Joined ${item.name}`);
      const joined = items.find((r) => r.slug === item.slug);
      if (joined) openRoomBySlug(item.slug);
    } catch (err) {
      toast(parseApiError(err, 'Could not join this room.').message);
    }
  };

  const handleSkipDiscover = async (item: DiscoverRoomDto) => {
    const remaining = discoverItems.filter((d) => d.slug !== item.slug);
    setDiscoverItems(remaining);
    if (remaining.length === 0 && discoverCursor) {
      try {
        const res = await discoverRooms(query.trim(), discoverCursor, 30);
        setDiscoverItems(res.data.items ?? []);
        setDiscoverCursor(res.data.next_cursor ?? null);
      } catch {
        // ignore
      }
    }
  };

  const startCall = async (type: CallType) => {
    if (!selectedSlug || callStatus === 'live' || callStatus === 'connecting') return;
    setCallStatus('connecting');
    setRightOpen(true);
    setRightClosed(false);
    startedAtRef.current = Date.now();
    secondsRef.current = 0;
    try {
      const res = await startCallApi({ room_slug: selectedSlug, type });
      setActiveCall(res.data);
      const tok = await getCallToken(res.data.id);
      setCredentials(tok.data);
      setActiveCall(tok.data.call ?? res.data);
      setCallStatus('live');
      setIncoming(null);
    } catch (err) {
      cleanupCall();
      toast(parseApiError(err, 'Could not start the call.').message);
    }
  };

  const answerIncoming = async () => {
    if (!incoming) return;
    const callId = incoming.call_id;
    setCallStatus('connecting');
    startedAtRef.current = Date.now();
    try {
      const res = await answerCall(callId, clientId);
      setActiveCall(res.data);
      const tok = await getCallToken(callId);
      setCredentials(tok.data);
      setActiveCall(tok.data.call ?? res.data);
      setCallStatus('live');
      setIncoming(null);
    } catch (err) {
      toast(parseApiError(err, 'Could not answer the call.').message);
      setCallStatus(incomingRef.current ? 'ringing' : 'idle');
    }
  };

  const declineIncoming = async () => {
    if (!incoming) return;
    const callId = incoming.call_id;
    cleanupCall();
    try {
      await declineCall(callId);
    } catch {
      // ignore
    }
  };

  const endActiveCall = async () => {
    const call = activeCallRef.current;
    cleanupCall();
    if (call) {
      try {
        await endCallApi(call.id, call.started_by === user?.id);
      } catch {
        // ignore
      }
    }
  };

  const hostMute = async (userId: number) => {
    const call = activeCallRef.current;
    if (!call) return;
    try {
      await muteCallParticipant(call.id, userId);
    } catch (err) {
      toast(parseApiError(err, 'Could not mute that participant.').message);
    }
  };

  const onListScroll = async (e: React.UIEvent<HTMLDivElement>) => {
    const el = e.currentTarget;
    if (el.scrollTop + el.clientHeight < el.scrollHeight - 80) return;
    if (tab === 'rooms' && roomsCursor) {
      try {
        const res = await getRoomPreview(roomsCursor, 50);
        setRooms((prev) => [...prev, ...(res.data.items ?? [])]);
        setRoomsCursor(res.data.next_cursor ?? null);
      } catch {
        // ignore
      }
    } else if (tab === 'disc' && discoverCursor) {
      try {
        const res = await discoverRooms(query.trim(), discoverCursor, 30);
        setDiscoverItems((prev) => [...prev, ...(res.data.items ?? [])]);
        setDiscoverCursor(res.data.next_cursor ?? null);
      } catch {
        // ignore
      }
    }
  };

  const openBell = async () => {
    const next = !bellOpen;
    setBellOpen(next);
    if (next) {
      setCollapsed(false);
      await refreshBellData();
      try {
        await markNotificationsRead();
      } catch {
        // ignore
      }
      setUnreadCount(0);
    }
  };

  const acceptRequest = async (req: MessageRequestDto) => {
    try {
      const res = await acceptMessageRequest(req.id);
      setRequests((prev) => prev.filter((r) => r.id !== req.id));
      await loadRooms();
      if (res.data?.slug) openRoomBySlug(res.data.slug);
      toast(`You and ${req.from_username} can message now`);
    } catch (err) {
      toast(parseApiError(err, 'Could not accept that request.').message);
    }
  };

  const declineRequest = async (req: MessageRequestDto) => {
    try {
      await declineMessageRequest(req.id);
      setRequests((prev) => prev.filter((r) => r.id !== req.id));
    } catch (err) {
      toast(parseApiError(err, 'Could not decline that request.').message);
    }
  };

  const messageContact = async (contact: ContactVM) => {
    if (contact.directSlug) {
      openRoomBySlug(contact.directSlug);
      return;
    }
    try {
      await createMessageRequest({
        to_username: contact.username,
        first_message: `Hi ${contact.display_name}`,
      });
      setSentRequests((prev) => new Set(prev).add(contact.username));
      toast(`Request sent to ${contact.display_name}`);
    } catch (err) {
      const parsed = parseApiError(err, 'Could not send that request.');
      if (parsed.code === 'incoming_request_exists') {
        toast(`${contact.display_name} already sent you a request`);
        await refreshBellData();
      } else {
        toast(parsed.message);
      }
    }
  };

  const filteredRooms = useMemo(() => {
    const q = query.trim().toLowerCase();
    const robotOn = userSettings?.robot_enabled !== false;
    return rooms.filter(
      (r) =>
        robotOn || (r.peer?.username ?? '') !== 'robot',
    ).filter(
      (r) =>
        !q ||
        roomDisplayName(r).toLowerCase().includes(q) ||
        r.name.toLowerCase().includes(q) ||
        (r.peer?.username ?? '').toLowerCase().includes(q)
    );
  }, [rooms, query, userSettings?.robot_enabled]);

  const filteredContacts = useMemo(() => {
    const q = query.trim().toLowerCase();
    if (!q) return contacts;
    return contacts.filter(
      (c) => c.display_name.toLowerCase().includes(q) || c.username.toLowerCase().includes(q)
    );
  }, [contacts, query]);

  const searchPlaceholder =
    tab === 'rooms' ? 'Search rooms' : tab === 'disc' ? 'Search public rooms' : 'Search people';

  const myName = myProfile
    ? myProfile.display_name || myProfile.username
    : user?.username ?? '';
  const inCall = callStatus === 'live' || callStatus === 'connecting' || callStatus === 'ringing';

  const shownProfileName =
    profileDetails?.display_name || profileTarget?.display || profileTarget?.username || '';
  const shownProfileAvatar = profileDetails?.avatar_url || profileTarget?.avatar_url || null;
  const shownProfileOnline = profileDetails
    ? !isAssistantUsername(profileTarget?.username) && profileDetails.is_online
    : profileTarget
      ? !isAssistantUsername(profileTarget.username) && presence[profileTarget.username]
      : undefined;
  const profileContactData = profileTarget
    ? contacts.find((c) => c.username === profileTarget.username)
    : undefined;
  const isBlockedProfile = !!profileTarget && blockedUsers.includes(profileTarget.username);
  const profileMember = profileTarget
    ? members.find((m) => m.username === profileTarget.username)
    : undefined;
  const sharedRooms = profileTarget
    ? rooms
        .filter(
          (r) =>
            r.slug === selectedSlug ||
            (r.member_previews ?? []).some((mp) => mp.username === profileTarget.username)
        )
        .slice(0, 6)
    : [];
  const profileUser = profileTarget
    ? {
        name: shownProfileName,
        username: profileTarget.username,
        photoUrl: shownProfileAvatar,
        online: !!shownProfileOnline,
        lastSeen: profileDetails?.last_seen ?? '',
        bio: profileDetails?.bio,
        assistant: isAssistantUsername(profileTarget.username),
      }
    : null;
  const profileMembership = profileMember
    ? { role: profileMember.role, joinedLabel: profileMember.joined_at ? `Joined ${fmtWhen(profileMember.joined_at)}` : '—' }
    : null;
  const profileRooms = sharedRooms.map((r) => ({ id: r.slug, name: r.name, photoUrl: r.peer?.avatar_url || r.avatar_url, kind: 'room' as const }));

  const handleProfileChange = useCallback((p: UserProfileDto) => setMyProfile(p), []);
  const handleSettingsLoaded = useCallback((s: UserSettingsDto) => setUserSettings(s), []);

  function openSettings() {
    setSettingsOpenToken((t) => t + 1);
    if (!settingsRef.current?.open) settingsRef.current?.showModal();
  }

  function openProfile(username: string, display?: string, avatarUrl?: string | null) {
    setProfileDetails(null);
    setProfileTarget({ username, display, avatar_url: avatarUrl ?? null });
  }

  useEffect(() => {
    if (!profileTarget) return;
    let cancelled = false;
    getProfileByUsername(profileTarget.username)
      .then((r) => {
        if (!cancelled) setProfileDetails(r.data);
      })
      .catch(() => {
        if (!cancelled) setProfileDetails(null);
      });
    return () => {
      cancelled = true;
    };
  }, [profileTarget]);

  useEffect(() => {
    let cancelled = false;
    getBlocks()
      .then((r) => {
        if (!cancelled) setBlockedUsers((r.data ?? []).map((b) => b.username));
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, []);

  const handleProfileMessage = async () => {
    if (!profileTarget) return;
    setProfileTarget(null);
    if (profileContactData) {
      await messageContact(profileContactData);
      return;
    }
    await messageContact({
      username: profileTarget.username,
      display_name: shownProfileName || profileTarget.username,
      avatar_url: shownProfileAvatar ?? '',
      is_online: false,
      directSlug: null,
    });
  };

  const handleBlockToggle = () => {
    if (!profileTarget) return;
    const targetUsername = profileTarget.username;
    const targetName = shownProfileName || targetUsername;
    setProfileTarget(null);
    if (blockedUsers.includes(targetUsername)) {
      confirmWith({
        title: `Unblock ${targetName}?`,
        body: `@${targetUsername} will be able to message you again.`,
        ok: 'Unblock',
        action: async () => {
          try {
            await unblockUser(targetUsername);
            setBlockedUsers((prev) => prev.filter((u) => u !== targetUsername));
            toast(`Unblocked ${targetName}`);
          } catch (err) {
            toast(parseApiError(err, 'Could not unblock this person.').message);
          }
        },
      });
    } else {
      confirmWith({
        title: `Block ${targetName}?`,
        body: `@${targetUsername} won't be able to message you, and any pending message request between you will be cancelled. You can unblock them later from their profile.`,
        ok: 'Block',
        danger: true,
        action: async () => {
          try {
            await blockUser(targetUsername);
            setBlockedUsers((prev) => [...prev, targetUsername]);
            setContacts((prev) => prev.filter((c) => c.username !== targetUsername));
            setRequests((prev) => prev.filter((r) => r.from_username !== targetUsername));
            toast(`Blocked ${targetName}`);
          } catch (err) {
            toast(parseApiError(err, 'Could not block this person.').message);
          }
        },
      });
    }
  };

  const openReportForProfile = () => {
    if (!profileTarget) return;
    setReportTarget(profileTarget.username);
    setReportReason('spam');
    setReportDetails('');
    setProfileTarget(null);
    if (!reportRef.current?.open) reportRef.current?.showModal();
  };

  const submitReport = async () => {
    if (!reportTarget) return;
    try {
      await createReport({
        username: reportTarget,
        reason: reportReason,
        details: reportDetails.trim() || null,
      });
      reportRef.current?.close();
      toast('Report submitted. Thank you.');
    } catch (err) {
      toast(parseApiError(err, 'Could not submit this report.').message);
    }
  };

  return (
    <div className={`app${collapsed ? ' col' : ''}${rightClosed ? ' rclosed' : ''}${entering ? ' app-enter' : ''}`}>
      <section
        id="left"
        className={`pane${leftOpen ? ' o' : ''}`}
        aria-label="Rooms"
      >
        <div className="hd">
          <button
            type="button"
            className="ib"
            id="colb"
            aria-label={collapsed ? 'Expand panel' : 'Collapse panel'}
            onClick={() => setCollapsed((v) => !v)}
          >
            <Icon d="M15 5l-7 7 7 7" />
          </button>
          <h2 className="brand">
            <LogoMark />
            <Wordmark />
          </h2>
          <button type="button" className="ib" aria-label="Notifications" onClick={() => void openBell()}>
            <Icon d="M18 8a6 6 0 10-12 0c0 7-3 8-3 8h18s-3-1-3-8M10 21a2 2 0 004 0" />
            <span className={`bd${badgePop ? ' pop' : ''}`} hidden={unreadCount === 0} key={unreadCount}>
              {unreadCount}
            </span>
          </button>
        </div>

        {!bellOpen ? null : (
          <div className="dd" role="menu" aria-label="Notifications">
            {requests.length > 0 ? (
              <>
                <p className="nh">Message requests</p>
                {requests.map((req) => (
                  <div key={`req-${req.id}`} className="nitem">
                    <Avatar name={req.from_username} imageUrl={req.from_avatar_url} onClick={() => openProfile(req.from_username)} />
                    <span className="tx">
                      <b>{req.from_username}</b>
                      <small>
                        wants to message you
                        {req.first_message ? ` — “${req.first_message}”` : ''}
                      </small>
                      <div className="rq">
                        <button type="button" className="btn" onClick={() => void acceptRequest(req)}>
                          Accept
                        </button>
                        <button type="button" className="btn g" onClick={() => void declineRequest(req)}>
                          Decline
                        </button>
                      </div>
                    </span>
                  </div>
                ))}
              </>
            ) : null}
            {notifications.length > 0 ? (
              notifications.map((n) => (
                <button
                  key={`notif-${n.id}`}
                  type="button"
                  className="nitem"
                  onClick={async () => {
                    try {
                      await markNotificationRead(n.id);
                    } catch {
                      // ignore
                    }
                    setNotifications((prev) => prev.filter((x) => x.id !== n.id));
                    setBellOpen(false);
                    if (n.room_slug) openRoomBySlug(n.room_slug);
                  }}
                >
                  <span
                    role="button"
                    tabIndex={0}
                    aria-label={`View ${n.sender_username} profile`}
                    onClick={(e) => {
                      e.stopPropagation();
                      openProfile(n.sender_username);
                    }}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter' || e.key === ' ') {
                        e.preventDefault();
                        e.stopPropagation();
                        openProfile(n.sender_username);
                      }
                    }}
                  >
                    <Avatar name={n.sender_username} imageUrl={n.sender_avatar_url} />
                  </span>
                  <span className="tx">
                    <b>{n.sender_username}</b>
                    <small>{n.preview || 'New notification'}</small>
                  </span>
                  <span className="mu">{fmtWhen(n.created_at)}</span>
                </button>
              ))
            ) : requests.length === 0 ? (
              <p>You’re all caught up.</p>
            ) : null}
            <button
              type="button"
              className="mu b"
              onClick={async () => {
                try {
                  await markNotificationsRead();
                } catch {
                  // ignore
                }
                setNotifications([]);
                setUnreadCount(0);
                toast('All caught up');
              }}
            >
              Mark all as read
            </button>
          </div>
        )}

        <div className="tabs" role="tablist" aria-label="Browse">
          <button type="button" role="tab" aria-selected={tab === 'rooms'} onClick={() => setTab('rooms')}>
            <span className="tabic" aria-hidden="true">
              <svg viewBox="0 0 24 24">
                <path d="M4 11l8-7 8 7v9a1 1 0 0 1-1 1h-5v-6h-4v6H5a1 1 0 0 1-1-1z" />
              </svg>
            </span>
            Rooms
          </button>
          <button type="button" role="tab" aria-selected={tab === 'disc'} onClick={() => setTab('disc')}>
            <span className="tabic" aria-hidden="true">
              <svg viewBox="0 0 24 24">
                <circle cx="12" cy="12" r="9" />
                <path d="M15.5 8.5 13 13l-4.5 2.5L11 11z" />
              </svg>
            </span>
            Discover
          </button>
          <button type="button" role="tab" aria-selected={tab === 'ppl'} onClick={() => setTab('ppl')}>
            <span className="tabic" aria-hidden="true">
              <svg viewBox="0 0 24 24">
                <path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2" />
                <circle cx="9" cy="7" r="4" />
                <path d="M23 21v-2a4 4 0 0 0-3-3.9M16 3.1a2 2 0 0 1 0 3.8" />
              </svg>
            </span>
            People
          </button>
        </div>

        <div className="srch">
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <circle cx="11" cy="11" r="7" />
            <path d="M20 20l-3.5-3.5" />
          </svg>
          <input
            type="search"
            aria-label="Search"
            placeholder={searchPlaceholder}
            value={query}
            onChange={(e) => setQuery(e.target.value)}
          />
        </div>

        {isNarrow && tab === 'disc' ? (
          <DiscoverDeck
            items={discoverItems}
            onJoin={(item) => void handleJoinDiscover(item)}
            onSkip={(item) => void handleSkipDiscover(item)}
            onRefresh={() => setDiscRefresh((r) => r + 1)}
            onToast={toast}
            emptyHint={query.trim() ? 'No public rooms match that search.' : ''}
          />
        ) : (
        <div className="list" onScroll={(e) => void onListScroll(e)}>
          {tab === 'rooms' ? (
            filteredRooms.length === 0 ? (
              <p className="mu" style={{ padding: 12 }}>
                {query.trim() ? `No rooms match “${query.trim()}”. Create one instead.` : 'No rooms yet. Create one below.'}
              </p>
            ) : (
              filteredRooms.map((r, i) => (
                <button
                  key={r.slug}
                  type="button"
                  className="row"
                  style={{ '--i': i } as React.CSSProperties}
                  aria-current={r.slug === selectedSlug ? true : undefined}
                  onClick={() => openRoomBySlug(r.slug)}
                >
                  {r.peer ? (
                    <span
                      role="button"
                      tabIndex={0}
                      aria-label={`View ${r.peer.display_name || r.peer.username} profile`}
                      onClick={(e) => {
                        e.stopPropagation();
                        if (r.peer) openProfile(r.peer.username, r.peer.display_name, r.peer.avatar_url);
                      }}
                      onKeyDown={(e) => {
                        if (e.key === 'Enter' || e.key === ' ') {
                          e.preventDefault();
                          e.stopPropagation();
                          if (r.peer) openProfile(r.peer.username, r.peer.display_name, r.peer.avatar_url);
                        }
                      }}
                    >
                      <Avatar name={roomDisplayName(r)} imageUrl={r.peer.avatar_url} online={onlineBadge(r.peer.username, !!r.peer.is_online)} />
                    </span>
                  ) : (
                    <Avatar name={roomDisplayName(r)} imageUrl={r.avatar_url ?? undefined} />
                  )}
                  <span className="tx">
                    <b>{roomDisplayName(r)}</b>
                    <small>{previewText(r)}</small>
                  </span>
                  {r.unread_count > 0 && !r.muted ? <span className="un">{r.unread_count}</span> : null}
                </button>
              ))
            )
          ) : tab === 'disc' ? (
            discoverItems.length === 0 ? (
              <p className="mu" style={{ padding: 12 }}>
                {query.trim() ? 'No public rooms match that search.' : 'You’ve joined every room that matches.'}
              </p>
            ) : (
              discoverItems.map((d, i) => (
                <div
                  key={d.slug}
                  className="row"
                  style={{ '--i': i } as React.CSSProperties}
                  onClick={() => {
                    if (collapsed) setCollapsed(false);
                  }}
                >
                  <Avatar name={d.name} />
                  <span className="tx">
                    <b>{d.name}</b>
                    <small>{d.description || `${d.member_count} people`}</small>
                  </span>
                  <button
                    type="button"
                    className="btn"
                    style={{ padding: '8px 14px' }}
                    onClick={() => void handleJoinDiscover(d)}
                  >
                    Join
                  </button>
                </div>
              ))
            )
          ) : filteredContacts.length === 0 ? (
            <p className="mu" style={{ padding: 12 }}>
              {query.trim() ? 'No one matches.' : 'No one here yet. Join a room to meet people.'}
            </p>
          ) : (
            filteredContacts.map((c, i) => (
              <div
                key={c.username}
                className="row"
                style={{ '--i': i } as React.CSSProperties}
                onClick={() => {
                  if (collapsed) setCollapsed(false);
                }}
              >
                <Avatar name={c.display_name} imageUrl={c.avatar_url} online={onlineBadge(c.username, c.is_online)} onClick={() => openProfile(c.username, c.display_name, c.avatar_url)} />
                <span className="tx">
                  <b>{c.display_name}</b>
                  <small>{presenceLabel(c.username, c.is_online)}</small>
                </span>
                {c.directSlug ? (
                  <button type="button" className="btn g" style={{ padding: '8px 14px' }} onClick={() => openRoomBySlug(c.directSlug as string)}>
                    Message
                  </button>
                ) : (
                  <button
                    type="button"
                    className="btn g"
                    style={{ padding: '8px 14px' }}
                    disabled={sentRequests.has(c.username)}
                    onClick={() => void messageContact(c)}
                  >
                    {sentRequests.has(c.username) ? 'Request sent' : 'Message'}
                  </button>
                )}
              </div>
            ))
          )}
          {tab === 'disc' && discoverItems.length > 0 ? (
            <p className="mu" style={{ padding: 12 }}>
              Showing public rooms. Only rooms whose owners allow discovery appear here.{' '}
              <button
                type="button"
                className="lk"
                onClick={() => {
                  setQuery('');
                  openSettings();
                }}
              >
                Change
              </button>
            </p>
          ) : null}
        </div>
        )}

        <div className="foot">
          <button
            type="button"
            className="btn"
            id="mk"
            style={{ flex: 1 }}
            onClick={() => {
              if (!createRef.current?.open) createRef.current?.showModal();
            }}
          >
            Create room
          </button>
          <button type="button" id="me" aria-label="Open settings" onClick={() => openSettings()}>
            <Avatar name={myName || meUsername || '?'} imageUrl={myProfile?.avatar_url} />
          </button>
        </div>
      </section>

      <section id="center" className="pane" aria-label="Conversation">
        <div className="hd mainhd">
          <button type="button" className="ib narrow l" aria-label="Open rooms" onClick={() => setLeftOpen(true)}>
            <Icon d="M4 6h16M4 12h16M4 18h16" />
          </button>
          {selectedSlug ? (
            <Avatar
              name={selectedName}
              imageUrl={isDirect ? headerPeer?.avatar_url : roomDetail?.avatar_url ?? undefined}
              online={isDirect && headerPeer ? onlineBadge(headerPeer.username, !!headerPeer.is_online) : undefined}
              onClick={
                isDirect && headerPeer
                  ? () => openProfile(headerPeer.username, headerPeer.display_name, headerPeer.avatar_url)
                  : !isDirect
                    ? openRoomInfo
                    : undefined
              }
            />
          ) : null}
          <div className="htitle">
            <h2 id="rn">{selectedSlug ? selectedName : 'ChatRoom'}</h2>
            {selectedSlug ? (
              <span className="htype">
                {isDirect && isAssistantUsername(headerPeer?.username) ? ASSISTANT_LABEL : isDirect ? 'Direct message' : selectedRoom?.type === 'private' || roomDetail?.type === 'private' ? 'Private room' : 'Public room'}
              </span>
            ) : null}
          </div>
          <button type="button" className="ib" aria-label="Audio call" disabled={!selectedSlug || inCall} onClick={() => void startCall('audio')}>
            <Icon d="M5 4h4l2 5-2.5 1.5a12 12 0 005 5L15 13l5 2v4a2 2 0 01-2 2A16 16 0 013 6a2 2 0 012-2z" />
          </button>
          <button type="button" className="ib" aria-label="Video call" disabled={!selectedSlug || inCall} onClick={() => void startCall('video')}>
            <Icon d="M3 7a2 2 0 012-2h9a2 2 0 012 2v10a2 2 0 01-2 2H5a2 2 0 01-2-2zM16 10l5-3v10l-5-3" />
          </button>
          <button
            type="button"
            className="ib mtoggle"
            aria-label="Open members"
            aria-expanded={!rightClosed}
            onClick={() => {
              setRightOpen(true);
              setRightClosed(false);
            }}
          >
            <Icon d="M17 21v-2a4 4 0 00-4-4H5a4 4 0 00-4 4v2M23 21v-2a4 4 0 00-3-3.9M16 3.1a4 4 0 010 7.8" />
            <circle cx="9" cy="7" r="4" />
          </button>
        </div>
        <div className="sub">
          <span className="mstack" aria-hidden="true">
            {members.slice(0, 5).map((m) => (
              <Avatar key={m.username} name={m.display_name || m.username} imageUrl={m.avatar_url}
                onClick={() => openProfile(m.username, m.display_name || m.username, m.avatar_url)} />
            ))}
          </span>
          <span id="rm" className="mu" style={{ color: 'inherit' }}>
            {selectedSlug ? `${memberCount} people` : ''}
          </span>
        </div>
        <Conversation
          slug={selectedSlug}
          roomId={selectedRoomId}
          roomName={selectedName}
          meUsername={meUsername}
          onToast={toast}
          onReadUpTo={onReadUpTo}
          onProfileClick={(u) => openProfile(u)}
          autoDownloadMedia={userSettings?.auto_download_media !== false}
          blockedUsers={blockedUsers}
          peerUsername={isDirect && headerPeer ? headerPeer.username : null}
        />
      </section>

      <aside id="right" className={`pane${rightOpen ? ' o' : ''}`} aria-label="Members and calls">
        <div className="hd">
          <h2>{inCall ? 'In call' : 'Members'}</h2>
          {inCall ? (
            <span className="tm" id="tm">
              {fmtClock(seconds)}
            </span>
          ) : null}
          <button
            type="button"
            className="ib"
            aria-label="Close panel"
            onClick={() => {
              setRightOpen(false);
              setRightClosed(true);
            }}
          >
            <Icon d="M6 6l12 12M18 6L6 18" />
          </button>
        </div>

        {callStatus === 'live' && credentials && activeCall ? (
          <LiveKitRoom
            serverUrl={credentials.server_url}
            token={credentials.token}
            connect
            audio
            video={activeCall.type === 'video'}
            onConnected={() => {
              startedAtRef.current = Date.now() - secondsRef.current * 1000;
            }}
            onDisconnected={() => undefined}
            onError={(err) => toast(err.message)}
          >
            <LiveCallStage
              isVideoCall={activeCall.type === 'video'}
              isHost={activeCall.started_by === user?.id}
              onEnd={() => void endActiveCall()}
              onHostMute={(uid) => void hostMute(uid)}
              onToast={toast}
            />
          </LiveKitRoom>
        ) : callStatus === 'ringing' && incoming ? (
          <RingingGrid
            callerName={incoming.caller_username}
            callerAvatarUrl={
              members.find((m) => m.username === incoming.caller_username)?.avatar_url ||
              (headerPeer?.username === incoming.caller_username ? headerPeer.avatar_url : undefined)
            }
            onAnswer={() => void answerIncoming()}
            onDecline={() => void declineIncoming()}
          />
        ) : callStatus === 'connecting' ? (
          <>
            <div className="idle">
              <h3>Connecting…</h3>
              <p>Setting up your call.</p>
            </div>
            <div className="dock">
              <div className="ctls">
                <button
                  type="button"
                  className="ctl end"
                  aria-label="End call"
                  onClick={() => {
                    void endActiveCall();
                    cleanupCall();
                  }}
                >
                  <svg className="ico" viewBox="0 0 24 24" aria-hidden="true">
                    <path d="M3 15c5-5 13-5 18 0l-2 3-4-1v-3a10 10 0 00-6 0v3l-4 1z" />
                  </svg>
                </button>
              </div>
            </div>
          </>
        ) : (
          <div className="plist">
            {members.length === 0 ? (
              <p className="mu" style={{ padding: 12 }}>
                {selectedSlug ? 'No members to show.' : 'Open a room to see its members.'}
              </p>
            ) : (
              [...members]
                .sort((a, b) => {
                  const score = (m: RoomMemberDto) =>
                    (m.username === meUsername ? 0 : m.role === 'owner' ? 1 : 2);
                  return score(a) - score(b);
                })
                .map((m) => {
                  const online = isAssistantUsername(m.username)
                    ? undefined
                    : m.is_online !== null && m.is_online !== undefined
                      ? !!m.is_online
                      : presence[m.username];
                  return (
                    <div key={m.username} className="row">
                      <Avatar name={m.display_name || m.username} imageUrl={m.username === meUsername && myProfile?.avatar_url ? myProfile.avatar_url : m.avatar_url} online={online} onClick={() => openProfile(m.username, m.display_name || m.username, m.avatar_url)} />
                      <span className="tx">
                        <b>{m.display_name || m.username}</b>
                        <small>
                          {m.username === meUsername
                            ? 'You'
                            : isAssistantUsername(m.username)
                              ? ASSISTANT_LABEL
                              : m.role === 'owner'
                              ? 'Room creator'
                              : online === undefined
                                ? m.username
                                : online
                                  ? 'Online'
                                  : 'Away'}
                        </small>
                      </span>
                      {!isDirect && isOwner && m.username !== meUsername ? (
                        <button
                          type="button"
                          className="ib kickbtn"
                          aria-label={`Kick ${m.display_name || m.username}`}
                          title={`Kick ${m.display_name || m.username}`}
                          onClick={() => handleKickMember(m)}
                        >
                          <Icon d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4M16 17l5-5-5-5M21 12H9" />
                        </button>
                      ) : null}
                    </div>
                  );
                })
            )}
          </div>
        )}

        {!inCall && selectedSlug ? (
          <div className="foot">
            <button type="button" className="btn g" style={{ flex: 1 }} onClick={handleLeave}>
              Leave
            </button>
            {!isDirect && isOwner ? (
              <button
                type="button"
                id="panelAddMemberBtn"
                className="ib addmem"
                aria-label="Add members"
                title="Add members"
                onClick={openAddMembers}
              >
                <UserPlusIcon />
              </button>
            ) : null}
            {!isDirect && isOwner ? (
              <button type="button" className="btn x" onClick={handleDelete}>
                Delete
              </button>
            ) : null}
          </div>
        ) : null}
      </aside>

      <CreateRoomDialog
        dialogRef={createRef}
        onToast={toast}
        onCreated={async (slug, name) => {
          createRef.current?.close();
          await loadRooms();
          openRoomBySlug(slug);
          toast(`Created ${name}`);
        }}
      />

      <dialog id="dDel" ref={confirmRef} aria-labelledby="dDel-t">
        <h2 id="dDel-t">{confirmSpec?.title ?? ''}</h2>
        <p className="mu">{confirmSpec?.body ?? ''}</p>
        <div className="acts">
          <button type="button" className="btn g" onClick={() => confirmRef.current?.close()}>
            Cancel
          </button>
          <button
            type="button"
            className={`btn${confirmSpec?.danger ? ' x' : ''}`}
            onClick={async () => {
              confirmRef.current?.close();
              const action = confirmActionRef.current;
              confirmActionRef.current = null;
              if (action) await action();
            }}
          >
            {confirmSpec?.ok ?? 'OK'}
          </button>
        </div>
      </dialog>

      <SettingsDialog
        dialogRef={settingsRef}
        openToken={settingsOpenToken}
        myProfile={myProfile}
        onProfileChange={handleProfileChange}
        onSettingsLoaded={handleSettingsLoaded}
        selectedRoomId={selectedRoomId ?? rooms[0]?.id ?? null}
        onToast={toast}
        themeChoice={resolvedTheme}
        onThemeChoice={(t) => setChoice(t)}
        onLogout={async () => {
          settingsRef.current?.close();
          await logout();
          navigate('/login', { replace: true });
        }}
      />

{profileUser ? (
        <UserProfile
          user={profileUser}
          membership={profileMembership}
          rooms={profileRooms}
          isBlocked={isBlockedProfile}
          canKick={isOwner && !isDirect && !!profileMember && profileMember.username !== meUsername}
          onClose={() => setProfileTarget(null)}
          onMessage={handleProfileMessage}
          onToggleBlock={handleBlockToggle}
          onReport={openReportForProfile}
          onBlock={handleBlockToggle}
          onEditProfile={() => {
            setProfileTarget(null);
            openSettings();
          }}
          onKick={() => profileMember && handleKickMember(profileMember)}
          onOpenRoom={(r) => {
            setProfileTarget(null);
            openRoomBySlug(r.id);
          }}
        />
      ) : null}

      <dialog
        id="dRoomInfo"
        ref={roomInfoRef}
        className="pcard"
        aria-labelledby="dRoomInfo-t"
        onClick={(e) => {
          if (e.target === e.currentTarget) roomInfoRef.current?.close();
        }}
      >
        {roomDetail ? (
          <>
            <div className="phead">
              <Avatar
                name={selectedName}
                imageUrl={resolvedRoomAvatar ?? undefined}
                className="big"
              />
              <div>
                <h2 id="dRoomInfo-t">{selectedName}</h2>
                <p className="mu">
                  {isDirect ? 'Direct message' : roomDetail.type === 'private' ? 'Private room' : 'Public room'}
                  {' · '}
                  {roomDetail.members_count} {roomDetail.members_count === 1 ? 'person' : 'people'}
                </p>
              </div>
              <button
                type="button"
                className="ib"
                style={{ marginLeft: 'auto' }}
                aria-label="Close room info"
                onClick={() => roomInfoRef.current?.close()}
              >
                <Icon d="M18 6 6 18M6 6l12 12" />
              </button>
            </div>

            {roomDetail.description ? (
              <p style={{ marginTop: 12, whiteSpace: 'pre-wrap' }}>{roomDetail.description}</p>
            ) : (
              <p className="mu" style={{ marginTop: 12 }}>
                This room has no description yet.
              </p>
            )}

            {isOwner ? (
              <div className="psec">
                <h3>Room settings</h3>
                <input
                  id="roomAvatarInput"
                  ref={roomFileRef}
                  type="file"
                  accept="image/*"
                  hidden
                  onChange={(e) => void pickRoomPhoto(e.target.files?.[0] ?? null)}
                />
                <div className="acts" style={{ marginTop: 8 }}>
                  <button
                    type="button"
                    className="btn"
                    onClick={() => roomFileRef.current?.click()}
                  >
                    {roomAvatarFile || roomAvatarPreview || roomAvatarRemoved ? 'Change photo' : 'Change photo'}
                  </button>
                  {resolvedRoomAvatar || roomAvatarFile || roomAvatarPreview ? (
                    <button
                      type="button"
                      className="btn x"
                      onClick={() => {
                        setRoomAvatarFile(null);
                        if (roomAvatarPreview) URL.revokeObjectURL(roomAvatarPreview);
                        setRoomAvatarPreview(null);
                        setRoomAvatarRemoved(true);
                      }}
                    >
                      Remove photo
                    </button>
                  ) : null}
                </div>
                <label htmlFor="roomDesc" style={{ display: 'block', marginTop: 14 }}>
                  Description (max 200 characters)
                </label>
                <textarea
                  id="roomDesc"
                  className="in"
                  rows={3}
                  maxLength={200}
                  value={roomDescDraft}
                  onChange={(e) => setRoomDescDraft(e.target.value)}
                  placeholder="What is this room about?"
                  style={{ width: '100%', marginTop: 6 }}
                />
                {roomSaveError ? <p className="err" role="alert" style={{ marginTop: 8 }}>{roomSaveError}</p> : null}
                <div className="acts" style={{ marginTop: 12 }}>
                  <button
                    id="roomSaveBtn"
                    type="button"
                    className="btn g"
                    disabled={roomBusy}
                    onClick={() => void saveRoomInfo()}
                  >
                    {roomBusy ? 'Saving…' : 'Save changes'}
                  </button>
                  <button id="roomCancelBtn" type="button" className="btn" onClick={() => roomInfoRef.current?.close()}>
                    Cancel
                  </button>
                </div>
              </div>
            ) : (
              <div className="acts" style={{ marginTop: 12 }}>
                <button type="button" className="btn" onClick={() => { roomInfoRef.current?.close(); }}>
                  Close
                </button>
              </div>
            )}
          </>
        ) : null}
      </dialog>

      {roomSettingsOpen && roomDetail && isOwner ? (
        <RoomSettings
          room={{
            name: roomDetail.name,
            description: roomDetail.description ?? '',
            isPublic: roomDetail.type === 'public',
            memberCount: roomDetail.members_count,
            photoUrl: settingsPhotoUrl ?? '',
          }}
          onSave={saveRoomSettings}
          onClose={() => setRoomSettingsOpen(false)}
        />
      ) : null}

      <AddMembersDialog
        open={addMemberOpen}
        input={addMemberInput}
        error={memberError}
        issues={memberIssues}
        addedCount={memberAddedCount}
        busy={addingMember}
        onInput={setAddMemberInput}
        onSubmit={(names) => void handleAddMembers(names.join(", "))}
        onClose={closeAddMembers}
      />

      <dialog
        ref={reportRef}
        aria-labelledby="dRep-t"
        onClick={(e) => {
          if (e.target === e.currentTarget) reportRef.current?.close();
        }}
      >
        <h2 id="dRep-t">Report @{reportTarget ?? ''}</h2>
        <p className="mu">
          Reports are about a person, not a room. Tell us what happened and our team will review it.
        </p>
        <span className="mu" style={{ display: 'block', margin: '14px 0 8px', fontWeight: 600, color: 'var(--tx)' }}>
          Reason
        </span>
        <div className="seg wrap" role="radiogroup" aria-label="Report reason">
          {REPORT_REASONS.map((r) => (
            <label key={r.value}>
              <input
                type="radio"
                name="report-reason"
                checked={reportReason === r.value}
                onChange={() => setReportReason(r.value)}
              />
              <span>{r.label}</span>
            </label>
          ))}
        </div>
        <label htmlFor="repDetails">Details (optional)</label>
        <textarea
          id="repDetails"
          maxLength={500}
          rows={4}
          value={reportDetails}
          onChange={(e) => setReportDetails(e.target.value)}
          placeholder="Anything our team should know?"
        />
        <div className="acts">
          <button type="button" className="btn g" onClick={() => reportRef.current?.close()}>
            Cancel
          </button>
          <button type="button" className="btn" onClick={() => void submitReport()}>
            Submit report
          </button>
        </div>
      </dialog>

      <nav className="mnav" aria-label="Screens">
        <button
          type="button"
          aria-current={leftOpen && tab === 'rooms' ? true : undefined}
          onClick={() => {
            setTab('rooms');
            setLeftOpen(true);
            setRightOpen(false);
          }}
        >
          Rooms
        </button>
        <button
          type="button"
          aria-current={leftOpen && tab === 'disc' ? true : undefined}
          onClick={() => {
            setTab('disc');
            setLeftOpen(true);
            setRightOpen(false);
          }}
        >
          Discover
        </button>
        <button
          type="button"
          aria-current={!leftOpen && !rightOpen ? true : undefined}
          onClick={() => {
            setLeftOpen(false);
            setRightOpen(false);
          }}
        >
          Chat
        </button>
        <button
          type="button"
          aria-current={rightOpen ? true : undefined}
          onClick={() => setRightOpen(true)}
        >
          Members
        </button>
      </nav>

      <div className={`toast${toastOn ? ' s' : ''}`} role="status">
        {toastText}
      </div>
    </div>
  );
}

function DiscoverDeck({
  items,
  onJoin,
  onSkip,
  onRefresh,
  onToast,
  emptyHint,
}: {
  items: DiscoverRoomDto[];
  onJoin: (item: DiscoverRoomDto) => void;
  onSkip: (item: DiscoverRoomDto) => void;
  onRefresh: () => void;
  onToast: (text: string) => void;
  emptyHint: string;
}) {
  const top = items[0] ?? null;
  const [dx, setDx] = useState(0);
  const [dragging, setDragging] = useState(false);
  const [leaving, setLeaving] = useState<1 | -1 | null>(null);
  const startXRef = useRef<number | null>(null);
  const dxRef = useRef(0);

  useEffect(() => {
    setDx(0);
    dxRef.current = 0;
    setDragging(false);
    setLeaving(null);
    startXRef.current = null;
  }, [top?.slug]);

  const decide = (dir: 1 | -1) => {
    if (!top || leaving !== null) return;
    setLeaving(dir);
    const item = top;
    window.setTimeout(() => {
      if (dir > 0) {
        onJoin(item);
      } else {
        onToast('Skipped');
        onSkip(item);
      }
      setLeaving(null);
      setDx(0);
      dxRef.current = 0;
    }, 320);
  };

  if (!top) {
    return (
      <div className="mdeck">
        <div className="dempty">
          <h2 style={{ color: 'var(--tx)' }}>You have seen every room</h2>
          <p>{emptyHint || 'New public rooms show up here as people create them.'}</p>
          <button type="button" onClick={onRefresh}>
            Review rooms again
          </button>
        </div>
      </div>
    );
  }

  const joinOpacity = leaving === 1 ? 1 : Math.min(1, Math.max(0, dx / 90));
  const skipOpacity = leaving === -1 ? 1 : Math.min(1, Math.max(0, -dx / 90));
  const transform =
    leaving !== null
      ? `translateX(${leaving * 520}px) rotate(${leaving * 25}deg)`
      : dx !== 0
        ? `translateX(${dx}px) rotate(${dx / 18}deg)`
        : undefined;

  return (
    <>
      <div className="mdeck">
        <div
          className={`dcard${dragging ? ' drag' : ''}`}
          style={
            {
              '--h': hueFor(top.name),
              transform,
              opacity: leaving !== null ? 0 : 1,
            } as React.CSSProperties
          }
          onPointerDown={(e) => {
            if (leaving !== null) return;
            startXRef.current = e.clientX;
            e.currentTarget.setPointerCapture(e.pointerId);
            setDragging(true);
          }}
          onPointerMove={(e) => {
            if (startXRef.current === null) return;
            const next = e.clientX - startXRef.current;
            dxRef.current = next;
            setDx(next);
          }}
          onPointerUp={() => {
            const d = dxRef.current;
            setDragging(false);
            startXRef.current = null;
            if (d > 90) decide(1);
            else if (d < -90) decide(-1);
            else {
              setDx(0);
              dxRef.current = 0;
            }
          }}
          onPointerCancel={() => {
            setDragging(false);
            startXRef.current = null;
            setDx(0);
            dxRef.current = 0;
          }}
        >
          <span className="dhint j" style={{ opacity: joinOpacity }}>
            JOIN
          </span>
          <span className="dhint s" style={{ opacity: skipOpacity }}>
            SKIP
          </span>
          <h1>{top.name}</h1>
          {top.description ? <p className="dtags">{top.description}</p> : null}
          {top.tags.length > 0 ? (
            <p className="dtags">{top.tags.map((t) => `#${t}`).join('  ')}</p>
          ) : null}
          <div className="dstack" aria-hidden="true">
            {(top.member_previews ?? []).slice(0, 5).map((mp) => (
              <Avatar key={mp.username} name={mp.display_name || mp.username} imageUrl={mp.avatar_url} />
            ))}
          </div>
          <p className="dmeta">
            <b>{top.member_count} members</b>
            Public room
          </p>
        </div>
      </div>
      <div className="macts">
        <button type="button" aria-label="Skip room" onClick={() => decide(-1)}>
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="M18 6 6 18M6 6l12 12" />
          </svg>
        </button>
        <button type="button" className="join" onClick={() => decide(1)}>
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="M19 14c1.5-1.5 3-3.3 3-5.5A5.5 5.5 0 0 0 16.5 3c-1.8 0-3 .5-4.5 2-1.5-1.5-2.7-2-4.5-2A5.5 5.5 0 0 0 2 8.5c0 2.2 1.5 4 3 5.5l7 7z" />
          </svg>
          Join
        </button>
        <button
          type="button"
          aria-label="Save room"
          onClick={() => onToast(`Saved ${top.name}`)}
        >
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="M12 2l3.1 6.3 6.9 1-5 4.9 1.2 6.8L12 17.8 5.8 21 7 14.2 2 9.3l6.9-1z" />
          </svg>
        </button>
      </div>
    </>
  );
}

function CreateRoomDialog({
  dialogRef,
  onToast,
  onCreated,
}: {
  dialogRef: React.RefObject<HTMLDialogElement>;
  onToast: (text: string) => void;
  onCreated: (slug: string, name: string) => void | Promise<void>;
}) {
  const [name, setName] = useState('');
  const [type, setType] = useState<'public' | 'private'>('public');
  const [search, setSearch] = useState('');
  const [results, setResults] = useState<UserSearchResultDto[]>([]);
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    const q = search.trim();
    if (q.length < 2) {
      setResults([]);
      return;
    }
    let cancelled = false;
    const t = window.setTimeout(async () => {
      try {
        const res = await searchUsers(q);
        if (!cancelled) setResults(res.data ?? []);
      } catch {
        if (!cancelled) setResults([]);
      }
    }, 220);
    return () => {
      cancelled = true;
      window.clearTimeout(t);
    };
  }, [search]);

  const submit = async () => {
    const trimmed = name.trim();
    if (!trimmed && picked.size === 0) {
      onToast('Give your room a name first.');
      return;
    }
    setBusy(true);
    try {
      const res = await createRoom(trimmed || null, type, picked.size > 0 ? Array.from(picked) : null);
      const slug = res.data.slug;
      const display = trimmed || res.data.name;
      setName('');
      setSearch('');
      setResults([]);
      setPicked(new Set());
      setType('public');
      await onCreated(slug, display);
    } catch (err) {
      onToast(parseApiError(err, 'Could not create that room.').message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <dialog id="dMk" ref={dialogRef} aria-labelledby="dMk-t">
      <h2 id="dMk-t">Create a room</h2>
      <form
        onSubmit={(e) => {
          e.preventDefault();
          void submit();
        }}
      >
        <label htmlFor="mkName">Room name</label>
        <input
          id="mkName"
          type="text"
          maxLength={40}
          placeholder="e.g. Sunrise hikes"
          value={name}
          onChange={(e) => setName(e.target.value)}
        />
        <label>Visibility</label>
        <div className="seg" role="radiogroup" aria-label="Visibility">
          <label>
            <input type="radio" name="mkType" checked={type === 'public'} onChange={() => setType('public')} />
            <span>Public</span>
          </label>
          <label>
            <input type="radio" name="mkType" checked={type === 'private'} onChange={() => setType('private')} />
            <span>Private</span>
          </label>
        </div>
        <label htmlFor="mkSearch">Add people</label>
        <input
          id="mkSearch"
          type="search"
          placeholder="Search by name or username"
          value={search}
          onChange={(e) => setSearch(e.target.value)}
        />
        {search.trim().length >= 2 && results.length === 0 ? (
          <p className="mu" style={{ marginTop: 8 }}>
            No one by that name.
          </p>
        ) : null}
        <div className="res" style={{ marginTop: 8 }}>
          {results.map((u) => {
            const on = picked.has(u.username);
            return (
              <button
                key={u.username}
                type="button"
                aria-pressed={on}
                onClick={() =>
                  setPicked((prev) => {
                    const next = new Set(prev);
                    if (next.has(u.username)) next.delete(u.username);
                    else next.add(u.username);
                    return next;
                  })
                }
              >
                <Avatar name={u.display_name || u.username} imageUrl={u.avatar_url} />
                <span>
                  <b>{u.display_name || u.username}</b>{' '}
                  <span className="mu">@{u.username}</span>
                </span>
              </button>
            );
          })}
        </div>
        {picked.size > 0 ? (
          <p className="mu" style={{ marginTop: 8 }}>
            {picked.size} {picked.size === 1 ? 'person' : 'people'} picked
            {picked.size === 1 ? ' — this creates a direct message.' : '.'}
          </p>
        ) : null}
        <div className="acts">
          <button
            type="button"
            className="btn g"
            onClick={() => dialogRef.current?.close()}
          >
            Cancel
          </button>
          <button type="submit" className="btn" disabled={busy}>
            {busy ? 'Creating…' : 'Create'}
          </button>
        </div>
      </form>
    </dialog>
  );
}

interface SettingsFormState {
  display_name: string;
  username: string;
  bio: string;
  discoverable: boolean;
  require_message_approval: boolean;
  show_online: boolean;
  read_receipts: boolean;
  add_to_groups: string;
  notify_sounds: boolean;
  notify_desktop: boolean;
  notify_mentions_only: boolean;
  auto_download_media: boolean;
  robot_enabled: boolean;
}

function SettingsDialog({
  dialogRef,
  openToken,
  myProfile,
  onProfileChange,
  onSettingsLoaded,
  selectedRoomId,
  onToast,
  themeChoice,
  onThemeChoice,
  onLogout,
}: {
  dialogRef: React.RefObject<HTMLDialogElement>;
  openToken: number;
  myProfile: UserProfileDto | null;
  onProfileChange: (p: UserProfileDto) => void;
  onSettingsLoaded: (s: UserSettingsDto) => void;
  selectedRoomId: number | null;
  onToast: (text: string) => void;
  themeChoice: string;
  onThemeChoice: (t: 'light' | 'dark') => void;
  onLogout: () => void | Promise<void>;
}) {
  const [form, setForm] = useState<SettingsFormState>({
    display_name: '',
    username: '',
    bio: '',
    discoverable: true,
    require_message_approval: false,
    show_online: true,
    read_receipts: true,
    add_to_groups: 'contacts',
    notify_sounds: true,
    notify_desktop: false,
    notify_mentions_only: false,
    auto_download_media: true,
    robot_enabled: true,
  });
  const [avatarFile, setAvatarFile] = useState<File | null>(null);
  const [avatarPreview, setAvatarPreview] = useState<string | null>(null);
  const [avatarRemoved, setAvatarRemoved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [saveError, setSaveError] = useState('');
  const fileRef = useRef<HTMLInputElement | null>(null);
  const avatarPreviewRef = useRef<string | null>(null);

  useEffect(() => {
    return () => {
      const url = avatarPreviewRef.current;
      if (url) URL.revokeObjectURL(url);
      avatarPreviewRef.current = null;
    };
  }, []);

  useEffect(() => {
    if (openToken === 0) return;
    let cancelled = false;
    void (async () => {
      try {
        const [pRes, sRes] = await Promise.all([getMyProfile(), getSettings()]);
        if (cancelled) return;
        onProfileChange(pRes.data);
        const s: UserSettingsDto = sRes.data;
        onSettingsLoaded(s);
        setForm({
          display_name: pRes.data.display_name ?? '',
          username: pRes.data.username ?? '',
          bio: pRes.data.bio ?? '',
          discoverable: !!s.discoverable,
          require_message_approval: !!s.require_message_approval,
          show_online: !!s.show_online,
          read_receipts: !!s.read_receipts,
          add_to_groups: s.add_to_groups || 'contacts',
          notify_sounds: !!s.notify_sounds,
          notify_desktop: !!s.notify_desktop,
          notify_mentions_only: !!s.notify_mentions_only,
          auto_download_media: !!s.auto_download_media,
          robot_enabled: !!s.robot_enabled,
        });
      } catch {
        // keep defaults
      }
      if (!cancelled) {
        setAvatarFile(null);
        if (avatarPreviewRef.current) {
          URL.revokeObjectURL(avatarPreviewRef.current);
          avatarPreviewRef.current = null;
        }
        setAvatarPreview(null);
        setAvatarRemoved(false);
        setSaveError('');
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [openToken, onProfileChange, onSettingsLoaded]);

  const set = <K extends keyof SettingsFormState>(key: K, value: SettingsFormState[K]) =>
    setForm((prev) => ({ ...prev, [key]: value }));

  const toggle = (
    key: 'discoverable' | 'require_message_approval' | 'show_online' | 'read_receipts' | 'notify_sounds' | 'notify_desktop' | 'notify_mentions_only' | 'auto_download_media' | 'robot_enabled',
    title: string,
    desc?: string
  ) => (
    <label className="tg">
      <span>
        {title}
        {desc ? <small>{desc}</small> : null}
      </span>
      <input
        type="checkbox"
        className="sw"
        checked={!!form[key]}
        onChange={(e) => {
          set(key, e.target.checked as never);
          if (key === 'notify_desktop' && e.target.checked) {
            void Notification.requestPermission().catch(() => undefined);
          }
        }}
      />
    </label>
  );

  const onPickPhoto = async (file: File | null) => {
    if (!file) return;
    try {
      const bitmap = await createImageBitmap(file);
      const size = 160;
      const side = Math.min(bitmap.width, bitmap.height);
      const sx = (bitmap.width - side) / 2;
      const sy = (bitmap.height - side) / 2;
      const canvas = document.createElement('canvas');
      canvas.width = size;
      canvas.height = size;
      const ctx = canvas.getContext('2d');
      if (!ctx) return;
      ctx.drawImage(bitmap, sx, sy, side, side, 0, 0, size, size);
      bitmap.close();
      const blob = await new Promise<Blob | null>((res) => canvas.toBlob(res, 'image/webp', 0.85));
      if (!blob) return;
      const cropped = new File([blob], 'avatar.webp', { type: 'image/webp' });
      setAvatarFile(cropped);
      setAvatarRemoved(false);
      if (avatarPreviewRef.current) {
        URL.revokeObjectURL(avatarPreviewRef.current);
        avatarPreviewRef.current = null;
      }
      const preview = URL.createObjectURL(cropped);
      avatarPreviewRef.current = preview;
      setAvatarPreview(preview);
    } catch {
      onToast('Could not use that photo. Try another image.');
    }
  };

  const save = async () => {
    setBusy(true);
    setSaveError('');
    try {
      let avatarFileId: number | undefined;
      if (avatarFile) {
        if (!selectedRoomId) {
          setSaveError('Join a room before setting a photo.');
          onToast('Join a room before setting a photo.');
          setBusy(false);
          return;
        }
        const up = await uploadFile(avatarFile, selectedRoomId);
        avatarFileId = up.fileId;
      }
      if (avatarRemoved) {
        try {
          await deleteAvatar();
        } catch {
          // ignore
        }
      }
      // Only send fields that actually changed: the backend rejects an empty
      // display_name, and sending an unchanged username must not trip the
      // 30-day username-change cooldown.
      const payload: UpdateProfileRequest = { bio: form.bio.trim() };
      const dn = form.display_name.trim();
      if (dn) payload.display_name = dn;
      const un = form.username.trim();
      if (un && un.toLowerCase() !== (myProfile?.username ?? '').toLowerCase()) {
        payload.username = un;
      }
      if (avatarFileId !== undefined) payload.avatar_file_id = avatarFileId;
      const profileRes = await updateMyProfile(payload);
      onProfileChange(profileRes.data);
      const settingsRes = await updateSettings({
        discoverable: form.discoverable,
        require_message_approval: form.require_message_approval,
        show_online: form.show_online,
        read_receipts: form.read_receipts,
        add_to_groups: form.add_to_groups,
        notify_sounds: form.notify_sounds,
        notify_desktop: form.notify_desktop,
        notify_mentions_only: form.notify_mentions_only,
        auto_download_media: form.auto_download_media,
        robot_enabled: form.robot_enabled,
        theme: themeChoice,
      });
      onSettingsLoaded(settingsRes.data);
      dialogRef.current?.close();
      onToast('Settings saved');
    } catch (err) {
      const message = parseApiError(err, 'Could not save settings.').message;
      setSaveError(message);
      onToast(message);
    } finally {
      setBusy(false);
    }
  };

  const shownAvatar = avatarPreview || (avatarRemoved ? null : myProfile?.avatar_url);
  const resolvedShownAvatar = useResolvedAvatar(shownAvatar);
  const shownName = form.display_name || myProfile?.username || '';

  return (
    <dialog id="dSet" ref={dialogRef} aria-labelledby="dSet-t" onClose={() => {
      const url = avatarPreviewRef.current;
      if (url) URL.revokeObjectURL(url);
      avatarPreviewRef.current = null;
      setAvatarPreview(null);
    }}>
      <h2 id="dSet-t">Settings</h2>
      <div className="ph-row">
        <span
          className="av big"
          style={
            resolvedShownAvatar
              ? {
                  backgroundImage: `url(${resolvedShownAvatar})`,
                  backgroundSize: 'cover',
                  backgroundPosition: 'center',
                }
              : { background: `hsl(${hueFor(shownName || '?')},75%,72%)` }
          }
          aria-hidden="true"
        >
          {resolvedShownAvatar ? null : initials(shownName || '?')}
        </span>
        <div>
          <button type="button" className="lk" onClick={() => fileRef.current?.click()}>
            Change photo
          </button>
          {resolvedShownAvatar || avatarFile || avatarPreview ? (
            <button
              type="button"
              className="lk"
              style={{ marginLeft: 12 }}
onClick={() => {
                setAvatarFile(null);
                if (avatarPreviewRef.current) {
                  URL.revokeObjectURL(avatarPreviewRef.current);
                  avatarPreviewRef.current = null;
                }
                setAvatarPreview(null);
                setAvatarRemoved(true);
              }}
            >
              Remove
            </button>
          ) : null}
          <input
            ref={fileRef}
            type="file"
            accept="image/*"
            hidden
            aria-hidden="true"
            tabIndex={-1}
            onChange={(e) => {
              void onPickPhoto(e.target.files?.[0] ?? null);
              e.target.value = '';
            }}
          />
        </div>
      </div>

      <label htmlFor="sDisp">Display name</label>
      <input id="sDisp" type="text" maxLength={40} value={form.display_name} onChange={(e) => set('display_name', e.target.value)} />
      <label htmlFor="sUser">Username</label>
      <input id="sUser" type="text" maxLength={24} value={form.username} onChange={(e) => set('username', e.target.value)} />
      <label htmlFor="sBio">Bio</label>
      <input id="sBio" type="text" maxLength={90} value={form.bio} onChange={(e) => set('bio', e.target.value)} />

      <div className="sec">
        <h3>Privacy</h3>
        {toggle('discoverable', 'Discoverable', 'Appear in Discover for public rooms.')}
        {toggle('require_message_approval', 'Require approval', 'People need your approval before messaging you.')}
        {toggle('show_online', 'Show when online', 'Others can see when you are online.')}
        {toggle('read_receipts', 'Read receipts', 'Let others know when you have read a message.')}
        <label>Who can add you to groups</label>
        <div className="seg" role="radiogroup" aria-label="Who can add you to groups">
          {(
            [
              { value: 'everyone', label: 'Everyone' },
              { value: 'contacts', label: 'Contacts' },
              { value: 'nobody', label: 'Nobody' },
            ] as const
          ).map((opt) => (
            <label key={opt.value}>
              <input
                type="radio"
                name="sAdd"
                checked={form.add_to_groups === opt.value}
                onChange={() => set('add_to_groups', opt.value)}
              />
              <span>{opt.label}</span>
            </label>
          ))}
        </div>
      </div>

      <div className="sec">
        <h3>Notifications</h3>
        {toggle('notify_sounds', 'Sounds')}
        {toggle('notify_desktop', 'Desktop notifications')}
        {toggle('notify_mentions_only', 'Mentions only', 'Only notify you when someone mentions you.')}
      </div>

      <div className="sec">
        <h3>Media</h3>
        {toggle('auto_download_media', 'Auto-download media', 'Download videos and voice notes automatically. When off, tap the download button on a file to fetch it.')}
        {toggle('robot_enabled', 'Robot assistant', 'Show the Robot direct room in your chat list. The Robot greets you and can answer questions about ChatRoom (AI replies coming later).')}
      </div>

      <div className="sec">
        <h3>Appearance</h3>
        <div className="seg" role="radiogroup" aria-label="Theme">
          <label>
            <input type="radio" name="sTheme" checked={themeChoice === 'light'} onChange={() => onThemeChoice('light')} />
            <span>Light</span>
          </label>
          <label>
            <input type="radio" name="sTheme" checked={themeChoice === 'dark'} onChange={() => onThemeChoice('dark')} />
            <span>Dark</span>
          </label>
        </div>
      </div>

      <div className="er" role="alert">
        {saveError}
      </div>
      <div className="acts" style={{ justifyContent: 'space-between' }}>
        <button
          type="button"
          className="btn g"
          onClick={() => void onLogout()}
        >
          Sign out
        </button>
        <span style={{ display: 'flex', gap: 8 }}>
          <button type="button" className="btn g" onClick={() => dialogRef.current?.close()}>
            Cancel
          </button>
          <button type="button" className="btn" disabled={busy} onClick={() => void save()}>
            {busy ? 'Saving…' : 'Save'}
          </button>
        </span>
      </div>
    </dialog>
  );
}
