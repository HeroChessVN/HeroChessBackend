// Helpers cho editor test. BE vẫn là nguồn xác thực cuối cùng.
export const classNames = {
  GENERAL: "Tướng",
  ADVISOR: "Sĩ",
  ELEPHANT: "Tượng",
  ROOK: "Xe",
  CANNON: "Pháo",
  HORSE: "Mã",
  SOLDIER: "Tốt",
};
const defaultLimits = {
  GENERAL: [1, 1],
  ADVISOR: [2, 2],
  ELEPHANT: [0, 4],
  ROOK: [0, 3],
  CANNON: [0, 4],
  HORSE: [0, 4],
  SOLDIER: [3, 7],
};
export const deploymentVersion = (catalog) =>
  catalog?.ruleset?.config?.armyDeploymentVersion;
export function editorMode(catalog) {
  const version = deploymentVersion(catalog);
  if ([2, 3].includes(version) && [undefined, 2].includes(catalog?.armyVersion))
    return "army";
  if (catalog?.armyVersion === 1 && version == null && catalog.slots?.length === 16)
    return "legacy";
  return "unsupported";
}

export function classLimits(catalog, code) {
  const config = catalog.ruleset?.config;
  const fallback = config?.armyRulesVersion >= 2 ? {
    ROOK: [0, config.maxRooks ?? 3], CANNON: [0, config.maxCannons ?? 4],
    HORSE: [0, config.maxHorses ?? 6], ELEPHANT: [0, config.maxElephants ?? 6],
    SOLDIER: [config.minSoldiers ?? 3, config.maxSoldiers ?? 9],
  } : {};
  const row = catalog.classes?.find((c) => c.code === code);
  return Number.isInteger(row?.minCount) && Number.isInteger(row?.maxCount)
    ? [row.minCount, row.maxCount]
    : fallback[code] ?? defaultLimits[code] ?? [0, 0];
}

export function advisorPoint(side, position) {
  if (!position) return false;
  const y = side === "red" ? position.y : 9 - position.y;
  return y === 1 ? position.x === 4 : [0, 2].includes(y) && [3, 5].includes(position.x);
}

export function replaceHero(entry, heroId) {
  return { ...entry, heroId, cosmeticId: null, startX: null, startY: null };
}

export const soldierY = (catalog) => deploymentVersion(catalog) === 2 ? 2 : 3;
export const reservedCenter = (x, y, catalog) => deploymentVersion(catalog) === 3 && x === 4 && y === 1;
export function deployable(type, x, y, catalog) {
  if (reservedCenter(x, y, catalog)) return false;
  if (!Number.isInteger(x) || x < 0 || x > 8 || !Number.isInteger(y))
    return false;
  if (type === "GENERAL") return x === 4 && y === 0;
  if (type === "ADVISOR") return (x === 3 || x === 5) && y === 0;
  if (type === "SOLDIER") return y === soldierY(catalog);
  if (!support.includes(type)) return false;
  if (y === 0) return ![3, 4, 5].includes(x);
  if (y === 1) return true;
  if (y !== 2 || deploymentVersion(catalog) !== 3) return false;
  return type === "CANNON" ||
    (catalog.ruleset.config.armyRulesVersion >= 2 && ["HORSE", "ELEPHANT"].includes(type));
}
export function availableHeroes(catalog, entries, slotNo) {
  return catalog.heroes.filter(
    (h) =>
      h.isOwned &&
      !entries.some((e) => {
        if (e.slotNo === slotNo) return false;
        const other = catalog.heroes.find((x) => x.id === e.heroId);
        if (h.classCode === "SOLDIER" && other?.classCode === "SOLDIER")
          return false;
        return (
          h.id === e.heroId ||
          (h.characterId && h.characterId === other?.characterId)
        );
      }),
  );
}
export function nextEntry(catalog, entries, heroId) {
  const hero = catalog.heroes.find((h) => h.id === heroId);
  if (!hero) return null;
  const slotNo = Array.from({ length: 20 }, (_, i) => i + 1).find(
    (n) => !entries.some((e) => e.slotNo === n),
  );
  if (!slotNo) return null;
  for (let y = 0; y <= soldierY(catalog); y++)
    for (let x = 0; x < 9; x++)
      if (
        deployable(hero.classCode, x, y, catalog) &&
        !entries.some((e) => e.startX === x && e.startY === y)
      )
        return { slotNo, heroId, cosmeticId: null, startX: x, startY: y };
  return { slotNo, heroId, cosmeticId: null, startX: null, startY: null };
}
const support = ["ROOK", "CANNON", "HORSE", "ELEPHANT"];
export function armyLimits(catalog) {
  const { minArmyPieces = 10, maxArmyPieces = 20, minMajorAndSupportPieces = 2 } = catalog.ruleset.config ?? {};
  return { minArmyPieces, maxArmyPieces, minMajorAndSupportPieces };
}

export function armyPreset(catalog, full) {
  const { minArmyPieces, minMajorAndSupportPieces } = armyLimits(catalog);
  if (full === undefined && deploymentVersion(catalog) === 3) {
    const standard = armyPreset(catalog, true);
    if (standard.entries.length === 16 &&
        !armyIssues(catalog, standard.entries, standard.skills).length)
      return standard;
  }
  const entries = [];
  const minimumSoldiers = classLimits(catalog, "SOLDIER")[0];
  const wanted = full
    ? [
        "GENERAL",
        "ADVISOR",
        "ADVISOR",
        "SOLDIER",
        "SOLDIER",
        "SOLDIER",
        "SOLDIER",
        "SOLDIER",
        "ROOK",
        "ROOK",
        "CANNON",
        "CANNON",
        "HORSE",
        "HORSE",
        "ELEPHANT",
        "ELEPHANT",
      ]
    : ["GENERAL", "ADVISOR", "ADVISOR", ...Array(minimumSoldiers).fill("SOLDIER")];
  for (const type of wanted) {
    const hero = availableHeroes(catalog, entries)
      .filter((h) => h.classCode === type)
      .filter((h) => type !== "GENERAL" || new Set(
        availableHeroes(catalog, [{ heroId: h.id, slotNo: 1 }])
          .filter(a => a.classCode === "ADVISOR")
          .map(a => a.characterId || a.id)
      ).size >= 2)
      .sort((a, b) => a.setupPoints - b.setupPoints)[0];
    if (!hero) continue;
    const entry = nextEntry(catalog, entries, hero.id);
    const cols = {
      SOLDIER: full ? [4, 0, 2, 6, 8] : [4, 2, 6, 0, 8],
      ROOK: [0, 8], HORSE: [1, 7], ELEPHANT: [2, 6], CANNON: [1, 7],
    }[type];
    if (cols) {
      const index = entries.filter((e) =>
        catalog.heroes.find((h) => h.id === e.heroId)?.classCode === type
      ).length;
      entry.startX = cols[index];
      entry.startY = type === "SOLDIER" ? soldierY(catalog)
        : type === "CANNON" ? soldierY(catalog) - 1 : 0;
    }
    entries.push(entry);
  }
  if (!full) {
    // Ưu tiên quân rẻ thuộc nhóm bắt buộc, sau đó bù đủ số lượng bằng các quân còn hợp lệ.
    const counts = {};
    while (entries.length < Math.max(minArmyPieces, 3 + minimumSoldiers + minMajorAndSupportPieces)) {
      const need = support.reduce((n, k) => n + (counts[k] || 0), 0) < minMajorAndSupportPieces;
      const hero = availableHeroes(catalog, entries)
        .filter(h => (support.includes(h.classCode) || (!need && h.classCode === "SOLDIER")) &&
          (counts[h.classCode] || 0) + (h.classCode === "SOLDIER" ? minimumSoldiers : 0) < classLimits(catalog, h.classCode)[1])
        .sort((a, b) => a.setupPoints - b.setupPoints)[0];
      if (!hero) break;
      counts[hero.classCode] = (counts[hero.classCode] || 0) + 1;
      entries.push(nextEntry(catalog, entries, hero.id));
    }
  }
  const skills = catalog.teamSkills
    .filter((s) => !s.factionId)
    .slice(0, 3)
    .map((s) => s.id);
  return { entries, skills: [0, 1, 2].map((i) => skills[i] || "") };
}
export function armyPayload(catalog, name, entries, skills, current, isDraft) {
  return {
    name: name.trim(),
    rulesetId: catalog.ruleset.id,
    isDraft,
    entries: entries.map(({ slotNo, heroId, cosmeticId, startX, startY }) => ({
      slotNo,
      heroId,
      cosmeticId: cosmeticId ?? null,
      startX: startX ?? null,
      startY: startY ?? null,
    })),
    skills: skills.flatMap((skillId, i) =>
      skillId ? [{ slotNo: i + 1, skillId }] : [],
    ),
    ...(current ? { expectedRevision: current.revision } : {}),
  };
}
export function armyIssues(catalog, entries, skills, isDraft = false) {
  const errors = [];
  const chosen = entries.map((e) =>
    catalog.heroes.find((h) => h.id === e.heroId),
  );
  const sp = chosen.reduce((n, h) => n + (h?.setupPoints || 0), 0);
  if (sp > catalog.ruleset.setupBudget) errors.push("Tổng SP vượt ngân sách.");
  const { minArmyPieces, maxArmyPieces, minMajorAndSupportPieces } = armyLimits(catalog);
  if (entries.length > maxArmyPieces) errors.push(`Đội hình có tối đa ${maxArmyPieces} quân.`);
  if (!isDraft && entries.length < minArmyPieces)
    errors.push(`Cần ít nhất ${minArmyPieces} quân để ra trận. Bạn có thể lưu nháp trước.`);
  if (!isDraft && chosen.filter(h => support.includes(h?.classCode)).length < minMajorAndSupportPieces)
    errors.push(`Cần ít nhất ${minMajorAndSupportPieces} quân thuộc nhóm Xe, Pháo, Mã, Tượng cộng lại.`);
  for (const code of Object.keys(classNames)) {
    const [min, max] = classLimits(catalog, code);
    const n = chosen.filter((h) => h?.classCode === code).length;
    if (n > max || (!isDraft && n < min))
      errors.push(classNames[code] + ": cần " + min + "–" + max + " quân.");
  }
  entries.forEach((e, i) => {
    const h = chosen[i];
    if (!h?.isOwned)
      errors.push(
        "Quân #" + e.slotNo + " chưa được sở hữu hoặc không còn trong catalog.",
      );
    if (
      h &&
      !availableHeroes(catalog, entries, e.slotNo).some((a) => a.id === h.id)
    )
      errors.push("Quân #" + e.slotNo + " trùng Hero/nhân vật.");
    if (e.startX == null && e.startY == null) {
      if (!isDraft) errors.push("Quân #" + e.slotNo + " chưa đặt vị trí.");
      return;
    }
    if (reservedCenter(e.startX, e.startY, catalog))
      errors.push("Quân #" + e.slotNo + " phải rời ô giữa cung ngay trước Tướng (cột 5, hàng 2).");
    else if (!deployable(h?.classCode, e.startX, e.startY, catalog))
      errors.push("Quân #" + e.slotNo + " nằm ngoài vùng triển khai.");
    if (
      entries.some(
        (other) =>
          other !== e && other.startX === e.startX && other.startY === e.startY,
      )
    )
      errors.push("Quân #" + e.slotNo + " bị trùng vị trí.");
  });
  if (
    !isDraft &&
    !entries.some(
      (e, i) =>
        chosen[i]?.classCode === "SOLDIER" && e.startX === 4 && e.startY === soldierY(catalog),
    )
  )
    errors.push(`Cần một Tốt tại cột 5, hàng ${soldierY(catalog) + 1} để chắn trước Tướng.`);
  const selected = skills.filter(Boolean);
  if (
    new Set(selected).size !== selected.length ||
    (!isDraft && selected.length !== 3)
  )
    errors.push("Cần 3 kỹ năng khác nhau khi lưu sẵn sàng.");
  if (selected.some((id) => !catalog.teamSkills.some((s) => s.id === id)))
    errors.push("Kỹ năng không còn trong danh sách. Hãy bỏ hoặc thay kỹ năng đó.");
  const factionSkills = selected
    .map((id) => catalog.teamSkills.find((s) => s.id === id))
    .filter((s) => s?.factionId);
  if (factionSkills.length > 1)
    errors.push("Chỉ được chọn tối đa một kỹ năng phe.");
  factionSkills.forEach((s) => {
    const n = new Set(
      chosen
        .filter(
          (h) =>
            h &&
            h.classCode !== "SOLDIER" &&
            h.factionIds?.includes(s.factionId),
        )
        .map((h) => h.id),
    ).size;
    if (n < (s.eligibility?.minNonSoldierFactionHeroes ?? 5))
      errors.push(s.name + ": chưa đủ Hero cùng phe, không tính Tốt.");
  });
  return [...new Set(errors)];
}
