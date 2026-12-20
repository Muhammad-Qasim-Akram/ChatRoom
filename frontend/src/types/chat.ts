import type { AttachmentDto } from './files';

export type RoomType = 'public' | 'private' | 'direct';

export interface RoomDto {
  id: number;
  name: string;
  slug: string;
  created_at: string;
  message_count: number;
  members_count: number;
  type: RoomType;
  description: string | null;
  tags: string[];
  avatar_url: string | null;
}

export interface RoomDetailDto extends RoomDto {
  recent_messages: MessageDto[];
  members: UserSearchResultDto[];
  created_by: number | null;
}

export interface MessageDto {
  id: number;
  room: number;
  sender: number;
  sender_username: string;
  sender_avatar_url: string;
  content: string;
  timestamp: string;
  message_type: 'text' | 'call_log';
  call_id: string | null;
  seen?: boolean;
  reactions: MessageReactionDto[];
  attachments: AttachmentDto[];
  reply_to_id?: number | null;
  reply_to_sender?: string | null;
  reply_to_content?: string | null;
}

export interface MessageReactionDto {
  id: number;
  message: number;
  user: number;
  username: string;
  emoji: string;
  created_at: string;
}

export interface NotificationDto {
  id: number;
  sender_username: string;
  sender_avatar_url: string;
  notif_type: string;
  preview: string;
  room_slug: string | null;
  is_read: boolean;
  created_at: string;
  type?: string;
  actor_username?: string | null;
}

export interface NotificationListResponseDto {
  items: NotificationDto[];
  next_cursor: string | null;
}

export interface UserProfileDto {
  username: string;
  email: string;
  display_name: string;
  bio: string;
  avatar_url: string;
  is_online: boolean;
  last_seen: string;
}

export interface BlockDto {
  username: string;
  created_at: string;
}

export interface LastMessagePreviewDto {
  id: number;
  kind: string;
  preview: string;
  sender_username: string;
  sender_display_name: string;
  created_at: string;
}

export interface PeerDto {
  username: string;
  display_name: string;
  avatar_url: string;
  is_online: boolean | null;
}

export interface MemberPreviewDto {
  username: string;
  display_name: string;
  avatar_url: string;
}

export interface RoomListItemDto {
  id: number;
  name: string;
  slug: string;
  type: RoomType;
  description: string | null;
  tags: string[];
  avatar_url: string | null;
  created_at: string;
  member_count: number;
  role: string;
  last_message: LastMessagePreviewDto | null;
  last_message_at: string | null;
  unread_count: number;
  muted: boolean;
  peer: PeerDto | null;
  member_previews: MemberPreviewDto[];
}

export interface RoomListResponseDto {
  items: RoomListItemDto[];
  next_cursor: string | null;
}

export interface DiscoverRoomDto {
  name: string;
  slug: string;
  description: string | null;
  tags: string[];
  member_count: number;
  member_previews: MemberPreviewDto[];
  created_at: string;
}

export interface DiscoverResponseDto {
  items: DiscoverRoomDto[];
  next_cursor: string | null;
}

export interface RoomMemberDto {
  username: string;
  display_name: string;
  avatar_url: string;
  role: string; // owner | member
  joined_at: string;
  is_online?: boolean | null;
}

export interface AddMemberSkipDto {
  username: string;
  reason: string;
}

export interface AddMembersResponseDto {
  room: RoomDto;
  added: string[];
  skipped: AddMemberSkipDto[];
}

export interface RoomMembersResponseDto {
  items: RoomMemberDto[];
  next_cursor: string | null;
}

export interface CreateMessageRequestRequest {
  to_username: string;
  first_message?: string | null;
}

export interface MessageRequestDto {
  id: number;
  from_username: string;
  from_avatar_url: string;
  to_username: string;
  status: string;
  first_message: string;
  created_at: string;
  expires_at: string;
  responded_at: string | null;
}

export interface PresenceDto {
  username: string;
  is_online: boolean;
  last_seen: string;
}

export interface UserSettingsDto {
  discoverable: boolean;
  add_to_groups: string;
  require_message_approval: boolean;
  show_online: boolean;
  read_receipts: boolean;
  notify_sounds: boolean;
  notify_desktop: boolean;
  notify_mentions_only: boolean;
  auto_download_media: boolean;
  theme: string;
  robot_enabled: boolean;
  updated_at: string;
}

export interface CreateRoomRequest {
  name: string | null;
  type: string | null;
  members: string[] | null;
  description?: string | null;
  tags?: string[] | null;
}

export interface AddMembersRequest {
  members: string[] | null;
}

export interface UserSearchResultDto {
  id: number;
  username: string;
  display_name: string;
  avatar_url: string;
}

export interface ReactRequest {
  emoji: string | null;
}

export interface UpdateProfileRequest {
  display_name?: string | null;
  username?: string | null;
  bio?: string | null;
  avatar_file_id?: number | null;
  avatar_url?: string | null;
}

export interface UpdateSettingsRequest {
  discoverable?: boolean | null;
  add_to_groups?: string | null;
  require_message_approval?: boolean | null;
  show_online?: boolean | null;
  read_receipts?: boolean | null;
  notify_sounds?: boolean | null;
  notify_desktop?: boolean | null;
  notify_mentions_only?: boolean | null;
  auto_download_media?: boolean | null;
  theme?: string | null;
  robot_enabled?: boolean | null;
}
