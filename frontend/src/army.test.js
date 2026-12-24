import { test } from "node:test";
import assert from "node:assert/strict";
import {
  classLimits, advisorPoint,
  armyPreset,
  editorMode,
  replaceHero,
  armyPayload,
  armyIssues,
  deployable,
  availableHeroes,
  nextEntry,
} from "./army.js";
import { selectionDeadline } from "./waiting.js";
test("Army rules 2: class limits, third rank and advisor points", () => {
  const current = { ruleset: { config: { armyDeploymentVersion: 3, armyRulesVersion: 2, maxHorses: 7 } } };
  assert.deepEqual(classLimits(current, "SOLDIER"), [3, 9]);
  assert.deepEqual(classLimits(current, "HORSE"), [0, 7]);
  for (const type of ["HORSE", "ELEPHANT"]) {
    assert.equal(deployable(type, 0, 2, catalog), false);
    assert.equal(deployable(type, 0, 2, current), true);
  }
  assert.equal(deployable("ROOK", 0, 2, current), false);
  for (const side of ["red", "black"]) {
    const points = Array.from({length: 90}, (_, i) => ({x: i % 9, y: Math.floor(i / 9)}));
    assert.equal(points.filter(p => advisorPoint(side, p)).length, 5);
    assert.equal(advisorPoint(side, { x: 4, y: side === "red" ? 0 : 9 }), false);
  }
});
test("preset reserves both distinct advisors before picking a general", () => {
  const book = { ...catalog, heroes: [
    { ...catalog.heroes[0], characterId: "a1-character" },
    { ...catalog.heroes[0], id: "g2", setupPoints: 1 },
    ...catalog.heroes.slice(1),
  ] };
  const { entries, skills } = armyPreset(book);
  assert.equal(entries[0].heroId, "g2");
  assert.deepEqual(armyIssues(book, entries, skills), []);
});
const catalog = {
  ruleset: { id: "v3", config: { armyDeploymentVersion: 3 }, setupBudget: 50 },
  heroes: [
    ["g", "GENERAL"],
    ["a1", "ADVISOR"],
    ["a2", "ADVISOR"],
    ["s", "SOLDIER"],
    ["r", "ROOK"],
    ["e", "ELEPHANT"],
  ].map(([id, classCode]) => ({
    id,
    classCode,
    characterId: id + "-character",
    isOwned: true,
    setupPoints: classCode === "GENERAL" ? 0 : 1,
  })),
  teamSkills: [1, 2, 3].map((i) => ({ id: "skill" + i, factionId: null })),
};
test("legacy requires explicit schema and fixed slots, unknown deployments stay locked", () => {
  const old = { armyVersion: 1, slots: Array(16), ruleset: { config: {} } };
  assert.equal(editorMode(old), "legacy");
  assert.equal(editorMode({ ...old, armyVersion: undefined }), "unsupported");
  assert.equal(editorMode({ ...old, ruleset: { config: { armyDeploymentVersion: 4 } } }), "unsupported");
  assert.equal(editorMode({ ...catalog, armyVersion: 2 }), "army");
  assert.equal(editorMode({ ...old, armyVersion: 2 }), "unsupported");
});
test("an unavailable skill cannot count towards readiness or be saved in a draft", () => {
  const { entries } = armyPreset(catalog);
  for (const draft of [false, true])
    assert.match(armyIssues(catalog, entries, ["skill1", "skill2", "gone"], draft).join(), /không còn/);
});
test("changing hero clears its cosmetic and position but keeps entry number", () => {
  assert.deepEqual(replaceHero({ slotNo: 17, heroId: "a1", cosmeticId: "skin", startX: 3, startY: 0 }, "a2"),
    { slotNo: 17, heroId: "a2", cosmeticId: null, startX: null, startY: null });
});
test("army validator reads the class limits supplied by the server", () => {
  const { entries, skills } = armyPreset(catalog);
  const book = { ...catalog, classes: [{ code: "SOLDIER", minCount: 6, maxCount: 7 }] };
  assert.match(armyIssues(book, entries, skills).join(), /Tốt: cần 6–7/);
});
test("ten-piece preset screens General and allows repeated historical Soldier with per-piece SP", () => {
  const p = armyPreset(catalog);
  assert.equal(p.entries.length, 10);
  assert.equal(p.entries.filter((e) => e.heroId === "s").length, 5);
  assert.equal(new Set(p.entries.map((e) => e.slotNo)).size, 10);
  assert.deepEqual(armyIssues(catalog, p.entries, p.skills), []);
  assert.equal(
    p.entries.find((e) => e.startX === 4 && e.startY === 3).heroId,
    "s",
  );
});
test("four-row preset restores all traditional intersections and validates deployment boundaries", () => {
  const book = { ...catalog, heroes: [...catalog.heroes,
    ...["ROOK", "HORSE", "HORSE", "ELEPHANT", "ELEPHANT", "CANNON", "CANNON"]
      .map((classCode, i) => ({ id: "extra" + i, classCode, setupPoints: 1, isOwned: true }))] };
  const p = armyPreset(book, true);
  assert.equal(p.entries.length, 16);
  assert.deepEqual(armyPreset(book), p);
  assert.equal(armyPreset(book, false).entries.length, 10);
  assert.deepEqual(armyIssues(book, p.entries, p.skills), []);
  const rows = [0, 1, 2, 3].map(y => Array.from({ length: 9 }, (_, x) => {
    const entry = p.entries.find(e => e.startX === x && e.startY === y);
    return book.heroes.find(h => h.id === entry?.heroId)?.classCode ?? "-";
  }).join(" "));
  assert.deepEqual(rows, [
    "ROOK HORSE ELEPHANT ADVISOR GENERAL ADVISOR ELEPHANT HORSE ROOK",
    "- - - - - - - - -",
    "- CANNON - - - - - CANNON -",
    "SOLDIER - SOLDIER - SOLDIER - SOLDIER - SOLDIER",
  ]);
  assert.equal(deployable("SOLDIER", 4, 2, book), false);
  assert.equal(deployable("CANNON", 4, 3, book), false);
  assert.equal(deployable("ROOK", 4, 2, book), false);
  for (const type of ["ROOK", "CANNON", "ELEPHANT", "HORSE"])
    assert.equal(deployable(type, 4, 1, book), false);
  const blocked = p.entries.map(e => e.startX === 0 && e.startY === 0 ? { ...e, startX: 4, startY: 1 } : e);
  for (const draft of [true, false])
    assert.match(armyIssues(book, blocked, p.skills, draft).join(), /ô giữa cung/);
  assert.equal(nextEntry(book, [], "s").startY, 3);
});
test("ten pieces including only soldiers and guards are draft-only", () => {
  const {entries, skills} = armyPreset(catalog);
  const weak = entries.filter(e => !["r", "e"].includes(e.heroId));
  while (weak.length < 10) weak.push(nextEntry(catalog, weak, "s"));
  assert.match(armyIssues(catalog, weak, skills).join(), /Xe, Pháo, Mã, Tượng/);
  assert.deepEqual(armyIssues(catalog, weak, skills, true), []);
  const changed = { ...catalog, ruleset: { ...catalog.ruleset, config: { ...catalog.ruleset.config, minArmyPieces: 11 } } };
  assert.equal(armyPreset(changed, false).entries.length, 11);
});
test("a pinned v2 catalog keeps three rows", () => {
  const book = { ...catalog, ruleset: { setupBudget: 50, config: { armyDeploymentVersion: 2 } } };
  const p = armyPreset(book);
  assert.equal(p.entries[3].startY, 2);
  assert.equal(deployable("CANNON", 1, 2, book), false);
  assert.equal(deployable("CANNON", 4, 1, book), true);
  assert.deepEqual(armyIssues(book, p.entries, p.skills), []);
});
test("draft may omit pieces, skills and coordinates; ready cannot", () => {
  assert.deepEqual(armyIssues(catalog, [], [], true), []);
  assert.ok(armyIssues(catalog, [], [], false).length);
  const p = armyPreset(catalog);
  const guards = p.entries.slice(0, 3);
  assert.deepEqual(armyIssues(catalog, guards, p.skills, true), []);
  assert.match(armyIssues(catalog, guards, p.skills).join(" "), /ít nhất 10 quân.*Tốt/);
  p.entries[0].startX = null;
  p.entries[0].startY = null;
  assert.deepEqual(armyIssues(catalog, p.entries, p.skills, true), []);
  assert.match(armyIssues(catalog, p.entries, p.skills).join(" "), /chưa đặt/);
});
test("duplicate cells, wrong deployment and over-budget are reported", () => {
  const p = armyPreset(catalog);
  p.entries[4] = { ...p.entries[4], startX: 4, startY: 3 };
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
  assert.equal(payload.rulesetId, "v3");
  assert.equal(payload.name, "Draft");
});
test("server selection deadline takes precedence over legacy 120-second fallback", () => {
  assert.equal(
    selectionDeadline("2026-12-11T00:00:00Z", "2026-12-11T00:00:45Z"),
    Date.parse("2026-12-11T00:00:45Z"),
  );
});
