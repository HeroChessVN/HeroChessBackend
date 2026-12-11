import { test } from "node:test";
import assert from "node:assert/strict";
import { api, configureSession } from "./api.js";
test("Army capability headers and a single token refresh protect concurrent expired requests", async () => {
  const original = globalThis.fetch;
  let session = { accessToken: "old", refreshToken: "refresh" },
    refreshes = 0;
  configureSession(
    () => session,
    (x) => {
      session = x;
    },
  );
  globalThis.fetch = async (url, options) => {
    assert.equal(options.headers["X-HeroChess-Capabilities"], "army-v2");
    if (url.endsWith("/auth/refresh")) {
      refreshes++;
      await new Promise((r) => setTimeout(r, 10));
      return new Response(
        JSON.stringify({ accessToken: "new", refreshToken: "new-refresh" }),
      );
    }
    return options.headers.Authorization === "Bearer new"
      ? new Response(JSON.stringify({ ok: true }))
      : new Response("{}", { status: 401 });
  };
  try {
    const results = await Promise.all([
      api("old", "/me"),
      api("old", "/lineups"),
    ]);
    assert.equal(refreshes, 1);
    assert.ok(results.every((x) => x.ok));
  } finally {
    globalThis.fetch = original;
    configureSession(
      () => null,
      () => {},
    );
  }
});

test("revoked refresh token clears only its expired session", async () => {
  const original = globalThis.fetch;
  let session = { accessToken: "revoked", refreshToken: "revoked-refresh" };
  configureSession(
    () => session,
    (x) => {
      session = x;
    },
  );
  globalThis.fetch = async () => new Response("{}", { status: 401 });
  try {
    await assert.rejects(api("revoked", "/me"), (e) => e.status === 401);
    assert.equal(session, null);
  } finally {
    globalThis.fetch = original;
    configureSession(
      () => null,
      () => {},
    );
  }
});
