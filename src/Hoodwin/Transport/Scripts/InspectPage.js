(() => {
  if (location.origin !== 'https://chatgpt.com') return {authPage:true};
  const maxClassNameChars = 300;
  const maxAncestorDepth = 9;
  const maxRecentButtons = 35;
  const maxRecentArticles = 2;
  const maxRecentSearchUnits = 6;
  const recentCopyButtonCount = 1;
  const maxMessageStructureNodes = 50;
  const all = (selector, root = document) => [...root.querySelectorAll(selector)];
  const attributes = element => [...element.attributes].map(({name, value}) => [name, value]);

  function describe(element) {
    return {
      tag: element.tagName,
      id: element.id,
      role: element.getAttribute('role'),
      editable: element.getAttribute('contenteditable'),
      label: element.getAttribute('aria-label'),
      placeholder: element.getAttribute('data-placeholder') || element.getAttribute('placeholder'),
      class: element.className?.toString().slice(0, maxClassNameChars),
      visible: !!element.getClientRects().length
    };
  }

  function parents(element) {
    const result = [];
    for (let parent = element.parentElement; parent && result.length < maxAncestorDepth; parent = parent.parentElement) {
      result.push(describe(parent));
    }
    return result;
  }

  return {
    title: document.title,
    path: location.pathname,
    adapterDiagnostics: window.__novaWebViewPoc?.diagnostics || null,
    editors: all('[contenteditable],textarea,[role=textbox]').map(element => ({
      ...describe(element), empty: !(element.value || element.innerText || '').trim(), parents: parents(element)
    })),
    fileInputs: all('input[type=file]').map(element => ({
      ...describe(element), accept: element.accept, multiple: element.multiple, parents: parents(element)
    })),
    buttons: all('button').map(button => ({
      label: button.getAttribute('aria-label'), testid: button.getAttribute('data-testid'), type: button.type,
      disabled: button.disabled, visible: !!button.getClientRects().length
    })).filter(button => button.label || button.testid).slice(-maxRecentButtons),
    messageAttributes: all('article').slice(-maxRecentArticles).map(article => ({
      attributes: attributes(article), children: [...article.children].map(describe)
    })),
    searchUnits: all('[data-chatgpt-search-unit-key]').slice(-maxRecentSearchUnits).map(element => ({
      ...describe(element), key: element.getAttribute('data-chatgpt-search-unit-key'), children: [...element.children].map(describe)
    })),
    copyParents: all(dom.textCompletionSelectors.join(', ')).slice(-recentCopyButtonCount).map(parents),
    composerForms: all('form').filter(form => form.querySelector('[contenteditable],textarea')).map(form => ({
      attributes: attributes(form), buttons: all('button', form).map(describe),
      images: all('img', form).map(image => ({alt: image.alt, sourceType: (image.getAttribute('src') || '').split(':')[0]}))
    })),
    messageStructure: all('div,section,li').filter(element =>
      /message|turn/i.test(element.className || '') && !/button|control|composer/i.test(element.className || '')
    ).slice(-maxMessageStructureNodes).map(element => ({
      ...describe(element), attributes: attributes(element).filter(([name]) => name.startsWith('data-'))
    }))
  };
})();
