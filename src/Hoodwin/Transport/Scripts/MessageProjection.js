// Read only the message elements already selected by the exchange adapter.
((ordinary, markdownRoot, activityNodes) => {
  const maxMessageDomNodes = 50_000;
  const maxMessageDomDepth = 64;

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

  return {plainText, projectText};
})
