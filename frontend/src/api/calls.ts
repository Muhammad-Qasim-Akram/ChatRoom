import api from './api';
import type { CallDto, CallTokenResponse, StartCallRequest } from '../types';

export const startCall = (request: StartCallRequest) =>
  api.post<CallDto>('/calls', request);

export const getCallToken = (callId: string) =>
  api.post<CallTokenResponse>(`/calls/${callId}/token`);

export const answerCall = (callId: string, clientId: string) =>
  api.post<CallDto>(`/calls/${callId}/answer`, { client_id: clientId });

export const declineCall = (callId: string) => api.post(`/calls/${callId}/decline`);

export const endCall = (callId: string, forAll: boolean) =>
  api.post(`/calls/${callId}/end`, { for_all: for_all });

export const inviteToCall = (callId: string, userIds: number[]) =>
  api.post<CallDto>(`/calls/${callId}/invite`, { user_ids: userIds });

export const muteCallParticipant = (callId: string, userId: number) =>
  api.post(`/calls/${callId}/participants/${userId}/mute`);

export const removeCallParticipant = (callId: string, userId: number) =>
  api.post(`/calls/${callId}/participants/${userId}/remove`);
