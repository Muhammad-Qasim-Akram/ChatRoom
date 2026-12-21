import api from './api';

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
  return response.data.ticket;
}
