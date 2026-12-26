import test from 'node:test';
import assert from 'node:assert/strict';
import { createMatchRefresh, mergeMatchSnapshot, pendingAfterResult, watchLegalActions } from './matchSync.js';

test('switching matches accepts lower versions and ignores stale and foreign snapshots', () => {
  const old = { matchId: 'a', version: 20, state: {} };
  const next = { matchId: 'b', version: 2, state: {} };
  assert.equal(mergeMatchSnapshot(old, next, 'b'), next);
  assert.equal(mergeMatchSnapshot(next, old, 'b'), next);
  assert.equal(mergeMatchSnapshot(next, { ...next, version: 1 }, 'b'), next);
});

test('duplicate ACK after retry cannot clear a newer command', () => {
  const pending = { commandId: 'retry' };
  assert.equal(pendingAfterResult(pending, 'retry'), null);
  assert.equal(pendingAfterResult(null, 'retry'), null);
  const newer = { commandId: 'new' };
  assert.equal(pendingAfterResult(newer, 'retry'), newer);
});

test('an in-flight refresh cannot replace replay data after disposal', async () => {
  let view = 'replay';
  const request = Promise.withResolvers();
  const sync = createMatchRefresh(() => request.promise, () => null, value => { view = value; }, assert.fail);
  const flight = sync.refresh();
  await Promise.resolve();
  sync.dispose();
  request.resolve({ version: 3 });
  await flight;
  assert.equal(view, 'replay');
});

test('uncertain REST failure preserves the original command for retry until a definite response', () => {
  const sent = { commandId: 'same', expectedVersion: 4, action: { type: 'move' } };
  const retry = pendingAfterResult(sent, sent.commandId, new TypeError('offline'));
  assert.equal(retry, sent);
  assert.equal(pendingAfterResult(retry, retry.commandId, { status: 409 }), null);
});

test('late legal actions from the previous match cannot replace current moves', async () => {
  const old = Promise.withResolvers();
  let moves;
  const accept = value => { moves = value; };
  const stop = watchLegalActions(old.promise, accept, assert.fail);
  stop();
  watchLegalActions(Promise.resolve(['current']), accept, assert.fail);
  old.resolve(['old']);
  await old.promise;
  assert.deepEqual(moves, ['current']);
});
