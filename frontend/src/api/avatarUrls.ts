export interface AvatarUrlResponse {
  url: string;
  expires_in?: number;
}

export type FetchAvatarUrl = (id: number) => Promise<AvatarUrlResponse | null>;

const avatarUrlCache = new Map<number, { url: string; exp: number }>();
const avatarInflight = new Map<number, Promise<string | null>>();
let generation = 0;

export function getAvatarCacheGeneration(): number {
  return generation;
}

export function clearAvatarUrlCache(): void {
  avatarUrlCache.clear();
  avatarInflight.clear();
  generation += 1;
}

export function getCachedAvatarUrl(id: number, expectedGeneration: number): string | null {
  if (generation !== expectedGeneration) return null;
  const hit = avatarUrlCache.get(id);
  if (!hit) return null;
  if (hit.exp <= Date.now()) {
    avatarUrlCache.delete(id);
    return null;
  }
  return hit.url;
}

export function fetchAvatarUrl(
  id: number,
  expectedGeneration: number,
  fetchAvatar: FetchAvatarUrl
): Promise<string | null> {
  let pending = avatarInflight.get(id);
  if (!pending) {
    pending = Promise.resolve(fetchAvatar(id))
      .then((r) => {
        if (r?.url && generation === expectedGeneration) {
          const ttl = Math.max(30, (r.expires_in ?? 300) - 30);
          avatarUrlCache.set(id, { url: r.url, exp: Date.now() + ttl * 1000 });
        }
        return r?.url || null;
      })
      .catch(() => null)
      .then((u) => {
        avatarInflight.delete(id);
        return u;
      });
    avatarInflight.set(id, pending);
  }
  return pending;
}