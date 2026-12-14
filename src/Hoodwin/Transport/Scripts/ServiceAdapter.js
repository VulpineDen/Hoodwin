// Text/image exchanges in our own WebView. Each invocation is synchronous;
// cancellation in the host cannot leave a timer that submits later.
(createProjection => p => {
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
  const connection = p.kind === 'connection';
  const creatingChat = !p.conversationId && (introduction || connection);
  const inspectingNewChat = creatingChat && p.action === 'inspect' && p.mayHaveSent;
  if (p.conversationId ? route !== p.conversationId : (path !== '' && !route && !inspectingNewChat))
    return {state:'error', reason:'wrong_chat'};
  if (Number.isFinite(p.deadlineUnixMs) && Date.now() >= p.deadlineUnixMs)
    return {state:'error', reason:'handshake_deadline_expired'};
  const { visible, rendered, enabled, markdownRoot, stopSelectors, textCompletionSelectors, imageCompletionSelectors } = dom;
  const roles = role => [...document.querySelectorAll(`[data-message-author-role="${role}"], [data-chatgpt-search-unit-key$=":${role}"]`)];
  const key = e => e.getAttribute('data-chatgpt-search-message-ids') || e.getAttribute('data-message-id');
  const maxResponseSourcePixels = 64_000_000;
  const maxEncodedImageEdgePx = 1536;
  const ordinary = p.kind === 'user';
  const imageBoard = '[data-testid="image-gen-loading-game-board"]';
  const imageBusy = '[data-testid="generated-image-gallery"][aria-busy="true"]';
  const activityNodes = '[data-response-starting], span[aria-live][data-markdown-copy], ' + imageBoard + ', ' + imageBusy;
  const {plainText, projectText} = createProjection(ordinary, markdownRoot, activityNodes);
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
        state:connection ? 'not_ready' : 'error', reason:'history_boundary_missing'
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
  const stop = dom.stops().length > 0;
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
    if (matches.some(e => key(e) !== key(own) || (ordinary && !own.contains(e))))
      return {state:'error', reason:'ambiguous_message'};
    operation.messageId = key(own);
    if (window.__hoodwinUpload?.id === operation.requestId) delete window.__hoodwinUpload;
    if (route) operation.conversationId = route;
    // One-way service messages require only the anchored outgoing turn.
    if (introduction && route) return {state:'submitted', conversationId:route, messageId:key(own)};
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
    if (p.action === 'discard' && image && window.__hoodwinUpload?.id !== p.id) return {state:'discarded'};
    if (stop) return {state:p.introductionMessageId ? 'not_ready' : 'error', reason:'generation_in_progress'};
    const editor = dom.editor();
    if (!editor) return {state:p.introductionMessageId ? 'not_ready' : 'error', reason:'composer_missing'};
    const form = editor.closest('form');
    if (!form) return {state:p.introductionMessageId ? 'not_ready' : 'error', reason:'composer_form_missing'};
    const preparingHandshake = connection && p.action === 'prepare';
    const attachmentPreview = 'img, ' + dom.attachmentCards;
    const { uploadBusy } = dom;
    const removeButtons = () => dom.removeControls(form);
    const selectedFiles = () => [...form.elements].filter(e => e.type === 'file' && e.files?.length);
    const attached = () => selectedFiles().length > 0 || !!form.querySelector(attachmentPreview + ', ' + uploadBusy) || removeButtons().length > 0;
    let upload = window.__hoodwinUpload;
    const owned = image && upload?.id === p.id && upload.form === form && upload.editor === editor;
    if (p.action === 'discard' && image && !owned) return {state:'discarded'}; // Preserve any unrelated/browser-restored draft.
    if (attached() && !owned) {
      if (!preparingHandshake) return {state:'error', reason:'existing_attachment'};
      const buttons = removeButtons();
      const files = selectedFiles();
      if (!buttons.length && !files.length && !operation.removingAttachments && !form.querySelector(uploadBusy))
        return {state:'error', reason:'attachment_remove_control_missing'};
      // Remove through the page so its upload state changes as well. A later poll
      // must see the cleared composer before this request can reach Send.
      operation.removingAttachments ??= new WeakSet();
      for (const button of buttons) {
        if (button.disabled || button.getAttribute('aria-disabled') === 'true' || operation.removingAttachments.has(button)) continue;
        operation.removingAttachments.add(button);
        if (button.type === 'submit') button.addEventListener('click', e => e.preventDefault(), {once:true});
        button.click();
      }
      for (const input of files) {
        if (!input.files?.length) continue;
        input.value = '';
        input.dispatchEvent(new Event('change', {bubbles:true}));
      }
      return {state:'not_ready'};
    }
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
    if (p.action === 'send' || (p.action === 'prepare' && operation.editor && !connection)) {
      if (draft !== expected || operation.editor !== editor || operation.form !== form)
        return {state:'error', reason:'draft_changed'};
    } else if (p.action !== 'discard' && !preparingHandshake && !replaceDraft && draft && draft !== expected)
      return {state:'error', reason:'existing_draft'};
    const setText = text => {
      if (editor instanceof HTMLTextAreaElement) {
        Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype,'value').set.call(editor,text);
        editor.dispatchEvent(new Event('input',{bubbles:true}));
      } else {
        const paragraph = document.createElement('p');
        // Preserve literal spacing and DOM line breaks through the page's Send handler.
        if (ordinary || introduction || connection) {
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
        // Clear only the input and action that still belong to this upload.
        const files = selectedFiles();
        const buttons = removeButtons();
        const ownsFile = [...upload.input.files || []].some(file => file.name === upload.file.name &&
          file.size === upload.file.size && file.lastModified === upload.file.lastModified);
        const button = dom.unique(buttons);
        if (files.some(input => input !== upload.input) || upload.input.files?.length && !ownsFile ||
            buttons.length > 1 || (form.querySelector(attachmentPreview) && (!button || (!ownsFile && upload.remove !== button))))
          return {state:'error', reason:'attachment_remove_control_missing'};
        if (button && (ownsFile || upload.remove === button)) button.click();
        if (ownsFile && upload.input.files?.length) {
          upload.input.value = '';
          upload.input.dispatchEvent(new Event('change',{bubbles:true}));
        }
        if (draft === expected) setText('');
        if (attached()) return {state:'not_ready'};
        delete window.__hoodwinUpload;
      } else if (draft.trim()) return {state:'error', reason:'draft_ownership_lost'};
      return {state:'discarded'};
    }
    let uploadInput;
    if (p.action === 'prepare') {
      if (image && !owned) {
        if (!p.imageData && !p.probeImageInput) return {state:'error', reason:'image_bytes_unavailable'};
        const mime = p.imageMime || 'image/png'; // Existing PNG journals remain recoverable.
        const { input, evidence } = dom.fileInput(form, mime, p.domTrace);
        uploadInput = evidence;
        if (!input) return {state:'error', reason:'file_input_missing', uploadInput};
        if (input.files?.length) return {state:'error', reason:'existing_attachment'};
        if (p.probeImageInput) return {state:'image_input_ready', uploadInput};
        const transfer = new DataTransfer();
        if (!['image/png', 'image/jpeg'].includes(mime)) return {state:'error', reason:'unsupported_image_type'};
        const bytes = Uint8Array.from(atob(p.imageData), c => c.charCodeAt(0));
        const maxUploadImageBytes = 8 * 1024 * 1024;
        if (!bytes.length || bytes.length > maxUploadImageBytes) return {state:'error', reason:'image_payload_too_large'};
        const file = new File([bytes], p.imageName, {type:mime});
        transfer.items.add(file);
        input.files = transfer.files;
        upload = window.__hoodwinUpload = {id:p.id, form, editor, input, file, ready:0};
        input.dispatchEvent(new Event('change',{bubbles:true}));
      }
      if ((draft !== expected && (preparingHandshake || !draft)) || replaceDraft) {
        setText(p.text);
        delete window.__hoodwinHomeDraft;
      }
      operation.editor = editor;
      operation.form = form;
      // The input handler itself can replace the editor before we inspect its Send button.
      if (connection && (!editor.isConnected || editor.closest('form') !== form)) return {state:'not_ready'};
      if (readDraft() !== expected) return {state:connection ? 'not_ready' : 'error', reason:'draft_changed'};
    } else if (p.action !== 'send') return {state:'error', reason:'invalid_action'};
    const send = dom.sendControl(form);
    const sendReady = send && enabled(send);
    if (image) {
      if (!upload || upload.id !== p.id || upload.form !== form) return {state:'error', reason:'image_ownership_lost'};
      if (!upload.remove) upload.remove = dom.unique(removeButtons());
      if (form.querySelector('[role="alert"]')) return {state:'error', reason:'image_upload_failed'};
      const preview = [...form.querySelectorAll('img')].some(e => visible(e) && e.complete && e.naturalWidth > 0);
      if (!preview || form.querySelector('[role="progressbar"], [aria-busy="true"]') || !sendReady) {
        upload.ready = 0; return {state:'not_ready', uploadInput};
      }
      if (!upload.ready) upload.ready = performance.now();
      const uploadReadyStabilityMs = 800;
      if (performance.now() - upload.ready < uploadReadyStabilityMs) return {state:'not_ready', uploadInput};
    }
    if (!sendReady) return {state:'not_ready', uploadInput};
    if (p.action === 'prepare') return {state:'prepared', uploadInput};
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

  // The hidden page can evict an offscreen turn as soon as streaming ends.
  // Its virtualizer needs the scroll event even when WebView defers native events.
  function positionQuestion(own) {
    for (let box = own.parentElement; box; box = box.parentElement) {
      if (!box.clientHeight || box.scrollHeight <= box.clientHeight ||
          !['auto', 'scroll'].includes(getComputedStyle(box).overflowY)) continue;
      const question = own.getBoundingClientRect();
      const viewport = box.getBoundingClientRect();
      if (question.top >= viewport.top && question.bottom <= viewport.bottom) return false;
      const before = box.scrollTop;
      own.scrollIntoView({block:'start', inline:'nearest', behavior:'instant'});
      if (box.scrollTop === before) return false;
      box.dispatchEvent(new Event('scroll'));
      return true;
    }
    return false;
  }

  function observeResponse(own) {
    const turn = own.closest('[data-turn-key]');
    const allUsers = roles('user');
    const nextUser = allUsers.find(e => e !== own && !own.contains(e) && (own.compareDocumentPosition(e) & Node.DOCUMENT_POSITION_FOLLOWING));
    // ChatGPT can place two alternative replies in a comparison dialog instead of
    // the anchored transcript. Do not read those unbound previews or vote for one.
    // Only the latest anchored request may dismiss a recognized comparison.
    const comparisons = nextUser ? [] : dom.matching(document, '[data-testid="response-comparison"], .codex-dialog')
      .filter(dialog => dialog.matches('[data-testid="response-comparison"]') ||
        dialog.querySelectorAll('[data-message-author-role="assistant"]').length > 1);
    if (comparisons.length > 1) return {state:'error', reason:'comparison_skip_unavailable'};
    const comparison = comparisons[0];
    if (comparison) {
      if (p.action === 'dismiss_comparison') {
        if (!p.messageId || key(own) !== p.messageId) return {state:'error', reason:'comparison_requires_anchor'};
        const skip = dom.unique(dom.matching(comparison, 'button[data-testid="response-comparison-skip"],button[data-action="skip"]',
          node => visible(node) && enabled(node) && !node.closest(markdownRoot)));
        if (!skip) return {state:'error', reason:'comparison_skip_unavailable'};
        skip.click(); return {state:'comparison_dismissed'};
      }
      return {state:'comparison', messageId:key(own), conversationId:route};
    }
    if (p.action === 'dismiss_comparison') return {state:'comparison_absent'};
    if (ordinary && p.action === 'inspect' && document.hidden && !nextUser && !operation.positioned) {
      const messageId = key(own);
      if (positionQuestion(own)) {
        operation.positioned = true;
        // A scroll handler can synchronously replace the turn. Check the token,
        // route and exact ID again on the next poll before projecting any content.
        return {state:'waiting', conversationId:route, messageId};
      }
    }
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
          !rendered(img) || (img.currentSrc || img.src) !== entry.src || !img.complete || !img.naturalWidth ||
          img.naturalWidth * img.naturalHeight > maxResponseSourcePixels) return {state:'image_absent'};
      try { return {state:'image_pixels', data:encodePixels(img, img.naturalWidth, img.naturalHeight)}; }
      catch { return {state:'image_resource'}; }
    }
    const {text, contentFormat} = projectText(answers);
    const activity = ordinary && turn ? readActivity(turn, own, inAnswer) : null;
    const generationActive = stop || (turn && dom.matching(turn, imageBoard + ', ' + imageBusy +
      ', [data-response-starting][aria-busy="true"]', node => visible(node) && inAnswer(node)).length > 0);
    const final = galleries.length ? galleries.every(gallery => dom.replyFinished(gallery, inAnswer, true)) :
      answers.some(answer => dom.replyFinished(answer, inAnswer));
    const images = ordinary ? readImages(answers, own) : [];
    const result = {state:'waiting', conversationId:route, messageId:key(own), responseStarted:!!text || !!images.length, ...(ordinary ? (p.structureOnly ? {textLength:text.length, images} : {text, contentFormat, images, activity}) : {text})};
    // Require final actions for this answer, no active generation, and a request-specific acknowledgement.
    // Optional name metadata cannot stand in for the existing acknowledgement.
    const acknowledged = text.split(/\r?\n/).filter(line => !line.trimStart().startsWith('HOODWIN_NAME'))
      .join('\n').includes('HOODWIN_OK ' + p.id);
    if (connection && p.handshakeTrace) result.handshake = {
      assistantTurnFound: answers.length !== 0, textDetected: !!text, acknowledgementMatches: acknowledged,
      completionControlsFound: !!final, generationActive: !!generationActive
    };
    if (connection && route && !nextUser && acknowledged && !final && !generationActive) result.handshakeCandidate = true;
    if (p.action === 'inspect' && p.domTrace && (p.sampleDom || final)) {
      try {
        const targets = galleries.length ? galleries : answers;
        result.controlDom = snapshotControls(own, nextUser, turn || dom.completionScope(own), targets, dom.completionScope, inAnswer,
          galleries.length ? imageCompletionSelectors : textCompletionSelectors, !!final, !!generationActive);
      } catch { result.controlDom = {captureUnavailable:true}; }
    }
    if (route && (text || (ordinary && images.length)) && final && !generationActive)
      return {...result, state:ordinary || acknowledged ? 'complete' : 'error', reason:'unexpected_acknowledgement'};
    return result;
  }

  function snapshotControls(own, nextUser, turn, targets, scopeFor, inAnswer, completionSelectors, final, stop) {
    const maxScopes = 4, maxNodes = 32, maxDepth = 7, maxVisits = 256, maxMatches = 64;
    const controlWords = /^(action|actions|assistant|button|chat|completion|control|controls|copy|dislike|edit|feedback|footer|generating|image|like|menu|message|more|read|regenerate|reply|response|retry|share|speech|stop|thumbs|toolbar|turn)$/;
    const tags = new Set(['article','aside','button','div','footer','header','li','main','nav','section','span','ul']);
    const roleSelector = '[data-message-author-role], [data-chatgpt-search-unit-key], [data-turn-key]';
    const scopes = [...new Set(targets.map(scopeFor).filter(Boolean))].slice(0, maxScopes);
    const inBoundary = e => !own.contains(e) && (own.compareDocumentPosition(e) & Node.DOCUMENT_POSITION_FOLLOWING) &&
      (!nextUser || (e.compareDocumentPosition(nextUser) & Node.DOCUMENT_POSITION_FOLLOWING));
    const tag = e => tags.has(e.localName) ? e.localName : 'other';
    function testId(e) {
      const value = e.getAttribute('data-testid');
      if (!value) return null;
      return value.slice(0, maxMatches).toLowerCase().split(/[-_]/).slice(0, maxDepth)
        .map(part => controlWords.test(part) ? part : 'other').join('-');
    }
    function counts(selector, roots, page) {
      const matches = new Set();
      for (const root of roots) {
        for (const e of root.querySelectorAll(selector)) {
          if (matches.size >= maxMatches) break;
          if (page || inBoundary(e)) matches.add(e);
        }
      }
      const visibleCount = [...matches].filter(visible).length;
      return { selector, matches: matches.size, visible: visibleCount,
        inAnswer: page ? null : [...matches].filter(inAnswer).length };
    }
    const nodes = [], seen = new Set();
    let visits = 0;
    function walk(node, scope, path) {
      if (nodes.length >= maxNodes || visits++ >= maxVisits || path.length >= maxDepth || node === nextUser ||
          own.contains(node) || node.matches(markdownRoot + ', pre, code, form, [contenteditable], [data-message-author-role="user"]')) return;
      const currentPath = [...path, tag(node)];
      if (!seen.has(node) && (path.length === 0 || inBoundary(node)) &&
          (path.length === 0 || node.matches('button,[role="button"],[data-testid],' + dom.actionPanel))) {
        seen.add(node);
        nodes.push({scope, path:currentPath, testId:testId(node), hasAriaLabel:node.hasAttribute('aria-label'),
          actionContainer:node.matches('.turn-action-controls,[data-testid="turn-action-controls"]'),
          toolbar:node.getAttribute('role') === 'toolbar',
          turnBoundary:node.hasAttribute('data-turn-key'), inAnswer:!!inAnswer(node), visible:visible(node)});
      }
      for (const child of node.children) {
        if (visits >= maxVisits || nodes.length >= maxNodes) break;
        walk(child, scope, currentPath);
      }
    }
    for (const scope of scopes) walk(scope, 'completion', []);
    if (turn && !scopes.includes(turn)) walk(turn, 'turn', []);
    for (const scope of scopes.length ? scopes : turn ? [turn] : []) {
      const sibling = scope.nextElementSibling;
      if (sibling && inBoundary(sibling) && !sibling.matches(roleSelector) && !sibling.querySelector(roleSelector))
        walk(sibling, 'adjacent', []);
    }
    return { completionControlsFound:final, generationActive:stop,
      completionSelectors:completionSelectors.map(selector => counts(selector, scopes, false)),
      generationSelectors:stopSelectors.map(selector => counts(selector, [document], true)), nodes };
  }

  function readActivity(turn, own, inAnswer) {
    for (const node of turn.querySelectorAll(activityNodes)) {
      if (!inAnswer(node) || own.contains(node) || !rendered(node) ||
          node.closest(markdownRoot + ', [data-d-text-flow], pre, code, form, nav, aside, [hidden], [data-message-author-role="user"]') ||
          (!document.hidden && getComputedStyle(node).visibility === 'hidden')) continue;
      if (node.matches(imageBoard + ', ' + imageBusy)) return 'image';
      if (node.matches('span[aria-live][data-markdown-copy][aria-busy="true"]')) return 'analysis';
    }
    return null;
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
        if (img.closest('[data-message-author-role="user"], nav, header, [data-testid*="avatar"]') ||
            img.closest('[hidden]') || img.getAttribute('aria-hidden') === 'true') return;
        const src = img.currentSrc || (img.hasAttribute('src') ? img.src : '');
        const rect = img.getBoundingClientRect();
        if (!src || !rendered(img) || (!img.closest(markdownRoot + ', [data-testid*="image"]') && Math.max(rect.width, rect.height) < minUnmarkedImageEdgeCssPx)) return;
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
})
