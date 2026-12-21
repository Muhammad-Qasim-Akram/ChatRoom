import { useEffect, useRef, useState } from "react";
import "./user-profile.css";
import { Avatar } from "./Avatar";
import { ASSISTANT_LABEL } from "./assistantIdentity";

interface ProfileUser {
  name: string;
  username: string;
  photoUrl?: string | null;
  online: boolean;
  lastSeen?: string;
  bio?: string;
  assistant?: boolean;
}

interface ProfileMembership {
  role: string;
  joinedLabel: string;
}

interface ProfileRoom {
  id: string;
  name: string;
  photoUrl?: string | null;
  kind: "room" | "dm";
}

interface Props {
  user: ProfileUser;
  membership?: ProfileMembership | null;
  rooms?: ProfileRoom[];
  isBlocked?: boolean;
  canKick?: boolean;
  isSelf?: boolean;
  onClose: () => void;
  onMessage: () => void;
  onReport: (user: ProfileUser) => void;
  onBlock: (user: ProfileUser) => void;
  onToggleBlock: () => void;
  onEditProfile?: () => void;
  onOpenRoom: (room: ProfileRoom) => void;
  onKick?: () => void;
}

export default function UserProfile({
  user,
  membership,
  rooms = [],
  isBlocked = false,
  canKick = false,
  isSelf = false,
  onClose,
  onMessage,
  onReport,
  onBlock,
  onToggleBlock,
  onEditProfile,
  onOpenRoom,
  onKick,
}: Props) {
  const [menu, setMenu] = useState(false);
  const [blocking, setBlocking] = useState(false);
  const [all, setAll] = useState(false);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const kebab = useRef<HTMLButtonElement | null>(null);
  const shown = all ? rooms : rooms.slice(0, 3);
  const firstName = user.name.split(" ")[0];

  // Block waits five seconds so it can be undone. Nothing is sent until then.
  function startBlock() {
    setMenu(false);
    if (isBlocked) {
      onToggleBlock();
      return;
    }
    setBlocking(true);
    timer.current = setTimeout(async () => {
      await onBlock(user);
      onClose();
    }, 5000);
  }
  function undoBlock() {
    if (timer.current) clearTimeout(timer.current);
    setBlocking(false);
  }
  useEffect(() => () => {
    if (timer.current) clearTimeout(timer.current);
  }, []);

  useEffect(() => {
    const onKey = (e: { key: string }) => {
      if (e.key !== "Escape") return;
      if (menu) { setMenu(false); kebab.current?.focus(); } else onClose();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [menu, onClose]);

  return (
    <div className="up-scrim" data-profile-scrim="true" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div className="up-card" role="dialog" aria-modal="true" aria-label={`${user.name} profile`} onMouseDown={() => menu && setMenu(false)}>
        <button className="up-x" onClick={onClose} aria-label="Close">
          <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round"><path d="M6 6l12 12M18 6L6 18" /></svg>
        </button>

        <div className="up-body">
          <div className="up-top">
            <Avatar name={user.name} imageUrl={user.photoUrl} className="up-ava" />
            <div className="up-id">
              <h2 className="up-name">{user.name}</h2>
              <div className="up-handle">@{user.username}</div>
              {user.assistant ? <div className="up-handle">{ASSISTANT_LABEL}</div> : null}
              {user.bio ? <p className="up-bio">{user.bio}</p> : null}
            </div>
          </div>

          {membership && (
            <div className="up-facts">
              <div className="up-fact"><small>Role</small><b>{membership.role}</b></div>
              <div className="up-fact"><small>Joined</small><b>{membership.joinedLabel}</b></div>
            </div>
          )}

          {rooms.length > 0 && (
            <div>
              <div className="up-h">Rooms in common <span>{rooms.length}</span></div>
              <ul className="up-list">
                {shown.map((r) => (
                  <li key={r.id}>
                    <button className="up-row" onClick={() => onOpenRoom(r)}>
                      <Avatar name={r.name} imageUrl={r.photoUrl} className="up-mini" />
                      <span className="up-rt"><b>{r.kind === "dm" ? "Direct messages" : r.name}</b><small>{r.kind === "dm" ? "Your private chat" : "Room"}</small></span>
                      <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"><path d="M9 6l6 6-6 6" /></svg>
                    </button>
                  </li>
                ))}
              </ul>
              {rooms.length > 3 && !all && <button className="up-more" onClick={() => setAll(true)}>Show all {rooms.length}</button>}
            </div>
          )}
        </div>

        <div className="up-foot">
          {isSelf ? (
            <button className="up-pill up-soft" onClick={onEditProfile}>Edit profile</button>
          ) : (
            <button className="up-pill up-go" onClick={onMessage}>Message</button>
          )}
          {canKick && onKick ? (
            <button
              type="button"
              className="up-kick"
              onClick={onKick}
              aria-label={`Kick ${user.name}`}
              title={`Kick ${user.name}`}
            >
              <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
                <path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4M16 17l5-5-5-5M21 12H9" />
              </svg>
            </button>
          ) : null}
          <button ref={kebab} className="up-pill up-kebab" aria-label="More actions" aria-haspopup="menu" aria-expanded={menu} onMouseDown={(e) => e.stopPropagation()} onClick={() => setMenu((m) => !m)}>
            <svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><circle cx="5" cy="12" r="1.8" /><circle cx="12" cy="12" r="1.8" /><circle cx="19" cy="12" r="1.8" /></svg>
          </button>
          {menu && (
            <div className="up-menu" role="menu" onMouseDown={(e) => e.stopPropagation()}>
              <button role="menuitem" autoFocus onClick={() => { setMenu(false); onReport(user); }}>Report</button>
              <button role="menuitem" className={isBlocked ? "" : "bad"} onClick={startBlock}>
                {isBlocked ? `Unblock ${firstName}` : `Block ${firstName}`}
              </button>
            </div>
          )}
        </div>

        {blocking && (
          <div className="up-undo" role="status">
            <span>Blocking {firstName}…</span>
            <button onClick={undoBlock}>Undo</button>
          </div>
        )}
      </div>
    </div>
  );
}
