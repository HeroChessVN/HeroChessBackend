import React, { useEffect, useRef, useState } from 'react';
import { api, configureSession, pollRetryDelay } from './api.js';
import CustomRoom from './CustomRoom.jsx';
import Shop from './Shop.jsx';
import { AccountAccess, AccountSettings, ReleaseNotes } from './Account.jsx';
import LineupEditor from './Lineup.jsx';
import MatchView from './Match.jsx';
import MatchDetail from './MatchDetail.jsx';
import MatchHistory from './MatchHistory.jsx';
import Ranking from './Ranking.jsx';
import PlayerProfile from './PlayerProfile.jsx';
import PlayerUid from './PlayerUid.jsx';
import { botDifficultyLabels, endReasonLabel, modeLabel, outcomeLabel, statusLabel } from './records.js';

const roomsPath = '/matchmaking/rooms';

const savedSession = () => {
  try { return JSON.parse(sessionStorage.getItem('heroChessSession') || 'null'); }
  catch { return null; }
};
const savedTicket = () => {
  try { return JSON.parse(sessionStorage.getItem('heroChessTicket') || 'null'); }
  catch { return null; }
};

function ErrorBox({ error, onClose }) {
  if (!error) return null;
  return <div className="error" role="alert"><button className="close" aria-label="Đóng thông báo" onClick={onClose}>×</button>
    <strong>{error.code || 'Lỗi'}</strong>: {error.message}
    {error.details && <pre>{JSON.stringify(error.details, null, 2)}</pre>}
  </div>;
}

export default function App() {
  const [session, setSession] = useState(savedSession);
  const [page, setPage] = useState(() => sessionStorage.getItem('heroChessMatchId') ? 'match' : 'lobby');
  const [release, setRelease] = useState(null);
  const [releaseNotice, setReleaseNotice] = useState('');
  const releaseRef=useRef(release);releaseRef.current=release;
  const [me, setMe] = useState(null);
  const [catalog, setCatalog] = useState(null);
  const [lineups, setLineups] = useState([]);
  const [matches, setMatches] = useState([]);
  const [ticket, setTicket] = useState(savedTicket);
  const [room, setRoom] = useState(null);
  const [botDifficulty, setBotDifficulty] = useState('medium');
  const [matchId, setMatchId] = useState(() => sessionStorage.getItem('heroChessMatchId'));
  const [detailId, setDetailId] = useState(null);
  const [publicPlayerId, setPublicPlayerId] = useState(null);
  const [publicMatchId, setPublicMatchId] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const [draftName, setDraftName] = useState('');
  const [draftAvatar, setDraftAvatar] = useState('');
  const [draftFrame, setDraftFrame] = useState('');
  const [draftDescription,setDraftDescription]=useState('');
  const openedRoomMatch = useRef(null);
  const rematchRequest = useRef(null);
  const sessionRef=useRef(session); sessionRef.current=session;
  function rememberSession(next){if(!next){clearSession();return;}sessionRef.current=next;sessionStorage.setItem('heroChessSession',JSON.stringify(next));setSession(next);}
  configureSession(()=>sessionRef.current,rememberSession);
  const token = session?.accessToken;
  const roomId = room?.roomId;
  const watchRoom = page === 'room' || !!roomId;

  function clearSession() {
    sessionRef.current=null;
    sessionStorage.removeItem('heroChessSession');
    sessionStorage.removeItem('heroChessMatchId');
    sessionStorage.removeItem('heroChessTicket');
    openedRoomMatch.current = null;
    rematchRequest.current = null;
    setRoom(null);setLineups([]);setMatches([]);setRelease(null);setReleaseNotice('');
    setDraftName('');setDraftAvatar('');setDraftFrame('');setDraftDescription('');
    setSession(null); setMe(null); setCatalog(null); setTicket(null); setMatchId(null); setDetailId(null); setPage('lobby');
  }
  async function logout() {
    await run(async () => {
      try {
        const signal = AbortSignal.timeout(4000);
        const id = roomId ?? (await api(token, `${roomsPath}/current`, { signal }))?.roomId;
        if (id) await api(token, `${roomsPath}/${id}/leave`, { method: 'POST', body: { reason: 'end_session' }, signal });
      } catch (failure) {
        if (failure.status !== 401 && failure.status !== 404) throw failure;
      }
      clearSession();
    });
  }
  function rememberTicket(next) {
    if (next?.status === 'waiting' || next?.status === 'matching') sessionStorage.setItem('heroChessTicket', JSON.stringify(next));
    else sessionStorage.removeItem('heroChessTicket');
    setTicket(next);
  }

  async function refresh() {
    if (!token) return;
    try {
      const [profile, book, teams, history, activeRelease] = await Promise.all([
        api(token, '/me'), api(token, '/catalog'), api(token, '/lineups'), api(token, '/matches?limit=20'), api(token, '/game-release')
      ]);
      if(activeRelease && activeRelease.rulesetId!==book.ruleset.id){setReleaseNotice('Luật vừa thay đổi. Bấm tải lại trước khi lưu đội hình hoặc tìm trận.');return;}
      setMe(profile); setCatalog(book); setLineups(teams); setMatches(history.items);setRelease(activeRelease);
      // Ô nhập hồ sơ lấy giá trị hiện tại, trừ khi người dùng đang sửa dở.
      setDraftName(previous => previous || profile.displayName || '');
      setDraftAvatar(previous => previous || profile.avatarName || '');
      setDraftFrame(previous => previous || profile.frameName || '');
      setDraftDescription(previous=>previous||profile.description||'');
    } catch (failure) {
      if (failure.status === 401) clearSession();
      setError(failure);
    }
  }
  useEffect(() => { refresh(); }, [token]);

  async function run(work) {
    setBusy(true); setError(null);
    try { await work(); }
    catch (failure) { setError(failure); }
    finally { setBusy(false); }
  }

  async function queue(mode) {
    await run(async () => {
      const body = mode === 'bot' ? { mode, difficulty: botDifficulty } : { mode };
      const created = await api(token, '/matchmaking/tickets', { method: 'POST', body });
      rememberTicket(created);
      if (created.matchId) openMatch(created.matchId);
      if (mode === 'bot' && created.bot?.difficulty !== body.difficulty) {
        setError(new Error('Backend chưa xác nhận cấp bot đã chọn. Hủy trận ở màn chọn đội hình và kiểm tra phiên bản API trước khi thử lại.'));
      }
    });
  }

  async function changeRoom(path, body) {
    await run(async () => {
      const next = await api(token, `${roomsPath}${path}`, { method: 'POST', body });
      setRoom(next);
      if (!next) setPage('lobby');
      await refresh();
    });
  }
  function rematch() {
    const previousMatchId = room.lastMatchId;
    if (rematchRequest.current?.previousMatchId !== previousMatchId) {
      rematchRequest.current = { previousMatchId, requestId: crypto.randomUUID() };
    }
    changeRoom(`/${roomId}/rematch`, rematchRequest.current);
  }
  function openMatch(id, status = 'selecting') {
    rememberTicket(null);
    if (status === 'selecting' || status === 'active') sessionStorage.setItem('heroChessMatchId', id);
    else sessionStorage.removeItem('heroChessMatchId');
    setMatchId(id); setPage('match');
    // Nạp lại lịch sử để có createdAt và phe của trận vừa tạo cho màn chờ.
    refresh();
  }
  // openDetail: Mở trang chi tiết trận đã kết thúc từ lịch sử; không ghi đè trận đang chơi.
  function openDetail(id) { setDetailId(id); setPage('detail'); }
  // openReplay: Mở bàn cờ replay của một trận đã kết thúc.
  function openReplay(id) {
    sessionStorage.setItem('heroChessMatchId', id);
    setMatchId(id); setDetailId(null); setPage('match');
  }
  const currentMatch = matches.find(match => match.matchId === matchId);
  const ongoingMatch = currentMatch && (currentMatch.status === 'selecting' || currentMatch.status === 'active');
  const waitingForRanked = ['waiting', 'matching'].includes(ticket?.status);
  const canStart = !busy && lineups.some(l=>l.isValid&&!l.isDraft) && !waitingForRanked && !ongoingMatch && !room;
  const inRoomMatch = matchId && (room?.matchId === matchId || room?.lastMatchId === matchId);

  function backFromMatch(ended) {
    if (ended) {
      sessionStorage.removeItem('heroChessMatchId');
      setMatchId(null);
    }
    setPage(inRoomMatch ? 'room' : 'lobby');
    refresh();
  }

  useEffect(() => {
    if (!token || busy) return;
    const controller = new AbortController();
    let timer;
    async function pollRoom() {
      let delay = 2000;
      let retry = watchRoom;
      try {
        const next = await api(token, `${roomsPath}/current`, { signal: controller.signal });
        if (!controller.signal.aborted) setRoom(next);
      } catch (failure) {
        if (controller.signal.aborted) return;
        if (failure.status === 401) { clearSession(); return; }
        delay = pollRetryDelay(failure.status);
        retry ||= !failure.status || failure.status >= 500;
      }
      if (retry && !controller.signal.aborted) timer = setTimeout(pollRoom, delay);
    }
    pollRoom();
    return () => { controller.abort(); clearTimeout(timer); };
  }, [token, watchRoom, busy]);

  useEffect(() => {
    if (!token || !roomId) return;
    function presence() {
      api(token, `${roomsPath}/${roomId}/presence`, { method: 'POST' }).catch(() => {});
    }
    function resumePresence() {
      if (document.visibilityState === 'visible') presence();
    }
    presence();
    const timer = setInterval(presence, 15000);
    window.addEventListener('online', presence);
    document.addEventListener('visibilitychange', resumePresence);
    return () => {
      clearInterval(timer);
      window.removeEventListener('online', presence);
      document.removeEventListener('visibilitychange', resumePresence);
    };
  }, [token, roomId]);

  useEffect(() => {
    if (busy || !catalog || !room?.matchId || openedRoomMatch.current === room.matchId) return;
    openedRoomMatch.current = room.matchId;
    openMatch(room.matchId, room.status);
  }, [busy, catalog, room?.matchId, room?.status]);
  useEffect(() => {
    if (page !== 'match' && currentMatch && !ongoingMatch) {
      sessionStorage.removeItem('heroChessMatchId');
      setMatchId(null);
    }
  }, [page, currentMatch?.status, matchId]);
  useEffect(() => {
    if (!ticket || ticket.matchId || !['waiting', 'matching'].includes(ticket.status) || !token) return;
    let polling = false;
    const timer = setInterval(async () => {
      if (polling) return;
      polling = true;
      try {
        const current = await api(token, `/matchmaking/tickets/${ticket.ticketId}`);
        rememberTicket(current);
        if(current.status==='release_changed'){setReleaseNotice('Luật đã đổi, vé tìm trận cũ đã hủy. Kiểm tra đội hình rồi tìm lại.');await refresh();}
        if (current.matchId) openMatch(current.matchId);
      } catch (failure) {
        if (failure.status === 404) {
          rememberTicket(null);
          try {
            const history = await api(token, '/matches?limit=20');
            setMatches(history.items);
            const ongoing = history.items.find(match => match.status === 'selecting' || match.status === 'active');
            if (ongoing) openMatch(ongoing.matchId, ongoing.status);
          } catch (historyError) { setError(historyError); }
        } else setError(failure);
      } finally { polling = false; }
    }, 2000);
    return () => clearInterval(timer);
  }, [ticket?.ticketId, ticket?.status, token]);

  useEffect(()=>{
    if(!token)return;
    let stopped=false,socket,timer;
    async function check(){try{const next=await api(token,'/game-release');if(!stopped && next?.id!==releaseRef.current?.id){setReleaseNotice('Có phiên bản luật mới. Đội đang chỉnh không tự chuyển luật; trận đã tạo giữ luật riêng.');await refresh();}}catch(e){if(!stopped)setError(e);}}
    async function connect(){try{const issued=await api(token,'/ws-ticket',{method:'POST'});if(stopped)return;socket=new WebSocket((location.protocol==='https:'?'wss':'ws')+'://'+location.host+'/ws/v1?ticket='+encodeURIComponent(issued.ticket));socket.onmessage=e=>{try{if(JSON.parse(e.data).type==='game.release_changed')void check();}catch{}};socket.onclose=()=>{if(!stopped)timer=setTimeout(connect,10000);};socket.onerror=()=>socket.close();}catch{if(!stopped)timer=setTimeout(connect,15000);}}
    connect();const poll=setInterval(check,30000);window.addEventListener('focus',check);
    return()=>{stopped=true;clearTimeout(timer);clearInterval(poll);socket?.close();window.removeEventListener('focus',check);};
  },[token]);

  if (!token) return <main className="auth-shell"><section className="auth-card"><AccountAccess onLogin={rememberSession} onError={setError}/><ErrorBox error={error} onClose={()=>setError(null)}/></section></main>;

  return <div className="shell">
    <header className="topbar"><div><span className="brand-mark">♜</span><strong>HERO CHESS</strong><span className="subbrand">Bản test 2D</span></div>
      <nav aria-label="Điều hướng chính"><button className={page === 'lobby' ? 'active' : ''} onClick={() => { setPage('lobby'); refresh(); }}>Sảnh</button>
        <button className={page==='shop'?'active':''} onClick={()=>setPage('shop')}>Cửa hàng</button>
        <button className={page==='release'?'active':''} onClick={()=>setPage('release')}>Luật & cập nhật</button>
        <button className={page==='account'?'active':''} onClick={()=>setPage('account')}>Tài khoản</button>
        {room && <button className={page === 'room' ? 'active' : ''} onClick={() => setPage('room')}>Phòng riêng</button>}
        <button className={page === 'lineup' ? 'active' : ''} onClick={() => { setPage('lineup'); refresh(); }}>Đội hình</button>
        <button className={page === 'history' ? 'active' : ''} onClick={() => setPage('history')}>Lịch sử</button>
        <button className={page === 'ranking' ? 'active' : ''} onClick={() => setPage('ranking')}>Xếp hạng</button>
        {detailId && <button className={page === 'detail' ? 'active' : ''} onClick={() => setPage('detail')}>Chi tiết trận</button>}
        {matchId && (page === 'match' || ongoingMatch) && <button className={page === 'match' ? 'active' : ''} onClick={() => setPage('match')}>{currentMatch?.status === 'completed' ? 'Xem replay' : 'Trận đang chơi'}</button>}</nav>
      <button className="secondary" disabled={busy} onClick={logout}>Đăng xuất</button>
    </header>
    <div className="content">{releaseNotice&&<div className="status-row" role="status"><span>{releaseNotice}</span><button className="secondary" onClick={()=>{setReleaseNotice('');refresh();}}>Tải lại dữ liệu</button></div>}<ErrorBox error={error} onClose={() => setError(null)} />
      {page === 'lobby' && <>
        <div className="hero-banner"><div><h1>Chọn trận đấu của bạn.</h1><p>Đội hình và luật được kiểm tra trên server. Bàn cờ chỉ gửi nước hợp lệ và lệnh skill thật.</p></div>
          <div className="profile">{me?.avatarUrl ? <img className="avatar" src={me.avatarUrl} alt="" /> : <span className="avatar placeholder">{(me?.displayName || 'P').slice(0, 1)}</span>}
            <span>{me?.displayName || 'Player'}</span><strong>Elo {me?.elo ?? '—'}</strong><small>{me?.coinBalance ?? '—'} coin · {me?.role || '...'}</small></div></div>
        <section className="card profile-edit"><h2>Hồ sơ</h2>
          <PlayerUid uid={me?.uid} />
          <div className="filters">
            <label>Tên hiển thị<input value={draftName} onChange={event => setDraftName(event.target.value)} maxLength={80} /></label>
            <label>Ảnh đại diện (mã)<input value={draftAvatar} onChange={event => setDraftAvatar(event.target.value)} placeholder="leloi" /></label>
            <label>Giới thiệu<input maxLength={500} value={draftDescription} onChange={e=>setDraftDescription(e.target.value)}/></label>
            <label>Khung (mã)<input value={draftFrame} onChange={event => setDraftFrame(event.target.value)} placeholder="khung-rong" /></label>
          </div>
          <div className="actions">
            <button className="secondary" disabled={busy || !draftName.trim()} onClick={() => run(async () => { await api(token, '/me', { method: 'PATCH', body: { displayName: draftName, avatarName: draftAvatar || null, frameName: draftFrame || null, description:draftDescription } }); await refresh(); })}>Lưu hồ sơ</button>
            <label className="file-label">Tải ảnh từ máy<input type="file" accept="image/png,image/jpeg,image/webp" disabled={busy}
              onChange={event => { const file = event.target.files?.[0]; if (!file) return; const form = new FormData(); form.append('file', file); run(async () => { await api(token, '/me/avatar', { method: 'POST', body: form }); await refresh(); }); event.target.value = ''; }} /></label>
          </div>
          {me?.avatarUrl ? <small>Ảnh hiện tại: {me.avatarUrl}</small> : <small className="muted">Chưa có ảnh tải lên từ máy.</small>}
        </section>
        <div className="cards"><section className="card"><h2>Chơi với bot</h2><p>Chọn cấp bot và đội hình để vào trận.</p>
          <div className="actions"><label>Độ khó<select value={botDifficulty} onChange={event => setBotDifficulty(event.target.value)} disabled={busy}>
            {Object.entries(botDifficultyLabels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
          </select></label><button disabled={!canStart} onClick={() => queue('bot')}>Bắt đầu trận bot</button></div></section>
          <section className="card"><h2>Ghép trận PvP</h2><p>Hai tài khoản cùng vào hàng đợi để ghép trận.</p><button disabled={!canStart} onClick={() => queue('ranked')}>Tìm đối thủ</button></section>
          <section className="card"><h2>Phòng riêng</h2><p>Tạo phòng hoặc nhập mã để đấu với bạn.</p><button className="secondary" onClick={() => setPage('room')}>Mở phòng riêng</button></section>
          <section className="card"><h2>Đội hình</h2><p>{lineups.length} đội hình đã lưu · {catalog?.heroes?.filter(x => x.isOwned).length ?? 0} hero sở hữu.</p><button className="secondary" onClick={() => setPage('lineup')}>Mở trình xếp đội</button></section></div>
        {!lineups.some(l=>l.isValid&&!l.isDraft) && <p className="hint">Hãy tạo đội hình trước khi tìm trận. Đội sẵn sàng phải thuộc luật hiện hành; nháp chưa vào trận được.</p>}
        {waitingForRanked && <div className="status-row">{ticket.status === 'matching' ? 'Đang tạo trận…' : 'Đang chờ ghép trận…'} <code>{ticket.ticketId}</code>
          {ticket.status === 'waiting' && <button className="secondary" onClick={() => run(async () => { await api(token, `/matchmaking/tickets/${ticket.ticketId}`, { method: 'DELETE' }); rememberTicket(null); })}>Hủy tìm trận</button>}</div>}
        {ongoingMatch && <div className="status-row">Trận đang chơi: <code>{matchId}</code><button onClick={() => setPage('match')}>Tiếp tục</button></div>}
        <div className="split"><section className="card"><div className="section-head"><h2>Lịch sử trận</h2>
          <button className="secondary" onClick={() => setPage('history')}>Xem tất cả</button></div>
          {matches.length ? matches.slice(0, 6).map(match => <button className="list-row" key={match.matchId} onClick={() => openDetail(match.matchId)}>
            <span>{modeLabel(match.mode)} · {statusLabel(match.status)}</span>
            <small>{match.outcome ? outcomeLabel(match.outcome) : match.endReason ? endReasonLabel(match.endReason) : new Date(match.createdAt).toLocaleString('vi-VN')}</small></button>) : <p className="muted">Chưa có trận.</p>}</section>
          <section className="card"><h2>Bộ sưu tập</h2><p>{catalog?.heroes?.filter(h=>h.isOwned).length??0} Hero đã sở hữu. Mở cửa hàng để mua tướng, bàn cờ, bộ quân hoặc đổi Gift Code.</p><button onClick={()=>setPage('shop')}>Mở cửa hàng</button></section></div>
      </>}
      {page === 'room' && <CustomRoom room={room} busy={busy} canStart={canStart}
        onCreate={() => changeRoom('')} onJoin={code => changeRoom('/join', { code })}
        onLeave={() => changeRoom(`/${roomId}/leave`, { reason: 'leave_room' })}
        onStart={()=>changeRoom('/'+roomId+'/start')} onRematch={rematch} onContinue={() => openMatch(room.matchId, room.status)} onError={setError} />}
      {page==='shop'&&<Shop token={token} onChanged={refresh} onError={setError}/>}
      {page==='release'&&<ReleaseNotes token={token} release={release} onError={setError}/>}
      {page==='account'&&<AccountSettings token={token} onError={setError}/>}
      {page === 'lineup' && catalog && <LineupEditor token={token} catalog={catalog} lineups={lineups} onChanged={refresh} onError={setError} />}
      {page === 'history' && <MatchHistory token={token} onOpenMatch={openDetail} onError={setError} />}
      {page === 'ranking' && <Ranking token={token} onOpenPlayer={id => { setPublicPlayerId(id); setPage('player'); }} onError={setError} />}
      {page === 'player' && publicPlayerId && <PlayerProfile key={publicPlayerId} token={token} playerId={publicPlayerId} onBack={() => setPage('ranking')} onOpenMatch={id => { setPublicMatchId(id); setPage('public-detail'); }} onError={setError} />}
      {page === 'public-detail' && publicMatchId && <MatchDetail token={token} playerId={publicPlayerId} matchId={publicMatchId} onBack={() => setPage('player')} onOpenReplay={() => setPage('public-replay')} onError={setError} />}
      {page === 'public-replay' && publicMatchId && <MatchView key={`public-${publicMatchId}`} token={token} matchId={publicMatchId} publicReplayPath={`/players/${publicPlayerId}/matches/${publicMatchId}/replay`} catalog={catalog} lineups={[]} backLabel="Hồ sơ" onBack={() => setPage('public-detail')} onError={setError} />}
      {page === 'detail' && detailId && <MatchDetail token={token} matchId={detailId} onOpenReplay={openReplay} onBack={() => setPage('history')} onError={setError} />}
      {page === 'match' && matchId && <MatchView key={matchId} token={token} matchId={matchId} catalog={catalog} lineups={lineups} matchInfo={currentMatch} playerId={me?.playerId} backLabel={inRoomMatch ? 'Phòng riêng' : 'Sảnh'} onBack={backFromMatch} onCancel={() => backFromMatch(true)} onFinished={refresh} onError={setError} />}
    </div>
  </div>;
}
