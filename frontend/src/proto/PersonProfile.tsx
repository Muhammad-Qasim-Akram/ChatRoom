import { useEffect, useId, useRef, type KeyboardEvent } from "react";
import "./room-settings.css";
import "./person-profile.css";
import { Avatar } from "./Avatar";

export interface PersonProfileProps {
  username: string;
  displayName: string;
  avatarUrl: string | null;
  online: boolean | undefined;
  statusText: string;
  bio?: string;
  isSelf: boolean;
  isBlocked: boolean;
  inRoomText?: string;
  sharedRooms: { slug: string; name: string; avatarUrl?: string }[];
  onClose: () => void;
  onMessage: () => void;
  onToggleBlock: () => void;
  onReport: () => void;
  onEditProfile: () => void;
  onOpenRoom: (slug: string) => void;
}

export default function PersonProfile({
  username,
  displayName,
  avatarUrl,
  online,
  statusText,
  bio,
  isSelf,
  isBlocked,
  inRoomText,
  sharedRooms,
  onClose,
  onMessage,
  onToggleBlock,
  onReport,
  onEditProfile,
  onOpenRoom,
}: PersonProfileProps) {
  const titleId = useId();
  const closeRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    const prev = document.activeElement as HTMLElement | null;
    closeRef.current?.focus();
    return () => prev?.focus?.();
  }, []);

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    if (e.key === "Escape") {
      e.stopPropagation();
      onClose();
    }
  }

  return (
    <div className="rs-scrim" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div
        className="rs-card"
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        onKeyDown={onKeyDown}
      >
        <div className="rs-head">
          <div className="pp-id">
            <Avatar name={displayName} imageUrl={avatarUrl} online={online} className="big" />
            <div className="pp-idtxt">
              <h2 id={titleId}>{displayName}</h2>
              <p className="mu">
                @{username}
                {isSelf ? " (you)" : ""}
              </p>
              <p className="mu pp-status">
                <i className={`pp-dot${online ? " on" : ""}`} />
                {statusText}
              </p>
            </div>
          </div>
          <button ref={closeRef} type="button" className="rs-x" onClick={onClose} aria-label="Close profile">
            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round">
              <path d="M6 6l12 12M18 6L6 18" />
            </svg>
          </button>
        </div>

        <div className="rs-body">
          {bio ? <p className="pp-bio">{bio}</p> : null}
          {isBlocked ? (
            <div className="blockedbar" role="status">
              <svg viewBox="0 0 24 24" aria-hidden="true">
                <circle cx="12" cy="12" r="9" />
                <path d="M12 7.5v6M12 16.2v.1" />
              </svg>
              <span>You blocked this contact. They can’t send you messages or invites, and you can’t message them.</span>
            </div>
          ) : null}
          {inRoomText ? (
            <div className="psec">
              <h3>In this room</h3>
              <p className="mu">{inRoomText}</p>
            </div>
          ) : null}
          {sharedRooms.length > 0 ? (
            <div className="psec">
              <h3>Rooms together</h3>
              {sharedRooms.map((r) => (
                <button
                  key={r.slug}
                  type="button"
                  className="prow"
                  onClick={() => {
                    onClose();
                    onOpenRoom(r.slug);
                  }}
                >
                  <Avatar name={r.name} imageUrl={r.avatarUrl} />
                  <span>{r.name}</span>
                </button>
              ))}
            </div>
          ) : null}
        </div>

        <div className="rs-foot">
          <div className="pp-actions">
            {isSelf ? (
              <button type="button" className="rs-pill rs-soft" onClick={onEditProfile}>
                Edit profile
              </button>
            ) : (
              <button type="button" className="rs-pill rs-go" disabled={isBlocked} onClick={onMessage}>
                Message
              </button>
            )}
            {!isSelf ? (
              <button type="button" className="rs-pill rs-ghost" onClick={onReport}>
                Report
              </button>
            ) : null}
            {!isSelf ? (
              <button
                type="button"
                className={`rs-pill ${isBlocked ? "rs-soft" : "rs-ghost"}`}
                onClick={onToggleBlock}
              >
                {isBlocked ? "Unblock" : "Block"}
              </button>
            ) : null}
          </div>
        </div>
      </div>
    </div>
  );
}