(action => {
  const site = location.origin === 'https://chatgpt.com';
  if (!site && location.origin !== 'https://auth.openai.com') return 'waiting';
  const visible = node => node.getClientRects().length && getComputedStyle(node).visibility !== 'hidden';
  const controls = (selector, root = document) => [...root.querySelectorAll(selector)].filter(visible);
  const first = selector => controls(selector)[0];
  const label = node => (node.getAttribute('aria-label') || node.innerText || '').trim();
  const logout = /^(log\s?out|sign out|выйти)$/i;
  const enabled = node => !node.disabled && node.getAttribute('aria-disabled') !== 'true';
  const page = location.pathname;
  if (first('#challenge-stage, #challenge-running, iframe[src*="challenges.cloudflare.com"]') ||
      /just a moment|verify you are human/i.test(document.title)) return 'verification';
  if (/(?:^|\/)error(?:\/|$)/.test(page)) return 'error';
  const loginPage = site ? /^\/auth\/login\/?$/.test(page) : /^\/(?:log-in|login|u\/login\/identifier)(?:\/|$)/.test(page);
  if (loginPage && first('input[type="email"], input[autocomplete~="username"]')) return 'guest';
  const profile = site && first('[data-testid="accounts-profile-button"], [data-testid="profile-button"], button[aria-label="Open profile menu"], button[aria-label="Открыть меню профиля"]');
  if (site && page === '/' && !profile) {
    if (first('[data-testid="login-button"], [data-testid="signup-button"], a[href^="/auth/login"], a[href="https://chatgpt.com/auth/login"]')) return 'guest';
    const guestHeader = controls('header, [role="banner"], nav').some(region =>
      !region.closest('aside, [data-testid*="sidebar"], [data-message-author-role], article') && !region.querySelector('a[href^="/c/"]') &&
      controls('button, [role="button"], a[href="/auth/login"], a[href="/auth/signup"]', region)
        .some(node => /^(log in|sign in|sign up|войти|зарегистрироваться)$/i.test(label(node))));
    if (guestHeader) return 'guest';
  }

  if (action === 'confirm') {
    const logoutPage = /\/(?:logout|log-out)\/?$/.test(page) && !profile && !first('#prompt-textarea, [data-message-author-role]');
    const dialog = first('[role="alertdialog"], [role="dialog"], dialog[open]') ||
      (logoutPage && (first('main, form') || document.body));
    if (dialog) {
      const buttons = controls('button, [role="button"], input[type="submit"]', dialog);
      const name = node => label(node) || node.value || '';
      const submit = buttons.filter(node => logout.test(name(node)));
      // Only a plain current-session confirmation is automatic. A selection might target another account.
      if (controls('input:not([type="hidden"]):not([type="submit"]), select, [role="radio"], [role="checkbox"], [role="option"]', dialog).length ||
          /(?:all|both|other) (?:other )?(accounts|sessions|devices)|everywhere|(?:choose|select) (?:an? |the )?account|всех (?:аккаунт|устройств|сеанс)|все (?:аккаунты|сеансы)|выберите (?:аккаунт|уч[её]тную запись)/i.test(dialog.innerText))
        return 'accountChoice';
      if (submit.length === 1 && buttons.every(node => node === submit[0] || /^(cancel|close|back|отмена|закрыть|назад)$/i.test(name(node)))) {
        if (!enabled(submit[0])) return 'waiting';
        submit[0].click();
        return 'confirmed';
      }
      if (buttons.length && submit.length) return 'unknownConfirmation';
    }
  }
  if (!site || page !== '/' || ['confirm', 'observe', 'verify'].includes(action)) return profile ? 'account' : 'waiting';

  // Profile menus can be rendered in a portal or a popover without role="menu".
  const menu = first('[role="menu"], [data-radix-popper-content-wrapper], [popover]:popover-open') ||
    (profile && document.getElementById(profile.getAttribute('aria-controls')));
  const candidates = controls('[role="menuitem"], [data-testid="log-out-menu-item"], [data-testid="logout-menu-item"], [data-testid="log-out-menuitem"], a[href="/auth/logout"]');
  if (menu) candidates.push(...controls('button, a, [role="button"]', menu));
  const item = candidates.find(node => !node.closest('[data-message-author-role], article, [data-turn-key]') &&
    enabled(node) && logout.test(label(node)));
  if (item) { item.click(); return 'logoutSelected'; }
  if (profile && enabled(profile) && profile.getAttribute('aria-expanded') !== 'true') {
    if (action === 'openMenu') { profile.click(); return 'menuPressed'; }
    if (action === 'activateMenu') {
      // Some dropdowns listen for primary pointer-down rather than click.
      const mouse = { pointerType: 'mouse', isPrimary: true, button: 0, bubbles: true, cancelable: true };
      profile.dispatchEvent(new PointerEvent('pointerdown', { ...mouse, buttons: 1 }));
      profile.dispatchEvent(new PointerEvent('pointerup', mouse));
      return 'menuActivated';
    }
  }
  return action === 'activateMenu' ? 'menuActivated' : profile ? 'account' : 'waiting';
})
