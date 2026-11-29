"use strict";
(() => {
  const parameters = new URLSearchParams(window.location.hash.slice(1));
  const email = parameters.get("email");
  const code = parameters.get("code");
  history.replaceState(null, "", window.location.pathname);
  const form = document.getElementById("reset-form");
  const button = document.getElementById("submit");
  const result = document.getElementById("result");
  if (!email || !code) {
    form.hidden = true;
    result.textContent = "Liên kết không hợp lệ. Hãy yêu cầu gửi lại email từ mục Quên mật khẩu trong game.";
    return;
  }
  form.addEventListener("submit", async event => {
    event.preventDefault();
    const password = document.getElementById("password").value;
    if (password !== document.getElementById("confirm").value) {
      result.textContent = "Hai mật khẩu chưa khớp.";
      return;
    }
    if (password.length < 8 || !/[a-z]/.test(password) || !/[A-Z]/.test(password) || !/[0-9]/.test(password)) {
      result.textContent = "Mật khẩu cần ít nhất 8 ký tự, có chữ hoa, chữ thường và chữ số.";
      return;
    }
    button.disabled = true;
    result.textContent = "Đang lưu…";
    try {
      const response = await fetch("/api/v1/auth/resetPassword", {
        method: "POST", credentials: "omit", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ email, resetCode: code, newPassword: password })
      });
      if (response.ok) {
        form.reset(); form.hidden = true;
        result.textContent = "Đã đổi mật khẩu. Bạn có thể quay lại HeroChess và đăng nhập bằng mật khẩu mới.";
      } else {
        result.textContent = response.status === 429
          ? "Bạn thao tác quá nhanh. Vui lòng chờ rồi thử lại."
          : "Chưa đổi được mật khẩu. Liên kết có thể đã hết hạn hoặc đã sử dụng. Hãy yêu cầu email mới trong game.";
      }
    } catch {
      result.textContent = "Không kết nối được máy chủ. Vui lòng kiểm tra mạng rồi thử lại.";
    } finally { button.disabled = false; }
  });
})();
