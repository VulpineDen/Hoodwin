(action => {
  const site = location.origin === 'https://chatgpt.com';
  if (!site && location.origin !== 'https://auth.openai.com') return 'waiting';
  const { visible, enabled, matching, unique, inUi } = dom;
  const page = location.pathname.replace(/\/$/, '') || '/';
  const logoutPaths = site ? ['/auth/logout'] : ['/logout', '/log-out'];
  const logoutId = '[data-testid="log-out-menu-item"], [data-testid="logout-menu-item"], [data-testid="log-out-menuitem"]';
  const confirmButton = '[data-testid="logout-confirm-button"], [data-testid="log-out-confirm-button"]';
  const confirmDialog = '[data-testid="logout-confirm-dialog"], [data-testid="log-out-confirm-dialog"]';
  const dismiss = '[data-testid="logout-cancel-button"], [data-testid="log-out-cancel-button"], button[formmethod="dialog"]';
  const alternateScope = '[name="all"], [name="scope"], [name="all_accounts"], [name="all_sessions"]';
  const modal = '[role="alertdialog"], [role="dialog"], dialog[open]';
  const first = selector => matching(document, selector)[0];
  if (dom.challenge()) return 'verification';
  if (/(?:^|\/)error(?:\/|$)/.test(page)) return 'error';
  const loginPage = site ? page === '/auth/login' : ['/log-in', '/login', '/u/login/identifier'].includes(page);
  if (loginPage && first('input[type="email"], input[autocomplete~="username"]')) return 'guest';
  const profile = site ? dom.accountControl() : null;
  if (site && page === '/' && !profile && (dom.guestControl() || dom.guestComposer())) return 'guest';

  if (action === 'confirm') {
    const dedicatedPage = logoutPaths.includes(page) && !profile && !first('#prompt-textarea, [data-message-author-role]');
    const knownDialogs = matching(document, confirmDialog, node => visible(node) && inUi(node));
    const dialogs = matching(document, modal, node => visible(node) && inUi(node));
    if (knownDialogs.length > 1 || dialogs.length > 1) return 'unknownConfirmation';
    const area = knownDialogs[0] || dialogs[0] || (dedicatedPage ? document.body : null);
    if (area) {
      if (matching(area, 'input:not([type="hidden"]):not([type="submit"]), select, [role="radio"], [role="checkbox"], [role="option"], [data-testid="logout-all-accounts"], [data-testid="logout-account-picker"]').length)
        return 'accountChoice';
      const buttons = matching(area, 'button, [role="button"], input[type="submit"]', node => visible(node) && inUi(node));
      const currentSessionForm = form => {
        const url = new URL(form.action);
        return visible(form) && url.origin === location.origin && logoutPaths.includes(url.pathname.replace(/\/$/, '')) &&
          !url.username && !url.password && !url.search && !url.hash && !form.querySelector(alternateScope);
      };
      const formSelector = 'form[method="post"][action]';
      const matchingForms = matching(area, formSelector, currentSessionForm);
      if (area.matches(formSelector) && currentSessionForm(area))
        matchingForms.push(area);
      const confirm = unique(buttons.filter(node =>
        ((knownDialogs.length || dedicatedPage) && node.matches(confirmButton)) ||
        (matchingForms.length === 1 && node.form === matchingForms[0] && node.type === 'submit' && !node.hasAttribute('formaction'))));
      if (confirm && buttons.every(node => node === confirm || node.matches(dismiss))) {
        if (!enabled(confirm)) return 'waiting';
        confirm.click();
        return 'confirmed';
      }
      // The logout route can return an empty document and navigate to the guest
      // home only after its client scripts run. DOM readiness alone is not a dialog.
      if (buttons.length && (area !== document.body || matchingForms.length)) return 'unknownConfirmation';
    }
  }
  if (!site || page !== '/' || ['confirm', 'observe', 'verify'].includes(action)) return profile ? 'account' : 'waiting';

  // Prefer the menu identified by the profile trigger. A unique visible menu
  // also supports known profile controls whose popover has no ARIA relationship.
  const menuId = profile?.getAttribute('aria-controls');
  const controlled = menuId ? document.getElementById(menuId) : null;
  const menu = visible(controlled) ? controlled : unique(matching(document,
    '[role="menu"], [popover]:popover-open', node => visible(node) && inUi(node)));
  if (profile && menu) {
    const item = unique(matching(menu, logoutId + ', a[href]',
      node => visible(node) && enabled(node) && inUi(node) &&
        (node.matches('a[href]') ? dom.authLink(node, logoutPaths) : node.matches(logoutId))));
    if (item) { item.click(); return 'logoutSelected'; }
  }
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
