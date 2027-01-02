(function () {
  'use strict';
  var app = document.getElementById('app');
  var agentId = app.dataset.agentId;
  var preview = app.dataset.preview === '1';
  var inFrame = window.parent !== window;
  var API = '/api/widget/v1';
  // Only the site Help frame can resume. Its tab reference requires a matching HttpOnly cookie.
  var helpView, reference;
  var tabKey = 'blabbo:help:v1';
  function remember(value) {
    try {
      if (value) sessionStorage.setItem(tabKey, value);
      else sessionStorage.removeItem(tabKey);
    } catch (_) { /* Storage blocked: this page still works. */ }
  }
  var idleTimer;
  function touch() {
    clearTimeout(idleTimer);
    idleTimer = setTimeout(expire, 30 * 60 * 1000);
  }
  function expire() {
    remember(null);
    try { sessionStorage.removeItem(tabKey + ':private'); } catch (_) {}
    app.replaceChildren();
    window.parent.postMessage({ source: 'agentdock', type: 'blabbo:expired' }, location.origin);
  }
  var pageSession = app.dataset.pageSession === '1';
  var ephemeral = pageSession ? new Map() : null;
  var store = pageSession ? null : (preview ? window.sessionStorage : window.localStorage);
  var K = {};
  function setKeys(sessionId) {
    var p = 'agentdock:v1:' + agentId + (sessionId ? ':s:' + sessionId : '');
    K = { token: p + ':token', conv: p + ':conv', model: 'agentdock:v1:' + agentId + ':model' };
  }
  setKeys(null);

  var state = { token: null, convId: null, config: null, hostOrigin: null, busy: false, ctrl: null, sessionId: null };
  var els = {};
  var draftFiles = [], knownFiles = new Map(), uploading = false;
  var fileMarker = /\[\[source:([0-9a-f-]{36}):([^\]\r\n]{1,100})\]\]/gi;

  function fileEndpoint(cid, file) {
    return '/conversations/' + cid + '/attachments' + (file ? '/' + file : '');
  }

  function documentAvailable(file) {
    return !file.deleted && Date.parse(file.expiresUtc) > Date.now();
  }

  function openFile(file, location) {
    var image = { jpg: 'image/jpeg', jpeg: 'image/jpeg', png: 'image/png', gif: 'image/gif', webp: 'image/webp' }[file.kind];
    var mime = file.kind === 'pdf' ? 'application/pdf' : image;
    var popup = mime ? window.open('', '_blank') : null;
    if (popup) popup.opener = null;
    api(fileEndpoint(state.convId, file.id) + '/content').then(async function (response) {
      if (!response.ok) throw new Error('missing');
      var url = URL.createObjectURL(new Blob([await response.arrayBuffer()], { type: mime || 'application/octet-stream' }));
      var page = file.kind === 'pdf' ? /^page\s+([1-9]\d{0,2})$/i.exec(location || '') : null;
      if (popup) popup.location.replace(url + (page ? '#page=' + page[1] : ''));
      else {
        var anchor = el('a'); anchor.href = url; anchor.download = file.name; anchor.click();
      }
      setTimeout(function () { URL.revokeObjectURL(url); }, 60000);
    }).catch(function () {
      if (popup) popup.close();
      note('This attachment could not be opened.', 'err');
    });
  }

  function removeFile(file, card) {
    return api(fileEndpoint(state.convId, file.id), { method: 'DELETE' }).then(function (response) {
      if (!response.ok) throw new Error('missing');
      file.deleted = true;
      draftFiles = draftFiles.filter(function (draft) { return draft.id !== file.id; });
      if (card) {
        card.replaceChildren(el('span', null, file.name + ' (removed)'));
      }
      paintDraftFiles();
    }).catch(function () { note('The attachment could not be removed.', 'err'); });
  }

  function paintDraftFiles() {
    if (!els.files) return;
    els.files.replaceChildren();
    draftFiles.forEach(function (file) {
      var status = { ready: 'Ready', scanning: 'Scanning', rejected: 'Rejected' }[file.status] || 'Scanning';
      var row = el('div', 'file-chip');
      var preview = el('button', 'attachment-source', file.name);
      preview.disabled = file.status !== 'ready';
      preview.onclick = function () { openFile(file); };
      row.append(preview, el('span', null, status));
      var remove = el('button', null, '×');
      remove.type = 'button';
      remove.setAttribute('aria-label', 'Remove ' + file.name);
      remove.onclick = function () { if (!state.busy) removeFile(file); };
      row.appendChild(remove);
      els.files.appendChild(row);
    });
    if (uploading) els.files.append(el('span', null, 'Uploading…'));
  }

  function watchScan(cid, file, attempts) {
    if (state.convId !== cid || file.deleted || !draftFiles.includes(file)) return;
    if (attempts >= 90) { file.status = 'rejected'; paintDraftFiles(); return; }
    setTimeout(async function () {
      if (state.convId !== cid || file.deleted || !draftFiles.includes(file)) return;
      try {
        var scan = await api(fileEndpoint(cid, file.id));
        if (!scan.ok) throw new Error('scan unavailable');
        file.status = (await scan.json()).status;
        paintDraftFiles();
        if (file.status === 'scanning') watchScan(cid, file, attempts + 1);
      } catch (error) {
        file.status = 'rejected';
        paintDraftFiles();
      }
    }, 2000);
  }

  async function uploadFiles(selected) {
    var policy = state.config.attachmentPolicy;
    if (!policy?.enabled || state.busy || uploading || !selected.length) return;
    var files = Array.from(selected);
    var existingBytes = draftFiles.reduce(function (total, file) { return total + file.size; }, 0);
    if (draftFiles.length + files.length > policy.maxFiles ||
        existingBytes + files.reduce(function (total, file) { return total + file.size; }, 0) > policy.maxTotalMiB * 1048576 ||
        files.some(function (file) {
          return !policy.allowedTypes.includes(file.name.split('.').pop().toLowerCase()) || file.size > policy.maxFileMiB * 1048576 || !file.size;
        })) {
      note('Check the allowed types, file sizes and attachment count.', 'err');
      return;
    }
    uploading = true;
    paintDraftFiles();
    try {
      var cid = await ensureConversation();
      for (var file of files) {
        var body = new FormData();
        body.append('file', file);
        var response = await api(fileEndpoint(cid), { method: 'POST', body: body });
        var result = await response.json().catch(function () { return {}; });
        if (!response.ok) throw new Error(typeof result.error === 'string' ? result.error : 'Upload failed.');
        result.status = 'scanning';
        draftFiles.push(result);
        knownFiles.set(result.id, result);
        watchScan(cid, result, 0);
        paintDraftFiles();
      }
    } catch (error) {
      note(error.message || 'Upload failed.', 'err');
    } finally {
      uploading = false;
      paintDraftFiles();
    }
  }

  function addAttachmentCards(message, files) {
    (files || []).forEach(function (file) {
      var card = el('div', 'file-chip');
      var name = el('button', 'attachment-source', file.name);
      name.disabled = !documentAvailable(file);
      name.onclick = function () { openFile(file); };
      card.appendChild(name);
      if (documentAvailable(file)) {
        var remove = el('button', null, 'Delete');
        remove.setAttribute('aria-label', 'Delete ' + file.name);
        remove.onclick = function () { if (!state.busy) removeFile(file, card); };
        card.appendChild(remove);
      } else card.appendChild(el('span', 'muted', 'Unavailable'));
      message.appendChild(card);
    });
  }


  function get(k) {
    if (ephemeral) return ephemeral.get(k) || null;
    try { return store.getItem(k); } catch (e) { return null; }
  }
  function set(k, v) {
    if (ephemeral) {
      if (v == null) ephemeral.delete(k); else ephemeral.set(k, v);
      return;
    }
    try { if (v == null) store.removeItem(k); else store.setItem(k, v); } catch (e) { /* storage unavailable */ }
  }
  function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }

  if (window.DOMPurify) {
    DOMPurify.addHook('afterSanitizeAttributes', function (node) {
      if (node.tagName === 'A') { node.setAttribute('target', '_blank'); node.setAttribute('rel', 'noopener noreferrer'); }
    });
  }
  var MARKER = /\u27E6(\d+)\u27E7/g;

  function safeUrl(u) { return /^https?:\/\//i.test(u) ? u : null; }

  function isKnowledgeCitation(source) { return source.kind === 'knowledge' || source.kind === 'knowledge-file'; }

  // Older saved citations can still contain GitHub's repository tab labels.
  function displayCitation(source) {
    if (source.kind !== 'knowledge' || !source.citedText || host(source.url) !== 'github.com') return source;
    return Object.assign({}, source, {
      citedText: source.citedText.replace(/^\s*(?:repository\s+)?files\s+navigation\s+README\s+More\s+items\b\s*/i, '')
    });
  }

  // Website citations link to the page. Private document citations show the file name.
  function applyCitations(root, sources) {
    var walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    var nodes = [];
    while (walker.nextNode()) if (walker.currentNode.nodeValue.indexOf('\u27E6') >= 0 &&
          !walker.currentNode.parentElement.closest('code, pre, a')) nodes.push(walker.currentNode);
    nodes.forEach(function (n) {
      var frag = document.createDocumentFragment(), text = n.nodeValue, last = 0, m;
      MARKER.lastIndex = 0;
      while ((m = MARKER.exec(text))) {
        frag.appendChild(document.createTextNode(text.slice(last, m.index)));
        last = m.index + m[0].length;
        var src = sources && sources[m[1]];
        var url = src && safeUrl(src.url);
        if (url) {
          var sup = el('sup', 'cite'), a = el('a', null, m[1]);
          a.href = url; a.target = '_blank'; a.rel = 'noopener noreferrer nofollow';
          if (src.citedText) a.title = src.citedText;
          sup.appendChild(a); frag.appendChild(sup);
        } else if (src && (src.pending || src.kind === 'knowledge-file')) {
          var label = el('sup', 'cite', m[1]);
          label.title = src.title;
          label.setAttribute('aria-label', 'Source ' + m[1] + ', ' + src.title);
          frag.appendChild(label);
        }
      }
      frag.appendChild(document.createTextNode(text.slice(last)));
      n.parentNode.replaceChild(frag, n);
    });
  }

  // Knowledge links come exclusively from validated citation metadata. Apply the
  // same restriction during streaming until the full source list is known.
  var formattingOnly = {
    ALLOWED_TAGS: ['p', 'br', 'strong', 'em', 'del', 'ul', 'ol', 'li', 'blockquote', 'pre', 'code',
      'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'hr', 'table', 'thead', 'tbody', 'tr', 'th', 'td'],
    ALLOWED_ATTR: [], ALLOW_DATA_ATTR: false, ALLOW_ARIA_ATTR: false
  };
  var safeRenderer = window.marked && new marked.Renderer();
  if (safeRenderer) safeRenderer.html = function () { return ''; };

  function renderMarkdown(target, text, sources, streaming) {
    var knowledge = sources && Object.values(sources).some(isKnowledgeCitation);
    var restricted = streaming || knowledge || privateMode;
    var citations = restricted ? [] : Array.from(text.matchAll(fileMarker));
    text = text.replace(fileMarker, '');
    target.classList.toggle('knowledge-answer', !!knowledge);
    target.classList.toggle('plain-answer', !window.marked || !window.DOMPurify);
    if (!window.marked || !window.DOMPurify) {
      target.textContent = text;
      applyCitations(target, sources);
      return;
    }
    var options = { gfm: true, breaks: true, async: false };
    if (restricted) options.renderer = safeRenderer;
    var html = marked.parse(text, options);
    target.innerHTML = DOMPurify.sanitize(html, restricted ? formattingOnly : {
      FORBID_TAGS: ['img', 'style', 'form', 'input', 'button', 'textarea', 'select', 'iframe', 'object', 'embed', 'svg', 'math', 'link', 'meta'],
      FORBID_ATTR: ['style', 'srcset'],
      ALLOWED_URI_REGEXP: /^(?:https?:|mailto:)/i
    });
    applyCitations(target, sources);
    var used = new Set();
    citations.forEach(function (match) {
      var file = knownFiles.get(match[1].toLowerCase());
      if (!file || used.has(match[0])) return;
      used.add(match[0]);
      var source = el('button', 'attachment-source', file.name + ' · ' + match[2]);
      source.disabled = !documentAvailable(file);
      source.onclick = function () { openFile(file, match[2]); };
      target.appendChild(source);
    });
  }

  // Diff sanitized output, never raw Markdown. Keep completed blocks (and their
  // selections, focused citations and horizontal scroll positions) in the DOM.
  function paintReply(target, text, sources, streaming) {
    var next = target.cloneNode(false);
    renderMarkdown(next, text, sources, streaming);
    target.className = next.className;
    var previous = target.firstChild;
    for (var node of Array.from(next.childNodes)) {
      if (!previous) { target.appendChild(node); continue; }
      var current = previous;
      previous = previous.nextSibling;
      if (current.isEqualNode(node)) continue;
      if (current.nodeName === 'P' && node.nodeName === 'P' &&
          current.childNodes.length === 1 && node.childNodes.length === 1 &&
          current.firstChild.nodeType === Node.TEXT_NODE && node.firstChild.nodeType === Node.TEXT_NODE &&
          node.textContent.startsWith(current.textContent)) {
        current.firstChild.appendData(node.textContent.slice(current.textContent.length));
      } else current.replaceWith(node);
    }
    while (previous) {
      var unused = previous;
      previous = previous.nextSibling;
      unused.remove();
    }
  }

  function host(url) { try { return new URL(url).hostname.replace(/^www\./, ''); } catch (e) { return ''; } }

  function sourcesBlock(list) {
    var shown = list.filter(function (s) { return safeUrl(s.url) || s.kind === 'knowledge-file'; });
    if (!shown.length) return null;
    var isKnowledge = shown.some(isKnowledgeCitation);
    var d = el('details', 'sources'), sum = el('summary', null, (isKnowledge ? 'Knowledge sources (' : 'Sources (') + shown.length + ')'), ol = el('ol');
    shown.forEach(function (s) {
      var li = el('li'), url = safeUrl(s.url);
      li.value = s.index;
      if (s.kind === 'knowledge-file') {
        li.appendChild(el('span', null, s.title));
      } else {
        var a = el('a', null, s.title || url);
        a.href = url; a.target = '_blank'; a.rel = 'noopener noreferrer nofollow';
        if (s.citedText) a.title = s.citedText;
        li.appendChild(a);
        var h = host(url); if (h && h !== s.title) li.appendChild(el('span', 'dom', ' \u00b7 ' + h));
      }
      if (isKnowledgeCitation(s) && s.citedText) li.appendChild(el('p', 'knowledge-excerpt', s.citedText));
      ol.appendChild(li);
    });
    d.appendChild(sum); d.appendChild(ol);
    return d;
  }

  function toHost(msg) {
    if (!inFrame || !state.hostOrigin) return;
    msg.source = 'agentdock';
    window.parent.postMessage(msg, state.hostOrigin);
  }

  function feedbackBar(id, previous) {
    var box = el('div', 'feedback');
    box.setAttribute('role', 'group');
    box.setAttribute('aria-label', 'Rate this reply');
    var actions = el('div', 'feedback-actions');
    var notice = el('span', '', 'Was this helpful?');
    notice.setAttribute('role', 'status');
    var rating = previous?.rating === 1 ? 'up' : previous?.rating === -1 ? 'down' : null;
    var saved = '', hasComment = !!previous?.hasComment;
    function action(label, fn) {
      var button = el('button', '', label);
      button.type = 'button';
      button.onclick = fn;
      return button;
    }
    var up = action('👍', function () { save('up', null); });
    var down = action('👎', function () { save('down', null); });
    up.setAttribute('aria-label', 'Helpful');
    down.setAttribute('aria-label', 'Unhelpful');
    var edit = action('Add comment', function () {
      editor.hidden = false;
      comment.placeholder = hasComment && !saved ? 'Replace your comment or save blank to clear it' : '';
      comment.value = saved;
      comment.focus();
    });
    var remove = action('Remove rating', function () { save('remove', ''); });
    var editor = el('div', 'feedback-editor');
    var comment = el('textarea');
    comment.setAttribute('aria-label', 'Optional feedback comment');
    comment.maxLength = 500;
    comment.rows = 3;
    var submit = action('Save comment', function () { save(rating, comment.value.trim()); });
    var cancel = action('Cancel', function () { editor.hidden = true; edit.focus(); });
    editor.append(el('p', '', 'The workspace owner can read your comment for up to 30 days. Leave out private details and passwords. Limit 500 characters.'),
      comment, submit, cancel);
    actions.append(notice, up, down, edit, remove);
    box.append(actions, editor);
    var privacy = el('a', '', 'Privacy');
    privacy.href = '/privacy';
    privacy.target = '_blank';
    privacy.rel = 'noopener noreferrer';
    actions.appendChild(privacy);
    els.msgs.appendChild(box);

    function display() {
      up.setAttribute('aria-pressed', String(rating === 'up'));
      down.setAttribute('aria-pressed', String(rating === 'down'));
      remove.hidden = edit.hidden = !rating;
      edit.textContent = hasComment && !saved ? 'Replace comment' : saved ? 'Edit comment' : 'Add comment';
      editor.hidden = true;
    }
    display();
    async function save(value, text) {
      var buttons = box.querySelectorAll('button,textarea');
      buttons.forEach(function (b) { b.disabled = true; });
      notice.textContent = 'Saving…';
      try {
        var res = await api('/feedback/' + encodeURIComponent(id), {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ rating: value, comment: text })
        }, true);
        if (!res.ok) {
          notice.textContent = res.status === 429 ? 'Please wait a minute.' : 'Feedback unavailable.';
          return;
        }
        rating = value === 'remove' ? null : value;
        if (text !== null) { saved = text; hasComment = !!text; }
        comment.value = '';
        display();
        notice.textContent = rating ? 'Feedback saved' : 'Feedback removed';
      } catch (_) { notice.textContent = 'Could not confirm. Try again.'; }
      finally { buttons.forEach(function (b) { b.disabled = false; }); }
    }
  }

  function authHeaders(extra) {
    var h = extra || {};
    if (helpView) h.Authorization = 'Help ' + reference;
    else if (state.token) h['Authorization'] = 'Bearer ' + state.token;
    return h;
  }

  function createSession() {
    if (helpView) {
      try { reference = sessionStorage.getItem(tabKey); } catch (_) {}
    }
    return fetch(API + '/agents/' + agentId + '/sessions', {
      method: 'POST', credentials: pageSession && !helpView ? 'omit' : 'same-origin',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ hostOrigin: state.hostOrigin, sessionId: state.sessionId, helpView: helpView, reference: reference })
    }).then(function (r) {
      if (!r.ok) throw new Error('session ' + r.status);
      return r.json();
    }).then(function (d) {
      if (helpView) {
        if (!d.reference) throw Error('Missing Help reference');
        reference = d.reference;
        accountHelp = d.accountHelp === true;
        remember(reference);
        set(K.conv, d.conversationId || null);
        touch();
      } else {
        state.token = d.token;
        set(K.token, d.token);
      }
    });
  }

  // Calls the API; on 401 in public mode it mints a fresh session once and retries.
  function api(path, opts, retried) {
    opts = opts || {};
    opts.headers = authHeaders(opts.headers);
    if (pageSession && !helpView) opts.credentials = 'omit';
    return fetch(API + path, opts).then(function (r) {
      if (helpView && r.ok) touch();
      if (r.status === 401 && helpView) { expire(); throw Error('Help session expired'); }
      if (r.status === 401 && !preview && !retried && state.hostOrigin) {
        state.token = null; set(K.token, null); set(K.conv, null); state.convId = null;
        return createSession().then(function () { return api(path, opts, true); });
      }
      return r;
    });
  }

  function addMsg(role, text, opts) {
    var d = el('div', 'm ' + role);
    var sources = opts && opts.sources;
    if (role === 'assistant') renderMarkdown(d, text || '', sources); else d.textContent = text;
    if (opts?.attachments) addAttachmentCards(d, opts.attachments);
    if (opts && opts.incomplete) d.classList.add('incomplete');
    els.msgs.appendChild(d);
    if (sources) {
      var list = Object.keys(sources).map(function (k) { return sources[k]; }).sort(function (a, b) { return a.index - b.index; });
      var block = sourcesBlock(list);
      if (block) els.msgs.appendChild(block);
    }
    if (!opts?.sending) scroll();
    return d;
  }
  function note(text, cls) {
    var d = el('div', cls || 'note', text);
    els.msgs.appendChild(d);
    if (reading && cls === 'err') reading.action = d;
    scroll();
    return d;
  }
  var following = true;
  var reading = null;
  function resetReading() {
    reading = null;
    following = true;
    els.msgs.style.removeProperty('--reply-space');
    els.jump.hidden = true;
    els.status.textContent = '';
  }
  function clearTranscript() {
    resetReading();
    els.msgs.replaceChildren();
  }

  function installTranscript() {
    var list = els.msgs = el('div', 'msgs');
    list.tabIndex = 0;
    list.setAttribute('role', 'region');
    list.setAttribute('aria-label', 'Conversation');
    els.status = el('span', 'reply-status');
    els.status.setAttribute('role', 'status');
    els.jump = el('button', 'jump');
    els.jump.type = 'button';
    els.jump.hidden = true;
    els.jump.onclick = function () {
      var action = offscreenAction();
      var last = action || list.lastElementChild;
      if (!last) return;
      var box = last.getBoundingClientRect(), viewport = list.getBoundingClientRect();
      list.scrollTop += action ? box.top - viewport.top - 8 : box.bottom - viewport.bottom + 12;
      list.focus({ preventScroll: true });
      updateJump();
    };
    list.addEventListener('scroll', function () {
      if (!list.clientHeight) return;
      if (!reading) following = list.scrollHeight - list.scrollTop - list.clientHeight < 36;
      else if (reading.width === list.clientWidth && reading.height === list.clientHeight)
        rememberPosition();
      updateJump();
    });
    list.addEventListener('toggle', function () { if (reading) scroll(); }, true);
    new ResizeObserver(function () {
      if (reading && list.clientHeight) scroll();
    }).observe(list);
  }

  // A rotated phone may rewrap the entire conversation above the reader.
  // Keep a visible paragraph (or the pending reply) as a resize reference.
  function rememberPosition() {
    var list = els.msgs, box = list.getBoundingClientRect();
    var point = document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 3);
    var block = point?.closest('.m > *, .m, .reply-progress, .approval, .sources');
    var opening = reading.opening;
    var start = opening?.getBoundingClientRect().top;
    reading.block = start >= box.top && start < box.bottom && opening.isConnected
      ? opening : list.contains(block) ? block : null;
    reading.offset = reading.block ? reading.block.getBoundingClientRect().top - box.top : 0;
    reading.position = list.scrollTop;
    reading.width = list.clientWidth;
    reading.height = list.clientHeight;
  }

  function offscreenAction() {
    var list = els.msgs, action = reading?.action;
    if (action?.isConnected && action.getBoundingClientRect().top >= list.getBoundingClientRect().bottom - 4)
      return action;
    return null;
  }

  function updateJump() {
    var list = els.msgs, last = list.lastElementChild;
    if (!reading || !list.clientHeight || !last) return;
    var box = last.getBoundingClientRect(), viewport = list.getBoundingClientRect();
    var action = offscreenAction();
    var label = action ? (action.matches('.err') ? 'View error' : 'Review request') : 'Jump to latest';
    if (els.jump.title !== label) {
      els.jump.title = label;
      els.jump.setAttribute('aria-label', label);
      els.jump.replaceChildren(el('span', null, '↓'), el('span', 'jump-label', label));
    }
    var hide = box.bottom <= viewport.bottom + 2;
    if (hide && document.activeElement === els.jump) list.focus({ preventScroll: true });
    els.jump.hidden = hide;
  }

  function beginReply(progress) {
    // Capture the pending slot synchronously, before any network work. Neither
    // first text nor returning to the bottom should start following the stream.
    els.msgs.style.removeProperty('--reply-space');
    reading = { pending: true, opening: progress };
    scroll();
  }

  function scroll(previousPosition) {
    var list = els.msgs;
    if (!reading) {
      if (following) list.scrollTop = list.scrollHeight;
      return;
    }
    if (!list.clientHeight || !list.lastElementChild) return;
    var viewport = list.getBoundingClientRect();
    // Final Markdown and removal of the streaming cursor can shorten the
    // bubble. Restore the range before the browser clamps a short answer.
    var position = previousPosition ?? list.scrollTop;
    var resized = reading.width !== list.clientWidth || reading.height !== list.clientHeight;
    if (reading.pending) {
      var target = state.fullscreen ? Math.min(180, list.clientHeight / 3) : list.clientHeight / 4;
      var opening = reading.opening.getBoundingClientRect().top - viewport.top;
      var firstQuestion = reading.opening.previousElementSibling === list.firstElementChild;
      if (!firstQuestion || opening > list.clientHeight / 2)
        position += Math.max(0, opening - target);
    } else if (resized) {
      position = reading.block?.isConnected
        ? list.scrollTop + reading.block.getBoundingClientRect().top - viewport.top - reading.offset
        : reading.position;
      position = Math.max(0, position);
    }
    // Padding provides just enough scroll range for a short reply. Real content
    // consumes it as it arrives. It never counts as unread content.
    var end = list.lastElementChild.getBoundingClientRect().bottom - viewport.top + list.scrollTop;
    var padding = parseFloat(getComputedStyle(list).paddingBottom);
    // Plan cards can resize the viewport several times per response. Drop
    // their temporary spacer on completion. Preserve the public widget's
    // short-reply anchor but never restore a position past real content.
    if (reading.complete) position = Math.min(position, Math.max(0, end - list.clientHeight / 4));
    var reserve = reading.complete && (privateMode || !reading.opening?.isConnected) ? 0 : Math.max(0, Math.ceil(position + list.clientHeight - end - padding));
    list.style.setProperty('--reply-space', reserve + 'px');
    if (list.scrollTop !== position) list.scrollTop = position;
    reading.pending = false;
    if (resized || !reading.block?.isConnected) rememberPosition();
    updateJump();
  }

  function panelText(background) {
    if (!/^#[0-9a-f]{6}$/i.test(background)) return '#111827';
    var values = background.slice(1).match(/../g).map(function (hex) {
      var component = parseInt(hex, 16) / 255;
      return component <= 0.04045 ? component / 12.92 : Math.pow((component + 0.055) / 1.055, 2.4);
    });
    var luminance = values[0] * 0.2126 + values[1] * 0.7152 + values[2] * 0.0722;
    return luminance < 0.179 ? '#ffffff' : '#000000';
  }

  // Only bootstrapped by the first-party Help session. Separate the private
  // composer and history from the documentation agent's visitor transcript.
  var accountHelp = false, privateMode = false, privateHistory, modeBar, picker, modeButton, settingsBar, shareText, compareSettings, carriedQuestion;
  var pendingDraft;
  var sharedId = 'ffffffff-ffff-ffff-ffff-ffffffffffff';
  var hostedId = 'ffffffff-ffff-ffff-ffff-fffffffffffe';
  function asksForHosted(text) {
    return /^(?:(?:can|could|would) you |please )?(?:create|add|issue|generate|revoke|show|list)\b.*\bhosted (?:integrations?|keys?)\b/i.test(text);
  }
  function asksForShared(text) {
    if (/^(?:(?:can|could|would) you |please )?(?:test\b.*\bconnection\b|discover\b.*\b(?:mcp|tools)\b)/i.test(text)) return true;
    return /^(?:(?:can|could|would) you |please )?(?:create|define|update|edit|rename|change|append to) (?:a |an |the |my )?(?:new |shared )?(?:skill|(?:http |mcp )?connection|http tool)\b/i.test(text);
  }
  var newAgentId = '00000000-0000-0000-0000-000000000000';
  function asksForAgent(text) {
    return /^(?:(?:can|could|would) you |please )?(?:create|build|make) .{0,65}\bagent\b/i.test(text);
  }
  function appendSettings(card, changes, labels) {
    changes.forEach(function (change) {
      var row = el('div', 'draft-field');
      row.append(el('strong', null, change.field));
      [[labels[0], change.before], [labels[1], change.after]].forEach(function (pair) {
        if (!pair[0]) return;
        var line = el('div');
        var value = el('bdi', null, pair[1] === '' ? '(empty)' : pair[1]);
        line.append(el('span', null, pair[0]), value);
        row.appendChild(line);
      });
      card.appendChild(row);
    });
  }

  async function inspectSettings() {
    var id = picker.value;
    if (!privateMode || state.busy || picker.disabled || !id) return;
    compareSettings.disabled = true;
    try {
      var response = await api('/help/agents/' + encodeURIComponent(id) + '/settings', { cache: 'no-store' });
      if (!response.ok) throw Error();
      var data = await response.json();
      if (!privateMode || picker.value !== id) return;
      els.msgs.querySelector('.settings-comparison')?.remove();
      var panel = el('details', 'draft-review settings-comparison');
      var changed = data.settings.filter(function (row) { return row.before !== row.after; });
      var both = data.hasPublished && data.hasDraft;
      var status = both ? changed.length + ' draft changes' : data.hasDraft ? 'Draft only' : 'Published · no draft';
      panel.append(el('summary', null, data.name + ' · ' + status));
      panel.open = true;
      if (both) appendSettings(panel, changed, ['Live', 'Draft']);
      var rest = el('details');
      rest.append(el('summary', null, both ? 'Unchanged settings' : 'All settings'));
      rest.open = !both;
      appendSettings(rest, both ? data.settings.filter(function (row) { return row.before === row.after; }) : data.settings,
        [null, data.hasDraft ? 'Draft' : 'Live']);
      panel.append(rest);
      els.msgs.append(panel);
      panel.scrollIntoView({ block: 'start' });
    } catch (_) {
      if (privateMode && picker.value === id) note('Could not load settings. Reopen My agents.', 'err');
    } finally { compareSettings.disabled = false; }
  }

  var lifecycleActions = {
    publish: { title: 'Publish draft', button: 'Approve publication',
      scope: 'Promote the saved draft. If enabled, visitors and hosted integrations get this version immediately. A disabled agent stays disabled.' },
    enable: { title: 'Enable agent', button: 'Approve enabling',
      scope: 'Make the published version available to permitted sites and enabled hosted integrations. Private drafts stay private.' },
    delete: { title: 'Delete agent', button: 'Approve deletion',
      scope: 'Remove the agent and its draft, detach knowledge and revoke sessions. History, shared resources, integrations and keys remain. You cannot undo this in Help.' },
    disable: { title: 'Disable agent', button: 'Approve disabling',
      scope: 'Stop new visitor and hosted requests. Keep the published version, private draft, integration settings and keys.' }
  };

  var hostedActions = {
    hosted_create: { button: 'Approve creation', done: 'Integration created. No key issued.',
      scope: 'Creates one integration. History storage cannot be changed later. No key, publication or agent change.' },
    hosted_issue: { button: 'Approve key issuance', done: 'Key issued.',
      scope: 'This key grants backend access for this integration when both it and the agent are enabled. Store it securely. It will be available once.' },
    hosted_revoke: { button: 'Approve revocation', done: 'Key revoked.',
      scope: 'Permanent. Requests using this key will fail immediately. Other keys stay valid.' }
  };

  // Separate from transcript rendering, model input, session storage and review history.
  function showHostedKey(secret) {
    var dialog = el('dialog', 'hosted-secret');
    dialog.setAttribute('aria-label', 'New hosted key');
    var input = el('input');
    input.type = 'password';
    input.readOnly = true;
    input.autocomplete = 'off';
    input.setAttribute('aria-label', 'Hosted key');
    input.value = secret;
    secret = null;
    var reveal = el('button', null, 'Show');
    var copy = el('button', null, 'Copy');
    var close = el('button', 'approve', 'Done');
    var buttons = el('div', 'approval-actions');
    buttons.append(reveal, copy, close);
    dialog.append(el('strong', null, 'Save your hosted key'),
      el('p', null, 'Copy it to your server’s secret store. Once dismissed, it cannot be shown again. Never paste it into chat.'),
      input, buttons);
    reveal.onclick = function () {
      input.type = input.type === 'password' ? 'text' : 'password';
      reveal.textContent = input.type === 'password' ? 'Show' : 'Hide';
    };
    copy.onclick = async function () {
      try {
        await navigator.clipboard.writeText(input.value);
        copy.textContent = 'Copied';
      } catch (_) {
        if (!dialog.open) return;
        input.type = 'text';
        reveal.textContent = 'Hide';
        input.select();
        copy.textContent = 'Copy manually';
      }
    };
    function clear() {
      input.value = '';
      dialog.remove();
      window.removeEventListener('pagehide', clear);
    }
    close.onclick = function () { dialog.close(); clear(); };
    dialog.onclose = clear;
    window.addEventListener('pagehide', clear);
    document.body.appendChild(dialog);
    dialog.showModal();
  }

  function draftReview(review) {
    if (!privateMode || picker.value !== review.agentId) return;
    stopGuide();
    pendingDraft = review;
    planBox.open = false;
    var card = el('section', 'approval draft-review');
    card.setAttribute('aria-label', 'Review draft changes');
    var page = review.action === 'add_page';
    var creating = review.action === 'create';
    var probe = review.action === 'test' || review.action === 'discover';
    var shared = probe || review.action === 'shared';
    if (probe) card.setAttribute('aria-label', 'Review external request');
    var hosted = (review.agentId === hostedId || review.guidedStep === 'hosted') && hostedActions[review.action];
    if (hosted) card.setAttribute('aria-label', review.agentName);
    var lifecycle = lifecycleActions[review.action];
    if (lifecycle) card.setAttribute('aria-label', lifecycle.title);
    var heading = lifecycle ? lifecycle.title : hosted ? 'Review' : probe ? 'External request' : shared ? 'Workspace' : review.action === 'binding' ? 'Review assignment' : creating ? 'Create draft' : page ? 'Index a page' : review.action === 'assign' ? 'Assign library' :
      review.action === 'approve' ? 'Review visitor access' : 'Review draft';
    card.append(el('strong', null, heading + ' · ' + review.agentName));
    if (lifecycle) {
      card.appendChild(el('p', 'draft-info', lifecycle.scope));
      review.changes.forEach(function (change) {
        if (change.before === change.after) {
          var line = el('div', 'draft-field');
          line.append(el('strong', null, change.field + ' (unchanged)'), el('bdi', null, change.after || '(empty)'));
          line.lastChild.style.display = 'block';
          card.appendChild(line);
        } else appendSettings(card, [change], ['From', 'To']);
      });
    } else appendSettings(card, review.changes, hosted ? [null, 'Value'] : probe ? [null, 'Send / apply'] : creating ? [null, 'Set'] : ['From', 'To']);
    var until = new Date(review.expires);
    var scope = lifecycle ? 'Only this action will be applied.' : hosted ? hosted.scope : probe ? 'Only approve a server you trust. Blabbo will contact it once for this operation. No tool will run or be assigned.' : shared ? 'Shared change. All listed agents, including published ones, use the new definition immediately. No tool runs or new assignments.' :
      review.action === 'binding' ? 'Draft only. Preview can use assigned skills and tools. No tool runs now. Shared definitions and published access stay unchanged.' :
      creating ? 'One approval creates this private draft with standard defaults elsewhere. Preview includes future library updates. No visitor access or publication.' :
      page ? 'Approve only if you have permission to index this page in Bedrock. Indexing may incur charges.' :
      review.action === 'approve' ? 'This approval applies only to this source version in this agent’s draft. Publish the draft to update visitor access.' :
      'Only the private draft will change. Visitors keep the published version.';
    var info = el('div', 'draft-info', scope + ' Review expires at ' +
      until.toLocaleTimeString() + '. A new question replaces this review.');
    var actions = el('div', 'approval-actions');
    var save = el('button', 'approve', lifecycle ? lifecycle.button : hosted ? hosted.button : probe ? (review.action === 'test' ? 'Approve test' : 'Approve discovery') : shared ? 'Approve shared change' : creating ? 'Approve and create draft' : page ? 'Approve and index page' : 'Approve and save draft');
    var decline = el('button', null, 'Decline');
    var confirmation;
    if (review.action === 'delete') {
      var label = el('label', 'draft-info', 'Type the exact agent name to delete ' + review.agentName);
      confirmation = el('input');
      confirmation.autocomplete = 'off';
      save.disabled = true;
      confirmation.addEventListener('input', function () { save.disabled = confirmation.value !== review.agentName; });
      label.appendChild(confirmation);
      card.appendChild(label);
    }
    actions.append(save, decline);
    card.append(info, actions);
    els.msgs.appendChild(card);
    if (reading) reading.action = card;
    if (!state.busy && (shared || hosted || lifecycle)) {
      following = false;
      card.scrollIntoView({ block: 'start' });
    } else scroll();
    if (['appearance','instructions','model','tools'].includes(review.guidedStep))
      info.before(el('small', null, 'Approval also marks this plan step done.'));
    function finish(message) {
      resetReading();
      pendingDraft = null;
      actions.remove();
      info.textContent = message;
      scroll();
    }
    async function decide(approve) {
      if (state.busy || decline.disabled || (approve && save.disabled) || pendingDraft !== review || picker.value !== review.agentId) return;
      if (until <= new Date()) return finish('Review expired. Ask again for a fresh comparison.');
      save.disabled = decline.disabled = true;
      if (confirmation) confirmation.disabled = true;
      modeButton.disabled = picker.disabled = els.newConversation.disabled = els.input.disabled = els.send.disabled = true;
      info.textContent = approve ? (hosted || lifecycle ? 'Applying approved change…' : probe ? 'Contacting server…' : shared ? 'Saving shared change…' : page ? 'Queuing page…' : 'Saving draft…') : 'Declining…';
      try {
        var response = await api('/help/agents/' + encodeURIComponent(review.agentId) + '/decision', {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ proposalId: review.id, approve: approve, confirmName: approve && confirmation ? confirmation.value : undefined })
        });
        if (response.status === 412) return finish('The settings or plan changed, or the review expired. Nothing saved. Ask again.');
        if (response.status === 409) return finish('Review no longer active. Check the editor before trying again.');
        if (response.status === 422) {
          var error = await response.json().catch(function () { return {}; });
          return finish((error.message || 'The editor rejected these values.') + ' Nothing saved.');
        }
        if (!response.ok) throw Error();
        var result = await response.json();
        if (result.saved !== approve) throw Error();
        if (approve) els.msgs.querySelector('.settings-comparison')?.remove();
        if (approve && review.action === 'delete') {
          finish('Agent deleted.');
          privateHistory = null;
          picker.selectedOptions[0].remove();
          picker.value = '';
          showAgent();
          note('Agent deleted. Reload the dashboard to update the list.');
          return;
        }
        if (approve && lifecycle) {
          var status = result.enabled ? 'Enabled' : 'Disabled';
          picker.selectedOptions[0].text = result.name + ' · ' + status;
          finish(review.action === 'publish' ? 'Draft published. Agent remains ' + status.toLowerCase() + '.' :
            'Agent ' + status.toLowerCase() + '. Published settings and drafts unchanged.');
          return;
        }
        if (approve && hosted) {
          if (!result.resourceId || (review.action === 'hosted_issue' && !result.secret)) throw Error();
          finish(hosted.done + ' ');
          var link = el('a', null, 'Open integration');
          link.href = '/HostedIntegrations/Edit/' + encodeURIComponent(result.resourceId);
          link.target = '_blank';
          link.rel = 'noopener noreferrer';
          info.appendChild(link);
          if (review.action === 'hosted_issue') {
            showHostedKey(result.secret);
            delete result.secret;
          }
          return;
        }
        if (approve && shared) {
          if (!['Skills', 'Connections', 'HttpTools'].includes(result.page) || !result.resourceId) throw Error();
          if (probe) {
            finish((result.ok ? (review.action === 'test' ? 'Test passed. ' : 'Discovery finished. ') :
              'Request failed. Check the URL, credentials and timeout in Connections. ') + result.message + ' ');
            if (result.tools.length) {
              info.appendChild(el('strong', null, ' Server-provided tools (up to 20)'));
              result.tools.forEach(function (tool) {
                info.appendChild(el('div', null, tool.name + ' — ' + tool.description));
              });
              info.appendChild(el('div', null, 'Review permissions before assigning tools. Prefer the narrowest tool that fits the task.'));
            }
          } else finish('Shared resource saved. ');
          var edit = el('a', null, 'Open editor');
          edit.href = '/' + result.page + '/Edit/' + encodeURIComponent(result.resourceId);
          edit.target = '_blank';
          edit.rel = 'noopener noreferrer';
          info.appendChild(edit);
          scroll();
          return;
        }
        if (approve && creating) {
          picker.selectedOptions[0].text = '+ New agent';
          if (!result.agentId) throw Error();
          finish('Draft created. Nothing published. ');
          picker.add(new Option(review.agentName + ' · Draft', result.agentId));
          picker.value = result.agentId;
          privateHistory = null;
          settingsBar.hidden = false;
          els.input.placeholder = 'Ask about analytics, settings or changes…';
          els.msgs.querySelector('.help-create-tip')?.remove();
          editorLink(info);
          scroll();
          return;
        }
        if (approve && page) return finish('Page queued for indexing. Check Knowledge for progress. Ask me to assign the library separately.');
        if (probe) return finish('Declined. No external request sent.');
        finish(approve ? 'Draft saved. Nothing published. Reload any open editor before editing further.' : 'Declined. Nothing saved.');
      } catch (_) {
        finish('Could not confirm the result. Check the editor before retrying.');
      } finally {
        modeButton.disabled = picker.disabled = els.newConversation.disabled = els.input.disabled = els.send.disabled = false;
        if (picker.value && (approve || review.guidedStep)) loadPlan(false,null,null,!!review.guidedStep);
        if (!picker.value) els.input.disabled = els.send.disabled = true;
      }
    }
    save.addEventListener('click', function () { decide(true); });
    decline.addEventListener('click', function () { decide(false); });
  }

  // Private-mode Markdown cannot make links. Only a separate server event can
  // open a report, and only for the current picker ID and known filter values.
  function reportLink(path, findingId) {
    if (!privateMode || !picker.value || typeof path !== 'string') return;
    var views = {
      Analytics: /^Days=(7|30|90)&Traffic=(visitor|preview|all|regression|draft-test|published-test)&Mode=(all|widget|host|managed)$/,
      SourcePerformance: /^traffic=(visitors|preview|published)$/,
      Gaps: /^tests=(true|false)$/,
      Feedback: /^$/
    };
    var parts = path.split('?');
    if (parts.length > 2 || !Object.keys(views).some(function (view) {
      return parts[0] === '/Agents/' + view + '/' + picker.value && views[view].test(parts[1] || '');
    })) return;
    var link = el('a', null, 'Open report');
    link.href = path;
    link.target = '_blank';
    link.rel = 'noopener noreferrer';
    els.msgs.appendChild(link);
    if (!findingId) return;
    els.msgs.querySelector('.improvement')?.remove();
    var improve = planButton('Review improvement', function () {
      if (pendingDraft || guiding) return note('Finish the review or exit guidance first.');
      planBox.hidden = false;
      planBox.open = true;
      planBox.replaceChildren(el('summary',null,'Checking the finding…'),planStatus(''));
      planCall({action:'read'},function (data) {
        planCall({action:'improve',version:data.plan?.version,reviewId:findingId},function (review) {
          reviewRevision(data,review);
        });
      });
    });
    improve.classList.add('improvement');
    els.msgs.append(improve);
  }

  function editorLink(details) {
    var link = el('a', null, 'Open editor');
    link.href = '/Agents/Edit/' + encodeURIComponent(picker.value);
    link.target = '_blank';
    link.rel = 'noopener noreferrer';
    details.appendChild(link);
  }

  // Private state lives on the server. Discard late responses on any context switch.
  var planBox, planSerial = 0, guiding;
  function stopGuide() {
    guiding = null;
    els.msgs.querySelector('.plan-guide')?.remove();
  }

  function continuePlan() {
    if (pendingDraft) {
      note('Approve or decline the open review before continuing.');
      return;
    }
    loadPlan(false, null, null, true);
  }

  function testControls(box, plan, kind) {
    var panel = el('div','test-controls'), version = plan.version;
    box.append(panel);
    function review(data) {
      var action = data.paid ? 'Approve paid run' : 'Save test only';
      panel.replaceChildren(el('strong',null,data.name),el('div',null,data.question),
        el('div',null,data.expect === 'cited' ? 'Expect an answer with citations.' : 'Expect a fallback without an answer.'),
        el('small',null,data.paid ? 'One isolated turn on the ' + data.configuration + ' (' + data.model +
          '). Sends the question to configured knowledge and model providers. Replaces the last result. Private answers and excerpts may be kept for up to 30 days. No tools.' :
          'Save only this private question and expectation. No provider request.'));
      if (data.paid) panel.append(el('div',null,data.cost || 'Cost unknown'),el('small',null,data.basis || ''));
      function decide(approve) {
        panel.replaceChildren(planStatus(!approve ? 'Cancelling…' : data.paid ? 'Running once…' : 'Saving…'));
        planCall({action:'testDecision',version:version,reviewId:data.id,approve:approve},function (result) {
          if (result.declined) return panel.replaceChildren(planStatus('Cancelled. Recheck to start again.'));
          panel.replaceChildren(el('strong',null,result.saved ? 'Test saved. Mark done to compare.' : result.status));
          (result.failures || []).concat(result.changes || []).forEach(function (line) { panel.append(el('div',null,line)); });
          if (result.usageSummary) panel.append(el('small',null,result.usageSummary));
          if (result.answer) {
            var reply = el('div');
            window.renderComparison(reply, result.answer, result.citations);
            panel.append(reply);
          }
          var link = el('a',null,'Open saved test');
          link.href = '/Agents/Tests/' + encodeURIComponent(picker.value) + '?testId=' + encodeURIComponent(result.id);
          link.target = '_blank';
          link.rel = 'noopener noreferrer';
          panel.append(link);
          panel.scrollIntoView({block:'nearest'});
        });
      }
      panel.append(planButton(action,function () { decide(true); }),planButton('Cancel',function () { decide(false); }));
      scroll();
    }
    if (kind === 'sample') {
      var name = el('input'), question = el('input'), expect = el('select');
      name.placeholder = 'Test name';
      name.maxLength = 100;
      question.placeholder = 'Synthetic question';
      question.maxLength = 200;
      [name,question].forEach(function (field) { field.setAttribute('aria-label',field.placeholder); });
      expect.setAttribute('aria-label','Expected answer');
      expect.add(new Option('Cited answer','cited'));
      expect.add(new Option('Fallback','abstain'));
      panel.append(name,question,expect,planButton('Review test',function () {
        planCall({action:'testReview',version:version,test:{name:name.value,question:question.value,expect:expect.value}},review);
      }));
    } else {
      planCall({action:'samples',version:version},function (value) {
        if (!value.tests.length) return panel.append(el('small',null,'Reopen the test question step to save a synthetic test.'));
        var tests = el('select');
        tests.setAttribute('aria-label','Saved synthetic test');
        value.tests.forEach(function (test) { tests.add(new Option(test.name,test.id)); });
        panel.append(tests,planButton('Review comparison',function () {
          planCall({action:'testReview',version:version,reviewId:tests.value},review);
        }));
      });
    }
  }

  function guideNext(plan) {
    var guide = plan?.guide;
    if (!guide) {
      if (plan) note('Plan finished. Review completed and skipped steps in Plan.');
      else note('No saved plan here. Expand Create a plan to get started.');
      return;
    }
    var step = plan.steps.find(function (s) { return s.kind === guide.kind; });
    var box = el('section', 'plan-guide');
    box.setAttribute('aria-live','polite');
    box.append(el('strong', null, 'Step ' + (plan.steps.indexOf(step)+1) + ' of ' + plan.steps.length + ' · ' + step.label),
      el('div', null, guide.question));
    var actions = el('div','plan-buttons');
    var testing = guide.kind === 'sample' || guide.kind === 'compare';
    var routes = {source:'#knowledge',preview:'?preview=open',install:'#embed-security',instructions:'#instructions',
      model:'#model',appearance:'#appearance',origins:'#embed-security',visitors:'#knowledge',knowledge:'#knowledge'};
    if (testing) testControls(box,plan,guide.kind);
    else if (picker.value !== newAgentId) {
      var link = el('a', null, guide.kind === 'preview' ? 'Open preview' : guide.kind === 'index' ? 'Knowledge' :
        guide.kind === 'credentials' ? 'Settings' : guide.kind === 'hosted' ? 'Hosted integrations' : 'Open editor');
      link.href = guide.kind === 'index' ? '/Knowledge' : guide.kind === 'credentials' ? '/Settings' : guide.kind === 'hosted' ? '/HostedIntegrations' :
        '/Agents/Edit/' + encodeURIComponent(picker.value) + (routes[guide.kind] || '');
      link.target = '_blank';
      link.rel = 'noopener noreferrer';
      actions.append(link);
    }
    guiding = {version:plan.version, kind:step.kind, canAsk:guide.canAsk};
    if (guide.canAsk) {
      box.append(el('small',null,'Reply below to request a review for this step. Nothing changes without approval.'));
    }
    if (!step.automatic) actions.append(planButton('Mark done', function () {
      if (pendingDraft) return;
      planCall({action:'progress', version:plan.version, kind:step.kind, state:'done'}, function (value) {
        renderPlan(value,false);
        guideNext(value.plan);
      });
    }));
    actions.append(planButton('Recheck',continuePlan),planButton('Exit guidance',stopGuide));
    box.append(actions);
    els.msgs.append(box);
    resetReading();
    scroll();
  }
  function resetPlan() {
    stopGuide();
    planSerial++;
    planBox.hidden = true;
    planBox.open = false;
    planBox.replaceChildren();
  }

  function planButton(label, action, name) {
    var button = el('button', null, label);
    button.type = 'button';
    if (name) button.setAttribute('aria-label', name);
    button.onclick = function () { if (!picker.disabled && !state.busy) action(); };
    return button;
  }

  async function planCall(body, receive) {
    var id = picker.value, serial = ++planSerial;
    var controls = Array.from(planBox.querySelectorAll('button,select,input')).concat(Array.from(els.msgs.querySelectorAll('.plan-guide button')));
    var enabled = controls.filter(function (c) { return !c.disabled; });
    enabled.forEach(function (c) { c.disabled = true; });
    var feedback = planBox.querySelector('[role=status]');
    if (feedback) feedback.textContent = body.action === 'revise' ? 'Preparing revision…' : body.action === 'suggest' ? 'Planning with Haiku…' : 'Checking saved progress…';
    try {
      var r = await api('/help/agents/' + encodeURIComponent(id) + '/plan', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body)
      });
      if (serial !== planSerial) return;
      if (r.status === 409) return loadPlan(true, 'The plan changed or the review expired. Check the latest plan and try again.');
      if (!r.ok) throw Error(r.status === 429 ? 'Usage limit reached. Try later.' :
        r.status === 422 && body.action.startsWith('test') ? 'Check source readiness, test limits and provider access before retrying.' :
        r.status === 400 && body.action === 'testReview' ? 'Enter a name and question without credentials.' :
        r.status === 400 ? 'Check the goal and steps. Keep secrets out of plans.' :
        body.action === 'revise' ? 'No valid revision returned. Try a more specific change.' :
        body.action === 'suggest' ? 'Could not suggest steps. Add them manually or retry.' :
        'Could not confirm progress. Reload before retrying.');
      var data = await r.json();
      if (serial === planSerial && privateMode && id === picker.value) {
        if (feedback) feedback.textContent = '';
        receive(data);
      }
    } catch (error) {
      if (serial !== planSerial) return;
      var guideBox = els.msgs.querySelector('.plan-guide');
      if (guideBox) {
        guideBox.querySelector('[role=status]')?.remove();
        guideBox.append(planStatus(error.message));
      } else if (feedback) feedback.textContent = error.message;
      else {
        planBox.replaceChildren(el('summary', null, 'Plan unavailable'), planButton('Retry', function () { loadPlan(true); }));
        planBox.hidden = false;
      }
    } finally {
      enabled.forEach(function (c) { c.disabled = false; });
    }
  }

  function loadPlan(open, message, goal, resume) {
    resetPlan();
    if (!privateMode || !picker.value || picker.value === sharedId || picker.value === hostedId) return;
    return planCall({action:'read'}, function (data) {
      renderPlan(data, open, message);
      if (resume) guideNext(data.plan);
      if (goal && !data.plan) editPlan(data, goal);
    });
  }

  function planStatus(text) {
    var line = el('div', 'plan-status', text);
    line.setAttribute('role','status');
    return line;
  }

  function asksForRevision(text) {
    return /\b(?:revise|change|adjust|update|rework|reorder|modify|adapt|expand|extend|redo|rethink)\b.{0,60}\b(?:plan|checklist)\b|\breplan\b|\b(?:add|remove|move|drop|replace|repeat|reopen)\b.{0,100}\b(?:my|the|our|this) (?:plan|checklist)\b/i.test(text) ||
      /^(?:actually[, ]+)?(?:we(?:'re|’re| are) going to |i(?:'d|’d| would) like to |i want to |let['’]s )?(?:switch|use|move|integrate)\b.*\b(?:instead|from .+ to)\b/i.test(text);
  }

  function requestRevision(data, request) {
    if (pendingDraft) return note('Resolve the open agent review before revising the plan.');
    stopGuide();
    planBox.open = true;
    planBox.scrollTop = 0;
    var panel = el('div','plan-panel');
    var input = el('input');
    input.placeholder = 'What should change?';
    input.setAttribute('aria-label','Revision request');
    input.maxLength = 200;
    input.value = request;
    var status = planStatus('');
    function propose() {
      if (!input.value.trim() || input.value.length > 200) {
        status.textContent = 'Describe the change in 1–200 characters.';
        return;
      }
      planCall({action:'revise',version:data.plan.version,goal:input.value.trim()},function (review) {
        reviewRevision(data, review);
      });
    }
    panel.append(el('small',null,'Haiku receives your saved goal, step names and request. Leave out credentials.'),
      input, status, planButton('Suggest revision',propose),planButton('Cancel',function () { renderPlan(data,true); }));
    planBox.replaceChildren(el('summary',null,'Revise plan'), panel);
    if (request) propose();
    else input.focus();
  }

  function planFixes() {
    if (state.busy || !privateMode || !picker.value || [sharedId,hostedId,newAgentId].includes(picker.value)) return;
    if (pendingDraft || guiding) return note('Finish the open review or exit guidance before planning fixes.');
    planBox.hidden = false;
    planBox.open = true;
    planBox.replaceChildren(el('summary',null,'Plan fixes'),planStatus('Checking saved settings…'));
    planCall({action:'read'},function (data) {
      var version = data.plan?.version;
      planCall({action:'corrections',version:version},function (result) {
        var panel = el('div','plan-panel');
        var kinds = Object.keys(result.options);
        panel.append(el('div',null,kinds.length ?
          'Choose what to address. Keep existing steps and review the new order before saving. Each change needs separate approval.' :
          'No current findings to address.'));
        var inputs = kinds.map(function (kind) {
          var label = el('label','plan-row'), input = el('input');
          input.type = 'checkbox';
          input.value = kind;
          label.append(input,el('span',null,data.choices[kind]));
          panel.append(label,el('small',null,result.options[kind]));
          return input;
        });
        var status = planStatus('');
        panel.append(status);
        if (kinds.length) panel.append(planButton('Review corrective plan',function () {
          if (pendingDraft || guiding) return note('Finish the open review or exit guidance first.');
          var steps = inputs.filter(function (i) { return i.checked; }).map(function (i) { return i.value; });
          if (!steps.length) { status.textContent = 'Choose at least one finding.'; return; }
          planCall({action:'correct',version:version,steps:steps},function (review) { reviewRevision(data,review); });
        }));
        panel.append(planButton('Cancel',function () { loadPlan(false); }));
        planBox.replaceChildren(el('summary',null,'Plan fixes'),panel);
        planBox.scrollTop = 0;
      });
    });
  }

  function reviewRevision(data, review) {
    stopGuide();
    planBox.open = true;
    var panel = el('div','plan-panel revision');
    if (review.evidence) panel.append(el('strong',null,'Report evidence'),el('div','finding',review.evidence));
    panel.append(el('small',null,'Current goal'),el('div',null,data.plan?.goal || 'No saved plan'),
      el('small',null,'Proposed goal'),el('strong',null,review.goal));
    review.after.forEach(function (step,i) {
      var old = review.before.findIndex(function (s) { return s.kind === step.kind; });
      var prior = review.before[old];
      var action = !prior ? 'Add' : prior.state !== step.state ?
        (step.state === 'pending' ? 'Reopen' : 'Update') : 'Keep';
      var row = el('div','plan-change');
      row.dataset.action = action;
      row.append(el('div',null,(i+1)+'. '+step.label),el('small',null,action +
        (prior && old !== i ? ' · moved from '+(old+1) : '')+' · '+
        (prior && prior.state !== step.state ? prior.state+' → ' : '')+step.state));
      if (review.fixes?.[step.kind]) row.append(el('div',null,review.fixes[step.kind]));
      if (action === 'Reopen') row.append(el('div',null,'Repeat this check for the revised requirements.'));
      panel.append(row);
    });
    review.before.forEach(function (step,i) {
      if (!review.after.some(function (s) { return s.kind === step.kind; }))
        panel.append(el('div','plan-change','Remove step '+(i+1)+' · '+step.label+' ('+step.state+')'));
    });
    function decide(approve) {
      planCall({action:'decision',version:review.version,reviewId:review.id,approve:approve}, function (value) {
        if (!approve) return loadPlan(!!data.plan,'Kept the existing plan.');
        renderPlan(value,true,review.fixes ? 'Checklist saved. Continue for separate fix reviews.' : 'Plan revised. Agent settings unchanged.');
      });
    }
    panel.append(el('small',null,'Only the checklist changes. No agent settings, permissions or publication will change. Review expires at '+new Date(review.expires).toLocaleTimeString()+'.'),
      planStatus(''),planButton(review.fixes ? 'Approve checklist only' : 'Approve revised plan',function () { decide(true); }),
      planButton(data.plan ? 'Keep existing plan' : 'Cancel',function () { decide(false); }));
    planBox.replaceChildren(el('summary',null,review.fixes ? 'Review corrective plan' : 'Review plan revision'),panel);
    planBox.scrollTop = 0;
  }

  function renderPlan(data, open, message) {
    stopGuide();
    planBox.scrollTop = 0;
    var plan = data.plan;
    var option = picker.selectedOptions[0];
    if (option) option.text = option.text.replace(/ · Plan$/, '') + (plan ? ' · Plan' : '');
    var steps = plan ? plan.steps : [];
    var done = steps.filter(function (s) { return s.state === 'done'; }).length;
    var skipped = steps.filter(function (s) { return s.state === 'skipped'; }).length;
    var remaining = steps.length - skipped - done;
    var summary = el('summary', null, plan ? (remaining ? 'Plan' : 'Plan finished') + ' · ' + done + '/' + steps.length +
      ' done' + (skipped ? ' · ' + skipped + ' skipped' : '') : 'Create a plan');
    planBox.replaceChildren(summary);
    planBox.hidden = false;
    planBox.open = !!open;
    if (!plan) {
      editPlan(data);
      if (message) planBox.querySelector('[role=status]').textContent = message;
      planBox.open = !!open;
      return;
    }
    var panel = el('div','plan-panel');
    panel.append(el('strong', null, plan.goal));
    var progress = el('progress');
    progress.max = steps.length;
    progress.value = done + skipped;
    progress.setAttribute('aria-label','Steps finished or skipped');
    panel.append(progress);
    var next = steps.find(function (s) { return s.state === 'pending' || s.state === 'blocked'; });
    if (next) panel.append(el('div','plan-next',(next.state === 'blocked' ? 'Blocked · ' : 'Next · ') + next.label));
    if (next && plan.guide) panel.append(planButton('Continue plan', continuePlan));
    panel.append(planButton('Revise plan',function () { requestRevision(data,''); }));
    if (plan.canRestore) panel.append(planButton('Review previous plan',function () {
      planCall({action:'restore',version:plan.version},function (review) { reviewRevision(data,review); });
    }));
    steps.forEach(function (s, i) {
      var row = el('div','plan-row');
      var label = el('span', null, (i+1) + '. ' + s.label);
      var select = el('select');
      select.setAttribute('aria-label', s.label);
      var options = s.automatic ? [s.state] : ['pending','done','blocked','skipped'];
      if (s.automatic) options.push(s.state === 'skipped' ? 'pending' : 'skipped');
      options.forEach(function (v) {
        select.add(new Option(s.automatic && v === 'pending' && s.state === 'skipped' ? 'Recheck' :
          v.charAt(0).toUpperCase()+v.slice(1), v));
      });
      select.value = s.state;
      select.onchange = function () {
        var next = select.value;
        select.value = s.state;
        if (picker.disabled || state.busy) return;
        planCall({action:'progress',version:plan.version,kind:s.kind,state:next}, function (value) { renderPlan(value,true); });
      };
      row.dataset.state = s.state;
      if (s.automatic) label.append(el('small', null, ' · Auto'));
      row.append(label, select);
      panel.append(row);
    });
    panel.append(el('small', null, 'Auto checks use saved settings. Other steps are yours to track. Updating progress never changes the agent.'));
    var buttons = el('div','plan-buttons');
    buttons.append(planButton('Refresh', function () { loadPlan(true); }),
      planButton('Edit', function () { editPlan(data); }),
      planButton('Abandon', function () {
        var confirmRow = el('div','plan-buttons');
        confirmRow.append(el('span',null,'Remove this plan and its progress? Your agent stays unchanged.'),
          planButton('Remove plan',function () {
            planCall({action:'abandon',version:plan.version},function (value) { renderPlan(value,false); });
          }), planButton('Cancel',function () { confirmRow.replaceWith(buttons); }));
        buttons.replaceWith(confirmRow);
        confirmRow.scrollIntoView({block:'nearest'});
      }));
    panel.append(buttons, planStatus(message));
    planBox.append(panel);
  }

  function editPlan(data, seed) {
    stopGuide();
    var plan = data.plan, fresh = !!data.choices.create;
    var kinds = plan ? plan.steps.map(function (s) { return s.kind; }).filter(function(k){return data.choices[k];}) :
      (fresh ? ['create'] : []).concat(['instructions','preview']);
    planBox.replaceChildren(el('summary', null, plan ? 'Edit plan' : 'Create a plan'));
    planBox.open = true;
    var panel = el('div','plan-panel');
    var goal = el('input');
    goal.placeholder = 'Goal, e.g. Launch a docs assistant';
    goal.setAttribute('aria-label','Plan goal');
    goal.maxLength = 200;
    goal.value = plan ? plan.goal : (seed || '').slice(0,200);
    var list = el('div'), add = el('select'), status = planStatus('');
    add.setAttribute('aria-label','Add a step');
    function draw() {
      list.replaceChildren();
      kinds.forEach(function (k,i) {
        var row = el('div','plan-row');
        row.append(el('span',null,(i+1)+'. '+data.choices[k]));
        if (i > (fresh ? 1 : 0)) row.append(planButton('↑',function () {
          kinds.splice(i-1,0,kinds.splice(i,1)[0]); draw();
        },'Move up '+data.choices[k]));
        if (k !== 'create') row.append(planButton('×', function () { kinds.splice(i,1); draw(); },'Remove '+data.choices[k]));
        list.append(row);
      });
      add.replaceChildren(new Option('+ Add a step',''));
      Object.keys(data.choices).forEach(function (k) { if (!kinds.includes(k)) add.add(new Option(data.choices[k],k)); });
    }
    add.onchange = function () { if (add.value) { kinds.push(add.value); draw(); } };
    function valid() {
      if (goal.value.trim()) return true;
      status.textContent = 'Enter a plan goal.';
      goal.focus();
      return false;
    }
    var buttons = el('div','plan-buttons');
    buttons.append(planButton('Save plan',function () {
      if (!valid()) return;
      if (kinds.length < 2) { status.textContent = 'Choose at least two steps.'; return; }
      planCall({action:'save',goal:goal.value.trim(),steps:kinds,version:plan?.version},function (value) { renderPlan(value,true,'Plan saved.'); });
    }),planButton('Cancel',function () { renderPlan(data,!!plan); }));
    panel.append(goal,el('small',null,'Suggest sends the goal to Haiku. Save keeps it in your account. No secrets or keys.'),
      planButton('Suggest steps',function () {
        if (valid()) planCall({action:'suggest',goal:goal.value.trim()},function (value) {
          kinds = value.steps;
          if (fresh && !kinds.includes('create')) kinds.unshift('create');
          draw(); status.textContent = 'Review the suggested steps, then save.';
        });
      }),status,list,add,buttons);
    draw();
    planBox.append(panel);
  }

  function asksForPlan(text) {
    return /^(?:(?:can|could|would) you |please )?(?:plan\b|(?:make|create|build|draft|give me|show me) (?:me )?(?:a |an |my )?(?:multi-step |step-by-step )?(?:plan|checklist)\b)/i.test(text);
  }

  var historyBar, archiveDialog, returnAgent, resumeButton, openThread, historyChannel;
  function historyCall(action, thread) {
    return api('/help/history', {method:'POST', cache:'no-store',
      headers:{'Content-Type':'application/json'}, body:JSON.stringify({action:action,thread:thread})})
      .then(function (r) {
        if (!r.ok) throw Error('History unavailable');
        return action === 'list' || action === 'open' ? r.json() : null;
      });
  }

  function safeToLeaveChat() {
    if (state.busy || picker.disabled || pendingDraft || els.input.value.trim()) {
      note('Finish your message or review first.');
      return false;
    }
    return true;
  }

  function forgetArchive(thread) {
    archiveDialog.close();
    archiveDialog.replaceChildren();
    if (privateMode && openThread && (!thread || openThread === thread)) {
      openThread = null;
      clearTranscript();
      note('Saved chat removed. Your current checklist is still available.');
    }
  }

  async function reopenThread(thread) {
    // Start a clean model session. Historical text is never added to privateHistory.
    archiveDialog.close();
    if (!safeToLeaveChat()) return;
    carriedQuestion = null;
    await createFreshHelp(true);
    if (!privateMode || picker.disabled || !app.contains(picker)) return;
    picker.disabled = modeButton.disabled = els.newConversation.disabled = els.input.disabled = els.send.disabled = true;
    try {
      var saved = await historyCall('open', thread);
      picker.value = saved.agentId;
      if (!picker.value) throw Error('Missing agent');
      showAgent();
      openThread = thread;
      note('Saved chat · expires ' + new Date(saved.expiresUtc).toLocaleDateString() + '. Earlier messages are for reference only. Include context in new questions.');
      saved.turns.forEach(function (turn) {
        addMsg('user',turn.question);
        var bubble = el('div','m assistant');
        window.renderComparison(bubble,turn.answer,[]);
        if (turn.test) {
          var link = el('a',null,'Open saved test');
          link.href = '/Agents/Tests/' + encodeURIComponent(saved.agentId) + '?testId=' + encodeURIComponent(turn.test);
          link.target = '_blank';
          link.rel = 'noopener noreferrer';
          bubble.append(el('br'),link);
        }
        els.msgs.append(bubble);
      });
      els.msgs.scrollTop = els.msgs.scrollHeight;
    } catch (_) {
      note('This chat is unavailable. Select an agent and use Resume plan to check its latest checklist.', 'err');
    } finally {
      picker.disabled = modeButton.disabled = els.newConversation.disabled = false;
      els.input.disabled = els.send.disabled = !picker.value;
    }
  }

  async function recentChats(action, thread) {
    if (action && action !== 'enable') {
      var warning = action === 'delete' ? 'Permanently delete this saved chat?' :
        action === 'disable' ? 'Turn off history and permanently erase all saved Help chats?' : 'Permanently clear all saved Help chats? History will stay on.';
      if (!confirm(warning + ' Saved tests and plans will remain.')) return;
    }
    var title = el('h2',null,'Recent Help chats');
    var close = planButton('Close',function () { archiveDialog.close(); });
    var status = planStatus('Loading…');
    archiveDialog.replaceChildren(close,title,status);
    if (!archiveDialog.open) { app.append(archiveDialog); archiveDialog.showModal(); }
    try {
      if (action) {
        await historyCall(action,thread);
        if (action !== 'enable') {
          historyChannel?.postMessage(thread || null);
          if (openThread && (!thread || openThread === thread)) {
            openThread = null;
            clearTranscript();
            note('Saved chat removed. Your checklist is unchanged.');
          }
        }
      }
      var data = await historyCall('list');
      if (!status.isConnected || !archiveDialog.open) return;
      status.textContent = data.enabled ? 'History is on' : 'History is off';
      archiveDialog.append(el('p',null,'Save up to 30 encrypted chats for existing agents, with the latest 20 exchanges per chat. Each expires 30 days after its first saved message. Avoid secrets. Sensitive replies and private test evidence are excluded.'));
      if (!data.write || !data.read) archiveDialog.append(el('p',null,'History is temporarily limited. Your checklist is still available.'));
      if (!data.enabled) {
        if (data.write && data.read) archiveDialog.append(planButton('Turn on history',function () { recentChats('enable'); }));
        return;
      }
      if (!data.recent.length && data.read) archiveDialog.append(el('p',null,'No saved chats yet. Ask about an existing agent to start one.'));
      data.recent.forEach(function (row) {
        var agent = Array.from(picker.options).find(function (item) { return item.value === row.agentId; });
        if (!agent) return;
        var item = el('section');
        item.append(el('small',null,agent.text), el('strong',null,row.title || 'Saved Help chat'));
        if (row.excerpt) item.append(el('div','help-excerpt',row.excerpt));
        item.append(el('div',null,new Date(row.updatedUtc).toLocaleString() +
          (row.exchanges ? ' · ' + row.exchanges + (row.exchanges === 1 ? ' exchange' : ' exchanges') : '')),
          planButton('Open chat',function () { reopenThread(row.id); }),
          planButton('Delete',function () { recentChats('delete',row.id); }));
        archiveDialog.append(item);
      });
      archiveDialog.append(planButton('Clear history',function () { recentChats('clear'); }),
        planButton('Turn off and erase',function () { recentChats('disable'); }));
    } catch (_) { status.textContent = 'Unable to load saved chats. Close this window and try again or use Resume plan.'; }
  }

  function installHistory() {
    archiveDialog = el('dialog','help-archive');
    archiveDialog.setAttribute('aria-label','Recent Help chats');
    archiveDialog.addEventListener('close',function () { if (!archiveDialog.open) { archiveDialog.remove(); archiveDialog.replaceChildren(); } });

    historyBar = el('div','help-history');
    historyBar.hidden = true;
    resumeButton = planButton('Resume plan',function () {
      if (safeToLeaveChat()) loadPlan(false,null,null,true);
    });
    historyBar.append(planButton('Recent Help chats',function () { recentChats(); }),resumeButton);
    if (window.BroadcastChannel) {
      historyChannel = new BroadcastChannel('blabbo-help-history');
      historyChannel.onmessage = function (event) { forgetArchive(event.data); };
    }
    window.addEventListener('message', function (event) {
      if (event.origin !== location.origin || event.source !== parent || event.data?.type !== 'blabbo:resume' || !safeToLeaveChat()) return;
      returnAgent = event.data.agent;
      switchHelp(true,true);
    });
  }


  function showAgent() {
    openThread = null;
    resumeButton.hidden = !picker.value || [sharedId,hostedId].includes(picker.value);
    var seed = carriedQuestion && asksForPlan(carriedQuestion) ? carriedQuestion : null;
    if (seed && picker.value) carriedQuestion = null;
    var returning = !!returnAgent && picker.value === returnAgent && !pendingDraft;
    returnAgent = null;
    loadPlan(!!seed, null, seed, returning);
    clearTranscript();
    els.input.value = '';
    shareText.checked = false;
    var creating = picker.value === newAgentId;
    var hosted = picker.value === hostedId;
    var shared = hosted || picker.value === sharedId;
    settingsBar.hidden = !picker.value || creating || shared;
    if (picker.value && carriedQuestion) {
      els.input.value = carriedQuestion;
      carriedQuestion = null;
    }
    els.input.disabled = els.send.disabled = !picker.value;
    suggestScreens('');
    following = true;
    if (!picker.value) {
      note(picker.options.length > 1 ? 'Choose an agent to ask about its saved settings.' : 'Create an agent first to inspect its settings.');
      return;
    }
    var details = note(hosted ?
      'Create an integration, issue a key or revoke one. Each needs approval. Haiku receives names, statuses, history modes and active key labels. Never paste keys here. Choose Host or Blabbo for history.' :
      shared ?
      'Manage shared skills, connections and HTTP tools. Test connections or discover MCP tools after approval. Haiku receives your question and resource names. Use the editor for credentials. Review affected agents before saving.' :
      creating ?
      'Describe a new draft. Include a name, model, launcher color and optionally a ready library name. Haiku receives your question and available library names. You review before anything is created.' :
      'Haiku receives your question and selected settings. Save, publish, enable, disable and delete each require separate approval. ');
    if (creating) details.classList.add('help-create-tip');
    else if (!shared) editorLink(details);
    if (privateHistory?.agentId === picker.value) privateHistory.turns.forEach(function (turn) {
      addMsg('user', turn.question);
      addMsg('assistant', turn.answer);
      reportLink(turn.reportPath);
    });
    if (pendingDraft) draftReview(pendingDraft);
    els.input.placeholder = hosted ? 'Create a hosted integration called…' : shared ? 'Create a skill called…' : creating ? 'Create an agent called…' : 'Ask about settings or propose an edit…';
    scroll();
  }

  function switchHelp(makePrivate, resume) {
    if (state.busy || uploading || draftFiles.length) return;
    if (!resume && els.input.value.trim() && !confirm('Discard your unsent question and switch Help modes?')) return;
    resetPlan();
    settingsBar.hidden = true;
    if (!makePrivate) carriedQuestion = null;
    privateMode = makePrivate;
    historyBar.hidden = !makePrivate;
    els.newConversation.textContent = makePrivate ? 'New chat' : 'New';
    els.input.value = '';
    modeButton.textContent = makePrivate ? 'Back to docs' : 'My agents';
    modeButton.setAttribute('aria-pressed', String(makePrivate));
    picker.hidden = !makePrivate;
    modeBar.querySelector('span').hidden = makePrivate;
    suggestScreens('');
    if (!makePrivate) {
      els.input.disabled = els.send.disabled = false;
      els.input.placeholder = state.config.appearance.placeholder || 'Type a message…';
      try { sessionStorage.removeItem(tabKey + ':private'); } catch (_) {}
      modeButton.disabled = els.newConversation.disabled = els.input.disabled = els.send.disabled = true;
      return loadHistory().finally(function () {
        modeButton.disabled = els.newConversation.disabled = els.input.disabled = els.send.disabled = false;
      });
    }
    clearTranscript();
    note('Loading your agents…');
    picker.replaceChildren();
    picker.disabled = modeButton.disabled = els.input.disabled = els.send.disabled = els.newConversation.disabled = true;
    return api('/help/agents', { cache: 'no-store' }).then(function (r) {
      if (!r.ok) throw Error('Unavailable');
      return r.json();
    }).then(function (data) {
      picker.add(new Option('Choose an agent', ''));
      var names = new Map();
      data.items.forEach(function (item) {
        var key = item.name.trim().toLowerCase();
        names.set(key, (names.get(key) || 0) + 1);
      });
      data.items.forEach(function (item) {
        var suffix = names.get(item.name.trim().toLowerCase()) > 1 ? ' · ' + item.id.slice(-8) : '';
        picker.add(new Option(item.name + suffix + (item.published ? item.enabled ? ' · Enabled' : ' · Disabled' : ' · Draft'), item.id));
      });
      picker.add(new Option('+ New agent', newAgentId), 1);
      picker.add(new Option('Shared resources', sharedId), 2);
      picker.add(new Option('Hosted integrations', hostedId), 3);
      Array.from(picker.options).forEach(function (option) {
        if (data.plans?.includes(option.value)) option.text += ' · Plan';
      });
      pendingDraft = data.proposal;
      privateHistory = data.history;
      if (carriedQuestion && (asksForPlan(carriedQuestion) || asksForRevision(carriedQuestion))) {
        if (/new agent/i.test(carriedQuestion) || !data.items.length) picker.value = newAgentId;
        else if (data.items.length === 1) picker.value = data.items[0].id;
      }
      else if (carriedQuestion && asksForHosted(carriedQuestion)) picker.value = hostedId;
      else if (carriedQuestion && asksForShared(carriedQuestion)) picker.value = sharedId;
      else if (carriedQuestion && asksForAgent(carriedQuestion)) picker.value = newAgentId;
      else if (pendingDraft) picker.value = pendingDraft.agentId;
      else if (returnAgent) picker.value = returnAgent;
      else if (privateHistory && (!data.plans?.length || data.plans.includes(privateHistory.agentId))) picker.value = privateHistory.agentId;
      else if (data.plans?.length && !carriedQuestion) picker.value = data.plans[0];
      else if (!data.items.length) picker.value = newAgentId;
      else if (data.items.length === 1) picker.value = data.items[0].id;
      try { sessionStorage.setItem(tabKey + ':private', reference); } catch (_) {}
      showAgent();
    }).catch(function () {
      clearTranscript();
      note('Unable to load settings. Return to docs or sign in again.', 'err');
    }).finally(function () { picker.disabled = modeButton.disabled = els.newConversation.disabled = false; });
  }

  function installAccountHelp(header) {
    modeBar = el('div', 'help-mode');
    modeButton = el('button', null, 'My agents');
    modeButton.type = 'button';
    modeButton.addEventListener('click', function () { switchHelp(!privateMode); });
    picker = el('select');
    picker.hidden = true;
    picker.setAttribute('aria-label', 'Agent to inspect');
    picker.addEventListener('change', showAgent);
    modeBar.append(el('span', null, 'Documentation'), picker, modeButton);
    settingsBar = el('div', 'help-settings');
    settingsBar.hidden = true;
    compareSettings = el('button', null, 'Compare settings');
    compareSettings.type = 'button';
    compareSettings.addEventListener('click', inspectSettings);
    var label = el('label');
    shareText = el('input');
    shareText.type = 'checkbox';
    label.append(shareText, 'Share instructions and description with Haiku once');
    var diagnose = el('button', null, 'Diagnose');
    diagnose.type = 'button';
    diagnose.addEventListener('click', function () {
      if (state.busy || !privateMode || !picker.value) return;
      if (els.input.value.trim() || pendingDraft || guiding) return note('Finish your message, review or guided step before diagnosing.');
      planBox.open = false;
      els.input.value = 'Diagnose my agent and recommend fixes without making changes.';
      send();
    });
    settingsBar.append(compareSettings, diagnose, planButton('Plan fixes',planFixes), label);
    planBox = el('details','help-plan');
    planBox.hidden = true;
    installHistory();
    header.after(modeBar, historyBar, settingsBar, planBox);
  }

  function buildUi(cfg) {
    var a = cfg.appearance;
    var root = document.documentElement.style;
    root.setProperty('--primary', a.primaryColor);
    root.setProperty('--on-primary', a.textOnPrimary);
    root.setProperty('--bg', a.panelBackground);
    root.setProperty('--fg', panelText(a.panelBackground));
    document.title = a.title;

    var hd = el('div', 'hd');
    hd.appendChild(el('h1', null, a.title));
    if (pageSession) hd.appendChild(manualLink());
    if (cfg.modelSelector) {
      var sel = el('select');
      sel.setAttribute('aria-label', 'Model');
      cfg.modelSelector.families.forEach(function (f) {
        var o = el('option', null, f.charAt(0).toUpperCase() + f.slice(1)); o.value = f; sel.appendChild(o);
      });
      var saved = get(K.model);
      sel.value = cfg.modelSelector.families.indexOf(saved) >= 0 ? saved : cfg.modelSelector.defaultFamily;
      sel.addEventListener('change', function () { set(K.model, sel.value); });
      els.model = sel; hd.appendChild(sel);
    }
    var nb = el('button', null, 'New'); nb.title = 'New conversation'; nb.id = 'new-conv';
    els.newConversation = nb;
    nb.addEventListener('click', newConversation);
    hd.appendChild(nb);
    if (inFrame && !preview && !state.fullscreen) {
      document.addEventListener('keydown', function (event) {
        if (event.key === 'Escape') toHost({ type: 'agentdock:close' });
      });
      var cb = el('button', null, '\u00d7'); cb.title = 'Close'; cb.setAttribute('aria-label', 'Close');
      cb.addEventListener('click', function () { toHost({ type: 'agentdock:close' }); });
      hd.appendChild(cb);
    }

    installTranscript();
    var ft = el('div', 'ft');
    els.input = el('textarea'); els.input.rows = 1; els.input.maxLength = cfg.maxMessageChars || 4000;
    els.input.placeholder = a.placeholder || 'Type a message\u2026';
    els.input.addEventListener('keydown', function (e) {
      if (e.key === 'Enter' && !e.shiftKey && !e.isComposing && e.keyCode !== 229) {
        e.preventDefault();
        if (!e.repeat) send();
      }
    });
    els.input.setAttribute('aria-label', 'Message');
    function resizeInput() {
      els.input.style.height = 'auto';
      els.input.style.height = els.input.scrollHeight + 'px';
      scroll();
    }
    els.input.addEventListener('input', resizeInput);
    window.addEventListener('resize', function () {
      if (els.input.clientWidth) resizeInput();
    });
    els.send = el('button', null, 'Send'); els.send.id = 'send';
    els.send.addEventListener('click', function (event) {
      // The second click of a double-click on Send must not activate Stop.
      if (event.detail > 1) return;
      if (state.busy) stop(); else send();
    });
    ft.append(els.input, els.jump, els.send, els.status);

    if (!accountHelp && cfg.attachmentPolicy?.enabled && cfg.attachmentPolicy.allowedTypes.length) {
      els.files = el('div', 'attachment-list');
      els.files.setAttribute('aria-live', 'polite');
      var picker = el('input'); picker.type = 'file'; picker.multiple = true; picker.hidden = true;
      picker.accept = cfg.attachmentPolicy.allowedTypes.map(function (type) { return '.' + type; }).join(',');
      picker.onchange = function () { uploadFiles(picker.files); picker.value = ''; };
      var attach = el('button', 'attachment-picker', '＋');
      attach.setAttribute('aria-label', 'Attach files');
      attach.onclick = function () { if (!uploading && !state.busy) picker.click(); };
      ft.prepend(attach, picker);
      if (navigator.maxTouchPoints > 0 && cfg.attachmentPolicy.allowedTypes.some(function (type) {
        return ['jpg', 'jpeg', 'png', 'webp', 'gif'].includes(type);
      })) {
        var camera = el('input'); camera.type = 'file'; camera.accept = 'image/*'; camera.hidden = true;
        camera.setAttribute('capture', 'environment');
        camera.onchange = function () { uploadFiles(camera.files); camera.value = ''; };
        var take = el('button', 'attachment-picker', 'Photo');
        take.setAttribute('aria-label', 'Take a photo');
        take.onclick = function () { if (!uploading && !state.busy) camera.click(); };
        ft.prepend(take, camera);
      }
      app.addEventListener('dragover', function (event) {
        if (event.dataTransfer.types.includes('Files')) event.preventDefault();
      });
      app.addEventListener('drop', function (event) {
        if (!event.dataTransfer.files.length) return;
        event.preventDefault();
        uploadFiles(event.dataTransfer.files);
      });
      els.input.addEventListener('paste', function (event) {
        if (!event.clipboardData.files.length) return;
        event.preventDefault();
        uploadFiles(event.clipboardData.files);
      });
      app.replaceChildren(hd, els.msgs, els.files, ft);
    } else app.replaceChildren(hd, els.msgs, ft);
    if (accountHelp) installAccountHelp(hd);
  }

  function setBusy(b) {
    state.busy = b;
    if (b && document.activeElement === els.input) els.send.focus({ preventScroll: true });
    if (modeButton) modeButton.disabled = picker.disabled = b;
    els.send.textContent = b ? 'Stop' : 'Send';
    els.send.classList.toggle('stop', b);
    if (els.model) els.model.disabled = b;
    els.input.disabled = b;
    els.newConversation.disabled = b;
    app.querySelectorAll('.attachment-picker').forEach(function (button) { button.disabled = b; });
    if (!b) state.ctrl = null;
    els.msgs.classList.toggle('busy', b);
    if (!b && document.activeElement === els.send && document.hasFocus() &&
        els.msgs.clientHeight && !matchMedia('(pointer: coarse)').matches) els.input.focus({ preventScroll: true });
  }

  function loadHistory() {
    clearTranscript();
    var welcome = state.config.appearance.welcomeMessage;
    var id = get(K.conv);
    var done = function () { if (welcome && !els.msgs.querySelector('.m')) addMsg('assistant', welcome); };
    var pick = id ? Promise.resolve(id) : (state.sessionId && !state.fresh ? api('/conversations').then(function (r) {
      return r.ok ? r.json() : [];
    }).then(function (list) { return list.length ? list[0].id : null; }) : Promise.resolve(null));
    return pick.then(function (cid) {
      id = cid;
      if (!id) { state.convId = null; done(); return null; }
      set(K.conv, id);
      return loadMessages(id, done);
    });
  }

  function loadMessages(id, done) {
    return api('/conversations/' + id + '/messages').then(function (r) {
      if (!r.ok) { set(K.conv, null); state.convId = null; return; }
      return r.json().then(function (d) {
        state.convId = id;
        knownFiles.clear();
        d.messages.forEach(function (m) {
          (m.attachments || []).forEach(function (file) { knownFiles.set(file.id, file); });
        });
        var ratings = new Map((d.feedback || []).map(function (r) { return [r.id, r]; }));
        d.messages.forEach(function (m) {
          var sources = null;
          (m.citations || []).forEach(function (c) { sources = sources || {}; sources[c.index] = displayCitation(c); });
          addMsg(m.role, m.text, { incomplete: m.incomplete, sources: sources, attachments: m.attachments });
          if (m.role === 'assistant' && ratings.has(m.id)) feedbackBar(m.id, ratings.get(m.id));
        });
        (d.pendingApprovals || []).forEach(function (a) { approvalCard(a); });
      });
    }).then(done);
  }

  // Match only the user's question locally. Neither the prompt nor the
  // navigation message carries the host's URLs or current resource IDs.
  var topics = [];
  function suggestScreens(question) {
    if (!topics.length) return;
    var words = ' ' + question.toLowerCase().replace(/[^a-z0-9]+/g, ' ') + ' ';
    var matches = topics.map(function (topic) {
      var score = topic.terms.split('|').reduce(function (best, term) {
        if (!words.includes(' ' + term + ' ')) return best;
        return Math.max(best, term === 'settings' || term === 'agents' ? 1 : term.length);
      }, 0);
      return { key: topic.key, score: score };
    }).filter(function (item) { return item.score; }).sort(function (a, b) { return b.score - a.score; });
    if (matches.length && matches[0].score > 1) matches = matches.filter(function (item) { return item.score > 1; });
    toHost({ type: 'blabbo:suggest', keys: matches.slice(0, 2).map(function (item) { return item.key; }) });
  }

  async function createFreshHelp(makePrivate = true) {
    els.input.disabled = els.send.disabled = modeButton.disabled = els.newConversation.disabled = true;
    clearTranscript();
    try { sessionStorage.removeItem(tabKey + ':private'); } catch (_) {}
    remember(null);
    reference = null;
    state.convId = null;
    try {
      await createSession();
      els.newConversation.disabled = modeButton.disabled = false;
      await switchHelp(makePrivate, true);
    } catch (_) { expire(); }
  }

  function newConversation() {
    if (uploading) return;
    draftFiles = [];
    knownFiles.clear();
    paintDraftFiles();
    following = true;
    if (state.busy) return;
    suggestScreens('');
    if (accountHelp) {
      pendingDraft = null;
      privateHistory = null;
      resetPlan();
      picker.replaceChildren();
      clearTranscript();
      els.input.disabled = els.send.disabled = modeButton.disabled = els.newConversation.disabled = true;
      return createFreshHelp(privateMode);
    }
    if (helpView) remember(null);
    set(K.conv, null); state.convId = null; state.fresh = true;
    loadHistory().then(function () { state.fresh = false; });
  }

  function ensureConversation(signal) {
    if (state.convId) return Promise.resolve(state.convId);
    return api('/conversations', { method: 'POST', signal: signal }).then(function (r) {
      if (!r.ok) throw new Error('conversation ' + r.status);
      return r.json();
    }).then(function (d) { if (helpView) remember(reference); state.convId = d.id; set(K.conv, d.id); return d.id; });
  }

  function stop() {
    if (!state.busy || state.ctrl.signal.aborted) return;
    if (!privateMode && state.convId) api('/conversations/' + state.convId + '/cancel', { method: 'POST' }).catch(function () {});
    state.ctrl.abort();
  }

  function approvalCard(a) {
    var card = el('div', 'approval');
    card.dataset.id = a.toolExecutionId;
    var title = el('div', 'approval-title');
    title.appendChild(document.createTextNode('The assistant wants to use '));
    title.appendChild(el('strong', null, a.name));
    card.appendChild(title);
    if (a.summary) card.appendChild(el('pre', 'approval-summary', a.summary));
    var row = el('div', 'approval-actions');
    var yes = el('button', 'approve', 'Approve'); yes.type = 'button';
    var no = el('button', 'deny', 'Deny'); no.type = 'button';
    yes.addEventListener('click', function () { decide(a.toolExecutionId, true, card); });
    no.addEventListener('click', function () { decide(a.toolExecutionId, false, card); });
    row.appendChild(yes); row.appendChild(no); card.appendChild(row);
    els.msgs.appendChild(card);
    if (reading) reading.action = card;
    scroll();
    return card;
  }

  function decide(id, approve, card) {
    if (state.busy || !state.convId) return;
    card.classList.add('decided');
    card.querySelector('.approval-actions').replaceChildren(el('span', 'muted', approve ? 'Approved' : 'Declined'));
    runStream(function () {
      return api('/conversations/' + state.convId + '/approvals/' + id, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ approve: approve }), signal: state.ctrl.signal
      });
    }, function (d) {
      card.remove();
      note((d.error && d.error.message) || 'Something went wrong. Please try again.', 'err');
      loadHistory();
    });
  }

  function send() {
    var text = els.input.value.trim();
    if (!text || state.busy || uploading || draftFiles.some(function (file) { return file.status !== 'ready'; })) return;
    if (accountHelp && /ad_host_|blb_mgmt_|sk-ant-/i.test(text)) {
      els.input.value = '';
      note('Keep credentials out of chat. Use only the key label.', 'err');
      return;
    }
    if (privateMode) {
      if (picker.value && ![sharedId,hostedId,newAgentId].includes(picker.value) &&
          /^(?:(?:can|could|would) you |please )?(?:plan (?:the |these )?fixes|(?:make|generate|create|build|suggest) (?:a |the )?(?:corrective plan|remediation plan|plan to (?:fix|resolve|address)))\b/i.test(text)) {
        if (pendingDraft || guiding) return note('Finish the open review or exit guidance first.');
        els.input.value = '';
        els.input.style.height = 'auto';
        shareText.checked = false;
        return planFixes();
      }
      if (picker.value && picker.value !== sharedId && picker.value !== hostedId && asksForRevision(text)) {
        if (pendingDraft) return note('Resolve the open agent review before revising the plan.');
        shareText.checked = false;
        planCall({action:'read'},function (data) {
          if (!data.plan) return note('Save a plan first, then ask for a revision.');
          if (els.input.value.trim() !== text) return;
          els.input.value = '';
          els.input.style.height = 'auto';
          requestRevision(data,text);
        });
        return;
      }
      var resume = /^(?:(?:can|could|would) you |please )?(?:what(?:'s|’s| is) next|resume|continue|guide me)(?: (?:on |with |through )?(?:my |the )?plan)?[?.! ]*$/i.test(text);
      if ((asksForPlan(text) || resume || /^show progress[?.! ]*$/i.test(text)) && picker.value && picker.value !== sharedId && picker.value !== hostedId) {
        els.input.value = '';
        els.input.style.height = 'auto';
        shareText.checked = false;
        if (resume) continuePlan();
        else loadPlan(true,null,asksForPlan(text) ? text : null);
        return;
      }
      if (guiding && !guiding.canAsk) {
        note('Use the step controls or exit guidance to ask a separate question.');
        return;
      }
      if (!guiding) {
        if (picker.value !== hostedId && asksForHosted(text)) {
          picker.value = hostedId;
          showAgent();
        } else if (picker.value !== sharedId && asksForShared(text)) {
          picker.value = sharedId;
          showAgent();
        } else if (picker.value !== newAgentId && asksForAgent(text)) {
          picker.value = newAgentId;
          showAgent();
        }
      }
      if (!picker.value) return;
      var includeText = shareText.checked;
      shareText.checked = false;
      if (pendingDraft) {
        pendingDraft = null;
        els.msgs.querySelector('.draft-review .approval-actions')?.closest('.draft-review').remove();
      }
      els.input.value = '';
      els.input.style.height = 'auto';
      addMsg('user', text, { sending: true });
      runStream(function () {
        return api('/help/agents/' + encodeURIComponent(picker.value) + '/ask', {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ text: text, includeText: includeText, planVersion: guiding?.version, step: guiding?.kind }), signal: state.ctrl.signal
        });
      }, function (d, status) {
        if (status === 409) {
          note('The plan changed. Check the current step before asking again.');
          return continuePlan();
        }
        var errors = { 429: 'Help has reached a usage limit. Try again later.', 404: 'Agent unavailable. Return to docs and reopen My agents.',
          413: 'This configuration is too large for Help. Use Open editor to review it.' };
        note(errors[status] || 'Settings unavailable. Check the selected agent or try again later.', 'err');
      }, text);
      return;
    }
    if (accountHelp && !draftFiles.length && (asksForRevision(text) || asksForPlan(text) || asksForHosted(text) || asksForShared(text) || asksForAgent(text) || /^(?:add|assign|approve|attach|index) .*\b(?:knowledge|library|source|visitors)\b/i.test(text) || /^(?:(?:can|could) you |please )?(?:change|set|update|edit|review|compare|show|enable|disable|publish|adjust|increase|reduce) .{0,80}\bmy (?:agent|widget|draft)\b/i.test(text))) {
      carriedQuestion = text;
      els.input.value = '';
      return switchHelp(true);
    }
    if (accountHelp && /^(?:please )?(?:list|show(?: me)?|what are|which) (?:all )?(?:of )?my agents[?.! ]*$/i.test(text)) {
      els.input.value = '';
      return switchHelp(true);
    }
    var files = draftFiles.slice();
    draftFiles = [];
    paintDraftFiles();
    els.input.value = ''; els.input.style.height = 'auto';
    suggestScreens(text);
    var userEl = addMsg('user', text, { attachments: files, sending: true });
    runStream(function () {
      return ensureConversation(state.ctrl.signal).then(function (cid) {
        state.ctrl.signal.throwIfAborted();
        var body = { text: text, attachmentIds: files.map(function (file) { return file.id; }) };
        if (!preview) body.streamKnowledgeSections = true;
        if (els.model) body.model = els.model.value;
        return api('/conversations/' + cid + '/turns', {
          method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), signal: state.ctrl.signal
        });
      });
    }, function (d) {
      userEl.remove();
      draftFiles = files;
      paintDraftFiles();
      els.input.value = text;
      note((d.error && d.error.message) || 'Something went wrong. Please try again.', 'err');
    });
  }

  // Runs one streamed request (a chat turn or an approval decision) and renders its events.
  function runStream(request, onReject, privateQuestion) {
    state.ctrl = new AbortController();
    setBusy(true);
    var progress = el('div', 'reply-progress');
    els.status.textContent = 'Preparing reply';
    var label = el('span', null, 'Preparing reply');
    var dots = el('span', 'reply-dots');
    dots.setAttribute('aria-hidden', 'true');
    dots.append(el('i'), el('i'), el('i'));
    progress.append(label, dots);
    els.msgs.appendChild(progress);
    beginReply(progress);
    var reportPath = null, findingId = null;
    var review = null;
    var feedbackId = null;
    var botEl = null, raw = '', raf = 0, stopped = false, chip = null, toolChip = null, sources = {}, nSources = 0;
    // Early sections contain only checked text and source numbers. Never mix
    // them into the final transcript or make their links interactive.
    var sectionText = '', pendingSources = {};

    function scheduleReply() {
      if (!botEl) {
        botEl = el('div', 'm assistant streaming');
        els.status.textContent = 'Reply started';
      }
      if (!raf) raf = requestAnimationFrame(paint);
    }

    function renderReply(streaming) {
      paintReply(botEl, sectionText || raw, sectionText ? pendingSources : sources, streaming);
      if (progress.isConnected) {
        progress.replaceWith(botEl);
        if (reading) reading.opening = botEl;
      }
    }
    function paint() {
      raf = 0;
      var position = els.msgs.scrollTop;
      renderReply(true);
      scroll(position);
    }
    function finish(opts) {
      var position = els.msgs.scrollTop;
      if (raf) cancelAnimationFrame(raf);
      if (sectionText) {
        // A short notice can replace a long draft. If the reader was down
        // inside the discarded text, keep the notice in view.
        if ((!nSources || opts?.incomplete || !raw) && botEl.isConnected) {
          var opening = botEl.getBoundingClientRect().top - els.msgs.getBoundingClientRect().top;
          if (opening < 0) position = Math.max(0, position + opening - 12);
        }
        sectionText = '';
        // Stop, error or a broken connection before the authoritative answer.
        if (opts?.incomplete || !raw) {
          raw = 'Reply interrupted.';
          sources = {};
          nSources = 0;
        }
      }
      if (botEl) renderReply(!!opts?.incomplete);
      else progress.remove();
      if (nSources) {
        var block = sourcesBlock(Object.keys(sources).map(function (k) { return sources[k]; }).sort(function (a, b) { return a.index - b.index; }));
        if (block) els.msgs.appendChild(block);
      }
      if (feedbackId && botEl && !preview && !privateMode && !opts?.incomplete) feedbackBar(feedbackId);
      if (privateMode && review && !opts?.incomplete) draftReview(review);
      if (privateMode && botEl && !opts?.incomplete) {
        reportLink(reportPath, findingId);
        var turns = privateHistory?.agentId === picker.value ? privateHistory.turns : [];
        privateHistory = { agentId: picker.value, turns: turns.concat({
          question: privateQuestion, answer: raw, reportPath: reportPath
        }).slice(-4) };
      }
      if (botEl) { botEl.classList.remove('streaming'); if (opts && opts.incomplete) botEl.classList.add('incomplete'); }
      setBusy(false);
      if (reading) reading.complete = true;
      scroll(position);
      var last = reading?.action || els.msgs.lastElementChild;
      els.status.textContent = last?.classList.contains('err') ? last.textContent :
        last?.classList.contains('approval') ? 'Review requested' :
        opts?.incomplete || !botEl ? 'Reply ended' : 'Reply complete';
    }

    request().then(function (r) {
      if (!r.ok) {
        return r.json().catch(function () { return {}; }).then(function (d) { onReject(d, r.status); finish(); });
      }
      if ((r.headers.get('content-type') || '').indexOf('text/event-stream') < 0) {
        if (privateMode) { onReject({}, r.status); finish(); return; }
        return r.json().catch(function () { return {}; }).then(function () { finish(); loadHistory(); });
      }
      var reader = r.body.getReader(), dec = new TextDecoder(), buf = '';
      var awaitingCompletion = false;
      function handle(name, data) {
        if (name === 'turn.started') {
          awaitingCompletion = true;
        } else if (name === 'turn.progress') {
          if (data.stage === 'writing') label.textContent = 'Writing answer';
          if (data.stage === 'checking') label.textContent = 'Checking sources';
          if (data.stage === 'verifying') label.textContent = 'Verifying answer';
          els.status.textContent = label.textContent;
        } else if (name === 'knowledge.section' && !privateMode && !raw && data.text) {
          sectionText += data.text;
          for (var i = 1; i <= Math.min(data.sourceCount, 100); i++)
            pendingSources[i] = { kind: 'knowledge', pending: true, title: 'Source details available when complete' };
          scheduleReply();
        } else if (name === 'text.delta') {
          if (!data.text) return;
          raw += data.text;
          if (!sectionText) scheduleReply();
        } else if (name === 'citation') {
          sources[data.index] = displayCitation(data); nSources++;
        } else if (name === 'search.started') {
          chip = el('div', 'chip', 'Searching the web for \u201c' + data.query + '\u201d\u2026');
          els.msgs.appendChild(chip); scroll();
        } else if (name === 'search.completed') {
          if (chip) chip.textContent = 'Found ' + data.resultCount + ' result' + (data.resultCount === 1 ? '' : 's');
          chip = null;
        } else if (name === 'search.failed') {
          if (chip) chip.textContent = 'Search unavailable';
          chip = null;
        } else if (name === 'tool.started') {
          toolChip = el('div', 'chip', 'Using ' + data.name + '\u2026');
          els.msgs.appendChild(toolChip); scroll();
        } else if (name === 'tool.completed') {
          if (toolChip) toolChip.textContent = 'Used ' + data.name;
          toolChip = null;
        } else if (name === 'tool.failed') {
          if (toolChip) toolChip.textContent = data.name + ' failed: ' + (data.message || 'unavailable');
          toolChip = null;
        } else if (name === 'analytics.view' && privateMode && privateQuestion) {
          reportPath = data.path;
          findingId = data.findingId;
        } else if (name === 'draft.review' && privateMode && privateQuestion) {
          review = data;
        } else if (name === 'approval.required') {
          if (!botEl) progress.remove();
          approvalCard(data);
        } else if (name === 'approval.decided') {
          note(data.status === 'Expired' ? 'That request expired.' : 'Request declined.');
        } else if (name === 'message.completed') {
          awaitingCompletion = false;
          feedbackId = data.feedbackId;
          if (data.stopReason === 'cancelled') stopped = true;
          else if (data.stopReason !== 'awaiting_approval') toHost({ type: 'agentdock:unread' });
        } else if (name === 'error') {
          awaitingCompletion = false;
          if (!botEl) progress.remove();
          if (botEl) botEl.classList.add('incomplete');
          note(data.message || 'Something went wrong.', 'err');
          stopped = !!botEl;
        }
      }
      function pump() {
        return reader.read().then(function (chunk) {
          if (chunk.done) {
            // A clean HTTP EOF can still cut a multi-section reply short.
            if (awaitingCompletion) note('The reply was interrupted. Please try again.', 'err');
            finish({ incomplete: stopped || awaitingCompletion });
            return;
          }
          buf += dec.decode(chunk.value, { stream: true });
          var idx;
          while ((idx = buf.indexOf('\n\n')) >= 0) {
            var block = buf.slice(0, idx); buf = buf.slice(idx + 2);
            var name = 'message', data = '';
            block.split('\n').forEach(function (line) {
              if (line.indexOf('event:') === 0) name = line.slice(6).trim();
              else if (line.indexOf('data:') === 0) data += line.slice(5).trim();
            });
            if (data) { try { handle(name, JSON.parse(data)); } catch (e) { /* ignore malformed event */ } }
          }
          return pump();
        });
      }
      return pump();
    }).catch(function (e) {
      if (e && e.name === 'AbortError') {
        if (!botEl) note('Response stopped.');
        finish({ incomplete: !!botEl });
        return;
      }
      note('Connection problem. Please try again.', 'err');
      finish({ incomplete: !!botEl });
    });
  }

  function start() {
    return api('/agents/' + agentId + '/config').then(function (r) {
      if (!r.ok) throw new Error('config ' + r.status);
      return r.json();
    }).then(function (cfg) {
      state.config = cfg;
      buildUi(cfg);
      if (accountHelp) {
        if (returnAgent) return switchHelp(true,true);
        try { if (sessionStorage.getItem(tabKey + ':private') === reference) return switchHelp(true, true); } catch (_) {}
      }
      if (modeButton) modeButton.disabled = true;
      return loadHistory().finally(function () { if (modeButton) modeButton.disabled = false; });
    });
  }

  function manualLink() {
    var link = el('a', 'manual-link', 'User manual');
    link.href = '/help/user-manual.md';
    link.target = '_blank';
    link.rel = 'noopener noreferrer';
    return link;
  }

  function fail(msg) {
    app.replaceChildren(el('div', 'note', msg));
    if (pageSession) app.appendChild(manualLink());
  }

  function boot() {
    if (preview) {
      var m = /[#&]pt=([^&]+)/.exec(location.hash);
      if (m) { set(K.token, decodeURIComponent(m[1])); history.replaceState(null, '', location.pathname + location.search); }
      state.token = get(K.token);
      if (!state.token) return fail('Preview session missing. Reload the preview page.');
      return start().catch(function () { fail('Preview unavailable.'); });
    }
    if (!inFrame) return fail('This chat must be embedded on an allowed website.');

    window.addEventListener('message', function onInit(ev) {
      if (ev.source !== window.parent || !ev.data || ev.data.type !== 'agentdock:init') return;
      window.removeEventListener('message', onInit);
      state.hostOrigin = ev.origin;
      if (pageSession && ev.origin === location.origin && Array.isArray(ev.data.topics)) {
        topics = ev.data.topics;
        helpView = ev.data.helpView;
        if (helpView) returnAgent = ev.data.returnAgent;
      }
      state.fullscreen = ev.data.fullscreen === true;
      app.classList.toggle('fullscreen', state.fullscreen);
      var sid = typeof ev.data.sessionId === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(ev.data.sessionId) ? ev.data.sessionId.toLowerCase() : null;
      if (sid && !pageSession) { state.sessionId = sid; setKeys(sid); }
      state.token = get(K.token);
      var ready = state.token ? Promise.resolve() : createSession();
      ready.then(start).catch(function () { fail(helpView ? 'Reload this page to reconnect to Help.' : 'This assistant is not available on this site.'); });
    });
    window.parent.postMessage({ source: 'agentdock', type: 'agentdock:ready' }, '*');
  }

  boot();
})();
