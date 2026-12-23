import React, { createContext, useContext, useEffect, useState } from 'react';
import { useAuth } from './AuthContext';
import { tokenStore } from '../auth/tokenStore';
import { refreshAccessToken } from '../auth/session';
import { isWsTicketAuthenticationFailure, requestWsTicket } from '../api/wsTicket';
import { assertNever } from '../types';
import type { CallStatus, CallType, UserServerFrame } from '../types';

interface UserRealtimeContextValue {
  connected: boolean;
  clientId: string;
  frames: UserServerFrame[];
}

const UserRealtimeContext = createContext<UserRealtimeContextValue | null>(null);

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null;
}

function isCallType(value: unknown): value is CallType {
  return value === 'audio' || value === 'video';
}

function isCallStatus(value: unknown): value is CallStatus {
  return value === 'ringing' ||
    value === 'active' ||
    value === 'ended' ||
    value === 'missed' ||
    value === 'declined' ||
    value === 'cancelled' ||
    value === 'busy';
}

function decodeFrame(value: unknown): UserServerFrame {
  if (!isRecord(value) || typeof value.type !== 'string') {
    throw new Error('Invalid user WebSocket frame.');
  }

  switch (value.type) {
    case 'call_ringing':
      if (typeof value.call_id === 'string' &&
          typeof value.room_slug === 'string' &&
          isCallType(value.call_type) &&
          typeof value.caller_id === 'number' &&
          typeof value.caller_username === 'string' &&
          typeof value.expires_at === 'string') {
        return {
          type: 'call_ringing',
          call_id: value.call_id,
          room_slug: value.room_slug,
          call_type: value.call_type,
          caller_id: value.caller_id,
          caller_username: value.caller_username,
          expires_at: value.expires_at,
        };
      }
      break;
    case 'call_answered_elsewhere':
      if (typeof value.call_id === 'string' && typeof value.answered_by_user_id === 'number') {
        return {
          type: 'call_answered_elsewhere',
          call_id: value.call_id,
          answered_by_user_id: value.answered_by_user_id,
        };
      }
      break;
    case 'call_ended':
      if (typeof value.call_id === 'string' &&
          typeof value.room_slug === 'string' &&
          isCallStatus(value.status) &&
          (value.end_reason === null || typeof value.end_reason === 'string')) {
        return {
          type: 'call_ended',
          call_id: value.call_id,
          room_slug: value.room_slug,
          status: value.status,
          end_reason: value.end_reason,
        };
      }
      break;
    case 'call_in_progress':
      if (typeof value.call_id === 'string' &&
          typeof value.room_slug === 'string' &&
          isCallType(value.call_type) &&
          typeof value.participant_count === 'number') {
        return {
          type: 'call_in_progress',
          call_id: value.call_id,
          room_slug: value.room_slug,
          call_type: value.call_type,
          participant_count: value.participant_count,
        };
      }
      break;
    case 'call_warning':
      if (typeof value.call_id === 'string' && value.warning === 'duration_limit_5_minutes') {
        return {
          type: 'call_warning',
          call_id: value.call_id,
          warning: 'duration_limit_5_minutes',
        };
      }
      break;
    case 'presence':
      if (typeof value.username === 'string' && typeof value.is_online === 'boolean') {
        return { type: 'presence', username: value.username, is_online: value.is_online };
      }
      break;
    case 'room_activity':
      if (typeof value.room_slug === 'string' &&
          isRecord(value.last_message) &&
          typeof value.last_message.id === 'number' &&
          typeof value.unread_count === 'number') {
        const lm = value.last_message;
        return {
          type: 'room_activity',
          room_slug: value.room_slug,
          last_message: {
            id: lm.id as number,
            kind: typeof lm.kind === 'string' ? lm.kind : 'text',
            preview: typeof lm.preview === 'string' ? lm.preview : '',
            sender_username: typeof lm.sender_username === 'string' ? lm.sender_username : '',
            sender_display_name: typeof lm.sender_display_name === 'string' ? lm.sender_display_name : '',
            created_at: typeof lm.created_at === 'string' ? lm.created_at : '',
          },
          unread_count: value.unread_count,
        };
      }
      break;
    case 'notification':
      if (isRecord(value.notification) &&
          typeof value.notification.id === 'number' &&
          typeof value.notification.sender_username === 'string' &&
          typeof value.notification.notif_type === 'string' &&
          typeof value.notification.preview === 'string' &&
          (value.notification.room_slug === null || typeof value.notification.room_slug === 'string') &&
          typeof value.notification.is_read === 'boolean' &&
          typeof value.notification.created_at === 'string') {
        return {
          type: 'notification',
          notification: {
            id: value.notification.id,
            sender_username: value.notification.sender_username,
            sender_avatar_url: typeof value.notification.sender_avatar_url === 'string' ? value.notification.sender_avatar_url : '',
            notif_type: value.notification.notif_type,
            preview: value.notification.preview,
            room_slug: value.notification.room_slug,
            is_read: value.notification.is_read,
            created_at: value.notification.created_at,
          },
        };
      }
      break;
    default:
      throw new Error(`Unknown user WebSocket frame type: ${value.type}`);
  }

  throw new Error(`Malformed user WebSocket frame: ${value.type}`);
}

function appendFrame(current: UserServerFrame[], frame: UserServerFrame): UserServerFrame[] {
  switch (frame.type) {
    case 'call_ringing':
    case 'call_answered_elsewhere':
    case 'call_ended':
    case 'call_in_progress':
    case 'call_warning':
    case 'notification':
    case 'presence':
    case 'room_activity':
      return [...current.slice(-199), frame];
    default:
      return assertNever(frame);
  }
}

export function UserRealtimeProvider({ children }: { children: React.ReactNode }) {
  const { user, loading } = useAuth();
  const [connected, setConnected] = useState(false);
  const [frames, setFrames] = useState<UserServerFrame[]>([]);
  const [clientId] = useState(() => window.crypto.randomUUID());

  useEffect(() => {
    if (loading || !user || !tokenStore.getAccess()) {
      setConnected(false);
      setFrames([]);
      return;
    }

    let disposed = false;
    let socket: WebSocket | null = null;
    let reconnectTimer: number | undefined;
    let pingTimer: number | undefined;
    let connecting = false;
    let reauthPending = false;
    let reconnectAttempts = 0;
    let authBlocked = false;
    let generation = 0;

    const scheduleReconnect = () => {
      if (disposed || authBlocked) return;
      window.clearTimeout(reconnectTimer);
      const delay = Math.min(30000, 1000 * 2 ** Math.min(reconnectAttempts, 5));
      reconnectAttempts += 1;
      const jittered = Math.round(delay * (0.8 + Math.random() * 0.4));
      reconnectTimer = window.setTimeout(() => void connect(), jittered);
    };

    const reauthenticate = async (current: WebSocket) => {
      if (reauthPending) return;
      reauthPending = true;
      const attempt = ++generation;
      try {
        await refreshAccessToken(tokenStore.getAccess());
        const ticket = await requestWsTicket('user', { clientId });
        if (!disposed && attempt === generation && current === socket && current.readyState === WebSocket.OPEN) {
          current.send(JSON.stringify({ type: 'reauth', ticket }));
        }
      } catch (error: unknown) {
        if (attempt === generation && current === socket) {
          authBlocked = isWsTicketAuthenticationFailure(error) || !tokenStore.getAccess();
          current.close();
        }
      }
    };

    const connect = async () => {
      if (disposed || connecting || socket?.readyState === WebSocket.OPEN) return;
      connecting = true;
      try {
        const ticket = await requestWsTicket('user', { clientId });
        if (disposed) return;
        const wsUrl = process.env.REACT_APP_WS_URL || 'ws://localhost:5086';
        const current = new WebSocket(
          `${wsUrl}/ws/user/?ticket=${encodeURIComponent(ticket)}&client_id=${encodeURIComponent(clientId)}`
        );
        socket = current;
        connecting = false;

        current.onopen = () => {
          if (!disposed) {
            reconnectAttempts = 0;
            setConnected(true);
            window.clearInterval(pingTimer);
            pingTimer = window.setInterval(() => {
              if (current.readyState === WebSocket.OPEN) {
                try {
                  current.send(JSON.stringify({ type: 'ping' }));
                } catch {
                  // ignore
                }
              }
            }, 20000);
          }
        };
        current.onmessage = (event: MessageEvent<string>) => {
          try {
            const value = JSON.parse(event.data) as unknown;
            if (isRecord(value) && value.type === 'auth_expiring') {
              void reauthenticate(current);
              return;
            }
            if (isRecord(value) && value.type === 'reauth_ok') {
              generation += 1;
              reauthPending = false;
              return;
            }
            if (isRecord(value) && value.type === 'reauth_failed') {
              authBlocked = true;
              generation += 1;
              current.close();
              return;
            }
            const frame = decodeFrame(value);
            setFrames((framesCurrent) => appendFrame(framesCurrent, frame));
          } catch (error) {
            if (process.env.NODE_ENV !== 'production') {
              console.error('Could not decode user WebSocket frame.', error);
            }
          }
        };
        current.onclose = () => {
          window.clearInterval(pingTimer);
          if (socket === current) socket = null;
          reauthPending = false;
          generation += 1;
          if (!disposed) {
            setConnected(false);
            scheduleReconnect();
          }
        };
        current.onerror = () => {
          if (!disposed) setConnected(false);
        };
      } catch (error: unknown) {
        connecting = false;
        if (isWsTicketAuthenticationFailure(error)) {
          authBlocked = true;
          return;
        }
        scheduleReconnect();
      }
    };

    void connect();

    return () => {
      disposed = true;
      window.clearTimeout(reconnectTimer);
      window.clearInterval(pingTimer);
      try {
        socket?.close();
      } catch {
        // ignore
      }
      socket = null;
      generation += 1;
      setConnected(false);
    };
  }, [clientId, loading, user?.id]);

  return (
    <UserRealtimeContext.Provider value={{ connected, clientId, frames }}>
      {children}
    </UserRealtimeContext.Provider>
  );
}

export function useUserRealtime() {
  const context = useContext(UserRealtimeContext);
  if (!context) throw new Error('useUserRealtime must be used within a UserRealtimeProvider');
  return context;
}
