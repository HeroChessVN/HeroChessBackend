import React, { useEffect, useState } from 'react';
import { api } from './api.js';
import MatchHistory from './MatchHistory.jsx';
import PlayerUid from './PlayerUid.jsx';
import { rankBadge, recordLabel } from './records.js';

export default function PlayerProfile({ token, playerId, onBack, onOpenMatch, onError }) {
  const [profile, setProfile] = useState(null);
  const [error, setError] = useState(null);
  useEffect(() => {
    const controller = new AbortController();
    api(token, `/players/${playerId}`, { signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setProfile(value); }).catch(failure => {
        if (!controller.signal.aborted) {
          setError(failure);
          if (failure.status === 401) onError(failure);
        }
      });
    return () => controller.abort();
  }, [token, playerId, onError]);

  return <>
    <section className="page">
      <button className="secondary" onClick={onBack}>← Bảng xếp hạng</button>
      {error ? <p className="error" role="alert">{error.message}</p> : !profile ? <p>Đang tải hồ sơ…</p> : <div className="card">
        <div className="side-card-head">
          {profile.player.avatarUrl ? <img className="avatar" src={profile.player.avatarUrl} alt="" /> : <span className="avatar placeholder">{profile.player.displayName?.slice(0, 1) || '?'}</span>}
          <h1>{profile.player.displayName}</h1>
        </div>
        <p>{profile.description}</p>
        <PlayerUid uid={profile.player.uid} />
        <p>{rankBadge(profile.ranking.rank)} · Elo {profile.player.elo} · {recordLabel(profile.ranking)} · {profile.ranking.gamesPlayed} trận</p>
      </div>}
    </section>
    {profile && <MatchHistory token={token} playerId={playerId} onOpenMatch={onOpenMatch} onError={onError} />}
  </>;
}
