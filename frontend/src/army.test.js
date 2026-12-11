import { test } from "node:test";
import assert from "node:assert/strict";
import {
  armyPreset,
  armyPayload,
  armyIssues,
  deployable,
  availableHeroes,
  nextEntry,
} from "./army.js";
import { selectionDeadline } from "./waiting.js";
const catalog = {
  ruleset: { id: "v2", setupBudget: 50 },
  heroes: [
    ["g", "GENERAL"],
    ["a1", "ADVISOR"],
    ["a2", "ADVISOR"],
    ["s", "SOLDIER"],
    ["r", "ROOK"],
  ].map(([id, classCode]) => ({
    id,
    classCode,
    characterId: id + "-character",
    isOwned: true,
    setupPoints: classCode === "GENERAL" ? 0 : 1,
  })),
  teamSkills: [1, 2, 3].map((i) => ({ id: "skill" + i, factionId: null })),
};
test("six-piece preset screens General and allows repeated historical Soldier with per-piece SP", () => {
  const p = armyPreset(catalog);
  assert.equal(p.entries.length, 6);
  assert.equal(p.entries.filter((e) => e.heroId === "s").length, 3);
  assert.equal(new Set(p.entries.map((e) => e.slotNo)).size, 6);
  assert.deepEqual(armyIssues(catalog, p.entries, p.skills), []);
  assert.equal(
    p.entries.find((e) => e.startX === 4 && e.startY === 2).heroId,
    "s",
  );
});
test("draft may omit pieces, skills and coordinates; ready cannot", () => {
  assert.deepEqual(armyIssues(catalog, [], [], true), []);
  assert.ok(armyIssues(catalog, [], [], false).length);
  const p = armyPreset(catalog);
  p.entries[0].startX = null;
  p.entries[0].startY = null;
  assert.deepEqual(armyIssues(catalog, p.entries, p.skills, true), []);
  assert.match(armyIssues(catalog, p.entries, p.skills).join(" "), /chưa đặt/);
});
test("duplicate cells, wrong deployment and over-budget are reported", () => {
  const p = armyPreset(catalog);
  p.entries[4] = { ...p.entries[4], startX: 4, startY: 2 };
  assert.match(
    armyIssues(catalog, p.entries, p.skills).join(" "),
    /trùng vị trí/,
  );
  assert.equal(deployable("GENERAL", 3, 0), false);
  assert.equal(deployable("ROOK", 4, 0), false);
  assert.equal(deployable("ELEPHANT", 8, 1), true);
  assert.equal(deployable("SOLDIER", 1, 1), false);
  assert.match(
    armyIssues(
      { ...catalog, ruleset: { setupBudget: 1 } },
      p.entries,
      p.skills,
    ).join(" "),
    /SP/,
  );
});
test("non-Soldier character cannot be reused and removed entry number is safely available", () => {
  const p = armyPreset(catalog);
  assert.equal(
    availableHeroes(catalog, p.entries).some((h) => h.id === "a1"),
    false,
  );
  const entries = p.entries.filter((e) => e.slotNo !== 2);
  assert.equal(nextEntry(catalog, entries, "r").slotNo, 2);
  const payload = armyPayload(
    catalog,
    " Draft ",
    entries,
    ["skill1", "", ""],
    { revision: 9 },
    true,
  );
  assert.equal(payload.expectedRevision, 9);
  assert.equal(payload.isDraft, true);
  assert.equal(payload.skills.length, 1);
  assert.equal(payload.rulesetId, "v2");
  assert.equal(payload.name, "Draft");
});
test("server selection deadline takes precedence over legacy 120-second fallback", () => {
  assert.equal(
    selectionDeadline("2026-12-11T00:00:00Z", "2026-12-11T00:00:45Z"),
    Date.parse("2026-12-11T00:00:45Z"),
  );
});
