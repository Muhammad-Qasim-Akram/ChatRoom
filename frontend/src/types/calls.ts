export type CallType = 'audio' | 'video';
export type CallStatus = 'ringing' | 'active' | 'ended' | 'missed' | 'declined' | 'cancelled' | 'busy';

export interface CallDto {
  id: string;
  room_slug: string;
  type: CallType;
  status: CallStatus;
  started_by: number;
  started_at: string;
  answered_at: string | null;
  ended_at: string | null;
  end_reason: string | null;
  participant_count: number;
}

export interface CallTokenResponse {
  call: CallDto;
  token: string;
  server_url: string;
  expires_at: string;
}

export interface StartCallRequest {
  room_slug: string;
  type: CallType;
}

export interface InviteCallRequest {
  user_ids: number[];
}

export interface UserCallRinging {
  type: 'call_ringing';
  call_id: string;
  room_slug: string;
  call_type: CallType;
  caller_id: number;
  caller_username: string;
  expires_at: string;
}

export interface UserCallAnsweredElsewhere {
  type: 'call_answered_elsewhere';
  call_id: string;
  answered_by_user_id: number;
}

export interface UserCallEnded {
  type: 'call_ended';
  call_id: string;
  room_slug: string;
  status: CallStatus;
  end_reason: string | null;
}

export interface UserCallInProgress {
  type: 'call_in_progress';
  call_id: string;
  room_slug: string;
  call_type: CallType;
  participant_count: number;
}

export interface UserCallWarning {
  type: 'call_warning';
  call_id: string;
  warning: 'duration_limit_5_minutes';
}

export interface UserNotification {
  type: 'notification';
  notification: {
    id: number;
    sender_username: string;
    sender_avatar_url: string;
    notif_type: string;
    preview: string;
    room_slug: string | null;
    is_read: boolean;
    created_at: string;
  };
}

export interface UserPresence {
  type: 'presence';
  username: string;
  is_online: boolean;
}

export interface UserRoomActivity {
  type: 'room_activity';
  room_slug: string;
  last_message: {
    id: number;
    kind: string;
    preview: string;
    sender_username: string;
    sender_display_name: string;
    created_at: string;
  };
  unread_count: number;
}

export type UserServerFrame =
  | UserCallRinging
  | UserCallAnsweredElsewhere
  | UserCallEnded
  | UserCallInProgress
  | UserCallWarning
  | UserNotification
  | UserPresence
  | UserRoomActivity;
