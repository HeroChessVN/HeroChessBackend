"use strict";

const outcome = new URLSearchParams(window.location.search).get("status");
const success = outcome === "success";
document.getElementById("heading").textContent = success ? "Email đã được xác nhận" : "Chưa thể xác nhận email";
document.getElementById("result").textContent = success
  ? "Email đã được xác nhận thành công. Bạn có thể quay lại HeroChess để đăng nhập."
  : outcome === "invalid"
    ? "Liên kết xác nhận đã hết hạn hoặc không hợp lệ. Vui lòng quay lại game và chọn “Gửi lại email xác nhận”."
    : "Chưa thể xác nhận email lúc này. Vui lòng mở lại liên kết trong email để thử lại sau.";
document.getElementById("next-step").textContent = success
  ? "Bạn có thể đóng trang này và quay lại HeroChess."
  : "Nếu bạn đã xác nhận email trước đó, hãy thử đăng nhập trong game. Nếu vẫn chưa được xác nhận, hãy yêu cầu email mới.";
