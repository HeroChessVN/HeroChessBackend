export const clientVersion = '2.0.0';
let sessionReader = () => null, sessionWriter = () => {}, refreshing;
export function configureSession(read,write) { sessionReader=read;sessionWriter=write; }
export async function api(token, path, options = {}, retry = true) {
  const current=sessionReader();
  if(token && current?.accessToken) token=current.accessToken;
  const headers = { 'X-HeroChess-Capabilities':'army-v2', 'X-HeroChess-Client-Version':clientVersion, ...options.headers, ...(token ? { Authorization: `Bearer ${token}` } : {}) };
  // FormData (tải ảnh) phải để trình duyệt tự đặt Content-Type, không stringify.
  const isForm = typeof FormData !== 'undefined' && options.body instanceof FormData;
  const body = isForm || typeof options.body === 'string' ? options.body : options.body ? JSON.stringify(options.body) : options.body;
  if (body && !isForm) headers['Content-Type'] = 'application/json';
  const response = await fetch(`/api/v1${path}`, { ...options, headers, body });
  const data = response.status === 204 ? null : await response.json().catch(() => null);
  if(response.status===401 && token && !path.startsWith('/auth/') && retry && sessionReader()?.refreshToken){
    const previous=sessionReader();
    refreshing??=api(null,'/auth/refresh',{method:'POST',body:{refreshToken:previous.refreshToken}},false).then(next=>{
      if(sessionReader()?.refreshToken===previous.refreshToken) sessionWriter(next);
      return next;
    }).catch(error=>{if(sessionReader()?.refreshToken===previous.refreshToken)sessionWriter(null);error.status=401;throw error;}).finally(()=>{refreshing=null;});
    await refreshing;
    if(!sessionReader()) throw new Error('Phiên đã kết thúc. Hãy đăng nhập lại.');
    return api(sessionReader().accessToken,path,options,false);
  }
  if (!response.ok) {
    const error = new Error(data?.message || data?.title || `${response.status} ${response.statusText}`);
    error.status = response.status;
    error.code = data?.code;
    error.details = data?.details || data?.errors;
    const retryAfter = response.headers.get('Retry-After');
    if (retryAfter != null) error.retryAfterMs = Math.max(0, /^\d+$/.test(retryAfter.trim())
      ? Number(retryAfter) * 1000 : Date.parse(retryAfter) - Date.now()) || 0;
    throw error;
  }
  return data;
}

export function skillTarget(key, point, targetPieceId = null) {
  if (key === 'thanh' || key === 'rao') return point && { position: point };
  if (key === 'khien') return targetPieceId && { pieceId: targetPieceId };
  return null;
}

// canPlaceStructure: ô trống cho Thành/Rào. Cùng luật với server (SkillPlacement):
// ô đang có quân, Cọc, Thành, Rào hoặc bẫy Bạch Đằng thì không đặt được — không phe nào đặt chồng.
export function canPlaceStructure(side, x, y, piece, obstacles, snares = []) {
  return (side === 'red' ? y <= 4 : side === 'black' && y >= 5) && !piece &&
    !obstacles.some(item => item.position?.x === x && item.position?.y === y) &&
    !snares.some(item => item.position?.x === x && item.position?.y === y);
}

export const pollRetryDelay = status => status >= 500 ? 10000 : 3000;
