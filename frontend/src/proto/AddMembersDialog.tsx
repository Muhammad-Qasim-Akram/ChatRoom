import { useEffect, useRef, useState, type KeyboardEvent } from "react";
import type { AddMemberSkipDto } from "../types/chat";
import "./add-members.css";

const VALID = /^[a-z0-9_.-]{2,32}$/i;
const clean = (s: string) => s.replace(/^@+/, "").trim().toLowerCase();

export interface AddMembersDialogProps {
  open: boolean;
  input: string;
  error: string;
  issues: AddMemberSkipDto[];
  addedCount: number;
  busy: boolean;
  onInput: (value: string) => void;
  onSubmit: (usernames: string[]) => void;
  onClose: () => void;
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

function issueMessage(reason: string): string {
  switch (reason) {
    case "not_found":
      return "No user with that username.";
    case "already_member":
      return "Already a member of this room.";
    case "self":
      return "You can't add yourself.";
    case "blocked":
      return "You blocked this user, so they can't be added.";
    case "privacy":
      return "This user doesn't allow being added to groups.";
    case "duplicate":
      return "That username was submitted more than once.";
    default:
      return "This user could not be added.";
  }
}

export default function AddMembersDialog({
  open,
  input,
  error,
  issues,
  addedCount,
  busy,
  onInput,
  onSubmit,
  onClose,
}: AddMembersDialogProps) {
  const [chips, setChips] = useState<string[]>([]);
  const [text, setText] = useState("");
  const [msg, setMsg] = useState("");
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (!open) {
      setChips([]);
      setText("");
      setMsg("");
      return;
    }
    const t = setTimeout(() => inputRef.current?.focus(), 0);
    const onKey: EventListener = (e) => {
      if ((e as unknown as { key: string }).key === "Escape") onClose();
    };
    document.addEventListener("keydown", onKey);
    return () => {
      clearTimeout(t);
      document.removeEventListener("keydown", onKey);
    };
  }, [open, onClose]);

  useEffect(() => {
    if (!open) return;
    const parts = input.split(/[\s,;]+/).map(clean).filter(Boolean);
    const valid = parts.filter((u) => VALID.test(u));
    setChips(valid);
  }, [input, open]);

  function commit(raw: string) {
    const parts = raw.split(/[\s,;]+/).map(clean).filter(Boolean);
    const all = [...chips, ...parts];
    const next = all.filter((u, i) => all.indexOf(u) === i && VALID.test(u));
    const problem = parts.find((u) => !VALID.test(u));
    setChips(next);
    setText("");
    setMsg(problem ? `"${problem}" isn't a valid username. Use letters, numbers, _ . or -` : "");
    onInput(next.join(", "));
  }

  function submitList(): string[] {
    const pending = text.trim();
    const validPending = pending && VALID.test(clean(pending)) ? [clean(pending)] : [];
    const all = [...chips, ...validPending];
    return all.filter((u, i) => all.indexOf(u) === i);
  }

  function submit() {
    if (busy) return;
    const full = submitList();
    if (!full.length) return;
    setText("");
    onInput(full.join(", "));
    onSubmit(full);
  }

  function onFieldKeyDown(e: KeyboardEvent<HTMLInputElement>) {
    if (e.key === "Escape") { e.stopPropagation(); onClose(); return; }
    if ((e.key === "Enter" || e.key === "," || e.key === " ") && text.trim()) { e.preventDefault(); commit(text); }
    else if (e.key === "Enter" && !text.trim() && chips.length) { e.preventDefault(); submit(); }
    else if (e.key === "Backspace" && !text && chips.length) { e.preventDefault(); setChips((c) => c.slice(0, -1)); }
  }

  function toggle(username: string) {
    setMsg("");
    const next = chips.includes(username) ? chips.filter((u) => u !== username) : [...chips, username];
    setChips(next);
    onInput(next.join(", "));
  }

  const q = clean(text);
  const n = chips.length + (text.trim() && VALID.test(q) ? 1 : 0);
  const issueSet = new Set(issues.map((i) => i.username));

  return (
    <div
      className="am-scrim"
      data-state={open ? "open" : "closed"}
      onMouseDown={(e) => e.target === e.currentTarget && onClose()}
    >
      <div className="rs-card am-card" role="dialog" aria-modal="true" aria-labelledby="am-t">
        <div className="am-head">
          <div className="am-headtxt">
            <h2 id="am-t">Add members</h2>
            <p className="mu">Invite people to this room by username.</p>
          </div>
          <button type="button" className="am-x" onClick={onClose} aria-label="Close add members">
            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round"><path d="M6 6l12 12M18 6L6 18" /></svg>
          </button>
        </div>

        <div className="am-body">
          <div className="am-field" onClick={() => inputRef.current?.focus()}>
            {chips.map((u) => {
              const bad = issueSet.has(u);
              return (
                <span key={u} className={"am-chip" + (bad ? " bad" : "")}>
                  @{u}
                  <button aria-label={`Remove ${u}`} onClick={(e) => { e.stopPropagation(); toggle(u); }}>
                    <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.6" strokeLinecap="round"><path d="M6 6l12 12M18 6L6 18" /></svg>
                  </button>
                </span>
              );
            })}
            <input
              ref={inputRef}
              className="am-in"
              value={text}
              aria-label="Username"
              placeholder={chips.length ? "Add another" : "Type or paste usernames"}
              onChange={(e) => {
                if (/[,;\s]$/.test(e.target.value) && e.target.value.trim()) { commit(e.target.value); }
                else setText(e.target.value);
              }}
              onPaste={(e) => {
                const t = e.clipboardData.getData("text");
                if (/[\s,;]/.test(t.trim())) { e.preventDefault(); commit(text + t); }
              }}
              onKeyDown={onFieldKeyDown}
            />
          </div>
          <div className={"am-msg" + (msg ? " err" : "")} role="status">{msg || "Press Enter or comma after each name."}</div>
          {error ? (
            <p className="am-err" role="alert">{error}</p>
          ) : null}
          {issues.length > 0 ? (
            <div className="am-issues" role="alert">
              <div className="am-issues-title">{addedCount > 0 ? `Added ${addedCount}` : "Not added"}</div>
              <ul className="am-issues-list">
                {issues.map((issue, index) => (
                  <li key={`${issue.username}:${issue.reason}:${index}`}>
                    <b>@{issue.username}</b>
                    <span>{issueMessage(issue.reason)}</span>
                  </li>
                ))}
              </ul>
            </div>
          ) : null}
        </div>

        <div className="am-foot">
          <span className="am-state">
            {busy ? "Adding…" : addedCount > 0 ? "Some added — review below" : issues.length > 0 ? "Check the names below" : "Press Enter to add"}
          </span>
          <button type="button" id="panelAddMemberCancel" className="am-pill am-soft" onClick={onClose}>
            Cancel
          </button>
          <button type="button" id="panelAddMemberConfirm" className="am-pill am-go" disabled={!n || busy} onClick={submit}>
            {busy ? "Adding…" : n > 1 ? `Add ${n} people` : "Add"}
          </button>
        </div>
      </div>
    </div>
  );
}
