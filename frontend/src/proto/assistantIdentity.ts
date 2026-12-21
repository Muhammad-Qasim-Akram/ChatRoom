export const ASSISTANT_USERNAME = 'robot';
export const ASSISTANT_LABEL = 'AI assistant';

export function isAssistantUsername(username: string | null | undefined): boolean {
  return username?.toLowerCase() === ASSISTANT_USERNAME;
}

export function presenceLabel(username: string, isOnline: boolean): string {
  return isAssistantUsername(username) ? ASSISTANT_LABEL : isOnline ? 'Online' : 'Away';
}

export function onlineBadge(username: string, isOnline: boolean | undefined): boolean | undefined {
  return isAssistantUsername(username) ? undefined : isOnline;
}
