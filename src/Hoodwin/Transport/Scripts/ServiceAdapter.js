// Text/image exchanges in our own WebView. Each invocation is synchronous;
// cancellation in the host cannot leave a timer that submits later.
(p => {
  if (location.origin !== 'https://chatgpt.com' || window.top !== window) return {state:'error', reason:'wrong_origin'};
  if (p.action === 'release') {
    if (p.operationId && window.__hoodwinActiveExchange?.token === p.operationId) {
      window.__hoodwinActiveExchange.routeWatch?.abort();
      delete window.__hoodwinActiveExchange;
      releaseResponseMedia();
    }
    return {state:'released'};
  }
  const normalize = s => (s || '').normalize('NFC').replace(/[\u200B-\u200D\uFEFF]/g, '').replace(/\s+/g, ' ').trim();
  const path = location.pathname.replace(/\/$/, '');
  const currentChat = () => /^\/c\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\/?$/i.exec(location.pathname)?.[1]?.toLowerCase();
  const route = currentChat();
  const introduction = p.kind === 'introduction';
  const creatingChat = !p.conversationId && (introduction || p.kind === 'connection');
  const inspectingNewChat = creatingChat && p.action === 'inspect' && p.mayHaveSent;
  if (p.conversationId ? route !== p.conversationId : (path !== '' && !route && !inspectingNewChat))
    return {state:'error', reason:'wrong_chat'};
  if (Number.isFinite(p.deadlineUnixMs) && Date.now() >= p.deadlineUnixMs)
    return {state:'error', reason:'handshake_deadline_expired'};
  const visible = e => e && e.getClientRects().length > 0;
  const roles = role => [...document.querySelectorAll(`[data-message-author-role="${role}"], [data-chatgpt-search-unit-key$=":${role}"]`)];
  const key = e => e.getAttribute('data-chatgpt-search-message-ids') || e.getAttribute('data-message-id');
  const maxResponseSourcePixels = 64_000_000;
  const maxEncodedImageEdgePx = 1536;
  const maxMessageDomNodes = 50_000;
  const maxMessageDomDepth = 64;
  const ordinary = p.kind === 'user';
  const markdownRoot = '.markdown, [class^="MarkdownRoot-"], [class*=" MarkdownRoot-"]';
  const imageBoard = '[data-testid="image-gen-loading-game-board"]';
  const imageBusy = '[aria-busy]:not([aria-busy="false"])[aria-label^="Generating image" i]';
  const activityNodes = '[data-response-starting], span[aria-live][data-markdown-copy], ' + imageBoard + ', ' + imageBusy;
  const image = ordinary && !!p.imageName;
  // Only this page's active native Send may establish a receipt. Saved journals,
  // caller-supplied baselines and known old IDs do not authorize history reads.
  // Discard uses the separate owned upload/composer checks below and reads no turns.
  let operation = window.__hoodwinActiveExchange;
  if (p.action !== 'discard') {
    if (!p.operationId) return {state:'error', reason:'inactive_operation'};
    if (operation?.token !== p.operationId) {
      if (p.action !== 'inspect' || p.mayHaveSent || p.messageId)
        return {state:'error', reason:'inactive_operation'};
      const baseline = roles('user').map(key).filter(Boolean);
      if (introduction && (path || baseline.length)) return {state:'error', reason:'wrong_chat'};
      // An existing chat with no mounted boundary cannot distinguish a new turn
      // from virtualized old history. Wait only for ID metadata, never read text
      // or scroll the transcript to manufacture a match.
      if (route && !baseline.length) return {
        state:p.kind === 'connection' || p.kind === 'game' ? 'not_ready' : 'error', reason:'history_boundary_missing'
      };
      operation?.routeWatch?.abort();
      releaseResponseMedia();
      operation = window.__hoodwinActiveExchange = {
        token:p.operationId, requestId:p.id, kind:p.kind, text:p.text, imageName:p.imageName ?? null,
        conversationId:p.conversationId, baseline:new Set(baseline), boundaryId:baseline.at(-1) ?? null,
        sent:false, messageId:null
      };
      return {state:'baseline'};
    }
    if (operation.leftNewChat) return {state:'error', reason:'wrong_chat'};
    if (operation.requestId !== p.id || operation.kind !== p.kind || operation.text !== p.text ||
        operation.imageName !== (p.imageName ?? null) || (operation.conversationId && operation.conversationId !== route))
      return {state:'error', reason:'operation_mismatch'};
    if (p.messageId && p.messageId !== operation.messageId)
      return {state:'error', reason:'unowned_message'};
    if (inspectingNewChat) {
      if (!operation.sent) return {state:'error', reason:'inactive_operation'};
      // Chat creation may pass through a temporary URL after Send. Wait without
      // reading its DOM. Only a permanent route can supply a receipt.
      if (!route) return {state:'waiting'};
    }
    if (p.action === 'send' && operation.sent) return {state:'error', reason:'send_already_dispatched'};
  }
  const stop = [...document.querySelectorAll('[data-testid="stop-button"], button[aria-label="Stop generating"], button[aria-label="Stop response"], button[aria-label="Остановить генерацию"]')].some(visible);
  let fresh = [];
  if (p.action !== 'discard' && operation.sent && !operation.messageId) {
    const users = roles('user');
    const boundary = operation.boundaryId && users.find(e => key(e) === operation.boundaryId);
    if (operation.boundaryId && !boundary) return {state:'error', reason:'history_boundary_unavailable'};
    fresh = users.filter(e => key(e) && !operation.baseline.has(key(e)) && (!boundary ||
      (!boundary.contains(e) && (boundary.compareDocumentPosition(e) & Node.DOCUMENT_POSITION_FOLLOWING))));
  }
  // A foreign or concurrent new turn cannot be resolved by scanning its history.
  const multiple = new Set(fresh.map(key)).size > 1;
  if (multiple) {
    const tail = ordinary && unansweredTail(fresh);
    if (!tail) return {state:'error', reason:image ? 'ambiguous_image_message' : 'ambiguous_message'};
    fresh = [tail];
  }
  const messageText = e => {
    // Use rendered line breaks from the original for ordinary text; image cards
    // sometimes render their filename in addition to the user's comment.
    return normalize(plainText(e)).replace(normalize(p.imageName || '\u0000'), '').trim();
  };
  const matches = p.action === 'discard' || !operation.sent ? [] : operation.messageId
    ? roles('user').filter(e => key(e) === operation.messageId)
    : fresh.filter(e => image ? !!e.querySelector('img[src]') && messageText(e) === normalize(p.text)
      : ordinary || introduction ? normalize(plainText(e)) === normalize(p.text) : normalize(plainText(e)).includes(normalize(p.text)));
  // Nested role wrappers can describe one message; distinct IDs/turns are ambiguous.
  const own = matches.find(e => key(e));
  if (own) {
    if (matches.some(e => key(e) && key(e) !== key(own))) return {state:'error', reason:'ambiguous_message'};
    operation.messageId = key(own);
    if (window.__hoodwinUpload?.id === operation.requestId) delete window.__hoodwinUpload;
    if (route) operation.conversationId = route;
    // One-way service messages require only the anchored outgoing turn.
    if ((introduction || p.kind === 'game_end') && route) return {state:'submitted', conversationId:route, messageId:key(own)};
    return observeResponse(own);
  }
  if (p.action === 'inspect') {
    if (operation.messageId) return {state:'error', reason:'unowned_message'};
    if (multiple) return {state:'error', reason:image ? 'ambiguous_image_message' : 'ambiguous_message'};
    return fresh.length ? {state:'error', reason:'unexpected_new_message'} : {state:'absent'};
  }

  return updateComposer();

  // A stale thread can mount several answered turns and the local send together.
  // Require an unbroken user/assistant sequence ending in exactly one open user.
  // Role and turn metadata suffice to skip all preceding payloads.
  function unansweredTail(candidates) {
    const userRole = '[data-message-author-role="user"],[data-chatgpt-search-unit-key$=":user"]';
    const assistantRole = '[data-message-author-role="assistant"],[data-chatgpt-search-unit-key$=":assistant"]';
    const nodes = [...document.querySelectorAll(userRole + ',' + assistantRole + ',[data-testid="generated-image-gallery"]')];
    const first = nodes.indexOf(candidates[0]);
    if (first < 0) return null;
    const expected = new Set(candidates.map(key));
    let open = null, previous = null;
    for (const node of nodes.slice(first)) {
      // Nested role wrappers for the same message (including an assistant gallery).
      if (previous?.contains(node)) {
        if (node.matches('[data-testid="generated-image-gallery"]') && previous.matches(assistantRole)) continue;
        if (key(node) === key(previous) && node.matches(userRole) === previous.matches(userRole)) continue;
        return null;
      }
      if (node.matches(userRole)) {
        if (open || !expected.delete(key(node))) return null;
        open = node;
      } else {
        if (!open || open.closest('[data-turn-key]') !== node.closest('[data-turn-key]')) return null;
        open = null;
      }
      previous = node;
    }
    return expected.size === 0 ? open : null;
  }

  function updateComposer() {
    if (!p.conversationId && path !== '') return {state:'error', reason:'new_chat_route_changed'};
    if (p.introductionMessageId && roles('user').map(key).filter(Boolean).at(-1) !== p.introductionMessageId)
      return {state:'error', reason:'history_boundary_unavailable'};
    if (stop) return {state:p.introductionMessageId ? 'not_ready' : 'error', reason:'generation_in_progress'};
    const editor = [...document.querySelectorAll('form[data-composer-placement="home"] [role="textbox"][contenteditable="true"], form[data-composer-placement="thread"] [role="textbox"][contenteditable="true"], #prompt-textarea')]
      .find(e => visible(e) && !e.disabled && e.getAttribute('aria-disabled') !== 'true');
    if (!editor) return {state:p.introductionMessageId ? 'not_ready' : 'error', reason:'composer_missing'};
    const form = editor.closest('form');
    if (!form) return {state:p.introductionMessageId ? 'not_ready' : 'error', reason:'composer_form_missing'};
    const removeButtons = () => [...form.querySelectorAll('button')].filter(e => /^(Remove|Удалить).*(file|attachment|image|файл|вложение|изображение)/i.test(e.getAttribute('aria-label') || ''));
    const attached = () => [...form.querySelectorAll('input[type=file]')].some(e => e.files?.length) ||
        !!form.querySelector('img, [role="progressbar"], [aria-busy="true"]') || removeButtons().length > 0;
    let upload = window.__hoodwinUpload;
    const owned = image && upload?.id === p.id && upload.form === form && upload.editor === editor;
    if (p.action === 'discard' && image && !owned) return {state:'discarded'}; // Preserve any unrelated/browser-restored draft.
    if (attached() && !owned)
      return {state:'error', reason:'existing_attachment'};
    const newlines = text => text.replace(/\r\n?/g, '\n');
    // Read text nodes directly: rendered innerText can collapse a player's spaces.
    // A native empty editable paragraph contains a single placeholder break.
    function editableText(node) {
      if (node.nodeType === Node.TEXT_NODE) return node.data;
      if (node.nodeName === 'BR') return node.classList.contains('ProseMirror-trailingBreak') ? '' : '\n';
      if (node.childNodes.length === 1 && node.firstChild.nodeName === 'BR') return '';
      const lines = [];
      let inline = '';
      for (const child of node.childNodes) {
        if (child.nodeName === 'P' || child.nodeName === 'DIV') {
          if (inline) { lines.push(inline); inline = ''; }
          lines.push(editableText(child));
        } else inline += editableText(child);
      }
      if (inline) lines.push(inline);
      return lines.join('\n');
    }
    const readDraft = () => newlines(editor instanceof HTMLTextAreaElement ? editor.value : editableText(editor));
    const draft = readDraft();
    const expected = newlines(p.text);
    const snapshot = window.__hoodwinHomeDraft;
    const replaceDraft = p.action === 'prepare' && introduction && !path && !p.conversationId &&
      p.replaceDraftKey && snapshot?.key === p.replaceDraftKey && snapshot.editor === editor &&
      snapshot.text === (editor instanceof HTMLTextAreaElement ? editor.value : editor.innerText) && snapshot.markup === editor.innerHTML;
    if (replaceDraft && [...document.querySelectorAll('input[type=file]')].some(e => e.files?.length))
      return {state:'error', reason:'existing_attachment'};
    if (p.action === 'send' || (p.action === 'prepare' && operation.editor)) {
      if (operation.editor !== editor || operation.form !== form || draft !== expected)
        return {state:'error', reason:'draft_changed'};
    } else if (!replaceDraft && draft && draft !== expected) return {state:'error', reason:'existing_draft'};
    const setText = text => {
      if (editor instanceof HTMLTextAreaElement) {
        Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype,'value').set.call(editor,text);
        editor.dispatchEvent(new Event('input',{bubbles:true}));
      } else {
        const paragraph = document.createElement('p');
        // Preserve literal spacing and DOM line breaks through the page's Send handler.
        if (ordinary || introduction) {
          paragraph.style.whiteSpace = 'pre-wrap';
          paragraph.innerText = text;
        } else paragraph.textContent = text;
        editor.replaceChildren(paragraph);
        editor.dispatchEvent(new InputEvent('input',{bubbles:true,inputType:'insertText',data:text}));
      }
    };
    if (p.action === 'discard') {
      if (!image) return {state:'error', reason:'not_an_image_draft'};
      if (owned) {
        // Native remove controls update React state; never just delete its DOM preview.
        if (form.querySelector('img') && !removeButtons().length) return {state:'error', reason:'attachment_remove_control_missing'};
        removeButtons().forEach(b => b.click());
        form.querySelectorAll('input[type=file]').forEach(e => { e.value=''; e.dispatchEvent(new Event('change',{bubbles:true})); });
        setText('');
        if (attached()) return {state:'not_ready'};
        delete window.__hoodwinUpload;
      } else if (draft.trim()) return {state:'error', reason:'draft_ownership_lost'};
      return {state:'discarded'};
    }
    if (p.action === 'prepare') {
      if (image && !owned) {
        if (!p.imageData) return {state:'error', reason:'image_bytes_unavailable'};
        const inputs = [...document.querySelectorAll('input[type=file]')];
        const input = inputs.find(e => e.getAttribute('aria-label') === 'Attach photos') ||
          inputs.find(e => /image|\.png|\.jpg/.test(e.accept) && !e.hasAttribute('capture')) || (inputs.length === 1 ? inputs[0] : null);
        if (!input) return {state:'error', reason:'file_input_missing'};
        if (input.files?.length) return {state:'error', reason:'existing_attachment'};
        const transfer = new DataTransfer();
        const mime = p.imageMime || 'image/png'; // Existing PNG journals remain recoverable.
        if (!['image/png', 'image/jpeg'].includes(mime)) return {state:'error', reason:'unsupported_image_type'};
        const bytes = Uint8Array.from(atob(p.imageData), c => c.charCodeAt(0));
        const maxUploadImageBytes = 8 * 1024 * 1024;
        if (!bytes.length || bytes.length > maxUploadImageBytes) return {state:'error', reason:'image_payload_too_large'};
        transfer.items.add(new File([bytes], p.imageName, {type:mime}));
        input.files = transfer.files;
        upload = window.__hoodwinUpload = {id:p.id, form, editor, ready:0};
        input.dispatchEvent(new Event('change',{bubbles:true}));
      }
      if ((!draft && expected) || replaceDraft) {
        setText(p.text);
        delete window.__hoodwinHomeDraft;
      }
      if (readDraft() !== expected) return {state:'error', reason:'draft_changed'};
      operation.editor = editor;
      operation.form = form;
    } else if (p.action !== 'send') return {state:'error', reason:'invalid_action'};
    const send = [...form.querySelectorAll('[data-testid="send-button"], button[aria-label="Send message"], button[aria-label="Send"], button[aria-label="Отправить сообщение"], button[aria-label="Отправить"]')].find(visible);
    const sendReady = send && !send.disabled && send.getAttribute('aria-disabled') !== 'true';
    if (image) {
      if (!upload || upload.id !== p.id || upload.form !== form) return {state:'error', reason:'image_ownership_lost'};
      if (form.querySelector('[role="alert"]')) return {state:'error', reason:'image_upload_failed'};
      const preview = [...form.querySelectorAll('img')].some(e => visible(e) && e.complete && e.naturalWidth > 0);
      if (!preview || form.querySelector('[role="progressbar"], [aria-busy="true"]') || !sendReady) {
        upload.ready = 0; return {state:'not_ready'};
      }
      if (!upload.ready) upload.ready = performance.now();
      const uploadReadyStabilityMs = 800;
      if (performance.now() - upload.ready < uploadReadyStabilityMs) return {state:'not_ready'};
    }
    if (!sendReady) return {state:'not_ready'};
    if (p.action === 'prepare') return {state:'prepared'};
    // Exclude IDs that appeared during preparation before our own click. This is
    // metadata only; their text and answers are never inspected by this operation.
    const beforeSend = roles('user').map(key).filter(Boolean);
    if (introduction && beforeSend.length) return {state:'error', reason:'unexpected_new_message'};
    if (route && !beforeSend.length) return {state:'error', reason:'history_boundary_unavailable'};
    beforeSend.forEach(id => operation.baseline.add(id));
    operation.boundaryId = beforeSend.at(-1) ?? operation.boundaryId;
    if (Number.isFinite(p.deadlineUnixMs) && Date.now() >= p.deadlineUnixMs)
      return {state:'error', reason:'handshake_deadline_expired'};
    if (creatingChat) {
      // A same-document navigation may change chats twice between host polls.
      // Bind the first permanent route at navigation time, before reading any turn.
      // The introduction is identical in every new Hoodwin chat. Reject a switch
      // to a chat that was already listed before the click, even if its text matches.
      const listedPaths = new Set([...document.querySelectorAll('nav a[href], aside a[href], [data-testid="sidebar"] a[href]')]
        .filter(link => link.origin === location.origin).map(link => link.pathname.replace(/\/$/, '').toLowerCase()));
      operation.routeWatch = new AbortController();
      window.navigation.addEventListener('currententrychange', () => {
        const chat = currentChat();
        if ((chat && listedPaths.has('/c/' + chat)) || (operation.conversationId && operation.conversationId !== chat)) operation.leftNewChat = true;
        else if (chat) operation.conversationId = chat;
      }, {signal:operation.routeWatch.signal});
    }
    operation.sent = true;
    send.click();
    return {state:'clicked'};
  }

  function observeResponse(own) {
    const turn = own.closest('[data-turn-key]');
    const allUsers = roles('user');
    const nextUser = allUsers.find(e => e !== own && !own.contains(e) && (own.compareDocumentPosition(e) & Node.DOCUMENT_POSITION_FOLLOWING));
    // ChatGPT can place two alternative replies in a comparison dialog instead of
    // the anchored transcript. Do not read those unbound previews or vote for one.
    // Only the latest anchored request may dismiss the observed dialog via Skip.
    const comparison = !nextUser && [...document.querySelectorAll('.codex-dialog,[role="dialog"],[aria-modal="true"]')].find(dialog => {
      const headings = [...dialog.querySelectorAll('h1,h2,h3')].map(e => normalize(e.textContent));
      const buttons = [...dialog.querySelectorAll('button')].filter(visible);
      return visible(dialog) && headings.includes('Compare responses') && headings.includes('Which option do you prefer?') &&
        buttons.some(e => normalize(e.innerText) === 'I prefer this option') &&
        buttons.some(e => normalize(e.innerText) === 'Skip');
    });
    if (comparison) {
      if (p.action === 'dismiss_comparison') {
        if (!p.messageId || key(own) !== p.messageId) return {state:'error', reason:'comparison_requires_anchor'};
        const skip = [...comparison.querySelectorAll('button')].find(e => visible(e) && !e.disabled &&
          e.getAttribute('aria-disabled') !== 'true' && normalize(e.innerText) === 'Skip');
        if (!skip) return {state:'error', reason:'comparison_skip_unavailable'};
        skip.click(); return {state:'comparison_dismissed'};
      }
      return {state:'comparison', messageId:key(own), conversationId:route};
    }
    if (p.action === 'dismiss_comparison') return {state:'comparison_absent'};
    const inAnswer = e =>
      (own.compareDocumentPosition(e) & Node.DOCUMENT_POSITION_FOLLOWING) &&
      (!nextUser || (e.compareDocumentPosition(nextUser) & Node.DOCUMENT_POSITION_FOLLOWING)) &&
      (!turn || e.closest('[data-turn-key]') === turn);
    // Image-generation replies can have message IDs but no assistant role wrapper.
    // Only the gallery in this exact bounded answer is eligible, never page-wide images.
    const galleries = ordinary ? [...document.querySelectorAll('[data-testid="generated-image-gallery"]')].filter(inAnswer) : [];
    const candidates = [...new Set([...roles('assistant'), ...galleries.map(e =>
      e.closest('[data-chatgpt-search-message-ids], [data-message-id]') || e)])].filter(inAnswer);
    const answers = candidates.filter(e => !candidates.some(parent => parent !== e && parent.contains(e)))
      .sort((a, b) => a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1);
    if (p.action === 'read_image') {
      const cache = window.__hoodwinResponseMedia;
      const entry = cache?.scope === p.id + ':' + route + ':' + key(own) && cache.entries.get(p.responseImageUrl);
      const img = entry?.img;
      if (!ordinary || !img || entry.id !== p.responseImageId || !answers.some(root => root.contains(img)) ||
          !visible(img) || (img.currentSrc || img.src) !== entry.src || !img.complete || !img.naturalWidth ||
          img.naturalWidth * img.naturalHeight > maxResponseSourcePixels) return {state:'image_absent'};
      try { return {state:'image_pixels', data:encodePixels(img, img.naturalWidth, img.naturalHeight)}; }
      catch { return {state:'image_resource'}; }
    }
    const {text, contentFormat} = projectText(answers);
    const activity = ordinary && turn ? readActivity(turn, own, inAnswer) : null;
    const final = galleries.length ? galleries.every(gallery => {
      const scope = gallery.closest('[data-turn-key]') || gallery.closest('article');
      return scope && [...scope.querySelectorAll('.turn-action-controls button[aria-label="Copy image"]')]
        .some(button => visible(button) && inAnswer(button) && (gallery.compareDocumentPosition(button) & Node.DOCUMENT_POSITION_FOLLOWING));
    }) : answers.some(e => (e.closest('[data-turn-key]') || e.closest('article'))?.querySelector(
      '[data-testid="copy-turn-action-button"], .turn-action-controls button[aria-label="Copy"]'));
    const images = ordinary ? readImages(answers, own) : [];
    const result = {state:'waiting', conversationId:route, messageId:key(own), responseStarted:!!text || !!images.length, ...(ordinary ? (p.structureOnly ? {textLength:text.length, images} : {text, contentFormat, images, activity}) : {text})};
    // Require final actions for this answer, no active generation, and a request-specific acknowledgement.
    // Optional name metadata cannot stand in for the existing acknowledgement.
    const acknowledged = text.split(/\r?\n/).filter(line => !line.trimStart().startsWith('HOODWIN_NAME'))
      .join('\n').includes('HOODWIN_OK ' + p.id);
    if (route && (text || (ordinary && images.length)) && final && !stop) return {...result, state:ordinary || acknowledged ? 'complete' : 'error', reason:'unexpected_acknowledgement'};
    return result;
  }

  function readActivity(turn, own, inAnswer) {
    let active = null;
    for (const node of turn.querySelectorAll(activityNodes)) {
      if (!inAnswer(node) || own.contains(node) || !visible(node) ||
          node.closest(markdownRoot + ', [data-d-text-flow], pre, code, form, nav, aside, [hidden], [data-message-author-role="user"]') ||
          (!document.hidden && getComputedStyle(node).visibility === 'hidden')) continue;
      if (node.matches(imageBoard + ', ' + imageBusy)) return 'image';
      if (node.matches('span[aria-live][data-markdown-copy]')) {
        if (/^Analyzing[.…]*$/i.test(normalize(node.textContent))) return 'analysis';
      } else {
        // The animated header can contain both an accessible copy and a visible label.
        const leaves = [...node.querySelectorAll('span')].filter(e => !e.childElementCount && visible(e));
        const labels = (leaves.length ? leaves : [node]).map(e => normalize(e.innerText || e.textContent));
        if (labels.some(s => /^Searching(?:\s|[.…]|$)/i.test(s))) active = 'search';
        else if (!active && labels.some(s => /^Thinking(?:\s|[.…]|$)/i.test(s))) active = 'thinking';
      }
    }
    return active;
  }

  function escapeMd(value) {
    return value.replace(/([\\`*_{}\[\]<>#+.!|~\-])/g, '\\$1');
  }

  function projectMarkdown(root) {
    let nodes = 0;
    const walk = (node, depth = 0) => {
      if (++nodes > maxMessageDomNodes || depth > maxMessageDomDepth) throw Error('markdown_structure_limit');
      if (node.nodeType === Node.TEXT_NODE) return escapeMd(node.textContent || '');
      if (node.nodeType !== Node.ELEMENT_NODE) return '';
      const tag = node.tagName.toLowerCase();
      if (ordinary && node.matches(activityNodes)) return '';
      if (['button','script','style','svg','img','input'].includes(tag) || node.matches('[aria-hidden="true"],[hidden],.sr-only')) return '';
      const children = () => [...node.childNodes].map(n => walk(n, depth + 1)).join('');
      if (tag === 'pre' || tag === 'code') {
        const code = (tag === 'pre' ? node.querySelector('code')?.textContent : null) ?? node.textContent ?? '';
        const minBlockFenceLength = 3;
        const minInlineDelimiterLength = 1;
        const fence = '`'.repeat(Math.max(tag === 'pre' ? minBlockFenceLength : minInlineDelimiterLength, ...[...code.matchAll(/`+/g)].map(m => m[0].length + 1)));
        return tag === 'pre' ? '\n\n' + fence + '\n' + code + '\n' + fence + '\n\n' : fence + ' ' + code.replace(/\n/g, ' ') + ' ' + fence;
      }
      if (tag === 'br') return '  \n';
      if (tag === 'hr') return '\n\n---\n\n';
      if (tag === 'strong' || tag === 'b') return '**' + children() + '**';
      if (tag === 'em' || tag === 'i') return '*' + children() + '*';
      if (tag === 'span') {
        // Current DIL responses express emphasis with semantic data attributes.
        const bold = node.hasAttribute('data-d-default-strong') || /^(bold|semibold)$/.test(node.getAttribute('data-d-weight') || '');
        const italic = node.getAttribute('data-d-font-style') === 'italic';
        if (bold || italic) { const marker = '*'.repeat((bold ? 2 : 0) + (italic ? 1 : 0)); return marker + children() + marker; }
      }
      if (tag === 'a') {
        const label = children(), url = node.getAttribute('href') || '';
        return /^https?:\/\//i.test(url) && node.textContent?.trim() !== url ? label + ' (' + escapeMd(url) + ')' : label;
      }
      if (/^h[1-6]$/.test(tag)) return '\n\n' + '#'.repeat(Number(tag[1])) + ' ' + children().trim() + '\n\n';
      if (tag === 'p') return '\n\n' + children().trim() + '\n\n';
      if (tag === 'blockquote') return '\n\n' + children().trim().split('\n').map(line => '> ' + line).join('\n') + '\n\n';
      if (tag === 'ul' || tag === 'ol') {
        let index = Number(node.getAttribute('start')) || 1;
        return '\n\n' + [...node.children].filter(n => n.tagName === 'LI').map(li => {
          const marker = tag === 'ol' ? (index++) + '. ' : '- ', lines = walk(li, depth + 1).trim().split('\n');
          return marker + lines[0] + lines.slice(1).map(line => '\n' + ' '.repeat(marker.length) + line).join('');
        }).join('\n') + '\n\n';
      }
      if (tag === 'table') {
        const rows = [...node.rows].map(row => [...row.cells].map(cell => {
          if (cell.colSpan !== 1 || cell.rowSpan !== 1) throw Error('unsupported_merged_table');
          return [...cell.childNodes].map(n => walk(n, depth + 1)).join('').trim().replace(/(?<!\\)\|/g, '\\|').replace(/\s*\n\s*/g, '&#10;');
        }));
        if (!rows.length) return '';
        const width = Math.max(...rows.map(row => row.length));
        const line = row => '| ' + Array.from({length:width}, (_, i) => row[i] || '').join(' | ') + ' |';
        return '\n\n' + line(rows[0]) + '\n' + line(Array(width).fill('---')) + '\n' + rows.slice(1).map(line).join('\n') + '\n\n';
      }
      return children();
    };
    return walk(root).trim();
  }

  function projectText(answers) {
    // Project the associated answer DOM into Markdown; no website controls or HTML.
    let contentFormat = 'plain';
    const parts = [];
    const textPlain = answers.map(e => {
      const blocks = [e, ...e.querySelectorAll(markdownRoot)].filter(b => b.matches(markdownRoot) && !(ordinary && b.closest(activityNodes)));
      const roots = blocks.filter(b => !blocks.some(parent => parent !== b && parent.contains(b)));
      if (roots.length) {
        return roots.map(b => {
          const plain = plainText(b, ordinary);
          if (ordinary && b.querySelector('p,strong,b,em,i,h1,h2,h3,h4,h5,h6,ul,ol,table,hr,pre,code,a,blockquote,[data-d-default-strong],[data-d-font-style],[data-d-weight]')) {
            try { parts.push({text:projectMarkdown(b), rich:true}); } catch { parts.push({text:plain, rich:false}); }
          } else parts.push({text:plain, rich:false});
          return plain;
        }).join('\n');
      }
      // Current search-unit wrappers contain a screen-reader speaker heading next
      // to the answer. Exclude that sibling even before the Markdown root mounts.
      // Never remove matching words from the answer itself or mutate the live DOM.
      const labels = [...e.children].filter(child => child.matches('h1.sr-only,h2.sr-only,h3.sr-only,h4.sr-only,h5.sr-only,h6.sr-only'));
      const fallback = labels.length ? [...e.childNodes].filter(node => !labels.includes(node))
        .map(node => node.nodeType === Node.TEXT_NODE ? node.textContent : plainText(node, ordinary)).join('\n').trim() : plainText(e, ordinary);
      parts.push({text:fallback, rich:false}); return fallback;
    }).join('\n\n');
    let text = textPlain;
    if (ordinary && parts.some(part => part.rich)) {
      text = parts.map(part => part.rich ? part.text : escapeMd(part.text)).join('\n\n');
      contentFormat = 'markdown';
    }
    return {text, contentFormat};
  }

  function encodePixels(source, width, height) {
    if (width * height > maxResponseSourcePixels) throw Error('size');
    const scale = Math.min(1, maxEncodedImageEdgePx / Math.max(width, height));
    const canvas = document.createElement('canvas');
    canvas.width = Math.max(1, Math.round(width * scale));
    canvas.height = Math.max(1, Math.round(height * scale));
    canvas.getContext('2d').drawImage(source, 0, 0, canvas.width, canvas.height);
    return canvas.toDataURL('image/png').split(',')[1];
  }

  function releaseImageEntry(entry) {
    entry.state = 'unavailable';
    delete entry.data;
    entry.fetch?.abort();
    entry.running = false;
  }

  function releaseResponseMedia() {
    const cache = window.__hoodwinResponseMedia;
    if (!cache) return;
    cache.entries.forEach(releaseImageEntry);
    cache.entries.clear();
    delete window.__hoodwinResponseMedia;
  }

  function readImages(answers, own) {
    const images = [];
    const minUnmarkedImageEdgeCssPx = 80;
    const maxConcurrentImageEncodes = 2;
    const responseImageFetchTimeoutMs = 15_000;
    const maxFetchedImageBytes = 8 * 1024 * 1024;
    const maxResponseImageBase64Chars = 12_000_000;
    const responseImageLoadTimeoutMs = 30_000;
    const scope = p.id + ':' + route + ':' + key(own);
    let cache = window.__hoodwinResponseMedia;
    if (cache?.scope !== scope) {
      releaseResponseMedia();
      cache = window.__hoodwinResponseMedia = {scope, next:0, entries:new Map()};
    }
    const found = [];
    const seen = new Set();
    answers.forEach((answer, index) => {
      answer.querySelectorAll('img').forEach(img => {
        if (img.closest(activityNodes)) return;
        if (img.closest('[data-message-author-role="user"], nav, [data-testid*="avatar"]') ||
            /^(?:(?:user|assistant) )?(?:avatar|profile (?:picture|photo)|favicon)$/i.test((img.alt || '').trim()) ||
            img.closest('[hidden]') || img.getAttribute('aria-hidden') === 'true') return;
        const src = img.currentSrc || (img.hasAttribute('src') ? img.src : '');
        const rect = img.getBoundingClientRect();
        if (!src || !visible(img) || (!img.closest('.markdown, [class^="MarkdownRoot-"], [class*=" MarkdownRoot-"], [data-testid*="image"]') && Math.max(rect.width, rect.height) < minUnmarkedImageEdgeCssPx)) return;
        if (seen.has(src)) return;
        seen.add(src);
        found.push({img, src, answerId:key(answer) || 'answer-' + index});
      });
    });
    const acknowledged = new Set(p.receivedImages || []);
    // Drop removed or replaced sources before handing any later bytes to the host.
    for (const [src, entry] of cache.entries) {
      if (!seen.has(src)) { releaseImageEntry(entry); cache.entries.delete(src); }
    }
    let available = maxConcurrentImageEncodes - [...cache.entries.values()].filter(entry => entry.running).length;
    for (const {img, src, answerId} of found) {
      let entry = cache.entries.get(src);
      if (!entry) {
        entry = {src, id:answerId + ':image-' + ++cache.next, state:'loading', started:performance.now(), running:false};
        cache.entries.set(src, entry);
      }
      entry.img = img;
      if (p.structureOnly) { images.push({id:entry.id, state:img.complete && img.naturalWidth ? 'rendered' : 'loading'}); continue; }
      let url;
      try { url = new URL(src, location.href); }
      catch {
        entry.state = 'unavailable';
        images.push({id:entry.id, state:entry.state});
        continue;
      }
      const external = url.protocol === 'https:' && !url.username && !url.password && url.origin !== location.origin;
      const generated = !!img.closest('[data-testid="generated-image-gallery"]');
      if (external && (!generated || (!img.naturalWidth && (img.complete || img.loading === 'lazy')))) entry.state = 'external';
      if (entry.state === 'loading' && !entry.running && img.complete && available > 0) {
        available--;
        if (!img.naturalWidth) entry.state = 'unavailable';
        else {
          entry.running = true;
          entry.started = performance.now();
          void loadImageEntry(entry, img, url, external);
        }
      }
      if (entry.state === 'loading' && (entry.running || !img.complete) && performance.now() - entry.started > responseImageLoadTimeoutMs) {
        releaseImageEntry(entry);
        if (external) entry.state = 'external';
      }
      images.push({id:entry.id, state:entry.state, ...(entry.state === 'external' ? {publicUrl:src,
        rendered:img.complete && img.naturalWidth > 0 && img.naturalWidth * img.naturalHeight <= maxResponseSourcePixels} : {}),
        ...(acknowledged.has(entry.id) ? {} : {data:entry.data})});
      if (acknowledged.has(entry.id)) delete entry.data;
    }
    return images;

    async function loadImageEntry(entry, img, url, external) {
      let bitmap, fetchTimer;
      try {
        let data;
        try {
          bitmap = await createImageBitmap(img);
          if (entry.state !== 'loading') return;
          data = encodePixels(bitmap, bitmap.width, bitmap.height);
        }
        catch {
          bitmap?.close(); bitmap = null;
          if (entry.state !== 'loading') return;
          // Leave the original browser resource intact. A repeat cross-origin fetch can
          // displace it even when the page is denied access to the new response.
          if (external) { entry.state = 'external'; return; }
          if (!['https:', 'blob:', 'data:'].includes(url.protocol)) throw Error('scheme');
          const controller = entry.fetch = new AbortController();
          fetchTimer = setTimeout(() => controller.abort(), responseImageFetchTimeoutMs);
          const response = await fetch(url, {signal:controller.signal, credentials:'same-origin'});
          if (!response.ok) throw Error('load');
          const reader = response.body.getReader(), chunks = [];
          let size = 0;
          try {
            while (true) {
              const {done, value} = await reader.read(); if (done) break;
              size += value.byteLength;
              if (size > maxFetchedImageBytes) throw Error('size');
              chunks.push(value);
            }
          } finally { await reader.cancel(); }
          const blob = new Blob(chunks, {type:response.headers.get('content-type') || 'image/png'});
          bitmap = await createImageBitmap(blob);
          if (entry.state !== 'loading') return;
          data = encodePixels(bitmap, bitmap.width, bitmap.height);
        }
        if (data.length > maxResponseImageBase64Chars) throw Error('size');
        if (entry.state === 'loading') { entry.data = data; entry.state = 'ready'; }
      } catch { if (entry.state === 'loading') entry.state = 'unavailable'; }
      finally {
        entry.running = false;
        clearTimeout(fetchTimer);
        delete entry.fetch;
        bitmap?.close();
      }
    }
  }

  function plainText(root, stripActivity = false) {
    if (stripActivity && root.closest(activityNodes)) return '';
    const rendered = root.innerText || '';
    if ((!stripActivity || !root.querySelector(activityNodes)) && (rendered || document.visibilityState !== 'hidden')) return rendered;
    // ChatGPT can hide the mounted transcript with an inherited visibility:hidden
    // while our WebView is hidden. innerText then loses even an already submitted
    // turn. Project only this message's DOM, retaining line boundaries and omitting
    // controls/accessibility labels; never search page-wide text or application state.
    const paragraphLineBreaks = 2;
    const blockLineBreaks = 1;
    let nodes = 0, output = '', pendingBreaks = 0;
    const append = text => {
      if (!text) return;
      if (output && pendingBreaks) {
        const trailing = output.match(/\n*$/)[0].length, leading = text.match(/^\n*/)[0].length;
        output += '\n'.repeat(Math.max(0, pendingBreaks - trailing - leading));
      }
      pendingBreaks = 0; output += text;
    };
    const walk = (node, depth = 0) => {
      if (++nodes > maxMessageDomNodes || depth > maxMessageDomDepth) throw Error('text_structure_limit');
      if (node.nodeType === Node.TEXT_NODE) { append(node.textContent || ''); return; }
      if (node.nodeType !== Node.ELEMENT_NODE) return;
      const tag = node.tagName.toLowerCase();
      if (stripActivity && node.matches(activityNodes)) return;
      if (['button','script','style','svg','img','input','textarea','select'].includes(tag) ||
          node.matches('[aria-hidden="true"],[hidden],.sr-only') || getComputedStyle(node).display === 'none') return;
      if (tag === 'br') { append('\n'); return; }
      const boundary = tag === 'p' ? paragraphLineBreaks : /^(div|section|article|blockquote|pre|li|tr|h[1-6])$/.test(tag) ? blockLineBreaks : 0;
      pendingBreaks = Math.max(pendingBreaks, boundary);
      node.childNodes.forEach(child => walk(child, depth + 1));
      pendingBreaks = Math.max(pendingBreaks, boundary);
    };
    walk(root);
    return output;
  }
})
