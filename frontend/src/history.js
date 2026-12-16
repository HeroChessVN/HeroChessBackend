const classes = { general: 'Tướng', advisor: 'Sĩ', elephant: 'Tượng', rook: 'Xe', cannon: 'Pháo', horse: 'Mã', soldier: 'Tốt' };
const sideName = side => side === 'red' ? 'Đỏ' : side === 'black' ? 'Đen' : 'Trận';
export const squareName = point => point ? `${String.fromCharCode(97 + point.x)}${point.y + 1}` : '?';

const replayRatingLabels = ['Sai lầm nghiêm trọng', 'Sai lầm', 'Thiếu chính xác', 'Tốt', 'Tối ưu'];

export function replayRatingLabel(analysis) {
  const rating = analysis?.rating;
  if (!Number.isInteger(rating) || rating < 1 || rating > 5) return null;
  const label = analysis.annotation === '!!' ? 'Nước xuất sắc' : analysis.annotation === '=' ? 'Bình thường'
    : analysis.annotation === '!' ? 'Nước tốt' : replayRatingLabels[rating - 1];
  return `${rating}/5 · ${label}${analysis.budgetExhausted ? ' · Điểm tạm' : ''}`;
}

// Chỉ mô tả những gì có trong biến phân tích. Không suy diễn ý định của người chơi.
export function replayLesson(analysis, before) {
  const reason = analysis?.feedback;
  if (reason === 'hidden_trap') return { note: 'Bẫy ẩn đã làm thay đổi nước đi. Bước này được miễn đánh giá.' };
  if (reason === 'support') return { note: 'Lam Sơn giữ lượt. Xem nhận xét ở nước đi tiếp theo.' };
  if (!reason || analysis.budgetExhausted || analysis.comparedOptions < 2 || analysis.completedDepth < 2) return null;
  const [played, reply] = analysis.played.variation;
  const best = analysis.recommended?.variation?.[0];
  if (!best || !played) return null;
  const name = id => {
    const p = before?.pieces?.find(x => x.pieceId === id);
    return p?.heroName || classes[p?.class] || 'quân';
  };
  const describe = step => {
    const a = step.action, target = a.target;
    const side = ['red', 'black'][step.side] ?? step.side;
    const skill = before?.skillStates?.[side]?.find(x => x.slotNo === a.slot);
    const label = a.type === 'team_skill' ? skill?.name || 'Kỹ năng ô ' + a.slot : step.heroName || name(step.pieceId);
    const to = step.to || target?.position || target?.to;
    return label + (a.type === 'hero_active' ? ' dùng kỹ năng' : '') +
      (step.from && to ? ' ' + squareName(step.from) + ' → ' : ' ') +
      (to ? squareName(to) : target?.pieceId ? 'cho ' + name(target.pieceId) : '') +
      (step.capturedPieceIds?.length ? ' ăn ' + step.capturedPieceIds.map(name).join(', ') : '');
  };
  const counter = reply && reply.side !== played.side ? describe(reply) : null;
  const reasons = {
    exposed: 'Đối phương có thể ăn quân và giành lợi thế trong chuỗi đã xét.',
    bad_trade: 'Đổi quân bất lợi. Đối phương có thể ăn lại một quân giá trị hơn quân bạn vừa lấy.',
    missed_capture: 'Có phương án ăn quân đem lại lợi thế vật chất lớn hơn trong chuỗi đã xét.',
    missed_win: 'Máy tìm thấy một nhánh dẫn tới chiến thắng.',
    allows_loss: 'Máy tìm thấy một nhánh đối phương có thể thắng.',
    standout: 'Nước này vượt trội so với những phương án máy đã xét.'
  };
  if (!reasons[reason]) return null;
  const mistake = reason !== 'standout';
  return { mistake, note: reasons[reason], counter: mistake ? counter : null, best: describe(best),
    title: mistake ? (analysis.rating === 1 ? 'Sai lầm nghiêm trọng' : analysis.rating === 2 ? 'Sai lầm' : 'Bỏ lỡ cơ hội') : 'Nước vượt trội' };
}

// Chỉ dựng lại nước thường. Các kỹ năng dùng mô tả từ engine để tránh tự suy diễn hiệu ứng.
export function previewMove(board, step) {
  if (!board || step?.action?.type !== 'move' || !step.to) return board;
  return { ...board, pieces: board.pieces.filter(p => !step.capturedPieceIds?.includes(p.pieceId))
    .map(p => p.pieceId === step.pieceId ? { ...p, position: step.to } : p),
    obstacles: board.obstacles?.filter(o => o.position.x !== step.to.x || o.position.y !== step.to.y) };
}

export function canAnalyseReplayStep(entry) {
  return entry?.sequenceNo > 0 && ['move', 'hero_active', 'team_skill'].includes(entry.kind);
}

export function replayDestination(entry, analysis) {
  const move = entry?.resolvedEvents?.find(event => event.type === 'piece.moved' || event.type === 'river_stake.hit');
  const first = analysis?.played?.variation?.[0];
  const target = first?.action?.target;
  if (target?.pieceId) return entry?.stateAfter?.pieces?.find(piece => piece.pieceId === target.pieceId)?.position;
  return move?.to ?? move?.position ?? target?.position ?? first?.to ?? target?.to ?? first?.action?.to;
}

export function replayArrows(entry, previous, analysis, flipped) {
  const move = entry?.resolvedEvents?.find(event => event.type === 'piece.moved' || event.type === 'river_stake.hit');
  const origin = move?.from ?? previous?.stateAfter?.pieces?.find(piece => piece.pieceId === move?.pieceId)?.position;
  // Use the committed movement on the board, including a move stopped by a stake.
  const played = move ? { from: origin, to: move.to ?? move.position } : analysis?.played?.variation?.[0];
  const suggested = analysis?.recommended?.variation?.[0];
  const arrows = [];
  for (const [kind, step] of [['played', played], ['suggested', suggested]]) {
    const { from, to } = step ?? {};
    if (!from || !to || (from.x === to.x && from.y === to.y)) continue;
    if (kind === 'suggested' && played?.from?.x === from.x && played?.from?.y === from.y &&
        played?.to?.x === to.x && played?.to?.y === to.y) continue;
    const center = point => ({
      x: (flipped ? 8 - point.x : point.x) + 0.5,
      y: (flipped ? point.y : 9 - point.y) + 0.5
    });
    arrows.push({ kind, from: center(from), to: center(to) });
  }
  return arrows;
}

export function skillNotice(event, fallbackSide, fallbackSkill) {
  if (event?.type === 'team_skill.activated')
    return `${sideName(event.side || fallbackSide)}: dùng ${event.skillName || fallbackSkill || event.code || 'Command skill'}`;
  if (event?.type !== 'hero_skill.activated') return null;
  const hero = event.heroName || classes[event.pieceClass] || 'Tướng';
  const unit = event.heroName && classes[event.pieceClass] ? ` (${classes[event.pieceClass]})` : '';
  return `${sideName(event.side || fallbackSide)} · ${hero}${unit} dùng ${event.skillName || fallbackSkill || event.code || 'kỹ năng'}`;
}

export function actionLabel(entry, previous, catalog) {
  if (entry.kind === 'start') return 'Bàn cờ ban đầu · chưa đi nước nào';
  const actor = sideName(entry.actorSide);
  const events = Array.isArray(entry.resolvedEvents) ? entry.resolvedEvents : [];
  const hit = events.find(event => event.type === 'river_stake.hit');
  const hitLabel = hit && `Cọc của ${sideName(hit.side)} bắt ${hit.victimName || classes[hit.victimClass] || 'quân'} ${sideName(hit.victimSide)} tại ${squareName(hit.position)}`;
  if (entry.kind === 'move') {
    if (hitLabel) return hitLabel;
    const moved = events.find(event => event.type === 'piece.moved');
    const piece = previous?.stateAfter?.pieces?.find(item => item.pieceId === moved?.pieceId);
    const hero = catalog?.heroes?.find(item => item.id === piece?.heroId);
    const name = piece?.heroName || hero?.name || classes[piece?.class] || 'Quân';
    const from = squareName(piece?.position);
    const to = squareName(moved?.to || entry.stateAfter?.pieces?.find(item => item.pieceId === moved?.pieceId)?.position);
    const victim = previous?.stateAfter?.pieces?.find(item => item.position?.x === moved?.to?.x && item.position?.y === moved?.to?.y && item.side !== piece?.side);
    const captured = victim && entry.stateAfter?.pieces?.find(item => item.pieceId === victim.pieceId)?.status !== 'alive';
    return `${actor}: ${name} ${from} → ${to}${captured ? ' · ăn quân' : ''}`;
  }
  if (entry.kind === 'team_skill') {
    const skill = events.find(event => event.type === 'team_skill.activated');
    const frozen = previous?.stateAfter?.skillStates?.[entry.actorSide]?.find(item => item.slotNo === skill?.slot);
    const name = frozen?.name || catalog?.teamSkills?.find(item => item.implementationKey === skill?.code)?.name || skill?.code || 'Command skill';
    return skillNotice(skill, entry.actorSide, name) || `${actor}: dùng ${name}`;
  }
  if (entry.kind === 'hero_active') {
    const skill = events.find(event => event.type === 'hero_skill.activated');
    if (skill?.skillName) {
      const label = skillNotice(skill, entry.actorSide);
      return hitLabel ? `${label} · ${hitLabel}` : label;
    }
    if (skill?.code === 'quang_trung.special_move') {
      const moved = events.find(event => event.type === 'piece.moved');
      const before = previous?.stateAfter?.pieces?.find(piece => piece.pieceId === moved?.pieceId);
      return `${actor}: Quang Trung dùng kỹ năng ${squareName(before?.position)} → ${squareName(moved?.to)}`;
    }
    return `${actor}: dùng Bạch Đằng Giang`;
  }
  if (entry.kind === 'timeout') return `${actor}: hết 90 giây`;
  if (entry.kind === 'end_turn') return `${actor}: kết thúc xem Lam Sơn`;
  if (entry.kind === 'resign') return `${actor}: đầu hàng`;
  if (entry.kind === 'undo') return `${actor}: hoàn tác về bước ${events.find(event => event.type === 'match.undone')?.targetSequence ?? '?'}`;
  return `${actor}: ${entry.kind}`;
}
