import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';

const code = fs.readFileSync(new URL('../../HeroChess.Api/wwwroot/account/confirm-email.js', import.meta.url), 'utf8');
for (const [status, expected] of [['success', 'thành công'], ['invalid', 'hết hạn hoặc không hợp lệ'], ['error', 'thử lại sau'], ['<script>alert(1)</script>', 'thử lại sau']]) {
  test(`confirmation page handles ${status} without reflecting the query`, () => {
    const fields = Object.fromEntries(['heading', 'result', 'next-step'].map(id => [id, { textContent: '' }]));
    vm.runInNewContext(code, { URLSearchParams, window: { location: { search: '?status=' + encodeURIComponent(status) } }, document: { getElementById: id => fields[id] } });
    assert.ok(fields.result.textContent.includes(expected));
    assert.ok(!Object.values(fields).some(field => field.textContent.includes('<script>')));
  });
}
