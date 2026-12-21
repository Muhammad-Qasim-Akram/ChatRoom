import { useEffect, useId, useRef, type KeyboardEvent } from "react";
import type { AddMemberSkipDto } from "../types/chat";
import "./room-settings.css";
import "./add-members.css";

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

export interface AddMembersDialogProps {
  open: boolean;
  input: string;
  error: string;
  issues: AddMemberSkipDto[];
  addedCount: number;
  busy: boolean;
  onInput: (value: string) => void;
  onSubmit: () => void;
  onClose: () => void;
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
  const titleId = useId();
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (!open) return;
    const prev = document.activeElement as HTMLElement | null;
    const t = window.setTimeout(() => inputRef.current?.focus(), 0);
    return () => {
      window.clearTimeout(t);
      prev?.focus?.();
    };
  }, [open]);

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    if (e.key === "Escape") {
      e.stopPropagation();
      onClose();
      return;
    }
    if (e.key === "Enter" && e.target === inputRef.current) {
      e.preventDefault();
      onSubmit();
    }
  }

  const names = input.trim() ? input.trim().split(/[\s,]+/).filter(Boolean).length : 0;
  const describedBy =
    [error ? "panelAddMemberError" : null, issues.length ? "panelAddMemberIssues" : null]
      .filter(Boolean)
      .join(" ") || undefined;
  const stateText = busy
    ? "Adding…"
    : addedCount > 0
      ? "Some added — review below"
      : issues.length > 0
        ? "Check the names below"
        : "Press Enter to add";

  return (
    <div
      className="rs-scrim"
      data-members-scrim="true"
      data-state={open ? "open" : "closed"}
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div
        id="dAddMember"
        className="rs-card am-card"
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        onKeyDown={onKeyDown}
      >
        <div className="am-head">
          <div className="am-headtxt">
            <h2 id={titleId}>Add members</h2>
            <p className="mu">Invite people to this room by username.</p>
          </div>
          <button type="button" className="rs-x" onClick={onClose} aria-label="Close add members">
            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round">
              <path d="M6 6l12 12M18 6L6 18" />
            </svg>
          </button>
        </div>

        <div className="am-body">
          <div className="am-intro">
            <span className="am-ic" aria-hidden="true">
              <UserPlusIcon />
            </span>
            <p>Type one or more usernames, separated by commas or spaces. Valid names are added right away; anything that can't be added is listed below.</p>
          </div>

          <div className="am-field">
            <label className="am-label" htmlFor="panelAddMember">
              Usernames
              <span>{names ? `${names} name${names === 1 ? "" : "s"}` : "Separate with commas or spaces"}</span>
            </label>
            <input
              id="panelAddMember"
              ref={inputRef}
              className="am-in"
              value={input}
              onChange={(e) => onInput(e.target.value)}
              placeholder="e.g. alice, bob"
              autoComplete="off"
              spellCheck={false}
              aria-invalid={error || issues.length > 0 ? true : undefined}
              aria-describedby={describedBy}
            />
            <div className="am-hint">
              <span>Commas or spaces both work.</span>
              <span className="am-kbd">Enter ↵</span>
            </div>
            {error ? (
              <p id="panelAddMemberError" className="am-err" role="alert">
                <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
                  <circle cx="12" cy="12" r="9" />
                  <path d="M12 7.5v6M12 16.2v.1" />
                </svg>
                {error}
              </p>
            ) : null}
            {issues.length > 0 ? (
              <div id="panelAddMemberIssues" className="am-issues" role="alert">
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
        </div>

        <div className="am-foot">
          <span className="am-state">{stateText}</span>
          <button type="button" id="panelAddMemberCancel" className="rs-pill rs-soft" onClick={onClose}>
            Cancel
          </button>
          <button
            id="panelAddMemberConfirm"
            type="button"
            className="rs-pill rs-go"
            disabled={busy || input.trim() === ""}
            onClick={onSubmit}
          >
            {busy ? "Adding…" : "Add"}
          </button>
        </div>
      </div>
    </div>
  );
}