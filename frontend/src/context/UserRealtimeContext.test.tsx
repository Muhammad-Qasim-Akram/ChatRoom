import React, { act } from 'react';
import { afterEach, beforeEach, describe, expect, it, jest } from '@jest/globals';
import { createRoot, Root } from 'react-dom/client';
import { UserRealtimeProvider } from './UserRealtimeContext';
import * as AuthContextModule from './AuthContext';
import { tokenStore } from '../auth/tokenStore';
import * as SessionModule from '../auth/session';
import * as WsTicketModule from '../api/wsTicket';

type SpyLike<R> = {
  mockReturnValue(value: R): void;
  mockResolvedValue(value: R extends Promise<infer T> ? T : never): void;
  mockRejectedValue(value: unknown): void;
  mockReset(): void;
  mockClear(): void;
  mockResolvedValueOnce(value: R extends Promise<infer T> ? T : never): SpyLike<R>;
  mockRejectedValueOnce(value: unknown): SpyLike<R>;
  mockReturnValueOnce(value: R): SpyLike<R>;
  mock: {
    results: { type: string; value: unknown }[];
  };
};

type FakeSocket = WebSocket & {
  open: () => void;
  message: (data: unknown) => void;
  disconnect: () => void;
  sent: string[];
};

const sockets: FakeSocket[] = [];

class MockWebSocket {
  static readonly CONNECTING = 0;
  static readonly OPEN = 1;
  static readonly CLOSING = 2;
  static readonly CLOSED = 3;
  readyState = MockWebSocket.CONNECTING;
  onopen: ((event: Event) => void) | null = null;
  onmessage: ((event: MessageEvent<string>) => void) | null = null;
  onclose: ((event: CloseEvent) => void) | null = null;
  onerror: ((event: Event) => void) | null = null;
  sent: string[] = [];
  constructor() {
    sockets.push(this as unknown as FakeSocket);
  }
  send(data: string) { this.sent.push(data); }
  close() {
    if (this.readyState === MockWebSocket.CLOSED) return;
    this.readyState = MockWebSocket.CLOSED;
    this.onclose?.({} as CloseEvent);
  }
  open() {
    this.readyState = MockWebSocket.OPEN;
    this.onopen?.({} as Event);
  }
  message(data: unknown) {
    this.onmessage?.({ data: JSON.stringify(data) } as MessageEvent<string>);
  }
  disconnect() { this.close(); }
}

type UseAuthFn = typeof AuthContextModule.useAuth;
type TokenAccessFn = typeof tokenStore.getAccess;
type RefreshFn = typeof SessionModule.refreshAccessToken;
type TicketFn = typeof WsTicketModule.requestWsTicket;

let mockedUseAuth: SpyLike<ReturnType<UseAuthFn>>;
let mockedTokenStore: SpyLike<ReturnType<TokenAccessFn>>;
let mockedRefresh: SpyLike<ReturnType<RefreshFn>>;
let mockedTicket: SpyLike<ReturnType<TicketFn>>;

describe('UserRealtimeProvider authentication lifecycle', () => {
  let host: HTMLDivElement;
  let root: Root;

  beforeEach(async () => {
    mockedUseAuth = jest.spyOn(AuthContextModule, 'useAuth');
    mockedTokenStore = jest.spyOn(tokenStore, 'getAccess');
    mockedRefresh = jest.spyOn(SessionModule, 'refreshAccessToken');
    mockedTicket = jest.spyOn(WsTicketModule, 'requestWsTicket');
    (globalThis as typeof globalThis & { IS_REACT_ACT_ENVIRONMENT: boolean }).IS_REACT_ACT_ENVIRONMENT = true;
    Object.defineProperty(window, 'crypto', {
      configurable: true,
      value: { randomUUID: () => 'test-client-id' },
    });
    Object.defineProperty(globalThis, 'WebSocket', { configurable: true, value: MockWebSocket });
    jest.useFakeTimers();
    jest.spyOn(Math, 'random').mockReturnValue(0.5);
    sockets.length = 0;
    mockedUseAuth.mockReturnValue({
      user: { id: 17 } as ReturnType<typeof AuthContextModule.useAuth>['user'],
      accessToken: 'initial-access',
      login: jest.fn(), logout: jest.fn(), logoutError: null, loading: false,
      sessionExpired: false, clearSession: jest.fn(),
    });
    mockedTokenStore.mockReturnValue('initial-access');
    mockedRefresh.mockResolvedValue('refreshed-access');
    mockedTicket.mockResolvedValueOnce('initial-ticket').mockResolvedValue('fresh-ticket');
    host = document.createElement('div');
    document.body.appendChild(host);
    root = createRoot(host);
    await act(async () => { root.render(<UserRealtimeProvider><span>ready</span></UserRealtimeProvider>); });
    await act(async () => { await Promise.resolve(); });
  });

  afterEach(async () => {
    await act(async () => { root.unmount(); });
    host.remove();
    jest.restoreAllMocks();
    jest.useRealTimers();
  });

  it('opens an authenticated socket with a ticket', () => {
    expect(mockedTicket).toHaveBeenCalledWith('user', { clientId: expect.any(String) });
    expect(sockets).toHaveLength(1);
    act(() => sockets[0].open());
    expect(sockets[0].readyState).toBe(WebSocket.OPEN);
  });

  it('refreshes an expiring access token and reauthenticates the existing socket with a new ticket', async () => {
    const socket = sockets[0];
    act(() => socket.open());
    await act(async () => { socket.message({ type: 'auth_expiring' }); await Promise.resolve(); });
    expect(mockedRefresh).toHaveBeenCalledWith('initial-access');
    expect(mockedTicket).toHaveBeenCalledTimes(2);
    expect(sockets).toHaveLength(1);
    expect(JSON.parse(socket.sent[0])).toEqual({ type: 'reauth', ticket: 'fresh-ticket' });
    act(() => socket.message({ type: 'reauth_ok' }));
    expect(sockets).toHaveLength(1);
  });

  it('does not issue duplicate tickets for repeated auth-expiring frames', async () => {
    const socket = sockets[0];
    act(() => socket.open());
    await act(async () => {
      socket.message({ type: 'auth_expiring' });
      socket.message({ type: 'auth_expiring' });
      await Promise.resolve();
    });
    expect(mockedRefresh).toHaveBeenCalledTimes(1);
    expect(mockedTicket).toHaveBeenCalledTimes(2);
  });

  it('stops reconnecting after failed reauthentication', () => {
    const socket = sockets[0];
    act(() => { socket.open(); socket.message({ type: 'reauth_failed' }); });
    expect(socket.readyState).toBe(WebSocket.CLOSED);
    act(() => { jest.advanceTimersByTime(60000); });
    expect(sockets).toHaveLength(1);
  });

  it('reconnects after a disconnect using a newly issued ticket', async () => {
    const socket = sockets[0];
    act(() => socket.open());
    act(() => socket.disconnect());
    await act(async () => { jest.advanceTimersByTime(1000); await Promise.resolve(); });
    expect(sockets).toHaveLength(2);
    expect(mockedTicket).toHaveBeenCalledTimes(2);
    expect(sockets[1].readyState).toBe(WebSocket.CONNECTING);
  });

  it('backs off repeated ticket API failures before retrying', async () => {
    await act(async () => { root.unmount(); });
    sockets.length = 0;
    mockedTicket.mockReset();
    mockedTicket
      .mockRejectedValueOnce(new Error('network failure'))
      .mockRejectedValueOnce(new Error('network failure'))
      .mockResolvedValue('ticket-after-retry');
    host = document.createElement('div');
    document.body.appendChild(host);
    root = createRoot(host);
    await act(async () => { root.render(<UserRealtimeProvider><span>ready</span></UserRealtimeProvider>); });
    await act(async () => { await Promise.resolve(); });
    expect(mockedTicket).toHaveBeenCalledTimes(1);
    await act(async () => { jest.advanceTimersByTime(1000); await Promise.resolve(); });
    expect(mockedTicket).toHaveBeenCalledTimes(2);
    await act(async () => { jest.advanceTimersByTime(1999); await Promise.resolve(); });
    expect(mockedTicket).toHaveBeenCalledTimes(2);
    await act(async () => { jest.advanceTimersByTime(1); await Promise.resolve(); });
    expect(mockedTicket).toHaveBeenCalledTimes(3);
    expect(sockets).toHaveLength(1);
  });

  it('keeps the established socket when AuthContext publishes a refreshed access token', async () => {
    const socket = sockets[0];
    act(() => socket.open());
    mockedUseAuth.mockReturnValue({ ...mockedUseAuth.mock.results[0].value as ReturnType<UseAuthFn>, accessToken: 'refreshed-access' });
    await act(async () => { root.render(<UserRealtimeProvider><span>ready</span></UserRealtimeProvider>); });
    expect(sockets).toHaveLength(1);
    expect(socket.readyState).toBe(WebSocket.OPEN);
  });

  it('does not open a socket when logout occurs during ticket issuance', async () => {
    await act(async () => { root.unmount(); });
    host.remove();
    sockets.length = 0;
    let resolveTicket!: (ticket: string) => void;
    mockedTicket.mockClear();
    mockedTicket.mockReturnValueOnce(new Promise<string>((resolve) => { resolveTicket = resolve; }));
    mockedUseAuth.mockReturnValue({ ...(mockedUseAuth.mock.results[0].value as ReturnType<UseAuthFn>), user: { id: 17 } as ReturnType<typeof AuthContextModule.useAuth>['user'] });
    mockedTokenStore.mockReturnValue('initial-access');
    host = document.createElement('div');
    document.body.appendChild(host);
    root = createRoot(host);
    await act(async () => { root.render(<UserRealtimeProvider><span>ready</span></UserRealtimeProvider>); });
    expect(mockedTicket).toHaveBeenCalledTimes(1);
    await act(async () => { root.unmount(); });
    resolveTicket('late-ticket');
    await act(async () => { await Promise.resolve(); });
    expect(sockets).toHaveLength(0);
  });
});
