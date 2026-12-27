// Runs only in the Blabbo site shell. The widget gets topic names, never URLs or resource IDs.
(() => {
  'use strict';
  const script = document.currentScript;
  const routes = JSON.parse(script.dataset.routes);
  const byKey = new Map(routes.map(route => [route.key, route]));
  const local = href => typeof href === 'string' && /^\/(?![\/\\])/.test(href)
    && new URL(href, location.origin).origin === location.origin;

  function reveal(target) {
    if (target.matches('details')) target.open = true;
    target.tabIndex = -1;
    target.focus({ preventScroll: true });
    target.scrollIntoView({ block: 'center' });
  }

  // Choose explicitly when several resources are available. Read only links and
  // headings from the authorized page, never IDs supplied in a chat message.
  function choose(title, choices, empty) {
    const box = document.createElement('section');
    box.id = 'help-choices';
    box.className = 'card wide';
    const heading = document.createElement('h2');
    heading.textContent = choices.length ? title : empty;
    box.append(heading);
    for (const [label, href] of choices) {
      if (!local(href)) continue;
      const link = document.createElement('a');
      link.href = href;
      link.textContent = label;
      box.append(link, document.createElement('br'));
    }
    const headingRow = document.querySelector('main h1');
    (headingRow.closest('header, .row-between') || headingRow).after(box);
    reveal(box);
  }

  function followFragment() {
    const hash = location.hash.slice(1);
    document.getElementById('help-choices')?.remove();
    if (hash.startsWith('edit-')) {
      const route = byKey.get(hash.slice(5) + '.edit');
      if (route?.href !== location.pathname + location.hash) return;
      const choices = Array.from(document.querySelectorAll('main td a[data-help-edit]'),
        a => [a.textContent, a.getAttribute('href')]);
      choose(route.label, choices, 'There is nothing to edit yet.');
      return;
    }
    if (hash.startsWith('choose-') && document.getElementById('new-agent')) {
      const key = hash.slice(7);
      const route = byKey.get('agent.' + key);
      if (!route) return;
      const choices = [];
      for (const card of document.querySelectorAll('.agent-card')) {
        const editor = card.querySelector('h2 a');
        const target = Array.from(card.querySelectorAll('a[data-help-agent]'))
          .find(link => link.dataset.helpAgent === key);
        if (editor) choices.push([editor.textContent, target?.getAttribute('href') || editor.getAttribute('href') + '#' + key]);
      }
      choose(route.label, choices, 'Create an agent to configure this setting.');
      return;
    }
    if (hash.startsWith('help-') && document.querySelector('[data-knowledge-progress-url]')) {
      const route = byKey.get(hash.slice(5));
      if (!route || !route.href?.endsWith('#' + hash)) return;
      const targets = Array.from(document.querySelectorAll('[data-help-source]'))
        .filter(node => node.dataset.helpSource === route.key);
      if (targets.length === 1) return reveal(targets[0]);
      if (!targets.length) {
        const create = document.getElementById(route.key === 'website' ? 'create-website' : 'create-library');
        if (create && !document.querySelector('[data-knowledge-library]')) return reveal(create);
      }
      choose(route.label + ' · Choose a library', targets.map(node =>
        [node.closest('[data-knowledge-library]').querySelector('h2').textContent, location.pathname + '#' + node.id]),
        'No library currently supports this action. Check the source status or create a library.');
      return;
    }
    if (!hash) return;
    const target = document.getElementById(hash);
    if (!target) return;
    if (hash === 'add-knowledge' && target.closest('#knowledge')) {
      document.querySelector('.editor-nav a[href="#knowledge"]')?.click();
      reveal(target);
      return;
    }
    const section = Array.from(document.querySelectorAll('.editor-nav a')).find(a => a.hash === location.hash);
    if (section) section.click();
    if (section || target.hasAttribute('data-help-source') || hash === 'publish-box') reveal(target);
  }
  window.addEventListener('hashchange', followFragment);
  window.addEventListener('DOMContentLoaded', () => { if (location.hash) followFragment(); });

  // The main agent form already has its own beforeunload guard.
  const changed = new Set();
  document.addEventListener('input', event => {
    const form = event.target.form;
    if (form && form.id !== 'agent-settings') changed.add(form);
  });
  document.addEventListener('submit', event => changed.delete(event.target));

  function mount(panel, close) {
    panel.classList.add('site-help');
    const nav = document.createElement('nav');
    nav.setAttribute('aria-label', 'Suggested screens');
    nav.setAttribute('aria-live', 'polite');
    nav.className = 'help-links';
    panel.append(nav);
    return keys => {
      nav.replaceChildren();
      for (const key of keys.slice(0, 2)) {
        const route = byKey.get(key);
        if (!route) continue;
        if (!route.href) {
          const note = document.createElement('span');
          note.textContent = route.label;
          nav.append(note);
          continue;
        }
        if (!local(route.href)) continue;
        const link = document.createElement('a');
        link.href = route.href;
        link.textContent = route.label + ' →';
        link.addEventListener('click', event => {
          if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
          if (link.pathname === location.pathname && link.search === location.search && !link.hash) {
            event.preventDefault();
            close();
            const heading = document.querySelector('main h1');
            if (heading) reveal(heading);
            return;
          }
          if (link.pathname === location.pathname && link.hash) {
            close();
            event.preventDefault();
            history.replaceState(history.state, '', link.hash);
            followFragment();
          } else if (changed.size && !confirm('Leave this page and lose unsaved changes?')) {
            event.preventDefault();
          }
        });
        nav.append(link);
      }
    };
  }
  window.blabboHelpNavigation = {
    agentId: script.dataset.agentId,
    topics: routes.map(({key, terms}) => ({key, terms})),
    mount
  };
})();
