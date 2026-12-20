import api from './api';
import type {
  AttachmentDto,
  BlockDto,
  CreateMessageRequestRequest,
  AddMembersResponseDto,
  DiscoverResponseDto,
  MessageRequestDto,
  NotificationDto,
  NotificationListResponseDto,
  PresenceDto,
  RoomDetailDto,
  RoomDto,
  RoomListResponseDto,
  RoomMembersResponseDto,
  UpdateProfileRequest,
  UpdateSettingsRequest,
  UserProfileDto,
  UserSearchResultDto,
  UserSettingsDto,
} from '../types';

const enc = encodeURIComponent;

export const getRooms = () => api.get<RoomDto[]>('/chat/rooms');

export const getRoomPreview = (cursor?: string | null, limit = 50) =>
  api.get<RoomListResponseDto>('/chat/rooms/preview', {
    params: { ...(cursor ? { cursor } : {}), limit },
  });

export const discoverRooms = (q = '', cursor?: string | null, limit = 30) =>
  api.get<DiscoverResponseDto>('/chat/rooms/discover', {
    params: { ...(q ? { q } : {}), ...(cursor ? { cursor } : {}), limit },
  });

export const createRoom = (name: string | null, type?: string | null, members?: string[] | null) =>
  api.post<RoomDto>('/chat/rooms', { name, type, members });

export const updateRoom = (slug: string, data: { name?: string | null; description?: string | null; tags?: string[] | null; avatar_file_id?: number | null }) =>
  api.patch<RoomDto>(`/chat/rooms/${enc(slug)}`, data);

export const deleteRoom = (slug: string) => api.delete(`/chat/rooms/${enc(slug)}`);

export const getRoom = (slug: string) => api.get<RoomDetailDto>(`/chat/rooms/${enc(slug)}`);

export const joinRoom = (slug: string) => api.post<RoomDto>(`/chat/rooms/${enc(slug)}/join`);

export const leaveRoom = (slug: string) => api.post(`/chat/rooms/${enc(slug)}/leave`);

export const addMembers = (slug: string, members: string[]) =>
  api.post<AddMembersResponseDto>(`/chat/rooms/${enc(slug)}/members`, { members });

export const removeMember = (slug: string, username: string) =>
  api.delete(`/chat/rooms/${enc(slug)}/members/${enc(username)}`);

export const getRoomMembers = (slug: string, cursor?: string | null, limit = 100) =>
  api.get<RoomMembersResponseDto>(`/chat/rooms/${enc(slug)}/members`, {
    params: { ...(cursor ? { cursor } : {}), limit },
  });

export const markRead = (slug: string, upToMessageId: number) =>
  api.post<{ unread_count: number }>(`/chat/rooms/${enc(slug)}/read`, {
    up_to_message_id: upToMessageId,
  });

export const setMute = (slug: string, untilIso: string) =>
  api.post(`/chat/rooms/${enc(slug)}/mute`, { until: untilIso });

export const clearMute = (slug: string) => api.delete(`/chat/rooms/${enc(slug)}/mute`);

export const searchUsers = (q: string) =>
  api.get<UserSearchResultDto[]>('/chat/rooms/search-users', { params: { q } });

export const getMessages = (slug: string, beforeId: number | null = null) =>
  api.get(`/chat/rooms/${enc(slug)}/messages`, {
    params: beforeId ? { before: beforeId } : {},
  });

export const getMessagesAfter = (slug: string, afterId: number) =>
  api.get(`/chat/rooms/${enc(slug)}/messages`, { params: { after_id: afterId } });

export const deleteMessage = (id: number, forEveryone = false) =>
  api.delete(`/chat/messages/${id}`, { params: { forEveryone } });

export const speakMessage = (id: number) =>
  api.post<{ attachment: AttachmentDto }>(`/chat/messages/${id}/speak`);

export const translateMessage = (id: number, language: string) =>
  api.post<{ text: string }>(`/chat/messages/${id}/translate`, { language });

export const reactToMessage = (id: number, emoji: string) =>
  api.post(`/chat/messages/${id}/react`, { emoji });

export const getMyProfile = () => api.get<UserProfileDto>('/chat/profile/me');

export const updateMyProfile = (data: UpdateProfileRequest) =>
  api.patch<UserProfileDto>('/chat/profile/me', data);

export const deleteAvatar = () => api.delete('/chat/profile/me/avatar');

export const getProfileByUsername = (username: string) =>
  api.get<UserProfileDto>(`/chat/profile/${enc(username)}`);

export const getSettings = () => api.get<UserSettingsDto>('/chat/settings');

export const updateSettings = (data: UpdateSettingsRequest) =>
  api.put<UserSettingsDto>('/chat/settings', data);

export const getPresence = (usernames: string[]) =>
  api.get<PresenceDto[]>('/chat/presence', { params: { usernames: usernames.join(',') } });

export const createMessageRequest = (data: CreateMessageRequestRequest) =>
  api.post<MessageRequestDto>('/chat/requests', data);

export const listMessageRequests = (direction: 'incoming' | 'outgoing') =>
  api.get<MessageRequestDto[]>('/chat/requests', { params: { direction } });

export const acceptMessageRequest = (id: number) =>
  api.post<RoomDto>(`/chat/requests/${id}/accept`);

export const declineMessageRequest = (id: number) =>
  api.post(`/chat/requests/${id}/decline`);

export const cancelMessageRequest = (id: number) => api.delete(`/chat/requests/${id}`);

export const blockUser = (username: string) => api.post(`/chat/blocks/${enc(username)}`);

export const unblockUser = (username: string) => api.delete(`/chat/blocks/${enc(username)}`);

export const getBlocks = () => api.get<BlockDto[]>('/chat/blocks');

export const createReport = (data: { username: string; reason: string; details?: string | null; message_id?: number | null }) =>
  api.post('/chat/reports', data);

export const getNotifications = (cursor?: string | null, limit = 50, unreadOnly = true) =>
  api.get<NotificationListResponseDto>('/chat/notifications', {
    params: { ...(cursor ? { cursor } : {}), limit, unread_only: unreadOnly },
  });

export const getUnreadCount = () => api.get<{ count: number }>('/chat/notifications/unread-count');

export const markNotificationRead = (id: number) => api.post(`/chat/notifications/${id}/read`);

export const markNotificationsRead = () => api.post('/chat/notifications/read');

export const clearNotifications = () => api.post('/chat/notifications/clear');

export const deleteNotification = (id: number) => api.delete(`/chat/notifications/${id}`);

export type { NotificationDto };
