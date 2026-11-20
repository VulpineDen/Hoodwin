(() => {
  if (location.origin !== 'https://chatgpt.com' || window.top !== window) return;
  if (window.__novaWebViewPoc?.running) return;
  let running = false, abort = () => {}, activeId = '', diagnostics = {};
  const users = () => [...document.querySelectorAll('[data-message-author-role="user"], [data-chatgpt-search-unit-key$=":user"]')];
  const assistants = () => [...document.querySelectorAll('[data-message-author-role="assistant"], [data-chatgpt-search-unit-key$=":assistant"]')];
  const key = e => e.getAttribute('data-chatgpt-search-message-ids') || e.getAttribute('data-message-id') || e;
  const normalize = s => (s || '').normalize('NFC').replace(/[\u200B-\u200D\uFEFF]/g, '').replace(/\s+/g, ' ').trim();
  const stopped = () => !!document.querySelector('[data-testid="stop-button"], button[aria-label="Stop generating"], button[aria-label="Stop response"], button[aria-label="Остановить генерацию"]');
  function renderedAnswer(answers) {
    return answers.map(answer => {
      const blocks = [...answer.querySelectorAll('.markdown')];
      return blocks.length ? blocks.map(block => block.innerText).join('\n') :
        (answer.innerText || '').replace(/^ChatGPT said:\s*/, '');
    }).join('\n\n');
  }
  window.__novaWebViewPoc = {
    get running() { return running; },
    get diagnostics() { return diagnostics; },
    cancel(id) { if(id===activeId) abort(); },
    recover(p) {
      if (running) return {accepted:false,reason:'already_running'};
      if (location.pathname.replace(/\/$/,'') !== '/c/'+p.target) return {accepted:false,reason:'wrong_chat'};
      const own = users().find(e=>key(e)===p.messageId);
      if (!own) return {accepted:false,reason:'message_not_rendered'};
      const turn = own.closest('[data-turn-key]');
      if (!turn) return {accepted:false,reason:'turn_missing'};
      const answers = [...turn.querySelectorAll('[data-message-author-role="assistant"], [data-chatgpt-search-unit-key$=":assistant"]')];
      const text = renderedAnswer(answers);
      if (!text || stopped() || !turn.querySelector('.turn-action-controls button[aria-label="Copy"], [data-testid="copy-turn-action-button"]')) return {accepted:false,reason:'reply_not_complete'};
      window.chrome.webview.postMessage({nova:p.id,kind:'phase',phase:'Восстановлен ответ по ID исходного сообщения; повторной отправки нет'});
      window.chrome.webview.postMessage({nova:p.id,kind:'reply',text});
      window.chrome.webview.postMessage({nova:p.id,kind:'complete'});
      return {accepted:true};
    },
    start(p) {
      const pageTimeoutMs = 230_000;
      const uploadConfirmationTimeoutMs = 60_000;
      const sendControlStabilityMs = 800;
      const completedReplyStabilityMs = 1800;
      const mutationCheckDelayMs = 80;
      const pollIntervalMs = 250;
      if (running) return {accepted:false, reason:'already_running'};
      if (location.pathname.replace(/\/$/, '') !== '/c/' + p.target) return {accepted:false, reason:'wrong_chat'};
      const editor = document.querySelector('form[data-composer-placement="thread"] [role="textbox"][contenteditable="true"]') || document.querySelector('#prompt-textarea');
      if (!editor) return {accepted:false, reason:'composer_missing'};
      if ((editor.innerText || editor.value || '').trim()) return {accepted:false, reason:'existing_draft'};
      const form = editor.closest('form');
      if (!form) return {accepted:false, reason:'composer_form_missing'};
      const hasImage = typeof p.data === 'string' && p.data.length > 0;
      const inputs = [...form.querySelectorAll('input[type=file]')];
      const fileInput = inputs.find(e=>e.getAttribute('aria-label')==='Attach photos') || inputs.find(e=> /image|\.png|\.jpg/.test(e.accept) && !e.hasAttribute('capture')) || (inputs.length === 1 ? inputs[0] : null);
      if (hasImage && !fileInput) return {accepted:false, reason:'file_input_missing'};
      if (inputs.some(input=>input.files?.length)) return {accepted:false, reason:'existing_attachment'};
      if (stopped()) return {accepted:false, reason:'generation_in_progress'};
      const oldPreviews = new Set([...form.querySelectorAll('img')].map(e=>e.getAttribute('src')));
      if ([...form.querySelectorAll('button')].some(b=>/^(Remove|Удалить).*(file|attachment|image|файл|вложение|изображение)/i.test(b.getAttribute('aria-label')||''))) return {accepted:false, reason:'existing_attachment'};
      running = true; activeId = p.id;
      let phase = 'upload', sent = false, last = '', sawStop = false, changed = Date.now(), ownKey = null;
      const oldAssistant = new Set(assistants().map(key));
      const oldUsers = new Set(users().map(key));
      const started = Date.now();
      let timer, observer, mutationTimer, uploadReadySince = 0;
      const emit = (kind, more={}) => window.chrome.webview.postMessage({nova:p.id,kind,...more});
      function cleanup() {
        clearInterval(timer);
        clearTimeout(mutationTimer);
        observer?.disconnect();
        running = false;
        activeId = '';
        abort = () => {};
      }
      abort = cleanup;
      function error(reason) { emit('error',{reason}); cleanup(); }
      function tick() {
        if (!running) return;
        if (location.pathname.replace(/\/$/,'') !== '/c/' + p.target) return error('chat_changed');
        if (Date.now()-started > pageTimeoutMs) return error('page_timeout_no_retry');
        const stop = stopped();
        if (!sent) {
          if (Date.now()-started > uploadConfirmationTimeoutMs) return error('upload_not_confirmed_no_send');
          const send = form.querySelector('[data-testid="send-button"], button[aria-label="Send message"], button[aria-label="Send"], button[aria-label="Отправить сообщение"], button[aria-label="Отправить"]');
          // Require a visible attachment preview and an enabled native Send control.
          const preview = [...form.querySelectorAll('img')].some(i=>i.getAttribute('src') && !oldPreviews.has(i.getAttribute('src')));
          const uploading = !!form.querySelector('[role="progressbar"], [aria-busy="true"]');
          if ((hasImage && !preview) || uploading || !send || send.disabled || send.getAttribute('aria-disabled') === 'true') { uploadReadySince=0; return; }
          if (!uploadReadySince) { uploadReadySince=Date.now(); return; }
          if (Date.now()-uploadReadySince < sendControlStabilityMs) return;
          sent = true; phase = 'waiting';
          emit('phase',{phase:'Нажимаю штатную отправку страницы'});
          send.click();
          return;
        }
        const newUsers = users().filter(e=>!oldUsers.has(key(e)));
        const expected = normalize(p.text);
        diagnostics = {phase,newUsers:newUsers.length,expectedLength:expected.length,matchLengths:newUsers.map(e=>normalize(e.innerText).length),exactMatch:newUsers.some(e=>(e.innerText||'').includes(p.text)),normalizedMatch:newUsers.some(e=>normalize(e.innerText).includes(expected))};
        const ownMessage = ownKey ? users().find(e=>key(e)===ownKey) : newUsers.find(e=>normalize(e.innerText).includes(expected));
        if (!ownMessage) return;
        if (!ownKey) { ownKey=key(ownMessage); emit('anchor',{messageId:typeof ownKey==='string'?ownKey:null,exactTextMatch:diagnostics.exactMatch,normalizedTextMatch:diagnostics.normalizedMatch}); }
        if (phase === 'waiting') { phase='reply'; emit('phase',{phase:'Новое сообщение появилось в целевом чате'}); }
        sawStop ||= stop;
        const ownTurn = ownMessage.closest('[data-turn-key]');
        const answers = assistants().filter(e=>!oldAssistant.has(key(e)) && (ownMessage.compareDocumentPosition(e) & Node.DOCUMENT_POSITION_FOLLOWING) && (!ownTurn || e.closest('[data-turn-key]')===ownTurn));
        const text = renderedAnswer(answers);
        if (text && text !== last) { last=text; changed=Date.now(); emit('reply',{text}); }
        // A stable DOM alone is not proof of completion; require stop->idle or final reply actions.
        const finalActions = answers.some(e=>(e.closest('[data-turn-key]') || e.closest('article'))?.querySelector('[data-testid="copy-turn-action-button"], .turn-action-controls button[aria-label="Copy"]'));
        if (last && !stop && (sawStop || finalActions) && Date.now()-changed > completedReplyStabilityMs) { emit('complete'); cleanup(); }
      }
      try {
        if (editor instanceof HTMLTextAreaElement) {
          Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype,'value').set.call(editor,p.text);
          editor.dispatchEvent(new Event('input',{bubbles:true}));
        } else {
          editor.replaceChildren(Object.assign(document.createElement('p'),{textContent:p.text}));
          editor.dispatchEvent(new InputEvent('input',{bubbles:true,inputType:'insertText',data:p.text}));
        }
        if (hasImage) {
          const bytes = Uint8Array.from(atob(p.data), c=>c.charCodeAt(0));
          const transfer = new DataTransfer();
          transfer.items.add(new File([bytes],p.name,{type:p.mime}));
          fileInput.files = transfer.files;
          fileInput.dispatchEvent(new Event('change',{bubbles:true}));
          emit('phase',{phase:'Изображение передано штатному полю загрузки'});
        } else emit('phase',{phase:'Текст подготовлен без вложения'});
        observer = new MutationObserver(() => {
          if (mutationTimer !== undefined) return;
          mutationTimer = setTimeout(() => {
            mutationTimer = undefined;
            tick();
          }, mutationCheckDelayMs);
        });
        observer.observe(document.body,{subtree:true,childList:true,characterData:true,attributes:true,attributeFilter:['disabled','aria-disabled','aria-busy']});
        timer=setInterval(tick,pollIntervalMs);
        return {accepted:true};
      } catch(e) { cleanup(); return {accepted:false,reason:'adapter_error',error:String(e)}; }
    }
  };
})();
