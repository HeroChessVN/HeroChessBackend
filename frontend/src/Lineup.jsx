import React, { useEffect, useState } from "react";
import { api } from "./api.js";
import LegacyLineupEditor from "./LegacyLineup.jsx";
import {
  armyIssues, armyLimits,
  reservedCenter,
  armyPayload,
  armyPreset,
  availableHeroes,
  classLimits,
  classNames,
  deployable,
  deploymentVersion,
  editorMode,
  replaceHero,
  soldierY,
  nextEntry,
} from "./army.js";

export default function LineupEditor(props) {
  // Không thay catalog dưới editor đang có nội dung chưa lưu khi Admin publish.
  const [book, setBook] = useState(props.catalog);
  const mode = editorMode(book);
  const outdated = mode !== editorMode(props.catalog) || book.ruleset.id !== props.catalog.ruleset.id ||
    deploymentVersion(book) !== deploymentVersion(props.catalog);
  return (
    <>
      {outdated && (
        <div className="status-row" role="status">
          <span>
            Đã có luật mới. Nội dung đang chỉnh giữ nguyên; cần tải builder mới
            để lưu theo phiên bản hiện hành.
          </span>
          <button
            onClick={() =>
              window.confirm(
                "Mở luật mới sẽ bỏ phần đang chỉnh chưa lưu. Tiếp tục?",
              ) && setBook(props.catalog)
            }
          >
            Mở builder theo luật mới
          </button>
        </div>
      )}
      <fieldset disabled={outdated} className="editor-lock">
        {mode === "army" ? (
          <ArmyEditor key={book.ruleset.id + ":" + deploymentVersion(book)} {...props} catalog={book} />
        ) : mode === "legacy" ? (
          <LegacyLineupEditor key={book.ruleset.id} {...props} catalog={book} />
        ) : (
          <p role="alert">Chưa hỗ trợ phiên bản bố trận này. Hãy tải lại trang hoặc cập nhật ứng dụng.</p>
        )}
      </fieldset>
    </>
  );
}
function ArmyEditor({ token, catalog, lineups, onChanged, onError }) {
  const { minArmyPieces, maxArmyPieces, minMajorAndSupportPieces } = armyLimits(catalog);
  const [editing, setEditing] = useState("new"),
    [name, setName] = useState("Đội hình thử nghiệm"),
    [entries, setEntries] = useState([]),
    [skills, setSkills] = useState(["", "", ""]);
  const [selected, setSelected] = useState(null),
    [adding, setAdding] = useState(""),
    [busy, setBusy] = useState(false),
    [notice, setNotice] = useState(""),
    [errors, setErrors] = useState([]);
  const current = lineups.find((l) => l.id === editing),
    readOnly = !!current && current.rulesetId !== catalog.ruleset.id;
  useEffect(() => {
    const preset = current
      ? {
          entries: current.entries,
          skills: [1, 2, 3].map(
            (n) => current.skills.find((s) => s.slotNo === n)?.skillId || "",
          ),
        }
      : armyPreset(catalog);
    setEntries(preset.entries.map((e) => ({ ...e })));
    setSkills(preset.skills);
    setName(current?.name || "Đội hình thử nghiệm");
    setSelected(null);
    setErrors(current ? [] : armyIssues(catalog, preset.entries, preset.skills));
  }, [editing, current?.revision, catalog.ruleset.id]);
  const heroOf = (e) => catalog.heroes.find((h) => h.id === e?.heroId);
  const active = entries.find((e) => e.slotNo === selected);
  const sp = entries.reduce((n, e) => n + (heroOf(e)?.setupPoints || 0), 0);
  const pool = availableHeroes(catalog, entries).filter(
    (h) =>
      entries.filter((e) => heroOf(e)?.classCode === h.classCode).length <
      classLimits(catalog, h.classCode)[1],
  );
  async function act(work) {
    setBusy(true);
    setErrors([]);
    onError(null);
    try {
      await work();
    } catch (e) {
      setErrors(
        Array.isArray(e.details)
          ? e.details.map(
              (x) => x.code === "RULESET_UNAVAILABLE"
                ? "Luật đã thay đổi. Tải lại trang và sao chép đội cũ sang luật hiện hành."
                : (x.slotNo ? "Quân #" + x.slotNo + ": " : "") + x.message,
            )
          : [e.message],
      );
      onError(e);
    } finally {
      setBusy(false);
    }
  }
  function preset(full) {
    if (
      entries.length &&
      !window.confirm("Thay nội dung đang chỉnh bằng đội gợi ý?")
    )
      return;
    const p = armyPreset(catalog, full);
    const issues = armyIssues(catalog, p.entries, p.skills);
    setErrors(issues);
    if (issues.length) {
      setNotice("Chưa tìm được đội gợi ý hợp lệ. Đội đang chỉnh vẫn được giữ nguyên.");
      return;
    }
    setEntries(p.entries);
    setSkills(p.skills);
    setSelected(null);
    setNotice(
      full && p.entries.length < 16
        ? `Chỉ xếp được ${p.entries.length}/16 quân từ các Hero đã sở hữu. Bạn có thể chỉnh lại trước khi lưu.`
        : "Đội gợi ý dùng Hero đã sở hữu. Có thể thêm, bỏ hoặc chuyển quân trước khi lưu.",
    );
  }
  function save(isDraft) {
    const issues = armyIssues(catalog, entries, skills, isDraft);
    if (!name.trim()) issues.unshift("Nhập tên đội hình.");
    if (issues.length) {
      setErrors(issues);
      return;
    }
    act(async () => {
      const saved = await api(
        token,
        current ? "/lineups/" + current.id : "/lineups",
        {
          method: current ? "PUT" : "POST",
          body: armyPayload(catalog, name, entries, skills, current, isDraft),
        },
      );
      await onChanged();
      setEditing(saved.id);
      setNotice(isDraft ? "Đã lưu nháp." : "Đã lưu đội sẵn sàng vào trận.");
    });
  }
  function add() {
    const e = nextEntry(catalog, entries, adding);
    if (!e) return;
    setEntries([...entries, e]);
    setSelected(e.slotNo);
    setAdding("");
  }
  function place(x, y) {
    if (!active || readOnly) return;
    if (!deployable(heroOf(active)?.classCode, x, y, catalog)) {
      setErrors([reservedCenter(x, y, catalog)
        ? "Để trống ô giữa cung ngay trước Tướng (cột 5, hàng 2)."
        : "Ô này không thuộc vùng triển khai của quân đang chọn."]);
      return;
    }
    if (
      entries.some(
        (e) => e.slotNo !== selected && e.startX === x && e.startY === y,
      )
    ) {
      setErrors(["Ô đã có quân. Hãy bỏ vị trí quân đó trước."]);
      return;
    }
    setEntries(
      entries.map((e) =>
        e.slotNo === selected ? { ...e, startX: x, startY: y } : e,
      ),
    );
    setErrors([]);
  }
  return (
    <div className="editor-page">
      <div className="section-head">
        <div>
          <h1>Xây dựng đội hình</h1>
          <p>
            Đã xếp {entries.length}/{maxArmyPieces} quân · tối đa {catalog.ruleset.setupBudget} SP.
            Để ra trận cần {minArmyPieces}–{maxArmyPieces} quân, gồm 1 Tướng, 2 Sĩ, {classLimits(catalog, "SOLDIER").join("–")} Tốt và 3 kỹ năng khác nhau.
            {minMajorAndSupportPieces > 0 && ` Tổng số Xe, Pháo, Mã và Tượng phải từ ${minMajorAndSupportPieces} quân.`}
            Đội chưa đủ có thể lưu nháp.
            <br />
            Giới hạn từng hệ · {["ROOK", "CANNON", "HORSE", "ELEPHANT"].map(code =>
              classNames[code] + " " + classLimits(catalog, code)[1]).join(" · ")}. Chỉ Tốt được lặp.
          </p>
        </div>
        <div className="budget">
          <strong>
            {sp}/{catalog.ruleset.setupBudget}
          </strong>
          <span>SP · {entries.length}/{maxArmyPieces} quân</span>
        </div>
      </div>
      <div className="editor-layout">
        <aside className="card">
          <h2>Đội hình của bạn</h2>
          <button
            className="list-row"
            disabled={busy}
            onClick={() => {
              if (editing === "new") {
                setEntries([]);
                setSkills(["", "", ""]);
              }
              setEditing("new");
            }}
          >
            Tạo đội mới
          </button>
          {lineups.map((l) => (
            <button
              className={"list-row " + (editing === l.id ? "active" : "")}
              key={l.id}
              disabled={busy}
              onClick={() => setEditing(l.id)}
            >
              <span>
                {l.name}
                <small className="block">
                  {l.rulesetId !== catalog.ruleset.id
                    ? "Luật cũ"
                    : l.isDraft
                      ? "Nháp"
                      : l.isValid
                        ? "Sẵn sàng"
                        : "Cần chỉnh"}
                </small>
              </span>
              <small>
                {l.entries.length} quân · {l.totalSp} SP
              </small>
            </button>
          ))}
        </aside>
        <div className="editor-main">
          <section className="card">
            <label>
              Tên đội hình
              <input
                value={name}
                maxLength={80}
                disabled={readOnly || busy}
                onChange={(e) => setName(e.target.value)}
              />
            </label>
            {readOnly ? (
              <div className="status-row">
                <span>
                  Đội thuộc luật cũ. Giữ bản gốc và tạo bản sao để bố trí theo
                  luật hiện tại.
                </span>
                <button
                  disabled={busy}
                  onClick={() =>
                    act(async () => {
                      const copy = await api(
                        token,
                        "/lineups/" + current.id + "/copy-to-current",
                        { method: "POST" },
                      );
                      await onChanged();
                      setEditing(copy.id);
                    })
                  }
                >
                  Sao chép sang luật mới
                </button>
              </div>
            ) : (
              <fieldset disabled={busy}>
                <div className="actions template-actions">
                  <button className="secondary" onClick={() => preset(false)}>
                    Gợi ý {minArmyPieces} quân
                  </button>
                  <button className="secondary" onClick={() => preset(true)}>
                    Gợi ý 16 quân
                  </button>
                  <span className="muted">
                    Gợi ý chọn quân rẻ đã sở hữu; server kiểm hợp lệ khi lưu.
                  </span>
                </div>
                <div className="actions">
                  <label className="grow">
                    Thêm quân
                    <select
                      value={adding}
                      onChange={(e) => setAdding(e.target.value)}
                    >
                      <option value="">Chọn Hero đã sở hữu</option>
                      {pool.map((h) => (
                        <option key={h.id} value={h.id}>
                          {classNames[h.classCode]} · {h.name} · {h.setupPoints}{" "}
                          SP
                        </option>
                      ))}
                    </select>
                  </label>
                  <button
                    disabled={!adding || entries.length >= maxArmyPieces}
                    onClick={add}
                  >
                    Thêm vào đội
                  </button>
                </div>
              </fieldset>
            )}
            <div className="deployment-layout">
              <div>
                <h2>Vùng triển khai</h2>
                <p>
                  {active
                    ? "Đang đặt #" +
                      active.slotNo +
                      " · " +
                      (heroOf(active)?.name || "Hero")
                    : "Chọn một quân trong danh sách để đặt hoặc chuyển vị trí."}
                </p>
                <div
                  className="deployment-board"
                  role="group"
                  aria-label="Vùng triển khai quân hướng Đỏ"
                >
                  {(soldierY(catalog) === 3 ? [3, 2, 1, 0] : [2, 1, 0]).flatMap((y) =>
                    Array.from({ length: 9 }, (_, x) => {
                      const e = entries.find(
                        (e) => e.startX === x && e.startY === y,
                      );
                      const h = heroOf(e);
                      return (
                        <button
                          key={x + "-" + y}
                          type="button"
                          className={
                            "deploy-cell " +
                            (e?.slotNo === selected ? "chosen " : "") +
                            (active && !e &&
                            deployable(heroOf(active)?.classCode, x, y, catalog)
                              ? "allowed"
                              : "")
                          }
                          disabled={busy || readOnly}
                          title={
                            "Cột " +
                            (x + 1) +
                            ", hàng " +
                            (y + 1) +
                            (h ? " · " + h.name : "")
                          }
                          aria-label={
                            "Cột " +
                            (x + 1) +
                            ", hàng " +
                            (y + 1) +
                            (h ? " · " + h.name : "")
                          }
                          onClick={() =>
                            active ? place(x, y) : e && setSelected(e.slotNo)
                          }
                        >
                          <small>
                            {x + 1},{y + 1}
                          </small>
                          {h && (
                            <>
                              <strong>{classNames[h.classCode]}</strong>
                              <span>{h.name}</span>
                            </>
                          )}
                        </button>
                      );
                    }),
                  )}
                </div>
                <p className="muted">
                  Hàng 1 sát người chơi. Tướng và Sĩ cố định. Xe ở hàng 1–2. Mã và Tượng ở hàng 1–{catalog.ruleset.config?.armyRulesVersion >= 2 ? 3 : 2}.
                  Pháo ở hàng 1–{soldierY(catalog)}. Tốt ở hàng {soldierY(catalog) + 1}, bắt buộc có một Tốt tại cột 5.
                </p>
                <div className="actions">
                  {active && (
                    <button
                      className="secondary"
                      disabled={busy || readOnly}
                      onClick={() =>
                        setEntries(
                          entries.map((e) =>
                            e.slotNo === selected
                              ? { ...e, startX: null, startY: null }
                              : e,
                          ),
                        )
                      }
                    >
                      Bỏ vị trí quân #{selected}
                    </button>
                  )}
                  <button
                    className="secondary"
                    onClick={() => setSelected(null)}
                  >
                    Bỏ chọn
                  </button>
                </div>
              </div>
              <div className="army-entries">
                {entries.map((e) => {
                  const h = heroOf(e);
                  return (
                    <div
                      key={e.slotNo}
                      className={
                        "army-entry " + (selected === e.slotNo ? "chosen" : "")
                      }
                    >
                      <button
                        className="secondary"
                        onClick={() => setSelected(e.slotNo)}
                      >
                        <strong>
                          #{e.slotNo} · {h?.name || e.heroId}
                        </strong>
                        <small>
                          {classNames[h?.classCode]} · {h?.setupPoints ?? "?"}{" "}
                          SP ·{" "}
                          {e.startX == null
                            ? "Chưa đặt"
                            : "C" + (e.startX + 1) + " H" + (e.startY + 1)}
                        </small>
                      </button>
                      {!readOnly && (
                        <>
                          <label>
                            Đổi Hero
                            <select
                              value={e.heroId}
                              disabled={busy}
                              onChange={(event) => {
                                setEntries(
                                  entries.map((row) =>
                                    row.slotNo === e.slotNo
                                      ? replaceHero(row, event.target.value)
                                      : row,
                                  ),
                                );
                                setSelected(e.slotNo);
                              }}
                            >
                              <option value={e.heroId}>
                                {h?.name || "Hero không còn trong catalog"}
                              </option>
                              {availableHeroes(catalog, entries, e.slotNo)
                                .filter(
                                  (other) =>
                                    other.id !== e.heroId &&
                                    other.classCode === h?.classCode,
                                )
                                .map((other) => (
                                  <option key={other.id} value={other.id}>
                                    {other.name} · {other.setupPoints} SP
                                  </option>
                                ))}
                            </select>
                          </label>
                          <button
                            className="danger"
                            disabled={busy}
                            aria-label={"Bỏ quân #" + e.slotNo}
                            onClick={() => {
                              setEntries(
                                entries.filter(
                                  (row) => row.slotNo !== e.slotNo,
                                ),
                              );
                              if (selected === e.slotNo) setSelected(null);
                            }}
                          >
                            Bỏ
                          </button>
                        </>
                      )}
                      <details>
                        <summary>Năng lực</summary>
                        <p>{h?.trait?.name || "Nước đi cơ bản"}</p>
                        <p>
                          {h?.trait?.description ||
                            h?.biography ||
                            "Không có năng lực riêng."}
                        </p>
                      </details>
                    </div>
                  );
                })}
                {!entries.length && (
                  <p>Chưa có quân. Thêm Hero hoặc dùng đội gợi ý.</p>
                )}
              </div>
            </div>
          </section>
          <section className="card">
            <h2>Kỹ năng chỉ huy</h2>
            <div className="skill-editor">
              {skills.map((id, i) => {
                const skill = catalog.teamSkills.find((s) => s.id === id);
                return (
                  <label key={i}>
                    Ô {i + 1}
                    <select
                      disabled={busy || readOnly}
                      value={id}
                      onChange={(e) =>
                        setSkills(
                          skills.map((v, j) => (i === j ? e.target.value : v)),
                        )
                      }
                    >
                      <option value="">Chưa chọn</option>
                      {id && !skill && <option value={id} disabled>Kỹ năng không còn khả dụng</option>}
                      {catalog.teamSkills.map((s) => (
                        <option
                          key={s.id}
                          value={s.id}
                          disabled={skills.some(
                            (value, j) => j !== i && value === s.id,
                          )}
                        >
                          {s.name}
                          {s.factionId ? " · Kỹ năng phe" : ""}
                        </option>
                      ))}
                    </select>
                    <small>
                      {skill?.description ||
                        "Chọn 3 kỹ năng khác nhau, tối đa 1 kỹ năng phe."}
                    </small>
                  </label>
                );
              })}
            </div>
            {!!errors.length && (
              <div className="error" role="alert">
                <ul>
                  {errors.map((e, i) => (
                    <li key={i}>{e}</li>
                  ))}
                </ul>
              </div>
            )}
            {notice && <p role="status">{notice}</p>}
            {current?.validationErrors?.length > 0 && (
              <details>
                <summary>Lý do đội đã lưu chưa hợp lệ</summary>
                <ul>
                  {current.validationErrors.map((e, i) => (
                    <li key={i}>
                      {e.code}: {e.message}
                    </li>
                  ))}
                </ul>
              </details>
            )}
            <div className="actions">
              {!readOnly && (
                <>
                  <button
                    className="secondary"
                    disabled={busy}
                    onClick={() => save(true)}
                  >
                    Lưu nháp
                  </button>
                  <button disabled={busy} onClick={() => save(false)}>
                    Lưu sẵn sàng vào trận
                  </button>
                </>
              )}
              {current && (
                <button
                  className="danger"
                  disabled={busy}
                  onClick={() =>
                    window.confirm("Xóa đội hình này?") &&
                    act(async () => {
                      await api(
                        token,
                        "/lineups/" +
                          current.id +
                          "?expectedRevision=" +
                          current.revision,
                        { method: "DELETE" },
                      );
                      setEditing("new");
                      await onChanged();
                    })
                  }
                >
                  Xóa đội hình
                </button>
              )}
            </div>
          </section>
        </div>
      </div>
    </div>
  );
}
