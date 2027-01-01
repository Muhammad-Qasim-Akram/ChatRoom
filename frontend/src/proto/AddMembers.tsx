import React, { useEffect, useMemo, useRef, useState } from "react";
import "./add-members.css";

const TINTS = ["#dd8fb0", "#1f6b73", "#d96b43", "#5b3f7a", "#c08a1c", "#2f6f9f"];
const tint = (s: string) => {
  let sum = 0;
  for (let i = 0; i < s.length; i += 1) sum += s.charCodeAt(i);
  return TINTS[sum % TINTS.length];
};
const initials = (n: string) => {
  const w = (n || "?").trim().split(/\s+/);
  return (w.length > 1 ? w[0][0] + w[1][0] : w[0].slice(0, 2)).toUpperCase();
};
const VALID = /^[a-z0-9_.-]{2,32}$/i;
const clean = (s: string) => s.replace(/^@+/, "").trim().toLowerCase();

export interface AddMemberSuggestion {
  username: string;
  name: string;
  photoUrl?: string;
}

export interface AddMemberFailure {
  username: string;
  reason: string;
}

interface AddMembersProps {
  roomName?: string;
  suggestions?: AddMemberSuggestion[];
  existing?: string[];
  onAdd: (usernames: string[]) => Promise<{ failed?: AddMemberFailure[] }>;
  onClose: () => void;
}

export default function AddMembers({ roomName, suggestions = [], existing = [], onAdd, onClose }: AddMembersProps) {
  const [chips, setChips] = useState<{ username: string; error?: string }[]>([]);
  const [text, setText] = useState("");
  const [msg, setMsg] = useState("");
  const [busy, setBusy] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  const inRoom = useMemo(() => new Set(existing.map(clean)), [existing]);
  const picked = useMemo(() => new Set(chips.map((c) => c.username)), [chips]);

  useEffect(() => {
    input.current?.focus();
    const onKey: EventListener = (e) => { if ((e as KeyboardEvent).key === "Escape") onClose(); };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [onClose]);

  function commit(raw: string) {
    const parts = raw.split(/[\s,;]+/).map(clean).filter(Boolean);
    const next = [...chips];
    let problem = "";
    for (const u of parts) {
      if (next.some((c) => c.username === u)) continue;
      if (!VALID.test(u)) { problem = `"${u}" isn't a valid username. Use letters, numbers, _ . or -`; continue; }
      if (inRoom.has(u)) { problem = `@${u} is already in this room`; continue; }
      next.push({ username: u });
    }
    setChips(next);
    setMsg(problem);
    setText("");
  }

  function onKeyDown(e: React.KeyboardEvent<HTMLInputElement>) {
    if ((e.key === "Enter" || e.key === "," || e.key === " ") && text.trim()) { e.preventDefault(); commit(text); }
    else if (e.key === "Enter" && !text.trim() && chips.length) { e.preventDefault(); submit(); }
    else if (e.key === "Backspace" && !text && chips.length) setChips((c) => c.slice(0, -1));
  }

  function toggle(username: string) {
    setMsg("");
    setChips((c) => (c.some((x) => x.username === username) ? c.filter((x) => x.username !== username) : [...c, { username }]));
  }

  async function submit() {
    const all = text.trim()
      ? [...chips, ...text.split(/[\s,;]+/).map(clean).filter((u) => VALID.test(u) && !inRoom.has(u) && !picked.has(u)).map((u) => ({ username: u }))]
      : chips;
    if (!all.length || busy) return;
    setBusy(true);
    setMsg("");
    try {
      const res = await onAdd(all.map((c) => c.username));
      const failed = res?.failed || [];
      if (!failed.length) return onClose();
      const why = new Map(failed.map((f) => [f.username, f.reason]));
      setChips(all.filter((c) => why.has(c.username)).map((c) => ({ ...c, error: why.get(c.username) ?? "" })));
      setText("");
      setMsg(failed.map((f) => `@${f.username}: ${f.reason}`).join(" · "));
    } catch {
      setMsg("Couldn't add them. Check your connection and try again.");
    }
    setBusy(false);
  }

  const q = clean(text);
  const list = suggestions.filter((s) => !q || s.username.toLowerCase().includes(q) || s.name.toLowerCase().includes(q));
  const n = chips.length + (text.trim() && VALID.test(clean(text)) ? 1 : 0);

  return (
    <div className="am-scrim" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div className="am-card" role="dialog" aria-modal="true" aria-labelledby="am-t">
        <div className="am-head">
          <div>
            <h2 id="am-t">Add members</h2>
            {roomName && <p>to {roomName}</p>}
          </div>
          <button className="am-x" onClick={onClose} aria-label="Close">
            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round"><path d="M6 6l12 12M18 6L6 18" /></svg>
          </button>
        </div>

        <div className="am-body">
          <div className="am-field" onClick={() => input.current?.focus()}>
            {chips.map((c) => (
              <span key={c.username} className={"am-chip" + (c.error ? " bad" : "")} title={c.error}>
                @{c.username}
                <button aria-label={`Remove ${c.username}`} onClick={(e) => { e.stopPropagation(); toggle(c.username); }}>
                  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.6" strokeLinecap="round"><path d="M6 6l12 12M18 6L6 18" /></svg>
                </button>
              </span>
            ))}
            <input
              ref={input}
              className="am-in"
              value={text}
              aria-label="Username"
              placeholder={chips.length ? "Add another" : "Type or paste usernames"}
              onChange={(e) => (/[,;\s]$/.test(e.target.value) && e.target.value.trim() ? commit(e.target.value) : setText(e.target.value))}
              onPaste={(e) => { const t = e.clipboardData.getData("text"); if (/[\s,;]/.test(t.trim())) { e.preventDefault(); commit(text + t); } }}
              onKeyDown={onKeyDown}
            />
          </div>
          <div className={"am-msg" + (msg ? " err" : "")} role="status">{msg || "Press Enter or comma after each name."}</div>

          {suggestions.length > 0 && (
            <>
              <div className="am-h">People you chat with <span>{list.length}</span></div>
              {list.length ? (
                <ul className="am-list">
                  {list.map((s) => {
                    const member = inRoom.has(s.username.toLowerCase());
                    const on = picked.has(s.username.toLowerCase());
                    return (
                      <li key={s.username}>
                        <button className={"am-row" + (on ? " on" : "") + (member ? " in" : "")} disabled={member} aria-pressed={on} onClick={() => toggle(s.username.toLowerCase())}>
                          <span className="am-mini" style={{ background: tint(s.name) }}>{s.photoUrl ? <img src={s.photoUrl} alt="" /> : initials(s.name)}</span>
                          <span className="am-rt"><b>{s.name}</b><small>{member ? "Already in this room" : `@${s.username}`}</small></span>
                          {!member && <span className="am-tick"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round"><path d="M5 12l5 5L20 7" /></svg></span>}
                        </button>
                      </li>
                    );
                  })}
                </ul>
              ) : <div className="am-empty">No one you chat with matches. Press Enter to add @{q} directly.</div>}
            </>
          )}
        </div>

        <div className="am-foot">
          <button className="am-pill am-soft" onClick={onClose}>Cancel</button>
          <button className="am-pill am-go" disabled={!n || busy} onClick={submit}>{busy ? "Adding…" : n > 1 ? `Add ${n} people` : "Add"}</button>
        </div>
      </div>
    </div>
  );
}

export function UserPlusIcon({ size = 20 }: { size?: number }) {
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.9"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
    >
      <path d="M16 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2" />
      <circle cx="8.5" cy="7" r="4" />
      <line x1="20" y1="8" x2="20" y2="14" />
      <line x1="23" y1="11" x2="17" y2="11" />
    </svg>
  );
  
}