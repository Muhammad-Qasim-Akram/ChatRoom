import { useEffect, useId, useMemo, useRef, useState, type ChangeEvent, type KeyboardEvent } from "react";
import "./room-settings.css";

const MAX = 200;
const initials = (n: string) => (n || "?").trim().slice(0, 2).toUpperCase();

export interface RoomSettingsRoom {
  name: string;
  description: string;
  isPublic: boolean;
  memberCount: number;
  photoUrl: string;
}

export interface RoomSettingsSave {
  name: string;
  description: string;
  photo: File | null;
  removePhoto: boolean;
}

/**
 * room: { name, description, isPublic, memberCount, photoUrl }
 * onSave({ name, description, photo: File | null, removePhoto: boolean }) -> Promise
 */
export default function RoomSettings({
  room,
  onSave,
  onClose,
}: {
  room: RoomSettingsRoom;
  onSave: (value: RoomSettingsSave) => Promise<void>;
  onClose: () => void;
}) {
  const titleId = useId();
  const fileRef = useRef<HTMLInputElement>(null);
  const cardRef = useRef<HTMLDivElement>(null);
  const [name, setName] = useState(room.name);
  const [about, setAbout] = useState(room.description || "");
  const [file, setFile] = useState<File | null>(null);
  const [preview, setPreview] = useState<string | null>(null);
  const [removePhoto, setRemove] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [confirmDiscard, setConfirmDiscard] = useState(false);

  const dirty = useMemo(
    () => name.trim() !== room.name || about !== (room.description || "") || !!file || removePhoto,
    [name, about, file, removePhoto, room]
  );
  const shownPhoto = removePhoto ? null : preview || room.photoUrl;

  useEffect(() => {
    if (!preview) return;
    return () => URL.revokeObjectURL(preview);
  }, [preview]);

  // reset the "Discard" state if the person walks away from it
  useEffect(() => {
    if (!confirmDiscard) return;
    const t = setTimeout(() => setConfirmDiscard(false), 3000);
    return () => clearTimeout(t);
  }, [confirmDiscard]);

  function requestClose() {
    if (!dirty || confirmDiscard) return onClose();
    setConfirmDiscard(true);
  }

  async function save() {
    if (!dirty || saving || !name.trim()) return;
    setSaving(true);
    setError("");
    try {
      await onSave({ name: name.trim(), description: about, photo: file, removePhoto });
      onClose();
    } catch (e) {
      setError("Couldn't save. Check your connection and try again.");
      setSaving(false);
    }
  }

  function pick(e: ChangeEvent<HTMLInputElement>) {
    const f = e.target.files?.[0];
    if (!f) return;
    if (!f.type.startsWith("image/")) return setError("Pick an image file.");
    setError("");
    setFile(f);
    setRemove(false);
    setPreview(URL.createObjectURL(f));
    e.target.value = "";
  }

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    if (e.key === "Escape") { e.stopPropagation(); requestClose(); }
    if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) save();
  }

  useEffect(() => {
    const prev = document.activeElement as HTMLElement | null;
    cardRef.current?.querySelector<HTMLInputElement>("input[type=text]")?.focus();
    return () => prev?.focus?.();
  }, []);

  const left = MAX - about.length;

  return (
    <div className="rs-scrim" data-room-settings-scrim="true" onMouseDown={(e) => e.target === e.currentTarget && requestClose()}>
      <div className="rs-card" role="dialog" aria-modal="true" aria-labelledby={titleId} ref={cardRef} onKeyDown={onKeyDown}>
        <div className="rs-head">
          <h2 id={titleId}>Room settings</h2>
          <button className="rs-x" onClick={requestClose} aria-label="Close">
            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round"><path d="M6 6l12 12M18 6L6 18" /></svg>
          </button>
        </div>

        <div className="rs-body">
          <div className="rs-id">
            <button className="rs-ava" onClick={() => fileRef.current?.click()} aria-label="Change room photo">
              {shownPhoto ? <img src={shownPhoto} alt="" /> : initials(name)}
            </button>
            <div className="rs-idtxt">
              <div>
                <label className="rs-label" htmlFor="rs-name">Room name</label>
                <input id="rs-name" type="text" className="rs-in" value={name} maxLength={60} onChange={(e) => setName(e.target.value)} />
              </div>
              <div className="rs-meta">
                <span className="rs-chip">{room.isPublic ? "Public room" : "Private room"}</span>
                <span className="rs-chip">{room.memberCount} {room.memberCount === 1 ? "person" : "people"}</span>
              </div>
            </div>
          </div>

          <div className="rs-photo">
            <input id="rs-photo-input" ref={fileRef} type="file" accept="image/*" hidden onChange={pick} />
            <button className="rs-pill rs-soft" onClick={() => fileRef.current?.click()}>Change photo</button>
            {removePhoto ? (
              <span className="rs-note">Photo goes when you save <button onClick={() => setRemove(false)}>Undo</button></span>
            ) : (
              <button id="rs-remove" className="rs-pill rs-ghost" disabled={!shownPhoto} onClick={() => { setRemove(true); setFile(null); setPreview(null); }}>Remove</button>
            )}
          </div>

          <div>
            <label className="rs-label" htmlFor="rs-about">
              Description
              <small className={left < 20 ? "warn" : ""} aria-live="polite">{about.length} / {MAX}</small>
            </label>
            <textarea id="rs-about" className="rs-ta" value={about} maxLength={MAX} placeholder="What is this room for?" onChange={(e) => setAbout(e.target.value)} />
          </div>
          {error && <div className="rs-note" role="alert" style={{ color: "var(--rs-danger)" }}>{error}</div>}
        </div>

        <div className="rs-foot">
          <div className={"rs-state" + (dirty ? " dirty" : "")}><i />{dirty ? "Unsaved changes" : "Nothing to save"}</div>
          <button id="rs-cancel" className={"rs-pill " + (confirmDiscard ? "rs-ghost" : "rs-soft")} onClick={requestClose}>{confirmDiscard ? "Discard" : "Cancel"}</button>
          <button id="rs-save" className="rs-pill rs-go" disabled={!dirty || saving || !name.trim()} onClick={save}>{saving ? "Saving…" : "Save changes"}</button>
        </div>
      </div>
    </div>
  );
}