(() => {
  // Read only rendered UI. Never access cookies, tokens, private APIs, or chat messages.
  if (location.origin !== 'https://chatgpt.com') return { state: 'signIn', chats: [], path: '' };
  const visible = e => !!e && !!e.getClientRects().length;
  const hasVisible = selector => [...document.querySelectorAll(selector)].some(visible);
  const login = hasVisible('[data-testid="login-button"], [data-testid="signup-button"], a[href^="/auth/login"]') ||
    [...document.querySelectorAll('button, a, [role="button"]')].some(e => visible(e) &&
      /^(log in|sign in|sign up|войти|зарегистрироваться)$/i.test((e.innerText || e.getAttribute('aria-label') || '').trim()));
  const verification = hasVisible('#challenge-running, #challenge-stage, iframe[src*="challenges.cloudflare.com"]') ||
    /just a moment|verify you are human|checking your browser/i.test(document.title);
  const account = hasVisible('[data-testid="accounts-profile-button"], [data-testid="profile-button"], button[aria-label="Open profile menu"], button[aria-label="Открыть меню профиля"]');
  // Current home/thread composers share the semantic form used by the transport.
  // Prefer a usable rendered editor; a hidden legacy textarea may coexist with it.
  const editor = [...document.querySelectorAll('form[data-composer-placement] [role="textbox"][contenteditable="true"], #prompt-textarea')]
    .find(e => visible(e) && !e.disabled && !e.readOnly && e.getAttribute('aria-disabled') !== 'true' &&
      (e.getAttribute('contenteditable') === 'true' || e instanceof HTMLTextAreaElement));
  const composer = !!editor;
  const maxChatTitleChars = 200;
  const chats = [];
  const seen = new Set();
  for (const link of document.querySelectorAll('nav a[href], aside a[href], [data-testid="sidebar"] a[href]')) {
    const url = new URL(link.href, location.origin);
    const match = url.pathname.match(/^\/c\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\/?$/i);
    if (url.origin !== location.origin || !match || seen.has(match[1].toLowerCase())) continue;
    seen.add(match[1].toLowerCase());
    chats.push({ id: match[1].toLowerCase(), title: (link.innerText || link.textContent || 'Untitled chat').trim().slice(0, maxChatTitleChars) });
  }
  const unavailable = hasVisible('[data-testid="conversation-not-found"], [data-testid="error-page"]') ||
    [...document.querySelectorAll('[role="alert"]')].some(e => visible(e) && /unable to load conversation|conversation not found|не удалось загрузить беседу/i.test(e.innerText));
  const draft = !!(editor?.innerText || editor?.value || '').trim() ||
    [...document.querySelectorAll('input[type="file"]')].some(e => e.files?.length > 0) ||
    !!editor?.closest('form')?.querySelector('img');
  return { state: verification ? 'verification' : login ? 'signIn' : unavailable ? 'unavailable' : account && composer ? 'signedIn' : 'loading',
    chats, path: location.pathname, draft };
})();
