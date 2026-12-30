(() => {
  const toggle = document.querySelector('#toggle');
  const menu = document.querySelector('#menu');
  const small = matchMedia('(max-width:960px)');
  function expand(open) {
    toggle.hidden = !small.matches;
    toggle.setAttribute('aria-expanded', String(open));
    menu.hidden = small.matches && !open;
  }
  expand(false);
  small.addEventListener('change', () => expand(false));
  toggle.onclick = () => expand(menu.hidden);
  menu.onclick = () => expand(false);
  document.addEventListener('keydown', event => {
    if (event.key === 'Escape' && small.matches && !menu.hidden) {
      expand(false);
      toggle.focus();
    }
  });

  // Scrollable reference tables need a keyboard stop at narrow widths.
  const tables = document.querySelectorAll('.guide table');
  if (tables.length) {
    const observer = new ResizeObserver(entries => {
      for (const { target } of entries) {
        if (target.scrollWidth > target.clientWidth) target.tabIndex = 0;
        else target.removeAttribute('tabindex');
      }
    });
    tables.forEach(table => observer.observe(table));
  }

  const samples = document.querySelector('.samples');
  if (!samples) return;
  const snippets = samples.querySelectorAll('pre');
  const tabs = samples.querySelectorAll('[aria-pressed]');
  const status = samples.querySelector('p');
  const copy = samples.querySelector('#copy');
  function select(index) {
    tabs.forEach((tab, i) => {
      tab.setAttribute('aria-pressed', String(i === index));
      snippets[i].hidden = i !== index;
    });
    status.textContent = index === 0 ? 'Replace YOUR_AGENT_ID and add the script before </body> on an allowed site.'
      : 'Server only. Set the environment variables for an integration with host-managed history and no tools. Derive both IDs from the authenticated session.';
    copy.textContent = 'Copy';
  }
  tabs.forEach((tab, i) => tab.onclick = () => select(i));
  samples.querySelector('.line').hidden = false;
  select(0);
  copy.onclick = async () => {
    const code = samples.querySelector('pre:not([hidden])');
    try {
      await navigator.clipboard.writeText(code.textContent);
      copy.textContent = 'Copied';
    } catch {
      window.getSelection().selectAllChildren(code);
      status.textContent = 'Code selected. Use your browser’s Copy command.';
    }
  };
})();
