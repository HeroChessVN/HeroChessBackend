import React, { useState } from "react";
import { api } from "./api.js";
export function AccountAccess({ onLogin, onError }) {
  const [mode, setMode] = useState("login"),
    [email, setEmail] = useState(""),
    [password, setPassword] = useState(""),
    [resetCode, setResetCode] = useState(""),
    [busy, setBusy] = useState(false),
    [notice, setNotice] = useState("");
  async function submit(e) {
    e.preventDefault();
    setBusy(true);
    setNotice("");
    onError(null);
    try {
      const body = { email: email.trim(), password };
      if (mode === "register") {
        await api(null, "/auth/register", { method: "POST", body });
        setMode("login");
        setNotice(
          "Đã tạo tài khoản. Nếu server yêu cầu xác minh email, mở liên kết trong hộp thư trước khi đăng nhập.",
        );
      } else if (mode === "login")
        onLogin(
          await api(null, "/auth/login?useCookies=false", {
            method: "POST",
            body,
          }),
        );
      else {
        await api(
          null,
          "/auth/" +
            {
              resend: "resendConfirmationEmail",
              forgot: "forgotPassword",
              reset: "resetPassword",
            }[mode],
          {
            method: "POST",
            body:
              mode === "reset"
                ? { email: email.trim(), resetCode, newPassword: password }
                : { email: email.trim() },
          },
        );
        setNotice(
          mode === "reset"
            ? "Đã đặt lại mật khẩu. Hãy đăng nhập."
            : "Nếu địa chỉ hợp lệ, server sẽ gửi thư. Kiểm tra hộp thư và thư rác.",
        );
      }
    } catch (e) {
      onError(e);
    } finally {
      setBusy(false);
    }
  }
  return (
    <>
      <h1>
        {
          {
            login: "Đăng nhập",
            register: "Tạo tài khoản",
            resend: "Gửi lại xác minh",
            forgot: "Quên mật khẩu",
            reset: "Đặt lại mật khẩu",
          }[mode]
        }
      </h1>
      <p>Hero Chess · Bản test 2D, dùng API và luật thật.</p>
      <form onSubmit={submit}>
        <label>
          Email
          <input
            required
            type="email"
            autoComplete="email"
            value={email}
            onChange={(e) => setEmail(e.target.value)}
          />
        </label>
        {["login", "register", "reset"].includes(mode) && (
          <label>
            {mode === "reset" ? "Mật khẩu mới" : "Mật khẩu"}
            <input
              required
              type="password"
              autoComplete={
                mode === "login" ? "current-password" : "new-password"
              }
              value={password}
              onChange={(e) => setPassword(e.target.value)}
            />
          </label>
        )}
        {mode === "reset" && (
          <label>
            Mã đặt lại trong email
            <input
              required
              value={resetCode}
              onChange={(e) => setResetCode(e.target.value)}
            />
          </label>
        )}
        <button disabled={busy}>{busy ? "Đang xử lý…" : "Tiếp tục"}</button>
      </form>
      {notice && <p role="status">{notice}</p>}
      <div className="actions auth-links">
        {[
          ["login", "Đăng nhập"],
          ["register", "Đăng ký"],
          ["resend", "Xác minh email"],
          ["forgot", "Quên mật khẩu"],
          ["reset", "Có mã đặt lại"],
        ]
          .filter(([key]) => key !== mode)
          .map(([key, label]) => (
            <button
              className="secondary"
              key={key}
              disabled={busy}
              onClick={() => {
                setMode(key);
                setNotice("");
                onError(null);
              }}
            >
              {label}
            </button>
          ))}
      </div>
    </>
  );
}
export function AccountSettings({ token, onError }) {
  const [oldPassword, setOld] = useState(""),
    [newPassword, setNew] = useState(""),
    [busy, setBusy] = useState(false),
    [notice, setNotice] = useState("");
  return (
    <section className="card">
      <h1>Bảo mật tài khoản</h1>
      <form
        onSubmit={async (e) => {
          e.preventDefault();
          setBusy(true);
          onError(null);
          try {
            await api(token, "/auth/manage/info", {
              method: "POST",
              body: { oldPassword, newPassword },
            });
            setOld("");
            setNew("");
            setNotice(
              "Đã đổi mật khẩu. Những phiên cũ có thể yêu cầu đăng nhập lại.",
            );
          } catch (e) {
            onError(e);
          } finally {
            setBusy(false);
          }
        }}
      >
        <label>
          Mật khẩu hiện tại
          <input
            required
            type="password"
            autoComplete="current-password"
            value={oldPassword}
            onChange={(e) => setOld(e.target.value)}
          />
        </label>
        <label>
          Mật khẩu mới
          <input
            required
            type="password"
            autoComplete="new-password"
            value={newPassword}
            onChange={(e) => setNew(e.target.value)}
          />
        </label>
        <button disabled={busy}>Đổi mật khẩu</button>
      </form>
      {notice && <p role="status">{notice}</p>}
    </section>
  );
}
export function ReleaseNotes({ token, release, onError }) {
  const [items, setItems] = useState(null);
  React.useEffect(() => {
    let live = true;
    api(token, "/game-releases/changelog")
      .then((x) => live && setItems(x))
      .catch((e) => live && onError(e));
    return () => {
      live = false;
    };
  }, [token, release?.id]);
  return (
    <section className="card">
      <h1>Luật & cập nhật</h1>
      {release ? (
        <>
          <h2>Đang áp dụng: {release.version}</h2>
          <dl className="config-list">
            {Object.entries(release.configuration).map(([key, value]) => (
              <React.Fragment key={key}>
                <dt>
                  {{
                    setupBudget: "SP đội hình",
                    heroSpMaximum: "SP tối đa mỗi Hero",
                    turnSeconds: "Giây mỗi lượt",
                    actionLimit: "Giới hạn hành động",
                    queueSeconds: "Giây chờ ghép",
                    selectionSeconds: "Giây chọn đội",
                    eloWindow: "Chênh Elo ghép trận",
                    eloKFactor: "Hệ số K",
                    winnerCoinReward: "Xu thưởng thắng",
                    drawCoinReward: "Xu thưởng hòa",
                  }[key] || key}
                </dt>
                <dd>{value}</dd>
              </React.Fragment>
            ))}
          </dl>
        </>
      ) : (
        <p>Chưa phát hành Army v2; server đang dùng bộ luật cũ.</p>
      )}
      {items?.map((item) => (
        <article key={item.id} className="release-note">
          <h2>
            {item.version} · {item.changelogTitle}
          </h2>
          <small>{new Date(item.publishedAt).toLocaleString("vi-VN")}</small>
          <p className="plain-text">{item.changelogBody}</p>
        </article>
      ))}
    </section>
  );
}
