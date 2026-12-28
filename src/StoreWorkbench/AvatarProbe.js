(() => {
  const platform = __BCH_PLATFORM__;
  // Verified merchant-header/store-card locations, scoped by platform rather than generic user portraits.
  const verified = {
    pdd: '.mms-header__user-info .user-info-top .avatar img',
    taobao: '.user-area-pop-up-panel img[class*="icon--"]',
    tmall: '.user-area-pop-up-panel img[class*="icon--"]',
    jd: '.shop-base img.shop-base__img',
    douyin: '[class*="headerShopName"] [class*="avatar"] img',
    weixin: '.header-v2 .btn-wrp img.rounded-full',
    kuaishou: '.kwaishop_seller_main_pc_header .seller-main-avatar-image img'
  };
  const attrs = el => [el.id, el.className && typeof el.className === 'string' ? el.className : '',
    el.getAttribute('alt'), el.getAttribute('title'), el.getAttribute('data-testid'), el.getAttribute('data-e2e')].filter(Boolean).join(' ').toLowerCase();
  const normal = s => s.replace(/[\s_-]/g, '');
  const shop = /shop|store|店铺/;
  const avatar = /avatar|logo|headimg|headimage|头像|图标|标识/;
  const strong = /(?:shop|store).{0,20}(?:avatar|logo|headimg|headimage)|(?:avatar|logo|headimg|headimage).{0,20}(?:shop|store)|店铺.{0,8}(?:头像|logo|标识|图标)/i;
  const candidates = [];
  for (const el of Array.from(document.querySelectorAll('img,[style*="background-image"],[class*="avatar"],[class*="Avatar"],[class*="logo"],[class*="Logo"],[class*="headimg"]')).slice(0, 1200)) {
    const r = el.getBoundingClientRect(), style = getComputedStyle(el);
    const exact = verified[platform] && el.matches(verified[platform]);
    if (style.display === 'none' || style.visibility === 'hidden' || Number(style.opacity) === 0 || r.width < 20 || r.height < 20 || r.width > 180 || r.height > 180 || r.width/r.height > 1.35 || r.height/r.width > 1.35) continue;
    if (r.bottom <= 0 || r.right <= 0 || r.left >= innerWidth || r.top >= innerHeight || (!exact && !(r.top < 130 || (r.top < 360 && r.left < 380)))) continue;
    if (el.closest('[role="option"],[role="menu"],[role="listbox"]')) continue;
    const own = normal(attrs(el));
    if (platform === 'jd' && /shopmenuaccount/.test(own)) continue;
    if (/qrcode|captcha|verifycode|二维码|验证码/.test(own)) continue;
    let chain = own, score = exact ? 150 : strong.test(own) ? 110 : 0, parent = el.parentElement;
    for (let depth = 0; parent && depth < 3; depth++, parent = parent.parentElement) {
      const hint = normal(attrs(parent));
      if (/product|goods|sku|recommend|商品|二维码|验证码/.test(hint)) { score = -100; break; }
      chain += ' ' + hint;
      if (strong.test(hint)) score = Math.max(score, 100-depth*3);
      if (shop.test(chain) && avatar.test(chain)) score = Math.max(score, 90-depth*3);
    }
    if (score < 80) continue;
    let url = '';
    if (el instanceof HTMLImageElement) {
      if (!el.complete || el.naturalWidth < 20 || el.naturalHeight < 20) continue;
      url = el.currentSrc || el.src;
    } else {
      const match = getComputedStyle(el).backgroundImage.match(/^url\(["']?(.*?)["']?\)$/);
      if (match) url = new URL(match[1], location.href).href;
    }
    if (!url || /qrcode|captcha|verifycode/i.test(url)) continue;
    let png = null;
    if (el instanceof HTMLImageElement) {
      try {
        const canvas = document.createElement('canvas'); canvas.width = canvas.height = 128;
        canvas.getContext('2d').drawImage(el, 0, 0, 128, 128);
        png = canvas.toDataURL('image/png');
      } catch (_) { /* Cross-origin images are fetched separately after an origin/CDN check. */ }
    }
    candidates.push({url, png, score});
  }
  candidates.sort((a,b) => b.score-a.score);
  if (!candidates.length) return {reason:'not-found'};
  const top = candidates[0];
  if (candidates.some(c => c.url !== top.url && c.score >= top.score-12)) return {reason:'ambiguous'};
  return {reason:'found', url:top.url, png:top.png};
})()
