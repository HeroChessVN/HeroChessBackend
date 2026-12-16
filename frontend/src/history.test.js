import { test } from 'node:test';
import assert from 'node:assert/strict';
import { replayLesson, previewMove, actionLabel, canAnalyseReplayStep, replayArrows, replayDestination, replayRatingLabel, skillNotice, squareName } from './history.js';

test('board badge follows the resolved destination even without an arrow', () => {
  const target = { x: 0, y: 0 };
  const analysis = { played: { variation: [{ action: { target: { position: target } } }] } };
  assert.deepEqual(replayDestination({}, analysis), target);
  assert.deepEqual(replayDestination({ resolvedEvents: [{ type: 'river_stake.hit', position: target }] }), target);
  assert.equal(replayDestination({ kind: 'start' }), undefined);
});

test('replay only requests analysis for supported steps and rotates actual and suggested arrows with the board', () => {
  const move = { sequenceNo: 1, kind: 'move', resolvedEvents: [{ type: 'piece.moved', pieceId: 'rook', to: { x: 2, y: 4 } }] };
  const previous = { stateAfter: { pieces: [{ pieceId: 'rook', position: { x: 2, y: 1 } }] } };
  const analysis = { recommended: { variation: [{ from: { x: 2, y: 1 }, to: { x: 2, y: 5 } }] } };
  assert.ok(canAnalyseReplayStep(move));
  assert.ok(canAnalyseReplayStep({ sequenceNo: 2, kind: 'hero_active',
    resolvedEvents: [{ type: 'hero_skill.activated', code: 'quang_trung.special_move' }] }));
  assert.ok(canAnalyseReplayStep({ sequenceNo: 2, kind: 'team_skill' }));
  assert.equal(canAnalyseReplayStep({ sequenceNo: 3, kind: 'resign' }), false);
  assert.deepEqual(replayArrows(move, previous, analysis, false), [
    { kind: 'played', from: { x: 2.5, y: 8.5 }, to: { x: 2.5, y: 5.5 } },
    { kind: 'suggested', from: { x: 2.5, y: 8.5 }, to: { x: 2.5, y: 4.5 } }
  ]);
  assert.deepEqual(replayArrows(move, previous, analysis, true)[0], {
    kind: 'played', from: { x: 6.5, y: 1.5 }, to: { x: 6.5, y: 4.5 }
  });
  const hit = { ...move, resolvedEvents: [{ type: 'river_stake.hit', pieceId: 'rook', position: { x: 2, y: 5 } }] };
  assert.deepEqual(replayArrows(hit, previous, analysis, false), [
    { kind: 'played', from: { x: 2.5, y: 8.5 }, to: { x: 2.5, y: 4.5 } }
  ]);
  assert.deepEqual(replayArrows({ kind: 'start' }, null, null, false), []);
});

test('replay uses the API rating and marks provisional ratings', () => {
  assert.equal(replayRatingLabel({ rating: 1 }), '1/5 · Sai lầm nghiêm trọng');
  assert.equal(replayRatingLabel({ rating: 2 }), '2/5 · Sai lầm');
  assert.equal(replayRatingLabel({ rating: 3, budgetExhausted: true }), '3/5 · Thiếu chính xác · Điểm tạm');
  assert.equal(replayRatingLabel({ rating: 4 }), '4/5 · Tốt');
  assert.equal(replayRatingLabel({ rating: 5, scoreLoss: 300 }), '5/5 · Tối ưu');
  assert.equal(replayRatingLabel({ rating: null, scoreLoss: 0 }), null);
  assert.equal(replayRatingLabel({ played: { score: 100 }, recommended: { score: 100 } }), null);
  assert.equal(replayRatingLabel({ rating: 6 }), null);
  assert.equal(replayRatingLabel({ rating: 5, annotation: '!!' }), '5/5 · Nước xuất sắc');
  assert.equal(replayRatingLabel({ rating: 5, annotation: '!' }), '5/5 · Nước tốt');
  assert.equal(replayRatingLabel({ rating: 4, annotation: '=' }), '4/5 · Bình thường');
});

test('public skill names are shared by the banner and history and a stake hit has its own label', () => {
  const skill = { type: 'hero_skill.activated', side: 'red', skillName: 'Bạch Đằng Giang', heroName: 'Trần Hưng Đạo', pieceClass: 'elephant' };
  assert.equal(skillNotice(skill), 'Đỏ · Trần Hưng Đạo (Tượng) dùng Bạch Đằng Giang');
  assert.equal(actionLabel({ kind: 'hero_active', resolvedEvents: [skill] }), skillNotice(skill));
  assert.equal(actionLabel({ kind: 'move', resolvedEvents: [{ type: 'river_stake.hit', side: 'red', victimSide: 'black', victimClass: 'horse', position: { x: 4, y: 4 } }] }), 'Cọc của Đỏ bắt Mã Đen tại e5');
});

test('replay starts at sequence zero and move labels use previous board', () => {
  const initial = { sequenceNo: 0, kind: 'start', stateAfter: { pieces: [
    { pieceId: 'p1', heroId: 'hero1', class: 'soldier', side: 'red', status: 'alive', position: { x: 0, y: 3 } }
  ] } };
  const move = { sequenceNo: 1, kind: 'move', actorSide: 'red', resolvedEvents: [
    { type: 'turn.started', side: 'red' }, { type: 'piece.moved', pieceId: 'p1', to: { x: 0, y: 4 } }
  ], stateAfter: { pieces: [{ pieceId: 'p1', status: 'alive', position: { x: 0, y: 4 } }] } };
  assert.equal(actionLabel(initial), 'Bàn cờ ban đầu · chưa đi nước nào');
  assert.equal(actionLabel(move, initial, { heroes: [{ id: 'hero1', name: 'Bùi Thị Xuân' }] }), 'Đỏ: Bùi Thị Xuân a4 → a5');
  assert.equal(squareName({ x: 8, y: 9 }), 'i10');
  assert.equal(actionLabel({ kind: 'team_skill', actorSide: 'black', resolvedEvents: [{ type: 'team_skill.activated', code: 'thanh' }] }, null,
    { teamSkills: [{ implementationKey: 'thanh', name: 'Thành' }] }), 'Đen: dùng Thành');
  assert.equal(actionLabel({ kind: 'undo', actorSide: 'red', resolvedEvents: [{ type: 'match.undone', targetSequence: 0 }] }), 'Đỏ: hoàn tác về bước 0');
});

test('replay leaves quiet, incomplete and single-option moves unmarked', () => {
  for (const data of [{}, { feedback: 'exposed', budgetExhausted: true }, { feedback: 'bad_trade', comparedOptions: 1 }])
    assert.equal(replayLesson(data), null);
  for (const feedback of ['hidden_trap', 'support']) {
    const lesson = replayLesson({ feedback });
    assert.ok(lesson.note);
    assert.equal(lesson.mistake, undefined);
  }
});

test('replay shows one alternative and a hypothetical reply without editing history', () => {
  const before = { pieces: [{ pieceId: 'r', class: 'rook' }, { pieceId: 'h', class: 'horse' }] };
  const move = { side: 'red', pieceId: 'r', action: { type: 'move' }, from: {x:0,y:0}, to:{x:0,y:1} };
  const reply = { ...move, side: 'black', pieceId: 'h', capturedPieceIds: ['r'] };
  const alternative = { ...move, to:{x:1,y:0} };
  const lesson = replayLesson({ feedback: 'exposed', comparedOptions: 3, completedDepth: 3,
    played: {variation:[move, reply]}, recommended: {variation:[alternative]} }, before);
  assert.match(lesson.counter, /Mã .*ăn Xe/);
  assert.match(lesson.best, /Xe a1 → b1/);
  assert.equal(previewMove(previewMove(before, move), reply).pieces.length, 1);
  assert.equal(before.pieces.length, 2);
  assert.equal(before.pieces[0].position, undefined);
});

test('replay handles numeric HTTP sides and names the correct frozen skill', () => {
  const skill = { side: 0, action: { type: 'team_skill', slot: 2, target: { position: { x:4, y:3 } } } };
  const before = { skillStates: { red: [{ slotNo: 2, name: 'Thành' }], black: [{ slotNo: 2, name: 'Rào' }] } };
  const report = { played: { variation: [skill] }, recommended: { variation: [skill] }, comparedOptions: 4, completedDepth: 3 };
  assert.equal(replayLesson({ ...report, feedback: 'standout' }, before).best, 'Thành e4');
  assert.equal(replayLesson({ ...report, feedback: 'standout' }, before).mistake, false);
  for (const feedback of ['missed_win', 'allows_loss', 'missed_capture', 'bad_trade'])
    assert.equal(replayLesson({ ...report, feedback }, before).mistake, true);
  assert.equal(replayLesson({ ...report, rating: 4, feedback: null }, before), null);
});
