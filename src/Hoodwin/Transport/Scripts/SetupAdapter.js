(metadataOnly => {
  // Read only rendered UI. Never access cookies, tokens, private APIs, or chat messages.
  const { visible, inUi } = dom;
  const accountPage = location.origin === 'https://auth.openai.com' ||
    (location.origin === 'https://chatgpt.com' && location.pathname.startsWith('/auth/'));
  if (metadataOnly && accountPage) {
    const error = [...document.querySelectorAll('[role="alert"], [data-testid="error-message"]')]
      .find(node => visible(node) && node.textContent.trim());
    if (error || /(?:^|\/)error(?:\/|$)/.test(location.pathname)) {
      const maxSignInErrorChars = 240;
      return { state: 'authError', chats: [], path: '', errorMessage:
        error?.innerText?.trim().slice(0, maxSignInErrorChars) || 'The provider reported a sign-in error.' };
    }
  }
  if (location.origin !== 'https://chatgpt.com') return { state: 'signIn', chats: [], path: '' };
  const hasVisible = selector => [...document.querySelectorAll(selector)].some(visible);
  const verification = dom.challenge();
  const account = dom.accountControl();
  const login = !!dom.guestControl() || (!account && !!dom.guestComposer()) ||
    (accountPage && hasVisible('input[type="email"],input[type="password"],input[autocomplete~="username"]'));
  const editor = dom.editor();
  const maxChatTitleChars = 200;
  const chats = [];
  const seen = new Set();
  for (const link of document.querySelectorAll('nav a[href], aside a[href], [data-testid="sidebar"] a[href]')) {
    if (!inUi(link)) continue;
    const url = new URL(link.href, location.origin);
    const match = url.pathname.match(/^\/c\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\/?$/i);
    if (url.origin !== location.origin || !match || seen.has(match[1].toLowerCase())) continue;
    seen.add(match[1].toLowerCase());
    chats.push({ id: match[1].toLowerCase(), title: (link.innerText || link.textContent || '').trim().slice(0, maxChatTitleChars) || match[1].toLowerCase() });
  }
  const threadMarker = 'main [data-message-author-role], main [data-chatgpt-search-unit-key$=":user"], main [data-chatgpt-search-unit-key$=":assistant"]';
  const onThread = location.pathname.startsWith('/c/');
  const threadMounted = !!document.querySelector(threadMarker);
  const unavailable = dom.matching(document, '[data-testid="conversation-not-found"], [data-testid="error-page"]',
    node => visible(node) && inUi(node)).length > 0 || (onThread && !threadMounted &&
    dom.matching(document, 'body > [role="alert"], main > [role="alert"]', node => visible(node) &&
      inUi(node) && !node.closest('form, nav, [role="dialog"], [data-sonner-toast], [data-toast]')).length > 0);
  const state = verification ? 'verification' : login ? 'signIn' : unavailable ? 'unavailable' : account && editor ? 'signedIn' : 'loading';
  const snapshot = { state, chats, path: location.pathname, pageTitle: document.title.trim().slice(0, maxChatTitleChars) };
  if (metadataOnly && location.pathname === '/' && state === 'signIn') {
    snapshot.signInFormVisible = hasVisible('input[type="email"], input[type="password"], input[autocomplete~="username"], input[autocomplete~="one-time-code"], [data-testid="login-modal"]');
  }
  // A deleted thread can briefly show an authenticated composer at its old URL.
  snapshot.waitingForThread = state === 'signedIn' && onThread && !threadMounted;
  if (metadataOnly) return snapshot;
  const text = editor instanceof HTMLTextAreaElement ? editor.value : editor?.innerText || '';
  const attachment = [...document.querySelectorAll('input[type="file"]')].some(e => e.files?.length > 0) ||
    !!editor?.closest('form')?.querySelector('img');
  const draft = !!text.trim() || attachment;
  const id = !attachment && location.pathname === '/' && /^\[Hoodwin service ([a-f0-9]{32})\]/.exec(text.trim())?.[1];
  let serviceDraft;
  const possibleIntroduction = !attachment && location.pathname === '/' && text.trimStart().startsWith('This chat is dedicated to Hoodwin.');
  if (id || possibleIntroduction) {
    let snapshot = window.__hoodwinHomeDraft;
    if (!snapshot || snapshot.editor !== editor || snapshot.text !== text || snapshot.markup !== editor.innerHTML) {
      snapshot = window.__hoodwinHomeDraft = { key:crypto.randomUUID(), editor, text, markup:editor.innerHTML };
    }
    serviceDraft = { id:id || null, key:snapshot.key, text };
  } else delete window.__hoodwinHomeDraft;
  return { ...snapshot, draft, serviceDraft };
})
