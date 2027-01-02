// Shared by private Help and the owner knowledge test page. Markdown can only
// supply formatting. Source labels, destinations and excerpts come from the run.
window.renderComparison = function (root, text, citations) {
  'use strict';
  function element(tag, content) {
    var node = document.createElement(tag);
    if (content != null) node.textContent = content;
    return node;
  }
  var body = element('div');
  body.className = 'comparison-text';
  root.replaceChildren(body);
  if (window.marked && window.DOMPurify) {
    var renderer = new marked.Renderer();
    renderer.html = function () { return ''; };
    var html = marked.parse(text, {renderer: renderer, breaks: true, gfm: true, async: false});
    body.innerHTML = DOMPurify.sanitize(html, {
      ALLOWED_TAGS: ['p','br','strong','em','del','ul','ol','li','blockquote','pre','code','h1','h2','h3','h4','h5','h6','hr','table','thead','tbody','tr','th','td'],
      ALLOWED_ATTR: [], ALLOW_DATA_ATTR: false, ALLOW_ARIA_ATTR: false
    });
  } else body.textContent = text;

  var list = element('div'), sources = new Map(), origin;
  list.className = 'comparison-sources';
  (citations || []).forEach(function (source) {
    var id = source.index;
    if (!Number.isSafeInteger(id) || id < 1 || sources.has(id)) return;
    var item = element('details'), label = element('summary', id + '. ' + (source.title || 'Source'));
    item.append(label, element('p', source.citedText || 'Excerpt unavailable.'));
    if (source.url && source.kind !== 'knowledge-file') {
      try {
        var url = new URL(source.url);
        if (/^https?:$/.test(url.protocol) && !url.username && !url.password && !url.search && !url.hash) {
          var link = element('a', 'Open source page');
          link.href = url.href;
          link.target = '_blank';
          link.rel = 'noopener noreferrer nofollow';
          item.append(link);
        }
      } catch (_) { /* Keep the excerpt without a destination. */ }
    }
    item.addEventListener('keydown', function (event) {
      if (event.key !== 'Escape') return;
      event.stopPropagation();
      item.open = false;
      (origin || label).focus();
    });
    sources.set(id, {item: item, label: label});
    list.append(item);
  });
  if (sources.size) {
    list.prepend(element('strong', 'Sources (' + sources.size + ')'));
    root.append(list);
  }
  var walker = document.createTreeWalker(body, NodeFilter.SHOW_TEXT);
  var nodes = [];
  while (walker.nextNode()) {
    var current = walker.currentNode;
    if (current.nodeValue.includes('⟦') && !current.parentElement.closest('code, pre')) nodes.push(current);
  }
  nodes.forEach(function (node) {
    var parts = node.nodeValue.split(/⟦(\d+)⟧/g);
    node.replaceWith(...parts.map(function (part, i) {
      if (i % 2 === 0) return part;
      var source = sources.get(Number(part));
      if (!source) return ' [source unavailable]';
      var button = element('button', part);
      button.type = 'button';
      button.className = 'comparison-cite';
      button.setAttribute('aria-label', 'View source ' + source.label.textContent);
      button.onclick = function () {
        origin = button;
        source.item.open = true;
        source.label.focus({preventScroll:true});
        source.item.scrollIntoView({block:'nearest'});
      };
      return button;
    }));
  });
};
