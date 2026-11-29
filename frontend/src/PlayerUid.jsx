import React, { useState } from 'react';

export default function PlayerUid({ uid }) {
  const [message, setMessage] = useState('');
  if (!uid) return null;
  async function copy() {
    try { await navigator.clipboard.writeText(uid); setMessage('Đã sao chép'); }
    catch { setMessage('Không sao chép được. Hãy chọn UID để sao chép thủ công.'); }
  }
  return <div className="actions"><span>UID: <code>{uid}</code></span>
    <button type="button" className="secondary" onClick={copy}>Sao chép UID</button>
    <small role="status">{message}</small></div>;
}
