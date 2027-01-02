(function () {
  'use strict';
  var script = document.currentScript;
  if (!script || !script.src) return;
  var agentId = script.getAttribute('data-agent-id');
  if (!agentId) return;
  var pageSession = script.getAttribute('data-page-session') === 'true';
  if (pageSession && window.parent !== window) return;
  var fullscreen = script.getAttribute('data-mode') === 'fullscreen';
  var adOrigin = new URL(script.src).origin;
  var rawSessionId = pageSession ? null : script.getAttribute('data-session-id');
  var sessionId = rawSessionId && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(rawSessionId.trim()) ? rawSessionId.trim() : null;

  var ICONS = {
    chat: '<path d="M4 4h16a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H9l-5 4v-4a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2z"/>',
    sparkle: '<path d="M12 2l2.2 6.3L21 10l-6.8 1.7L12 18l-2.2-6.3L3 10l6.8-1.7z"/>',
    help: '<path d="M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm1 15h-2v-2h2zm1.5-6.2c-.7.6-1.5 1-1.5 2.2h-2c0-1.9 1.1-2.6 1.8-3.2.5-.4.7-.7.7-1.1 0-.7-.6-1.2-1.5-1.2s-1.5.5-1.5 1.3H8.5c0-1.9 1.5-3.3 3.5-3.3s3.5 1.2 3.5 3c0 1-.4 1.7-1 2.5z"/>'
  };

  fetch(adOrigin + '/api/widget/v1/agents/' + encodeURIComponent(agentId) + '/config', { credentials: 'omit', referrerPolicy: pageSession ? 'no-referrer' : undefined })
    .then(function (r) { if (!r.ok) throw new Error('unavailable'); return r.json(); })
    .then(mount)
    .catch(function () { /* agent disabled or unreachable: render nothing */ });

  function mount(cfg) {
    var a = cfg.appearance;
    var host = document.createElement('div');
    host.setAttribute('data-blabbo', agentId);
    if (pageSession) host.setAttribute('data-blabbo-page-session', '');
    host.setAttribute('data-agentdock', agentId); // Legacy host selectors.
    var root = host.attachShadow({ mode: 'closed' });
    var side = a.position === 'bottom-left' ? 'left' : 'right';
    var style = document.createElement('style');
    style.textContent =
      ':host{all:initial}' +
      '.btn{position:fixed;' + side + ':20px;bottom:20px;width:56px;height:56px;border-radius:50%;border:0;cursor:pointer;z-index:2147483646;' +
      'background:' + a.primaryColor + ';color:' + a.textOnPrimary + ';box-shadow:0 4px 14px rgba(0,0,0,.25);display:flex;align-items:center;justify-content:center;padding:0}' +
      '.btn svg{width:26px;height:26px;fill:currentColor}' +
      '.dot{position:absolute;top:6px;right:6px;width:12px;height:12px;border-radius:50%;background:#ef4444;display:none}' +
      '.panel{position:fixed;' + side + ':20px;bottom:88px;width:' + a.panelWidth + 'px;height:' + a.panelHeight + 'px;max-width:calc(100vw - 24px);max-height:calc(100dvh - 108px);' +
      'border:0;border-radius:14px;overflow:hidden;box-shadow:0 10px 40px rgba(0,0,0,.3);z-index:2147483647;background:#fff;display:none}' +
      '.panel.open{display:block}.panel.site-help.open{display:flex;flex-direction:column}.site-help iframe{min-height:0;flex:1}' +
      '.help-links:not(:empty){order:1;display:flex;flex-wrap:wrap;gap:6px;padding:9px 12px;background:#fff7ed;border-top:1px solid #fed7aa;color:#7c2d12;font:600 13px/1.4 system-ui;max-height:30%;overflow:auto}' +
      '.help-links a{color:inherit;background:white;border:1px solid #fdba74;border-radius:8px;padding:6px 9px;text-decoration:none}' +
      '.help-links a:hover,.help-links a:focus-visible{background:#ffedd5;text-decoration:underline}' +
      '.panel iframe{width:100%;height:100%;border:0;display:block}' +
      '@media (max-width:480px){.panel{left:8px;right:8px;bottom:86px;width:auto;height:calc(100dvh - 94px);max-height:none}}' +
      '.panel.fullscreen{inset:0;width:100%;height:100dvh;max-width:none;max-height:none;border-radius:0;box-shadow:none}';
    var btn = document.createElement('button');
    btn.className = 'btn'; btn.type = 'button'; btn.setAttribute('aria-label', a.title); btn.setAttribute('aria-expanded', 'false');
    btn.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true">' + (ICONS[a.iconPreset] || ICONS.chat) + '</svg><span class="dot"></span>';
    var dot = btn.querySelector('.dot');
    var panel = document.createElement('div'); panel.className = 'panel';
    panel.id = 'blabbo-panel';
    btn.setAttribute('aria-controls', panel.id);
    root.appendChild(style);
    root.appendChild(panel);
    if (!fullscreen) root.appendChild(btn);
    panel.setAttribute('role', fullscreen ? 'region' : 'dialog');
    panel.setAttribute('aria-label', a.title);
    if (fullscreen) panel.classList.add('fullscreen');
    document.body.appendChild(host);

    // The keyboard can shrink the visual viewport without resizing the iframe.
    var viewport = window.visualViewport;
    function fitViewport() {
      if (!viewport || viewport.scale !== 1) return;
      var offset = Math.max(0, window.innerHeight - viewport.height - viewport.offsetTop);
      if (fullscreen) {
        panel.style.top = viewport.offsetTop + 'px';
        panel.style.height = viewport.height + 'px';
      } else {
        btn.style.bottom = (offset + 20) + 'px';
        panel.style.bottom = (offset + 88) + 'px';
        panel.style.maxHeight = Math.max(0, viewport.height - 100) + 'px';
      }
    }
    if (viewport) {
      viewport.addEventListener('resize', fitViewport);
      viewport.addEventListener('scroll', fitViewport);
      fitViewport();
    }

    var navigation = pageSession && adOrigin === location.origin && window.blabboHelpNavigation;
    var suggest = navigation && navigation.agentId === agentId ? navigation.mount(panel, close) : null;
    var helpView = suggest && script.dataset.helpView;
    var frame = null, returnAgent;
    if (helpView) document.querySelectorAll('[data-resume-help]').forEach(function (button) {
      button.hidden = false;
      button.onclick = function () {
        if (frame) frame.contentWindow.postMessage({type:'blabbo:resume',agent:button.dataset.resumeHelp},adOrigin);
        else returnAgent = button.dataset.resumeHelp;
        open();
      };
    });
    function open() {
      if (!frame) {
        frame = document.createElement('iframe');
        frame.title = a.title;
        frame.allow = 'clipboard-write';
        if (pageSession) frame.referrerPolicy = 'no-referrer';
        frame.src = adOrigin + '/embed/' + encodeURIComponent(agentId) + '?v=1' + (pageSession ? '&pageSession=true' : '');
        panel.prepend(frame);
      }
      panel.classList.add('open'); btn.setAttribute('aria-expanded', 'true'); dot.style.display = 'none';
      if (pageSession) frame.focus();
    }
    function close() {
      if (fullscreen) return;
      panel.classList.remove('open');
      btn.setAttribute('aria-expanded', 'false');
      btn.focus();
    }
    function discard() {
      if (!frame) return;
      if (suggest) suggest([]);
      returnAgent = null;
      frame.remove();
      frame = null;
      panel.classList.remove('open');
      btn.setAttribute('aria-expanded', 'false');
    }
    if (pageSession) window.addEventListener('pagehide', discard);
    if (helpView) {
      // Do not redisplay a background tab's transcript before checking its browser identity.
      var check = 0;
      function validate() {
        if (!frame) return;
        var current = ++check;
        frame.style.visibility = 'hidden';
        if (document.hidden) return;
        fetch('/api/widget/v1/help/view', { cache: 'no-store', headers: { 'X-Help-View': helpView } })
          .then(function (r) {
            if (current !== check || !frame) return;
            if (r.status === 204) frame.style.visibility = '';
            else discard();
          }).catch(function () { if (current === check) discard(); });
      }
      document.addEventListener('visibilitychange', validate);
      window.addEventListener('focus', validate);
      if (window.BroadcastChannel) {
        var channel = new BroadcastChannel('blabbo-help');
        channel.onmessage = function () { if (!document.hidden) validate(); };
        channel.postMessage('check');
      }
    }
    // Only the first-party Help widget can adopt the public site's demo links.
    if (helpView) document.querySelectorAll('[data-open-help]').forEach(function (link) {
      link.textContent = 'Try Blabbo Help';
      link.addEventListener('click', function (event) {
        if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        open();
      });
    });
    btn.addEventListener('click', function () { panel.classList.contains('open') ? close() : open(); });

    window.addEventListener('message', function (ev) {
      if (ev.origin !== adOrigin || !frame || ev.source !== frame.contentWindow) return;
      var d = ev.data;
      if (!d || d.source !== 'agentdock') return;
      if (d.type === 'agentdock:ready') frame.contentWindow.postMessage({ source: 'agentdock', type: 'agentdock:init', v: 1, sessionId: sessionId, fullscreen: fullscreen,
        returnAgent: returnAgent, helpView: helpView || undefined, topics: suggest ? navigation.topics : undefined }, adOrigin);
      else if (helpView && d.type === 'blabbo:expired') discard();
      else if (suggest && d.type === 'blabbo:suggest' && Array.isArray(d.keys)) suggest(d.keys);
      else if (d.type === 'agentdock:close') close();
      else if (d.type === 'agentdock:unread' && !panel.classList.contains('open')) dot.style.display = 'block';
    });
    if (fullscreen) open();
  }
})();
