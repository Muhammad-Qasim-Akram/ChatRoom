import React, { useEffect, useState } from 'react';
import { getAvatarUrl } from '../api/files';
import { fetchAvatarUrl, getAvatarCacheGeneration, getCachedAvatarUrl } from '../api/avatarUrls';

export function hueFor(name: string): number {
  let h = 0;
  for (let i = 0; i < name.length; i += 1) h = (h * 31 + name.charCodeAt(i)) >>> 0;
  return h % 360;
}

export function initials(name: string): string {
  const parts = name.trim().split(/\s+/).filter(Boolean);
  if (parts.length === 0) return '?';
  if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase();
  return `${parts[0][0]}${parts[1][0]}`.toUpperCase();
}

function usable(url: string | null | undefined): boolean {
  return !!url && /^(https?:|data:|blob:)/.test(url);
}

function avatarIdFromUrl(url: string | null | undefined): number | null {
  if (!url) return null;
  const m = /^\/api\/files\/avatars\/(\d+)$/.exec(url.trim());
  return m ? Number(m[1]) : null;
}

/**
 * Avatar values arrive as absolute URLs (http/data/blob) or as API paths
 * (/api/files/avatars/{id}) whose endpoint returns a presigned URL as JSON.
 * Resolve the latter to a fetchable image URL, with a module-level cache.
 */
export function useResolvedAvatar(imageUrl: string | null | undefined): string | null {
  const avatarId = avatarIdFromUrl(imageUrl);
  const direct =
    imageUrl && avatarId === null && usable(imageUrl) ? imageUrl : null;
  const generation = getAvatarCacheGeneration();
  const [fetched, setFetched] = useState<string | null>(() =>
    avatarId !== null ? getCachedAvatarUrl(avatarId, generation) : null
  );

  useEffect(() => {
    if (avatarId === null) {
      setFetched(null);
      return;
    }
    const cached = getCachedAvatarUrl(avatarId, generation);
    if (cached) {
      setFetched(cached);
      return;
    }
    let cancelled = false;
    void fetchAvatarUrl(avatarId, generation, getAvatarUrl).then((u) => {
      if (!cancelled) setFetched(u);
    });
    return () => {
      cancelled = true;
    };
  }, [avatarId, generation]);

  return direct ?? fetched;
}

export function Avatar({
  name,
  imageUrl,
  allowImage = true,
  online,
  className = '',
  onClick,
}: {
  name: string;
  imageUrl?: string | null;
  allowImage?: boolean;
  online?: boolean;
  className?: string;
  onClick?: () => void;
}) {
  const resolvedUrl = useResolvedAvatar(imageUrl);
  const showImg = allowImage && !!resolvedUrl;
  const face = (
    <span
      className={`av ${className}`}
      style={
        showImg
          ? { backgroundImage: `url(${resolvedUrl})`, backgroundSize: 'cover', backgroundPosition: 'center' }
          : { background: `hsl(${hueFor(name)},75%,72%)` }
      }
      aria-hidden="true"
    >
      {showImg ? null : initials(name)}
      {online !== undefined ? (
        <span
          className="dot"
          style={{ background: online ? 'var(--on)' : 'color-mix(in srgb,var(--mu) 70%,transparent)' }}
        />
      ) : null}
    </span>
  );
  if (!onClick) return face;
  return (
    <button
      type="button"
      className="avbtn"
      aria-label={`View ${name} profile`}
      onClick={(e) => {
        e.stopPropagation();
        onClick();
      }}
    >
      {face}
    </button>
  );
}
