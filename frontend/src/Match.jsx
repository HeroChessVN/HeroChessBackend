import { advisorPoint } from "./army.js";
import React, { useCallback, useEffect, useRef, useState } from 'react';
import { api, canPlaceStructure, skillTarget } from './api.js';
import { replayLesson, previewMove, actionLabel, canAnalyseReplayStep, replayArrows, replayDestination, replayRatingLabel, skillNotice } from './history.js';
import { botDifficultyLabels, endReasonLabel, modeLabel, playerAvatar, playerName, sideLabel } from './records.js';
import MatchSelection from './MatchSelection.jsx';
import { createMatchRefresh, mergeMatchSnapshot, pendingAfterResult, syncDelay, watchLegalActions } from './matchSync.js';

const classes = { general: 'TƯỚNG', advisor: 'SĨ', elephant: 'TƯỢNG', rook: 'XE', cannon: 'PHÁO', horse: 'MÃ', soldier: 'TỐT' };
const pointSkills = new Set(['thanh', 'rao']);
const trapSkill = 'bach_dang_tran_phap';
const forecastSkill = 'lam_son_quan_luoc';
const untargetedSkills = new Set([forecastSkill, 'hich_xuat_quan']);
const knownSkills = new Set([...pointSkills, ...untargetedSkills, trapSkill, 'khien']);
const ratingSymbols = ['??', '?', '?!', '=', '!'];

function ReplayRating({ analysis }) {
  const label = replayRatingLabel(analysis);
  return label && <span className="replay-rating" data-rating={analysis.rating} data-annotation={analysis.annotation}>
    <span className="replay-rating-symbol" aria-hidden="true">{analysis.annotation ?? ratingSymbols[analysis.rating - 1]}</span>
    {analysis.feedback === "standout" ? "Nước vượt trội" : analysis.rating === 1 ? "Sai lầm nghiêm trọng" : analysis.rating === 2 ? "Sai lầm" : "Bỏ lỡ cơ hội"}
  </span>;
}

function ReplayArrows({ arrows, analysis }) {
  if (!arrows.length) return null;
  const annotation = analysis?.annotation;
  return <svg className="replay-arrows" data-rating={analysis?.rating} data-annotation={annotation} aria-hidden="true" viewBox="0 0 9 10" preserveAspectRatio="none">
    {arrows.map(({ kind, from, to }) => {
      const dx = to.x - from.x;
      const dy = to.y - from.y;
      const angle = Math.atan2(dy, dx) * 180 / Math.PI;
      return <g key={kind} className={`replay-arrow-${kind}`} transform={`translate(${from.x} ${from.y}) rotate(${angle})`}>
        <g transform={`translate(${Math.hypot(dx, dy) - 0.14} 0)`}>
          <line x1={0.27 - Math.hypot(dx, dy)} x2={-0.27} y1="0" y2="0" />
          <path d="M0 0 L-.32 -.19 L-.32 .19 Z" />
        </g>
      </g>;
    })}
  </svg>;
}

function forecastLabel({ side, action, from, pieceClass, pieceName, skillName }) {
  const coordinate = point => `${String.fromCharCode(97 + point.x)}${point.y + 1}`;
  const label = sideLabel(side);
  const to = action.to || action.target?.to;
  if (to && from) return `${label} · ${pieceName || classes[pieceClass] || 'Quân'} ${coordinate(from)} → ${coordinate(to)}`;
  return `${label} · dùng ${skillName || (action.type === 'team_skill' ? `Command Skill ô ${action.slot}` : 'Hero Skill')}`;
}

export default function MatchView({ token, matchId, publicReplayPath, catalog: lobbyCatalog, lineups: lobbyLineups, matchInfo, playerId, backLabel = 'Sảnh', onBack, onCancel, onFinished, onError }) {
  const [context,setContext]=useState(null);
  const catalog=context?.catalog??lobbyCatalog;
  const lineups=context?.lineups??[];
  const [replayAnalyses, setReplayAnalyses] = useState(null);
  const [analysisProgress, setAnalysisProgress] = useState(null);
  useEffect(()=>{
    if(publicReplayPath){setContext({catalog:lobbyCatalog,lineups:[]});return;}
    const controller=new AbortController();
    Promise.all([api(token,'/catalog?matchId='+matchId,{signal:controller.signal}),api(token,'/lineups?matchId='+matchId,{signal:controller.signal})]).then(([book,teams])=>{if(!controller.signal.aborted)setContext({catalog:book,lineups:teams});}).catch(e=>{if(!controller.signal.aborted)onError(e);});
    return()=>controller.abort();
  },[token,matchId,publicReplayPath]);
  const [selection, setSelection] = useState(null);
  const [snapshot, setSnapshot] = useState(null);
  useEffect(()=>{if(snapshot?.status==='completed')onFinished?.();},[snapshot?.status]);
  const [legal, setLegal] = useState([]);
  const [selectedPiece, setSelectedPiece] = useState(null);
  const [heroTargetMode, setHeroTargetMode] = useState(null);
  const [heroMoves, setHeroMoves] = useState([]);
  const [targetPieceId, setTargetPieceId] = useState(null);
  const [selectedLineupId, setSelectedLineupId] = useState('');
  const [skillSlot, setSkillSlot] = useState(null);
  const [targetPoint, setTargetPoint] = useState(null);
  const [trapTargets, setTrapTargets] = useState([]);
  const [forecast, setForecast] = useState(null);
  const [pending, setPending] = useState(null);
  const [socketStatus, setSocketStatus] = useState('đang kết nối');
  const [timeLeft, setTimeLeft] = useState(null);
  const [blockedUndoVersion, setBlockedUndoVersion] = useState(null);
  const [events, setEvents] = useState([]);
  const [history, setHistory] = useState([]);
  const [historyError, setHistoryError] = useState(false);
  const [historyRetry, setHistoryRetry] = useState(0);
  const [replay, setReplay] = useState(null);
  const [replayIndex, setReplayIndex] = useState(0);
  const [replayPlaying, setReplayPlaying] = useState(false);
  const [flipped, setFlipped] = useState(false);
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState('');
  const [skillBanners, setSkillBanners] = useState([]);
  const skillBanner = skillBanners.find(banner => banner.matchId === matchId);
  useEffect(()=>{setSelectedLineupId(previous=>lineups.some(l=>l.id===previous&&l.isValid&&!l.isDraft)?previous:lineups.find(l=>l.isValid&&!l.isDraft)?.id||'');},[lineups]);
  const clockOffset = useRef(0);
  const latestSnapshot = useRef(null);
  const seenSkills = useRef(new Set());
  const historyCache = useRef(null);
  const socketReady = useRef(false);
  const selectionStatus = useRef(null);
  const viewSession = useRef(null);
  const syncRef = useRef(null);
  const errorHandler = useRef(onError);
  errorHandler.current = onError;
  const viewKey = `${token}\n${matchId}`;
  if (viewSession.current !== viewKey) {
    viewSession.current = viewKey;
    latestSnapshot.current = null;
    selectionStatus.current = null;
    socketReady.current = false;
  }

  const showSkill = useCallback((sequence, event) => {
    if (!Number.isInteger(sequence)) return;
    const label = skillNotice(event);
    const key = `${matchId}/${sequence}`;
    if (!label || seenSkills.current.has(key)) return;
    seenSkills.current.add(key);
    setSkillBanners(previous => [...previous.filter(banner => banner.matchId === matchId), { matchId, label }]);
  }, [matchId]);

  useEffect(() => {
    if (!skillBanner) return;
    const timer = setTimeout(() => setSkillBanners(previous => previous.filter(banner => banner !== skillBanner)), 2500);
    return () => clearTimeout(timer);
  }, [skillBanner]);

  const accept = useCallback(next => {
    if (viewSession.current !== viewKey) return;
    const previous = latestSnapshot.current;
    const merged = mergeMatchSnapshot(previous, next, matchId);
    if (!merged || merged === previous) return;
    latestSnapshot.current = merged;
    clockOffset.current = Date.now() - Date.parse(merged.serverNow);
    setSnapshot(merged);
  }, [matchId, viewKey]);

  const refresh = useCallback(options => viewSession.current === viewKey ? syncRef.current?.refresh(options) ?? Promise.resolve() : Promise.resolve(), [viewKey]);
  useEffect(() => {
    if (publicReplayPath) return;
    const sync = createMatchRefresh(async signal => {
      if (!latestSnapshot.current) {
        const stage = await api(token, `/matches/${matchId}/selection`, { signal });
        if (signal.aborted || viewSession.current !== viewKey) return;
        selectionStatus.current = stage.status;
        setSelection(stage);
        if (stage.status !== 'active' && stage.status !== 'completed') return;
      }
      return api(token, `/matches/${matchId}/state`, { signal });
    }, () => latestSnapshot.current, accept, error => { if (viewSession.current === viewKey) errorHandler.current(error); });
    syncRef.current = sync;
    setSnapshot(latestSnapshot.current); setSelection(null);
    return () => { sync.dispose(); if (syncRef.current === sync) syncRef.current = null; };
  }, [token, matchId, viewKey, accept, publicReplayPath]);

  useEffect(() => {
    if (publicReplayPath) return;
    let stopped = false, timer, failures = 0, terminalReads = 0, retryAfter = 0;
    async function poll() {
      try {
        await refresh(); failures = 0; retryAfter = 0;
        const state = latestSnapshot.current;
        if (state && state.status !== 'active') {
          if (state.settledAt || ++terminalReads >= 5) return;
        } else if (selectionStatus.current === 'cancelled') return;
      } catch (error) {
        if (stopped) return;
        failures++; retryAfter = error.retryAfterMs || 0; onError(error);
      }
      if (!stopped) timer = setTimeout(poll, syncDelay(socketReady.current, failures, retryAfter));
    }
    poll();
    return () => { stopped = true; clearTimeout(timer); };
  }, [refresh, publicReplayPath]);

  useEffect(() => {
    if (snapshot?.status !== 'active') { setSocketStatus('chờ bắt đầu trận'); return; }
    let stopped = false, socket, retry, subscriptionTimer, failures = 0;
    async function connect() {
      try {
        const issued = await api(token, '/ws-ticket', { method: 'POST' });
        if (stopped) return;
        socket = new WebSocket(`${location.protocol === 'https:' ? 'wss' : 'ws'}://${location.host}/ws/v1?ticket=${encodeURIComponent(issued.ticket)}`);
        subscriptionTimer = setTimeout(() => socket.close(), 10000);
        socket.onopen = () => {
          if (stopped) return;
          setSocketStatus('đang đồng bộ');
          socket.send(JSON.stringify({ type: 'match.subscribe', requestId: crypto.randomUUID(), payload: { matchId } }));
        };
        socket.onmessage = event => {
          if (stopped) return;
          let message;
          try { message = JSON.parse(event.data); } catch { socket.close(); return; }
          if (!message || typeof message !== 'object') { socket.close(); return; }
          const messageMatch = message.payload?.matchId || message.payload?.snapshot?.matchId;
          if (messageMatch && messageMatch !== matchId) return;
          if (message.type === 'match.state' && message.payload?.matchId === matchId) {
            clearTimeout(subscriptionTimer);
            accept(message.payload); socketReady.current = true; failures = 0; setSocketStatus('trực tuyến');
          }
          if (message.type === 'match.changed') {
            if (message.payload?.matchId === matchId) showSkill(message.payload.version, message.payload.skillUsed);
            refresh({ version: message.payload?.version }).catch(onError);
          }
          if (message.payload?.snapshot) accept(message.payload.snapshot);
          if (message.type === 'match.command_accepted' || message.type === 'match.command_rejected')
            setPending(previous => pendingAfterResult(previous, message.payload?.commandId));
          if (message.type === 'match.command_rejected') {
            setActionError(message.payload?.code === 'CELL_OCCUPIED' ? 'Ô này đang có quân hoặc vật cản. Hãy chọn ô trống.' : message.payload?.message || 'Lệnh không hợp lệ.');
          }
          if (message.payload?.resolvedEvents) setEvents(previous => [...message.payload.resolvedEvents, ...previous].slice(0, 12));
          if (message.type === 'match.ended' || message.type === 'match.settled') refresh().catch(onError);
        };
        socket.onclose = () => { clearTimeout(subscriptionTimer); if (!stopped) { socketReady.current = false; setSocketStatus('mất kết nối · đang thử lại');
          refresh().catch(onError); retry = setTimeout(connect, syncDelay(false, ++failures)); } };
        socket.onerror = () => { socketReady.current = false; if (!stopped) setSocketStatus('mất kết nối'); };
      } catch (error) {
        if (!stopped) { socketReady.current = false; setSocketStatus('REST polling'); retry = setTimeout(connect, syncDelay(false, ++failures, error.retryAfterMs)); }
      }
    }
    connect();
    return () => { stopped = true; socketReady.current = false; clearTimeout(retry); clearTimeout(subscriptionTimer); socket?.close(); };
  }, [token, matchId, accept, refresh, snapshot?.status, showSkill]);

  useEffect(() => {
    setSelectedPiece(null); setSkillSlot(null); setTargetPoint(null); setTrapTargets([]); setHeroTargetMode(null); setTargetPieceId(null);
    if (!snapshot || snapshot.status !== 'active' || replay) { setLegal([]); return; }
    return watchLegalActions(api(token, `/matches/${matchId}/legal-actions`), setLegal, onError);
  }, [token, matchId, snapshot?.version, snapshot?.status, replay]);

  useEffect(() => {
    function syncClock() {
      if (!snapshot?.deadlineAt || snapshot.status !== 'active') { setTimeLeft(null); return; }
      setTimeLeft(Math.max(0, Math.ceil((Date.parse(snapshot.deadlineAt) - (Date.now() - clockOffset.current)) / 1000)));
    }
    syncClock();
    const timer = setInterval(syncClock, 250);
    return () => clearInterval(timer);
  }, [snapshot?.deadlineAt, snapshot?.status]);

  async function selectLineup() {
    const lineup = lineups.find(item => item.id === selectedLineupId);
    if (!lineup) return onError(new Error('Chưa chọn đội hình.'));
    setBusy(true);
    try {
      setSelection(await api(token, `/matches/${matchId}/selection`, { method: 'PUT', body: { lineupId: lineup.id, expectedRevision: lineup.revision } }));
    } catch (error) { onError(error); } finally { setBusy(false); }
  }
  async function confirm() {
    setBusy(true);
    try { setSelection(await api(token, `/matches/${matchId}/confirm`, { method: 'POST' })); await refresh(); }
    catch (error) { onError(error); } finally { setBusy(false); }
  }
  async function cancel() {
    setBusy(true);
    try { await api(token, `/matches/${matchId}/selection`, { method: 'DELETE' }); onCancel(); }
    catch (error) { onError(error); } finally { setBusy(false); }
  }

  async function submit(payload) {
    setBusy(true);
    setActionError('');
    try {
      const result = await api(token, `/matches/${matchId}/commands`, { method: 'POST', body: payload });
      setPending(previous => pendingAfterResult(previous, payload.commandId)); accept(result.snapshot);
      if (payload.action.type === 'undo') setForecast(null);
      if (!result.duplicate) showSkill(result.sequenceNo, result.resolvedEvents?.find(event => skillNotice(event)));
      setEvents(previous => [...(result.resolvedEvents || []), ...previous].slice(0, 12));
    } catch (error) {
      if (payload.action.type === 'undo' && (error.code === 'NO_UNDO_AVAILABLE' || error.code === 'STALE_STATE')) {
        setBlockedUndoVersion(payload.expectedVersion);
        setActionError(error.code === 'NO_UNDO_AVAILABLE'
          ? 'Không còn nước để hoàn tác.'
          : 'Trạng thái trận đã thay đổi. Hãy bấm Hoàn tác lại.');
      } else {
        setActionError(error.code === 'CELL_OCCUPIED' ? 'Ô này đang có quân hoặc vật cản. Hãy chọn ô trống.' : error.message);
      }
      setPending(previous => pendingAfterResult(previous, payload.commandId, error));
      await refresh().catch(onError);
    } finally { setBusy(false); }
  }
  function command(action) {
    if (pending || busy || !snapshot || snapshot.status !== 'active') return;
    if (action.type === 'team_skill' && pointSkills.has(activeInfo?.implementationKey)) {
      const { x, y } = action.target.position;
      if (!canPlaceStructure(ownSide, x, y, pieces.find(piece => piece.position.x === x && piece.position.y === y), obstacles, snares)) {
        setTargetPoint(null);
        setActionError('Thành/Rào chỉ đặt được vào ô trống bên sông mình.');
        return;
      }
    }
    setActionError('');
    const payload = { commandId: crypto.randomUUID(), expectedVersion: snapshot.version, action };
    setPending(payload); submit(payload);
  }

  useEffect(() => {
    if (!publicReplayPath && snapshot?.status !== 'active' && snapshot?.status !== 'completed') return;
    let current = true;
    setHistoryError(false);
    async function loadHistory() {
      const cached = historyCache.current?.matchId === matchId ? historyCache.current.entries : [];
      const all = [...cached]; let after = cached.at(-1)?.sequenceNo ?? -1;
      do {
        const page = await api(token, `${publicReplayPath || `/matches/${matchId}/replay`}?afterSequence=${after}&limit=100`);
        all.push(...page.entries); after = page.nextAfterSequence ?? -1;
      } while (after >= 0);
      if ((publicReplayPath || snapshot?.status === 'completed') && !all.length) throw new Error('Replay không có bàn cờ ban đầu.');
      if (current) {
        historyCache.current = { matchId, entries: all };
        setHistory(all);
        if ((publicReplayPath || snapshot?.status === 'completed') && all.length) { setReplay(all); setReplayIndex(0); }
      }
    }
    loadHistory().catch(error => { if (current) { setHistoryError(true); onError(error); } });
    return () => { current = false; };
  }, [token, matchId, publicReplayPath, snapshot?.version, snapshot?.status, historyRetry]);

  const replayStep = replay?.[replayIndex];
  const analysesBySequence = !publicReplayPath && replayAnalyses?.matchId === matchId ? replayAnalyses.bySequence : null;
  const analysisEntry = analysesBySequence?.[replayStep?.sequenceNo];
  const [showLessons, setShowLessons] = useState(true);
  const [mine, setMine] = useState(false);
  const [preview, setPreview] = useState(null);
  useEffect(() => setPreview(null), [replayIndex, matchId, showLessons, mine]);
  const report = analysisEntry?.analysis;
  const before = replay?.[replayIndex - 1]?.stateAfter;
  const lesson = showLessons && replayLesson(report, before);
  const analysis = lesson?.title ? report : null;
  const annotation = analysis?.annotation ?? ratingSymbols[analysis?.rating - 1];
  const destination = !preview && annotation && replayDestination(replayStep, analysis);
  const batchProgress = analysisProgress?.matchId === matchId ? analysisProgress : null;
  const analyseMatch = !publicReplayPath && !!replay;

  useEffect(() => {
    if (!analyseMatch) return;
    const controller = new AbortController();
    let timer;
    let after = 0, processed = 0, failures = 0;
    const progress = (message = '', done = false) => setAnalysisProgress({ matchId, processed, message, done });

    async function loadPage() {
      progress();
      try {
        const page = await api(token, `/matches/${matchId}/replay/analysis?afterSequence=${after}`, { signal: controller.signal });
        if (controller.signal.aborted) return;
        if (page.nextAfterSequence != null && page.nextAfterSequence <= after) throw new Error('Replay trả về sai thứ tự nước đi.');
        const entries = Object.fromEntries(page.entries.map(entry => [entry.sequenceNo, entry]));
        setReplayAnalyses(previous => ({
          matchId,
          bySequence: { ...(previous?.matchId === matchId ? previous.bySequence : {}), ...entries }
        }));
        processed += page.entries.length;
        failures = 0;
        if (page.nextAfterSequence == null) { progress('', true); return; }
        after = page.nextAfterSequence;
        timer = setTimeout(loadPage, 0);
      } catch (error) {
        if (controller.signal.aborted) return;
        if (error.status === 429 || ((!error.status || error.status >= 500) && failures++ < 3)) {
          progress('Máy chủ đang bận. Sẽ tự thử lại.');
          timer = setTimeout(loadPage, Math.max(1000, error.retryAfterMs ?? 1000));
        } else {
          progress(error.message, true);
        }
      }
    }

    loadPage();
    return () => { clearTimeout(timer); controller.abort(); };
  }, [token, matchId, analyseMatch]);

  // Replay autoplay: Bước tiếp theo mỗi 900ms; dừng ở bước cuối.
  useEffect(() => {
    if (!replayPlaying || !replay) return;
    if (replayIndex >= replay.length - 1) { setReplayPlaying(false); return; }
    const timer = setTimeout(() => setReplayIndex(index => index + 1), 900);
    return () => clearTimeout(timer);
  }, [replayPlaying, replay, replayIndex]);

  // ownSide: Phe của người đang chơi; /matches trả sẵn nên dùng khi chưa chọn đội hình.
  const ownSide = matchInfo?.side || snapshot?.sides?.find(side=>side.isSelf)?.side || selection?.sides?.find(side => side.isSelf || side.player?.playerId===playerId || side.ownLineupId)?.side;
  const reviewingForecast = snapshot?.status === 'active' && ownSide && snapshot?.state?.forecastReview?.owner === ownSide;
  const lamSon = snapshot?.state?.skillStates?.[ownSide]?.find(s => s.implementationKey === forecastSkill && s.parameters?.supportTurns);
  const elapsed = lamSon?.cooldownStartedAtTurn == null ? Infinity : snapshot.turnIndex - lamSon.cooldownStartedAtTurn;
  const moveOnly = elapsed === 0;
  const assisted = !replay && snapshot?.status === 'active' && ownSide && snapshot.sideToMove === ownSide &&
    elapsed >= 0 && elapsed < lamSon?.parameters.supportTurns;
  const forecastActivation = assisted ? snapshot.version : reviewingForecast ? snapshot.state.forecastReview.activationSequence : null;
  const advice = assisted && forecast?.matchId === matchId && forecast.version === snapshot.version ? forecast.prediction : null;
  const [retryAdvice, setRetryAdvice] = useState(0);
  const [adviceError, setAdviceError] = useState('');
  const ourTurn = ownSide && snapshot?.sideToMove === ownSide && !snapshot?.state?.forecastReview;
  useEffect(() => {
    setAdviceError('');
    if (!forecastActivation) return;
    let live = true;
    api(token, `/matches/${matchId}/forecast?version=${forecastActivation}`)
      .then(data => { if (live) setForecast({ matchId, ...data }); })
      .catch(error => { if (live) (assisted ? setAdviceError : setActionError)(error.message); });
    return () => { live = false; };
  }, [token, matchId, forecastActivation, assisted, retryAdvice]);
  useEffect(() => {
    if (heroTargetMode !== 'quangtrung' || !selectedPiece || !ourTurn) { setHeroMoves([]); return; }
    let live = true;
    api(token, `/matches/${matchId}/hero-actions?pieceId=${selectedPiece}`).then(value => { if (live) setHeroMoves(value); }).catch(onError);
    return () => { live = false; };
  }, [token, matchId, selectedPiece, heroTargetMode, snapshot?.version, ourTurn]);
  const visible = entry => !mine || !ownSide || entry.actorSide === ownSide;
  const mistakes = (replay || []).flatMap((entry,i) =>
    visible(entry) && replayLesson(analysesBySequence?.[entry.sequenceNo]?.analysis, replay[i-1]?.stateAfter)?.mistake ? [i] : []);
  const previousMistake = mistakes.filter(i => i < replayIndex).at(-1);
  const nextMistake = mistakes.find(i => i > replayIndex);
  const jump = i => {setReplayPlaying(false);setReplayIndex(i);};
  const demo = preview === 'reply' ? analysis?.played.variation[1] : preview === 'best' ? analysis?.recommended?.variation[0] : null;
  const view = replay ? demo ? previewMove(preview === 'reply' ? replayStep.stateAfter : before, demo)
    : preview === 'before' ? before : replayStep?.stateAfter : snapshot?.state;
  const status = replay ? 'replay' : snapshot?.status || selection?.status || 'đang tải';
  const arrows = !analysis ? [] : demo ? replayArrows(null, null, { played: { variation: [demo] } }, flipped)
    .map(a => ({ ...a, kind: preview === 'best' ? 'suggested' : 'played' }))
    : replayArrows(replayStep, replay?.[replayIndex - 1], analysis, flipped);
  const replayEnd = replay?.at(-1)?.sequenceNo ?? 0;
  const pieces = (view?.pieces || []).filter(piece => piece.status === 'alive' && piece.position);
  const obstacles = view?.obstacles || [];
  const snares = view?.riverSnares || [];
  const effects = (view?.effectInstances || []).filter(effect => effect.state !== 'ended');
  const sideSkills = ownSide ? view?.skillStates?.[ownSide] || [] : [];
  const enemySide = ownSide === 'red' ? 'black' : 'red';
  const enemySkills = view?.skillStates?.[enemySide] || [];
  function describeMove(move) {
    const piece = pieces.find(p => p.pieceId === move.pieceId);
    return forecastLabel({ side: ownSide, action: move, from: move.from, pieceName: piece?.heroName, pieceClass: piece?.class });
  }
  const inspectedPiece = pieces.find(piece => piece.pieceId === selectedPiece);
  const invalidSwap = view?.armyRulesVersion >= 2 && inspectedPiece?.traitImplementationKey === 'le_lai.swap_general' &&
    (!advisorPoint(inspectedPiece.side, inspectedPiece.position) ||
     !advisorPoint(inspectedPiece.side, pieces.find(p => p.side === inspectedPiece.side && p.class === 'general')?.position));
  const inspectedHero = catalog?.heroes?.find(hero => hero.id === inspectedPiece?.heroId);
  const heroCooldown = inspectedPiece?.traitState?.heroCooldownRemaining || 0;
  const hasPlacedStake = !!view?.thdTuongCocStakes?.[inspectedPiece?.pieceId];
  const quangTrungCooldown = inspectedPiece?.traitState?.quangTrungCooldownRemaining || 0;
  const isQuangTrung = ['quang_trung.special_move', 'general.orthogonal_range_3'].includes(inspectedPiece?.traitImplementationKey);
  const activeState = sideSkills.find(skill => skill.slotNo === skillSlot);
  const activeCatalog = catalog?.teamSkills?.find(skill => skill.id === activeState?.skillId);
  const activeInfo = activeState && { ...activeCatalog, ...activeState, name: activeState.name || activeCatalog?.name };
  const selectingTrap = activeInfo?.implementationKey === trapSkill;
  const target = selectingTrap ? (trapTargets.length === 3 ? { positions: trapTargets } : null) :
    untargetedSkills.has(activeInfo?.implementationKey) ? {} :
      activeInfo && skillTarget(activeInfo.implementationKey, targetPoint, targetPieceId);
  const ys = flipped ? Array.from({ length: 10 }, (_, y) => y) : Array.from({ length: 10 }, (_, y) => 9 - y);
  const xs = flipped ? Array.from({ length: 9 }, (_, x) => 8 - x) : Array.from({ length: 9 }, (_, x) => x);
  const moves = legal.filter(move => move.pieceId === selectedPiece);
  const displayMoves = heroTargetMode === 'quangtrung' ? heroMoves : moves;

  function clickCell(x, y, piece) {
    if (replay || snapshot?.status !== 'active') return;
    if (selectingTrap) {
      if ((y === 4 || y === 5) && !piece && !obstacles.some(item => item.position?.x === x && item.position?.y === y) &&
          !snares.some(item => item.position?.x === x && item.position?.y === y))
        setTrapTargets(previous => previous.some(p => p.x === x && p.y === y)
          ? previous.filter(p => p.x !== x || p.y !== y)
          : previous.length < 3 ? [...previous, { x, y }] : previous);
      return;
    }
    if (heroTargetMode === 'stake') { if ((y === 4 || y === 5) && !piece && !obstacles.some(item => item.position?.x === x && item.position?.y === y) && !snares.some(item => item.position?.x === x && item.position?.y === y)) setTargetPoint({ x, y }); return; }
    if (heroTargetMode === 'quangtrung') { if (heroMoves.some(move => move.toX === x && move.toY === y)) setTargetPoint({ x, y }); return; }
    if (activeInfo?.implementationKey === 'khien') { setTargetPieceId(piece?.side === ownSide ? piece.pieceId : null); return; }
    if (activeInfo && pointSkills.has(activeInfo.implementationKey)) {
      if (!canPlaceStructure(ownSide, x, y, piece, obstacles, snares)) {
        setTargetPoint(null);
        setActionError('Thành/Rào chỉ đặt được vào ô trống bên sông mình.');
        return;
      }
      setActionError('');
      setTargetPoint({ x, y });
      return;
    }
    const move = moves.find(item => item.toX === x && item.toY === y);
    if (move && ourTurn) { command({ type: 'move', pieceId: selectedPiece, to: { x, y } }); return; }
    setSelectedPiece(piece?.pieceId || null);
  }

  const botDifficulty = snapshot?.bot?.difficulty ?? selection?.sides?.find(side => side.isBot)?.bot?.difficulty;
  const botLabel = botDifficultyLabels[botDifficulty];
  const mode = snapshot?.mode ?? selection?.mode ?? matchInfo?.mode;
  const heading = mode === 'custom' ? modeLabel(mode).toLocaleUpperCase('vi') : 'TRẬN ĐẤU';
  return <div className="match-page">{actionError && <div className="error match-error-toast" role="alert">{actionError}<button type="button" className="close" aria-label="Đóng thông báo" onClick={() => setActionError('')}>×</button></div>}<div className="section-head"><div><span className="eyebrow">{mode === 'bot' ? `CHƠI VỚI BOT${botLabel ? ` · ${botLabel}` : ''}` : heading}</span><h1>{replay || snapshot?.status === 'completed' ? 'Xem lại trận' : 'Bàn cờ'}</h1><p className="match-id">{matchId}</p></div>
    <div className="match-controls"><button className="secondary" onClick={() => onBack(snapshot?.status === 'completed' || selection?.status === 'cancelled')}>← {backLabel}</button><button className="secondary" onClick={() => refresh().catch(onError)}>Đồng bộ</button><button className="secondary" onClick={() => setFlipped(!flipped)}>Xoay bàn</button></div></div>
    <div className="match-meta"><span className="pill">{replay ? 'replay' : status}</span>{replay ? <><span>Bước {replayStep?.sequenceNo ?? 0}/{replayEnd}</span><span>{actionLabel(replayStep, replay[replayIndex - 1], catalog)}</span></> : <><span>{snapshot?.status === 'active' && snapshot.countedActions === 0 ? 'Đi trước' : 'Lượt'}: <strong>{snapshot?.sideToMove || '—'}</strong>{ownSide ? ` · bạn: ${ownSide}` : ''}</span><span>#{snapshot?.countedActions ?? 0}/{catalog?.ruleset?.actionLimit ?? '—'}</span><span className="timer">{timeLeft == null ? '—' : `${timeLeft}s`}</span><span>Socket: {socketStatus}</span></>}</div>
    <div className="match-skill-notice" role="status">{!replay && skillBanner?.matchId === matchId ? skillBanner.label : ''}</div>
    {status === 'selecting' && <MatchSelection selection={selection} catalog={catalog} lineups={lineups} ownSide={matchInfo?.side} playerId={playerId}
      matchCreatedAt={matchInfo?.createdAt} selectedLineupId={selectedLineupId}
      onPickLineup={setSelectedLineupId} onSelect={selectLineup} onConfirm={confirm} onCancel={cancel} busy={busy||!context} />}
    {(publicReplayPath || snapshot?.status === 'completed') && !replay ? <div className="card"><p className="hint">{historyError ? 'Không tải được replay.' : 'Đang tải replay từ bước 0…'}</p>{historyError && <button onClick={() => setHistoryRetry(value => value + 1)}>Thử lại</button>}</div> : <div className="battle-layout"><section className="board-wrap"><div className="board" role="grid" aria-label="Bàn cờ Hero Chess">{ys.flatMap(y => xs.map(x => {
      const piece = pieces.find(item => item.position.x === x && item.position.y === y);
      const obstacle = obstacles.find(item => item.position?.x === x && item.position?.y === y);
      const stake = obstacles.find(item => item.kind === 'thd_tuong_coc' && item.position?.x === x && item.position?.y === y);
      const stakeOwner = stake && view?.obstacleMetadata?.[stake.obstacleId]?.placer;
      const legalMove = displayMoves.some(move => move.toX === x && move.toY === y);
      const inEffect = effects.some(effect => effect.targetPositions?.some(position => position.x === x && position.y === y));
      const ownTrap = snares.some(trap => trap.position?.x === x && trap.position?.y === y);
      const picked = (targetPoint?.x === x && targetPoint?.y === y) || trapTargets.some(p => p.x === x && p.y === y);
      const at = m => m.pieceId === selectedPiece && m.to.x === x && m.to.y === y;
      const mark = !advice ? '' : legalMove && advice.checkRisks.some(at) ? 'check' :
        legalMove && advice.risks.some(at) ? 'risk' :
        legalMove && advice.captures.some(at) ? 'gain' : legalMove && advice.suggestions.some(at) ? 'suggest' :
        piece && advice.threats.some(t => t.pieceId === piece.pieceId) ? 'threat' : '';
      const rated = destination?.x === x && destination?.y === y;
      return <button data-advice={mark} data-annotation={rated ? annotation : undefined} type="button" role="gridcell" key={`${x}-${y}`} className={`cell ${legalMove ? 'legal' : ''} ${inEffect || ownTrap ? 'effect-cell' : ''} ${(selectingTrap || heroTargetMode === 'stake') && (y === 4 || y === 5) && !piece && !obstacle && !ownTrap ? 'hero-target' : ''} ${picked ? 'target-cell' : ''}`} title={`(${x},${y})${piece ? ` · ${piece.side} ${piece.class}` : ''}${obstacle ? ` · ${obstacle.kind}` : ''}${ownTrap ? ' · Bẫy Bạch Đằng' : ''}${rated ? ' · ' + replayRatingLabel(analysis) : ''}`} onClick={() => clickCell(x, y, piece)}>
        {rated && <span className="replay-board-annotation" aria-label={replayRatingLabel(analysis)}>{annotation}</span>}
        <span className="coord">{x},{y}</span>{obstacle && obstacle !== stake && <span className="obstacle" title={obstacle.kind}>▣</span>}{stake && <span className={`river-stake ${stakeOwner || ''}`} title={`Bạch Đằng Giang · ${sideLabel(stakeOwner)}`}>Cọc</span>}{piece && <span className={`piece ${piece.side} ${selectedPiece === piece.pieceId ? 'selected' : ''}`}><span>{classes[piece.class] || piece.class}{piece.effects?.some(effect => effect.code === 'shield') ? ' 🛡' : ''}</span><small>{piece.heroName || catalog?.heroes?.find(hero => hero.id === piece.heroId)?.name || ''}</small></span>}
        {legalMove && <span className="move-dot" />}</button>;
    }))}<ReplayArrows arrows={arrows} analysis={analysis} />
      {!preview && annotation && !destination && <div className="replay-board-summary"><ReplayRating analysis={analysis} /></div>}
    </div>
      {replay ? arrows.length > 0 && <p className="board-note replay-arrow-legend">
        {arrows.some(arrow => arrow.kind === 'played') && <span className="replay-arrow-played">→ {preview === 'reply' ? 'Phản công giả định' : 'Nước đã đi'}</span>}
        {arrows.some(arrow => arrow.kind === 'suggested') && <span className="replay-arrow-suggested">⇢ Nước bot đề xuất</span>}
      </p> : <p className="board-note">Chọn quân của bạn rồi chọn ô sáng. Viền vàng: ô có hiệu ứng; ▣: vật cản. Nước hợp lệ do API tính.</p>}
      {inspectedPiece && <div className="card hero-card"><h2>{inspectedPiece.heroName || inspectedHero?.name || classes[inspectedPiece.class]}</h2><p>{inspectedPiece.side} · {classes[inspectedPiece.class]} · {inspectedPiece.traitDescription || 'Nước đi cơ bản'}</p>
        {inspectedPiece.effects?.filter(effect => ['bach_dang_rooted', 'hich_xuat_quan'].includes(effect.code)).map(effect => <p key={effect.code}>{effect.code === 'bach_dang_rooted' ? 'Khóa chân' : 'Hịch Xuất Quân'} · còn {effect.remainingTurns} lượt</p>)}
        {inspectedPiece.effects?.some(effect => effect.code === 'shield') && <p>🛡 Khiên: còn {inspectedPiece.effects.find(effect => effect.code === 'shield')?.remainingTurns} lượt</p>}
        {inspectedPiece.traitImplementationKey === 'tran_hung_dao_tuong.coc' && <><p>{inspectedPiece.traitName || inspectedHero?.trait?.name} · CD {heroCooldown}{hasPlacedStake ? ' · Cọc còn trên bàn' : ''}</p><button disabled={moveOnly || !ourTurn || inspectedPiece.side !== ownSide || heroCooldown > 0 || hasPlacedStake || !!pending || busy} onClick={() => { setHeroTargetMode('stake'); setSkillSlot(null); setTargetPoint(null); }}>Dùng {inspectedPiece.traitName || inspectedHero?.trait?.name}</button></>}
        {isQuangTrung && <><p>Di chuyển đặc biệt 1–3 ô · CD {quangTrungCooldown}</p><button disabled={moveOnly || !ourTurn || inspectedPiece.side !== ownSide || quangTrungCooldown > 0 || inspectedPiece.traitState?.cooldownReady !== 1 || !!pending || busy} onClick={() => { setHeroTargetMode('quangtrung'); setSkillSlot(null); setTargetPoint(null); }}>Dùng di chuyển đặc biệt</button></>}
        {['le_lai.swap_general','tran_thu_do.general_shield'].includes(inspectedPiece.traitImplementationKey)&&<><p>{inspectedPiece.traitName} · hồi chiêu {heroCooldown}</p>{invalidSwap && <p>Lê Lai và Tướng phải đứng ở góc hoặc tâm cung nhà.</p>}<button disabled={invalidSwap||moveOnly||!ourTurn||inspectedPiece.side!==ownSide||heroCooldown>0||!!pending||busy} onClick={()=>{const general=pieces.find(p=>p.side===ownSide&&p.class==='general');if(general)command({type:'hero_active',pieceId:inspectedPiece.pieceId,skillCode:inspectedPiece.traitImplementationKey,target:{pieceId:general.pieceId}});}}>Dùng {inspectedPiece.traitName||'kỹ năng lên Tướng'}</button></>}
        {inspectedPiece.traitImplementationKey === 'rook.hoanh_soc' && <p>Hoành Sóc Giang Sơn: {inspectedPiece.traitState?.hoanhSocCharged === 1 ? 'sẵn sàng xuyên 1 quân đồng minh ở nước đi kế tiếp' : 'chưa tích điện'}</p>}
        {heroTargetMode && <div className="target-panel"><p>{heroTargetMode === 'stake' ? 'Chọn ô trống ở hàng sông y=4 hoặc y=5.' : 'Chọn ô sáng cho nước đi kỹ năng.'}</p><button disabled={!targetPoint || !!pending || busy} onClick={() => command({ type: 'hero_active', pieceId: inspectedPiece.pieceId, skillCode: heroTargetMode === 'stake' ? inspectedPiece.traitImplementationKey : 'quang_trung.special_move', target: heroTargetMode === 'stake' ? { position: targetPoint } : { to: targetPoint } })}>Xác nhận {targetPoint && `(${targetPoint.x},${targetPoint.y})`}</button><button className="secondary" onClick={() => { setHeroTargetMode(null); setTargetPoint(null); }}>Hủy</button></div>}
      </div>}</section>
    <aside className="battle-side"><section className="card"><h2>Người chơi</h2>
      {(snapshot?.sides || selection?.sides || []).map(side => {
        const profile = side.player;
        const avatar = playerAvatar(profile);
        return <div key={side.side} className="side-card">
          <div className="side-card-head">
            {avatar ? <img className="avatar" src={avatar} alt="" /> : <span className="avatar placeholder">{sideLabel(side.side).slice(0, 1)}</span>}
            <div><strong>{side.isBot ? 'Bot' : playerName(profile)}</strong>
              <small>{sideLabel(side.side)}{profile ? ` · Elo ${profile.elo}` : ''}{profile?.avatarName ? ` · ${profile.avatarName}` : ''}{profile?.frameName ? ` · ${profile.frameName}` : ''}</small></div>
          </div>
        </div>;
      })}
      {!snapshot?.sides?.length && !selection?.sides?.length && <p className="muted">Chưa có dữ liệu người chơi.</p>}
    </section><section className="card"><h2>Command skill</h2>{!ownSide && <p className="muted">Chọn đội hình để hiện skill của bạn.</p>}
      {assisted && <section className="target-panel" aria-live="polite">
        <strong>Lam Sơn · còn {lamSon.parameters.supportTurns - elapsed} lượt chung</strong>
        {moveOnly && <p>Đi một nước thường hoặc ăn quân. Đồng hồ vẫn chạy.</p>}
        {adviceError ? <p>{adviceError} <button onClick={() => setRetryAdvice(n => n + 1)}>Thử lại</button></p> :
          !advice ? <p>Đang phân tích… Bạn vẫn có thể đi quân.</p> : <>
          {advice.inCheck && <strong>Tướng đang bị chiếu</strong>}
          <p>Đỏ · quân bị đe dọa ({new Set(advice.threats.map(t => t.pieceId)).size}). Chọn quân để xem ô vàng có nguy cơ bị chiếu, ô cam có thể bị ăn, ô xanh lá có cơ hội ăn quân và ô xanh dương được gợi ý.</p>
          {advice.suggestions.length > 0 && <><strong>Gợi ý</strong><ol>{advice.suggestions.map(m => <li key={describeMove(m)}>{describeMove(m)}</li>)}</ol></>}
          {advice.captures.length > 0 && <><strong>Cơ hội ăn quân</strong><ul>{advice.captures.map(m => <li key={describeMove(m)}>{describeMove(m)}</li>)}</ul></>}
          <small>{advice.partial && 'Chỉ phân tích một phần. '}Chỉ xét nước thường và thông tin công khai. Ô không đánh dấu vẫn có thể gặp nguy hiểm.</small>
        </>}
      </section>}
      {sideSkills.map(skill => {
        const info = catalog?.teamSkills?.find(item => item.id === skill.skillId);
        const turnAlreadyProcessed = view?.processedTurns?.[ownSide]?.includes(snapshot?.turnIndex);
        const shownCooldown = (snapshot?.state?.skillTimingVersion ?? 1) < 2 && ourTurn && !turnAlreadyProcessed ? Math.max(0, skill.cooldownRemaining - 1) : skill.cooldownRemaining;
        const allowed = !moveOnly && ourTurn && status === 'active' && !pending && shownCooldown === 0 && skill.usesRemaining !== 0 && knownSkills.has(skill.implementationKey);
        return <button key={skill.slotNo} className={`skill-button ${skillSlot === skill.slotNo ? 'active' : ''}`} disabled={!allowed} onClick={() => { setSkillSlot(skill.slotNo); setTargetPoint(null); setTargetPieceId(null); setHeroTargetMode(null); setSelectedPiece(null); setActionError(''); }}><strong>#{skill.slotNo} · {skill.name || info?.name || skill.implementationKey}</strong><small>{shownCooldown ? `Hồi chiêu: ${shownCooldown}` : `Lượt dùng: ${skill.usesRemaining ?? '∞'}`} · {skill.implementationKey}</small>{skill.cooldownTurns != null && <small>CD cấu hình: {skill.cooldownTurns} lượt chung tiếp theo</small>}{skill.parameters?.durationTurns != null && <small>Hiệu lực: {skill.parameters.durationTurns} lượt chung tiếp theo{skill.parameters.rootDurationTurns != null ? ` · Khóa chân: ${skill.parameters.rootDurationTurns}` : ''}</small>}</button>;
      })}
      {activeInfo && !moveOnly && <div className="target-panel"><strong>{activeInfo.name}</strong><p>{selectingTrap ? `Chọn 3 ô trống trên sông (${trapTargets.length}/3).` : activeInfo.parameters?.supportTurns ? `Hỗ trợ ${activeInfo.parameters.supportTurns} lượt chung, tính từ bây giờ. Sau khi kích hoạt, đi một nước thường trước khi hết giờ.` : untargetedSkills.has(activeInfo.implementationKey) ? 'Dùng kỹ năng sẽ kết thúc lượt.' : pointSkills.has(activeInfo.implementationKey) ? 'Chọn ô trống bên sông mình trên bàn cờ.' : activeInfo.implementationKey === 'khien' ? 'Chọn một quân đồng minh trên bàn cờ.' : 'Kỹ năng không được hỗ trợ.'}</p>
        {targetPoint && <small>Ô: ({targetPoint.x}, {targetPoint.y})</small>}
        <button disabled={!target || pending || busy} onClick={() => command({ type: 'team_skill', slot: skillSlot, target })}>Dùng skill</button></div>}
      {reviewingForecast && !replay && <div className="target-panel"><strong>Đang xem Lam Sơn · còn {timeLeft ?? '—'} giây</strong>
        <p>Skill đã dùng. Bấm Đi để chốt lượt; hết giờ máy chủ tự chuyển lượt.</p>
        <button disabled={!!pending || busy} onClick={() => command({ type: 'end_turn' })}>Đi · kết thúc lượt</button></div>}
      {forecast?.matchId === matchId && forecast.prediction?.variation && !replay && <div className="target-panel">
        <strong>Lam Sơn Quân Lược · Dự đoán riêng</strong>
        {forecast.version !== snapshot?.version && <p>Dự báo tại bước {forecast.version}; bàn thật đã thay đổi.</p>}
        <p>Chuỗi giả định luân phiên hai bên, tối đa 5 hành động. Đối thủ có thể chọn phương án khác.</p>
        <ol>{forecast.prediction.variation.map((action, index) => <li key={index}>{forecastLabel(action)}</li>)}</ol>
        <p>Phương án nguy hiểm của địch</p>
        <ol>{forecast.prediction.threats.map((action, index) => <li key={index}>{forecastLabel(action)}</li>)}</ol>
      </div>}
      <h3>Skill đối thủ</h3>{enemySkills.map(skill => { const info = catalog?.teamSkills?.find(item => item.id === skill.skillId); return <div className="skill-button" key={skill.slotNo}><strong>#{skill.slotNo} · {skill.name || info?.name || skill.implementationKey}</strong><small>CD {skill.cooldownRemaining} · lượt dùng {skill.usesRemaining ?? '∞'}</small></div>; })}
      <h3>Hero skill hai bên</h3><div className="hero-skill-list">{pieces.filter(piece => piece.traitKind === 'active' || piece.traitKind === 'special_move').map(piece => { const hero = catalog?.heroes?.find(item => item.id === piece.heroId); const cd = piece.traitState?.heroCooldownRemaining ?? piece.traitState?.quangTrungCooldownRemaining ?? 0; return <button className="skill-button" key={piece.pieceId} onClick={() => setSelectedPiece(piece.pieceId)}><strong>{piece.side}: {piece.heroName || hero?.name} · {piece.traitName || hero?.trait?.name}</strong><small>{piece.traitImplementationKey === 'rook.hoanh_soc' ? (piece.traitState?.hoanhSocCharged === 1 ? 'Hoành Sóc sẵn sàng' : 'Hoành Sóc chưa tích điện') : piece.traitKind === 'active' || piece.traitImplementationKey === 'general.orthogonal_range_3' ? `CD ${cd}` : 'Nội tại'}</small></button>; })}</div></section>
      <section className="card"><h2>Điều khiển trận</h2><div className="actions"><button className="danger" disabled={status !== 'active' || !!pending || busy} onClick={() => window.confirm('Đầu hàng trận này?') && command({ type: 'resign' })}>Đầu hàng</button>
        {snapshot?.mode === 'bot' && status === 'active' && <button className="secondary" disabled={!!snapshot.state?.forecastReview || !snapshot.version || snapshot.version === blockedUndoVersion || !!pending || busy} onClick={() => command({ type: 'undo' })}>Hoàn tác</button>}</div>
        {pending && <div className="pending"><small>Lệnh #{pending.commandId} chưa xác nhận.</small><button disabled={busy} onClick={() => submit(pending)}>Thử lại cùng mã lệnh</button></div>}
        {snapshot?.state?.result && <p>Kết quả: <strong>{snapshot.state.result}</strong> · {endReasonLabel(snapshot.state.endReason)}</p>}
        {replay && <div className="replay-controls"><button className="secondary" disabled={replayIndex === 0} onClick={() => { setReplayPlaying(false); setReplayIndex(replayIndex - 1); }}>←</button>
          <button className="secondary" onClick={() => { if (replayIndex >= replay.length - 1) setReplayIndex(0); setReplayPlaying(!replayPlaying); }} aria-label={replayPlaying ? 'Tạm dừng' : 'Phát'}>
            {replayPlaying ? '⏸' : '▶'}</button>
          <span>Bước {replayStep?.sequenceNo ?? 0}/{replayEnd}</span>
          <button className="secondary" disabled={replayIndex === replay.length - 1} onClick={() => { setReplayPlaying(false); setReplayIndex(replayIndex + 1); }}>→</button>
          <button className="secondary" onClick={() => { setReplayPlaying(false); setReplayIndex(0); }}>⏮</button></div>}</section>
      {replay && !publicReplayPath && <section className="card">
        <h2>Phân tích nước đi</h2>
        <p className="replay-analysis-progress">
          {batchProgress?.message || (batchProgress?.done
            ? `Đã xử lý ${batchProgress.processed} nước trong trận.`
            : `Đang phân tích cả trận · ${batchProgress?.processed ?? 0} nước đã xử lý`)}
        </p>
        <label><input type="checkbox" checked={showLessons} onChange={e=>setShowLessons(e.target.checked)} /> Hiện phân tích</label>
        {ownSide && <label><input type="checkbox" checked={mine} onChange={e=>setMine(e.target.checked)} /> Chỉ lọc lịch sử và lỗi của tôi</label>}
        {showLessons && <>
          <div className="replay-controls">
            <button disabled={previousMistake == null} onClick={()=>jump(previousMistake)}>← Lỗi trước</button>
            <span>{mistakes.length} lỗi đã tìm thấy</span>
            <button disabled={nextMistake == null} onClick={()=>jump(nextMistake)}>Lỗi sau →</button>
          </div>
          {lesson && <div role="status" className="target-panel">
            <strong>{lesson.title}</strong><p>{lesson.note}</p>
            {lesson.counter && <p>Phản công giả định · {lesson.counter}</p>}
            {lesson.best && <p>{lesson.mistake ? 'Gợi ý' : 'Nước đã đi'} · {lesson.best}</p>}
            {lesson.mistake && <>
              <button onClick={()=>{setReplayPlaying(false);setPreview('before')}}>So sánh trên bàn trước</button>
              {analysis.recommended.variation[0].action.type === 'move' && <button onClick={()=>{setReplayPlaying(false);setPreview('best')}}>Xem nước đề xuất</button>}
              {lesson.counter && analysis.played.variation[1].action.type === 'move' && <button onClick={()=>{setReplayPlaying(false);setPreview('reply')}}>Xem phản công</button>}
              {preview && <p>{preview === 'before' ? 'Bàn trước khi đi' : 'Minh họa vị trí giả định'} <button onClick={()=>setPreview(null)}>Về diễn biến thật</button></p>}
            </>}
          </div>}
          {report && <details><summary>Chi tiết kỹ thuật</summary>
            <p>{report.completedDepth} ply · {report.comparedOptions} phương án · {report.profileVersion}</p>
            {report.rating && <p>{replayRatingLabel(report)}</p>}
            <p>Đã đi {report.played?.score ?? '—'} · Gợi ý {report.recommended?.score ?? '—'} · Chênh lệch {report.scoreLoss ?? '—'}</p>
            {report.budgetExhausted && <small>Phân tích chưa hoàn tất</small>}
          </details>}
        </>}
      </section>}
      <section className="card">
        <h2>Lịch sử nước đi</h2>
        <p className="muted">Bước 0 là bàn cờ ban đầu. Skill, hết giờ và hoàn tác cũng là một bước.</p>
        <div className="history-list">{history.length > 1 ? history.slice(1).map((entry, index) => {
          if (replay && !publicReplayPath && !visible(entry)) return null;
          const entryAnalysis = showLessons && analysesBySequence?.[entry.sequenceNo]?.analysis;
          return <button key={entry.sequenceNo} type="button"
            className={`history-row ${replayStep?.sequenceNo === entry.sequenceNo ? 'active' : ''}`}
            onClick={() => { setReplayPlaying(false); setReplayIndex(index + 1); }} disabled={!replay}>
            <strong>#{entry.sequenceNo}</strong>
            <span>{actionLabel(entry, history[index], catalog)}
              {replayLesson(entryAnalysis, history[index]?.stateAfter)?.title && <small className="replay-history-rating"><ReplayRating analysis={entryAnalysis} /></small>}
            </span>
          </button>;
        }) : <p className="muted">Chưa có nước đi.</p>}</div>
      </section>
      <section className="card"><h2>Hiệu ứng trên bàn</h2><p className="muted">{effects.length} hiệu ứng · {obstacles.length} vật cản</p>{effects.map(effect => <p key={effect.effectId}>{effect.code || effect.effectId} · còn {effect.remainingDuration} lượt</p>)}{obstacles.map(obstacle => <p key={obstacle.obstacleId || `${obstacle.position?.x}-${obstacle.position?.y}`}>{obstacle.kind} · ô {obstacle.position?.x},{obstacle.position?.y}</p>)}<details className="event-debug"><summary>Sự kiện kỹ thuật (API)</summary><p>turn.started: bắt đầu lượt; piece.moved: quân đã di chuyển. Đây là log server, không phải ký hiệu nước cờ.</p><div className="event-list">{events.map((event, index) => <div key={index}>{event.type || JSON.stringify(event)}</div>)}</div></details></section>
    </aside></div>}
  </div>;
}
