(() => {
  const messageMarkers = '[data-message-author-role], [data-chatgpt-search-unit-key], [data-turn-key]';
  const messageBoundary = messageMarkers + ', article';
  const inertSelector = '[inert]';
  const editorSelector = 'form[data-composer-placement] [role="textbox"][contenteditable="true"]';
  const markdownRoot = '.markdown, [class^="MarkdownRoot-"], [class*=" MarkdownRoot-"]';
  const attachmentCards = '[data-testid^="file-thumbnail"], [data-testid="attachment-preview"], [data-testid="attachment-card"]';
  const uploadBusy = '[role="progressbar"], [aria-busy="true"]';
  const stopSelectors = ['[data-testid="stop-button"]', '#composer-stop-button'];
  const actionPanel = '.turn-action-controls, [data-testid="turn-action-controls"], [role="toolbar"]';
  const panelSelectors = actionPanel.split(', ');
  const textCompletionSelectors = ['[data-testid="copy-turn-action-button"]', ...panelSelectors];
  const imageCompletionSelectors = ['[data-testid="copy-image-button"]', '[data-testid="copy-image-action-button"]', ...panelSelectors];
  const controls = 'button, [role="button"], a[href]';

  const rendered = node => !!node && node.getClientRects().length > 0 && !node.closest('[hidden], [inert], [aria-hidden="true"]');
  const visible = node => rendered(node) && getComputedStyle(node).visibility === 'visible';
  const ariaDisabled = node => node.getAttribute('aria-disabled') === 'true';
  const enabled = node => !node.disabled && !ariaDisabled(node) && !node.closest(inertSelector);
  const matching = (root, selector, predicate = visible) => [...root.querySelectorAll(selector)].filter(predicate);
  const unique = items => items.length === 1 ? items[0] : null;
  const inUi = node => !node.closest(messageBoundary);
  const following = (first, next) => !first.contains(next) &&
    !!(first.compareDocumentPosition(next) & Node.DOCUMENT_POSITION_FOLLOWING);

  function editor() {
    const usable = node => visible(node) && inUi(node) && enabled(node) && !node.readOnly &&
      (node.getAttribute('contenteditable') === 'true' || node instanceof HTMLTextAreaElement);
    const current = matching(document, editorSelector, usable);
    return unique(current.length ? current : matching(document, '#prompt-textarea', usable));
  }

  function sendControl(form) {
    const marked = matching(form, '[data-testid="send-button"], #composer-submit-button[type="submit"]');
    if (marked.length) return unique(marked.filter(node => node.matches(controls) && !node.matches(stopSelectors.join(', '))));
    return unique(matching(form, 'button[type="submit"], input[type="submit"]',
      node => visible(node) && node.form === form && !node.matches(stopSelectors.join(', '))));
  }

  function fileInput(form, mime = 'image/png', trace = false) {
    const maxTracedUploadFields = 16;
    const local = [...form.querySelectorAll('input[type="file"]')];
    const inputs = local.length ? local : [...document.querySelectorAll('input[type="file"]')];
    const candidates = inputs.filter(node => !node.hasAttribute('capture') && enabled(node) &&
      (!node.form || node.form === form) && !node.closest(messageBoundary));
    const extension = mime === 'image/jpeg' ? ['.jpg', '.jpeg'] : ['.png'];
    const accepts = value => value === mime || value === 'image/*' || extension.includes(value);
    const imageType = value => /^(?:image\/[^, ]+|\.(?:png|jpe?g|webp|gif|bmp|heic|avif))$/i.test(value);
    const entries = candidates.map(node => ({ node, types:node.accept.toLowerCase().split(',').map(value => value.trim()).filter(Boolean) }));
    const compatible = entries.filter(entry => entry.types.some(accepts));
    const photoOnly = compatible.filter(entry => entry.types.every(imageType));
    // ChatGPT can render camera, photo, photo/video and generic upload inputs together.
    // When the MIME matches, prefer the unique picker dedicated to photos.
    const generic = entries.filter(entry => !entry.types.length || entry.types.includes('*/*'));
    const preferred = photoOnly.length ? photoOnly : compatible.length ? compatible : generic;
    const input = unique(preferred)?.node;
    if (!trace) return { input };
    return {
      input,
      evidence: {
        mime: mime === 'image/png' ? 'png' : mime === 'image/jpeg' ? 'jpeg' : 'other',
        result: preferred.length > 1 ? 'ambiguous' : preferred.length === 1 ? 'selected' : 'missing',
        local: local.length, total: inputs.length, eligible: candidates.length,
        photoOnly: photoOnly.length, compatible: compatible.length, generic: generic.length,
        fields: inputs.slice(0, maxTracedUploadFields).map(node => ({
          capture: node.hasAttribute('capture'),
          disabled: node.disabled,
          ariaDisabled: ariaDisabled(node),
          inert: !!node.closest(inertSelector),
          formOwner: !node.form ? 'none' : node.form === form ? 'active' : 'other',
          messageMarker: !!node.closest(messageMarkers),
          article: !!node.closest('article')
        }))
      }
    };
  }

  function removeControls(form) {
    return matching(form, 'button, [role="button"]').filter(node => {
      if (/^(?:remove-(?:attachment|file|image))(?:-button)?$/.test(node.dataset.testid || '')) return true;
      const card = node.closest(attachmentCards);
      const preview = card && unique(matching(card, 'img'));
      return !!preview && node.matches('button[type="button"]:not([aria-haspopup])') && following(preview, node) &&
        !node.contains(preview) && unique(matching(card, 'button, [role="button"]')) === node;
    });
  }

  function authLink(node, paths, allowQuery = false) {
    if (!node.matches('a[href]') || !URL.canParse(node.href)) return false;
    const url = new URL(node.href);
    return url.origin === location.origin && !url.username && !url.password &&
      (allowQuery || !url.search && !url.hash) && paths.includes(url.pathname.replace(/\/$/, ''));
  }

  function guestControl() {
    const marked = matching(document, '[data-testid="login-button"], [data-testid="signup-button"]',
      node => visible(node) && inUi(node));
    return marked[0] ?? matching(document, 'a[href]', node =>
      visible(node) && inUi(node) && authLink(node, ['/auth/login', '/auth/signup'], true))[0];
  }

  function guestComposer() {
    // The guest home can render consent and sign-in dialogs over the page.
    // Its anonymous composer uses a dedicated first-party form action.
    if (location.pathname !== '/') return null;
    return unique(matching(document, 'form[method="post"][action]', form => {
      if (!visible(form) || !inUi(form) || !URL.canParse(form.action)) return false;
      const url = new URL(form.action);
      return url.origin === location.origin && url.pathname === '/unauth-mweb/conversation' &&
        !url.username && !url.password && !url.search && !url.hash;
    }));
  }

  function accountControl() {
    const marked = matching(document, '[data-testid="accounts-profile-button"], [data-testid="profile-button"]',
      node => visible(node) && inUi(node));
    if (marked.length) return unique(marked);
    return unique(matching(document, 'button[aria-haspopup="menu"]', node => {
      if (!visible(node) || !inUi(node)) return false;
      const sidebarRow = node.closest('.sidebar-item');
      return !!(node.closest('[data-testid="sidebar"], [data-testid="profile-menu-trigger"], nav, aside') &&
        node.querySelector('[data-testid*="avatar"], img')) ||
        !!(sidebarRow?.closest('.h-toolbar') && sidebarRow.querySelector('img, [data-testid*="avatar"]'));
    }));
  }

  const challenge = () => !!matching(document,
    '#challenge-stage, #challenge-running, iframe[src^="https://challenges.cloudflare.com/"]').length;
  const completionScope = node => node.closest('[data-turn-key]') || node.closest('article');
  const inContent = node => node.closest(markdownRoot + ', [data-d-text-flow], pre, code, form, [contenteditable], [data-message-author-role="user"]');

  function panelControl(panel, target, inAnswer) {
    if (!visible(panel) || !inAnswer(panel) || inContent(panel) || !following(target, panel)) return false;
    const candidates = matching(panel, controls, node => visible(node) && enabled(node) && !inContent(node) &&
      node.closest(actionPanel) === panel);
    if (panel.getAttribute('role') !== 'toolbar' || panel.matches('.turn-action-controls, [data-testid="turn-action-controls"]'))
      return candidates.length > 0;
    // A standalone content toolbar or an isolated menu trigger cannot prove a reply ended.
    const minFooterActions = 2;
    const answer = target.closest('[data-message-author-role="assistant"], [data-chatgpt-search-unit-key$=":assistant"]') || target;
    const footer = panel.closest('footer') || panel;
    return candidates.length >= minFooterActions &&
      [target.parentElement, answer, answer.parentElement].includes(footer.parentElement);
  }

  function replyFinished(target, inAnswer, image = false) {
    const scope = completionScope(target);
    if (!scope) return false;
    const anchor = image ? target : [...target.querySelectorAll(markdownRoot)].at(-1) || target;
    const selector = (image ? imageCompletionSelectors : textCompletionSelectors).join(', ');
    return [...scope.querySelectorAll(selector)].some(node => {
      if (node.matches(actionPanel)) return panelControl(node, anchor, inAnswer);
      if (!rendered(node) || !inAnswer(node) || !following(anchor, node) || inContent(node)) return false;
      // The exact site action may inherit visibility:hidden with the hidden transcript.
      // A generic panel, unlike this action, must actually be visible.
      return visible(node) || (document.hidden && getComputedStyle(scope).visibility === 'hidden' && node.style.visibility !== 'hidden');
    });
  }

  const stops = () => matching(document, stopSelectors.join(', '), node => visible(node) &&
    !node.closest(markdownRoot + ', pre, code, [data-message-author-role="user"]'));
  return { messageBoundary, markdownRoot, attachmentCards, uploadBusy, stopSelectors, actionPanel,
    textCompletionSelectors, imageCompletionSelectors, rendered, visible, enabled, matching, unique, inUi, following,
    editor, sendControl, fileInput, removeControls, authLink, guestControl, guestComposer, accountControl, challenge, completionScope,
    replyFinished, stops };
})()
