import React, { useEffect, useRef, useState } from "react";
import { api } from "./api.js";
import { classNames } from "./army.js";
const money = (value) => {
  try {
    return BigInt(value || 0).toLocaleString("vi-VN");
  } catch {
    return value ?? "—";
  }
};
export default function Shop({ token, onChanged, onError }) {
  const [tab, setTab] = useState("heroes"),
    [heroes, setHeroes] = useState([]),
    [boards, setBoards] = useState(null),
    [pieces, setPieces] = useState(null),
    [history, setHistory] = useState([]),
    [owned, setOwned] = useState([]),
    [query, setQuery] = useState(""),
    [busy, setBusy] = useState(false),
    [loaded, setLoaded] = useState(false),
    [code, setCode] = useState(""),
    [receipt, setReceipt] = useState(null),
    [notice, setNotice] = useState("");
  const attempts = useRef(new Map());
  async function load() {
    const [h, b, p, r, o] = await Promise.all(
      [
        "/shop/heroes",
        "/board-cosmetics",
        "/piece-cosmetics",
        "/shop/purchases",
        "/shop/owned",
      ].map((path) => api(token, path)),
    );
    setHeroes(h);
    setBoards(b);
    setPieces(p);
    setHistory(r);
    setOwned(o);
    setLoaded(true);
  }
  useEffect(() => {
    let live = true;
    load().catch((e) => live && onError(e));
    return () => {
      live = false;
    };
  }, [token]);
  async function act(work) {
    setBusy(true);
    onError(null);
    setNotice("");
    try {
      await work();
      await load();
      await onChanged();
    } catch (e) {
      onError(e);
    } finally {
      setBusy(false);
    }
  }
  function purchase(type, item) {
    const key = type + "/" + item.id;
    let attempt = attempts.current.get(key);
    if (!attempt) {
      attempt = { id: crypto.randomUUID(), price: item.coinPrice };
      attempts.current.set(key, attempt);
    }
    act(async () => {
      try {
        await api(token, "/shop/" + type + "/" + item.id + "/purchase", {
          method: "POST",
          headers: { "Idempotency-Key": attempt.id },
          body: { expectedCoinPrice: String(attempt.price) },
        });
      } catch (error) {
        if (error.status >= 400 && error.status < 500 && ![408, 429].includes(error.status))
          attempts.current.delete(key);
        if (error.code !== "HERO_PRICE_CHANGED" && error.code !== "COSMETIC_PRICE_CHANGED") throw error;
        setNotice("Giá " + item.name + " đã thay đổi. Chưa trừ Xu. Hãy kiểm tra giá mới trước khi mua lại.");
        return;
      }
      attempts.current.delete(key);
      setNotice("Đã mua " + item.name + ".");
    });
  }
  const items =
    tab === "heroes"
      ? heroes
      : tab === "board-cosmetics"
        ? boards?.items
        : pieces?.items;
  const selected =
    tab === "board-cosmetics" ? boards?.selectedCode : pieces?.selectedCode;
  return (
    <section className="card">
      <div className="section-head">
        <div>
          <h1>Cửa hàng & bộ sưu tập</h1>
          <p>
            Mua bằng Xu, giá và quyền sở hữu do server xác nhận. Bản test dùng
            tên và ký hiệu 2D.
          </p>
        </div>
        <button
          className="secondary"
          disabled={busy}
          onClick={() => act(async () => {})}
        >
          Tải lại
        </button>
      </div>
      <div
        className="tabs"
        role="tablist"
        aria-label="Danh mục cửa hàng"
        onKeyDown={(e) => {
          const tabs = [...e.currentTarget.querySelectorAll('[role="tab"]')];
          const index = tabs.indexOf(document.activeElement);
          const next =
            e.key === "ArrowRight"
              ? (index + 1) % tabs.length
              : e.key === "ArrowLeft"
                ? (index - 1 + tabs.length) % tabs.length
                : e.key === "Home"
                  ? 0
                  : e.key === "End"
                    ? tabs.length - 1
                    : null;
          if (next !== null) {
            e.preventDefault();
            tabs[next].focus();
            tabs[next].click();
          }
        }}
      >
        {[
          ["heroes", "Tướng"],
          ["board-cosmetics", "Bàn cờ"],
          ["piece-cosmetics", "Bộ quân"],
          ["owned", "Đã sở hữu"],
          ["history", "Lịch sử mua"],
          ["gift", "Gift Code"],
        ].map(([key, label]) => (
          <button
            role="tab"
            id={"shop-tab-" + key}
            aria-controls="shop-panel"
            tabIndex={tab === key ? 0 : -1}
            aria-selected={tab === key}
            className={tab === key ? "active" : "secondary"}
            key={key}
            onClick={() => setTab(key)}
          >
            {label}
          </button>
        ))}
      </div>
      <div role="tabpanel" id="shop-panel" aria-labelledby={"shop-tab-" + tab}>
        {!loaded && <p role="status">Đang tải cửa hàng…</p>}
        {notice && <p role="status">{notice}</p>}
        {["heroes", "board-cosmetics", "piece-cosmetics"].includes(tab) && (
          <>
            <label>
              Tìm theo tên
              <input
                type="search"
                value={query}
                onChange={(e) => setQuery(e.target.value)}
              />
            </label>
            <div className="shop-list">
              {items
                ?.filter((h) =>
                  h.name
                    .toLocaleLowerCase("vi")
                    .includes(query.toLocaleLowerCase("vi")),
                )
                .map((item) => (
                  <article className="catalog-row" key={item.id}>
                    <div>
                      <strong>{item.name}</strong>
                      <small>
                        {tab === "heroes"
                          ? classNames[item.classCode] +
                            " · " +
                            item.setupPoints +
                            " SP"
                          : item.code}
                      </small>
                      <p>{item.trait?.description || item.trait?.name}</p>
                      {item.biography && (
                        <details>
                          <summary>Tiểu sử</summary>
                          <p>{item.biography}</p>
                        </details>
                      )}
                    </div>
                    <div className="actions">
                      {item.isOwned ? (
                        <>
                          <span className="owned">Đã sở hữu</span>
                          {tab !== "heroes" && (
                            <button
                              disabled={busy || selected === item.code}
                              onClick={() =>
                                act(async () => {
                                  await api(
                                    token,
                                    tab === "board-cosmetics"
                                      ? "/me/board-cosmetic"
                                      : "/me/piece-cosmetic",
                                    {
                                      method: "PUT",
                                      body: { code: item.code },
                                    },
                                  );
                                  setNotice("Đã trang bị " + item.name + ".");
                                })
                              }
                            >
                              {selected === item.code
                                ? "Đang trang bị"
                                : "Trang bị"}
                            </button>
                          )}
                        </>
                      ) : (
                        <button
                          disabled={busy}
                          onClick={() => purchase(tab, item)}
                        >
                          Mua · {money(item.coinPrice)} Xu
                        </button>
                      )}
                    </div>
                  </article>
                ))}
            </div>
          </>
        )}
        {tab === "owned" && (
          <>
            <p>
              {owned.length} Hero đã sở hữu. Bàn cờ/bộ quân nằm ở tab tương ứng.
            </p>
            {owned.map((item) => (
              <div key={item.heroId} className="catalog-row">
                <strong>{item.heroName || item.heroCode || item.heroId}</strong>
                <small>
                  {item.acquiredVia} ·{" "}
                  {new Date(item.acquiredAt).toLocaleString("vi-VN")}
                </small>
              </div>
            ))}
          </>
        )}
        {tab === "history" && (
          <>
            <p>Lịch sử mua Hero do API hiện có cung cấp.</p>
            {history.length ? (
              history.map((item) => (
                <div key={item.id} className="catalog-row">
                  <strong>
                    {heroes.find((h) => h.id === item.heroId)?.name ||
                      item.heroCode ||
                      item.heroId}
                  </strong>
                  <span>{money(item.amount)} Xu</span>
                  <small>
                    {new Date(item.createdAt).toLocaleString("vi-VN")}
                  </small>
                </div>
              ))
            ) : (
              <p>Chưa có giao dịch mua Hero.</p>
            )}
          </>
        )}
        {tab === "gift" && (
          <form
            onSubmit={(e) => {
              e.preventDefault();
              act(async () => {
                setReceipt(
                  await api(token, "/gift-codes/redeem", {
                    method: "POST",
                    body: { code: code.trim() },
                  }),
                );
                setCode("");
              });
            }}
          >
            <label>
              Mã quà tặng
              <input
                maxLength={64}
                autoComplete="off"
                value={code}
                onChange={(e) => setCode(e.target.value)}
              />
            </label>
            <button disabled={busy || !code.trim()}>Đổi mã</button>
            {receipt && (
              <div role="status">
                <p>
                  Đã đổi {receipt.code}. Số dư: {money(receipt.coinBalance)} Xu.
                </p>
                {receipt.rewards && (
                  <>
                    <p>Nhận {money(receipt.rewards.coinAmount)} Xu.</p>
                    <ul>
                      {receipt.rewards.heroes.map((h) => (
                        <li key={h.heroId}>
                          {h.heroName}
                          {receipt.rewards.skippedHeroIds?.includes(h.heroId)
                            ? " · đã sở hữu"
                            : ""}
                        </li>
                      ))}
                    </ul>
                  </>
                )}
              </div>
            )}
          </form>
        )}
      </div>
    </section>
  );
}
