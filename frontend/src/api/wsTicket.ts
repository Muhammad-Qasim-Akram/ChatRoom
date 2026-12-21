import api from './api';
import axios from 'axios';

type WsTicketKind = 'chat' | 'user';

interface WsTicketResponse {
  ticket: string;
  expires_in: number;
}

export async function requestWsTicket(
  kind: WsTicketKind,
  binding: { roomSlug?: string; clientId?: string } = {}
): Promise<string> {
  const response = await api.post<WsTicketResponse>('/ws/ticket', {
    kind,
    room_slug: binding.roomSlug,
    client_id: binding.clientId,
  });
  if (typeof response.data.ticket !== 'string' || response.data.ticket.length === 0) {
    throw new Error('The WebSocket ticket response was invalid.');
  }
  return response.data.ticket;
}

export function isWsTicketAuthenticationFailure(error: unknown): boolean {
  return axios.isAxiosError(error) && (error.response?.status === 401 || error.response?.status === 403);
}
