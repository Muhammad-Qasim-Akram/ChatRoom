import React, { useState } from 'react';
import {
  VideoTrack,
  useIsSpeaking,
  useLocalParticipant,
  useParticipants,
  useTracks,
} from '@livekit/components-react';
import type { TrackReference } from '@livekit/components-react';
import { Track } from 'livekit-client';
import type { Participant as LKParticipant, RemoteParticipant } from 'livekit-client';
import { Avatar } from './Avatar';

function hueFor(key: string): number {
  let h = 0;
  for (let i = 0; i < key.length; i += 1) h = (h * 31 + key.charCodeAt(i)) >>> 0;
  return h % 360;
}

const MicOffIcon = (
  <svg viewBox="0 0 24 24">
    <path d="M3 3l18 18M9 5a3 3 0 016 0v6M5 11a7 7 0 0011 5" />
  </svg>
);
const CameraIcon = (
  <svg className="ico" viewBox="0 0 24 24">
    <rect x="3" y="6" width="12" height="12" rx="3" />
    <path d="M15 10l6-3v10l-6-3" />
  </svg>
);
const DeafenIcon = (
  <svg className="ico" viewBox="0 0 24 24">
    <path d="M4 15v-3a8 8 0 0116 0v3M4 15h3v5H5a1 1 0 01-1-1zM20 15h-3v5h2a1 1 0 001-1z" />
  </svg>
);
const MicIcon = (
  <svg className="ico" viewBox="0 0 24 24">
    <rect x="9" y="3" width="6" height="12" rx="3" />
    <path d="M5 11a7 7 0 0014 0M12 18v3" />
  </svg>
);
const EndIcon = (
  <svg className="ico" viewBox="0 0 24 24">
    <path d="M3 15c5-5 13-5 18 0l-2 3-4-1v-3a10 10 0 00-6 0v3l-4 1z" />
  </svg>
);
const AnswerIcon = (
  <svg className="ico" viewBox="0 0 24 24">
    <path d="M5 4h4l2 5-2.5 1.5a12 12 0 005 5L15 13l5 2v4a2 2 0 01-2 2A16 16 0 013 6a2 2 0 012-2z" />
  </svg>
);

interface ParticipantTileProps {
  participant: LKParticipant;
  cameraTrack: TrackReference | undefined;
  isLocal: boolean;
  onTileClick: (participant: LKParticipant) => void;
}

function ParticipantTile({ participant, cameraTrack, isLocal, onTileClick }: ParticipantTileProps) {
  const speaking = useIsSpeaking(participant);
  const name = participant.name || (isLocal ? 'You' : participant.identity);
  const micOn = participant.isMicrophoneEnabled;
  return (
    <button
      type="button"
      className={`tile${speaking ? ' sp' : ''}`}
      style={{ '--h': hueFor(participant.identity) } as React.CSSProperties}
      aria-label={name}
      onClick={() => onTileClick(participant)}
    >
      {cameraTrack ? <VideoTrack trackRef={cameraTrack} /> : <span>{(name[0] || '?').toUpperCase()}</span>}
      <span className="st" hidden={micOn}>
        {MicOffIcon}
      </span>
      <span className="nm">{isLocal ? 'You' : name}</span>
    </button>
  );
}

interface LiveCallStageProps {
  isVideoCall: boolean;
  isHost: boolean;
  onEnd: () => void;
  onHostMute: (userId: number) => void;
  onToast: (text: string) => void;
}

export function LiveCallStage({ isVideoCall, isHost, onEnd, onHostMute, onToast }: LiveCallStageProps) {
  const participants = useParticipants();
  const { localParticipant } = useLocalParticipant();
  const cameraTracks = useTracks([Track.Source.Camera], { onlySubscribed: false });
  const [camOn, setCamOn] = useState(isVideoCall);
  const [micOn, setMicOn] = useState(true);
  const [deafened, setDeafened] = useState(false);

  const sorted = [...participants].sort((a, b) => {
    if (a.isLocal === b.isLocal) return 0;
    return a.isLocal ? -1 : 1;
  });

  const toggleMic = () => {
    const next = !micOn;
    setMicOn(next);
    void localParticipant.setMicrophoneEnabled(next);
  };

  const toggleCamera = () => {
    const next = !camOn;
    setCamOn(next);
    void localParticipant.setCameraEnabled(next);
  };

  const toggleDeafen = () => {
    const next = !deafened;
    setDeafened(next);
    participants.forEach((participant) => {
      if (participant.isLocal) return;
      (participant as RemoteParticipant).setVolume(next ? 0 : 1);
    });
  };

  const handleTileClick = (participant: LKParticipant) => {
    if (participant.isLocal) {
      toggleMic();
      return;
    }
    const userId = Number(participant.identity);
    if (isHost && Number.isFinite(userId)) {
      onHostMute(userId);
      onToast(participant.isMicrophoneEnabled ? `Muted ${participant.name || participant.identity}` : `Unmuted ${participant.name || participant.identity}`);
    }
  };

  return (
    <>
      <div className="grid" id="grid">
        {sorted.map((participant) => (
          <ParticipantTile
            key={participant.identity}
            participant={participant}
            cameraTrack={cameraTracks.find((t) => t.participant.identity === participant.identity)}
            isLocal={participant.isLocal}
            onTileClick={handleTileClick}
          />
        ))}
      </div>
      <div className="dock">
        <div className="ctls">
          <button
            type="button"
            className="ctl"
            aria-pressed={!camOn}
            aria-label="Camera"
            onClick={toggleCamera}
          >
            {CameraIcon}
          </button>
          <button
            type="button"
            className="ctl"
            aria-pressed={deafened}
            aria-label="Deafen"
            onClick={toggleDeafen}
          >
            {DeafenIcon}
          </button>
          <button
            type="button"
            className="ctl"
            aria-pressed={!micOn}
            aria-label="Mute microphone"
            onClick={toggleMic}
          >
            {MicIcon}
          </button>
          <button type="button" className="ctl end" aria-label="End call" onClick={onEnd}>
            {EndIcon}
          </button>
        </div>
      </div>
    </>
  );
}

interface RingingGridProps {
  callerName: string;
  callerAvatarUrl?: string;
  onAnswer: () => void;
  onDecline: () => void;
}

export function RingingGrid({ callerName, callerAvatarUrl, onAnswer, onDecline }: RingingGridProps) {
  return (
    <>
      <div className="grid" id="grid">
        <button
          type="button"
          className="tile sp"
          style={{ '--h': hueFor(callerName) } as React.CSSProperties}
          aria-label={`Answer call from ${callerName}`}
          onClick={onAnswer}
        >
          {callerAvatarUrl ? (
            <Avatar name={callerName} imageUrl={callerAvatarUrl} className="lg" />
          ) : (
            <span>{(callerName[0] || '?').toUpperCase()}</span>
          )}
          <span className="nm">{callerName}</span>
        </button>
        <button
          type="button"
          className="tile"
          style={{ '--h': hueFor('you') } as React.CSSProperties}
          aria-label="You"
        >
          <span>Q</span>
          <span className="nm">You</span>
        </button>
      </div>
      <p className="ringnote">
        <b>{callerName}</b> is calling…
      </p>
      <div className="dock">
        <div className="ctls">
          <button type="button" className="ctl answer" aria-label="Answer call" onClick={onAnswer}>
            {AnswerIcon}
          </button>
          <button type="button" className="ctl end" aria-label="Decline call" onClick={onDecline}>
            {EndIcon}
          </button>
        </div>
      </div>
    </>
  );
}
