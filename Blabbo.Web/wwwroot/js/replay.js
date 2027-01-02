const replay = document.querySelector('.replay-form');
replay?.addEventListener('submit', event => {
    if (replay.ariaBusy === 'true') return event.preventDefault();
    replay.ariaBusy = 'true';
    replay.querySelector('[role=status]').textContent =
        event.submitter?.value === 'run' ? 'Running comparison…' : 'Saving test…';
});
window.addEventListener('pageshow', () => {
    if (replay) {
        replay.ariaBusy = 'false';
        replay.querySelector('[role=status]').textContent = '';
    }
});
document.querySelectorAll('.replay-answer[data-citations]').forEach(node => {
    window.renderComparison(node, node.textContent, JSON.parse(node.dataset.citations));
    node.removeAttribute('data-citations');
});
document.querySelector('#comparison')?.scrollIntoView({block: 'start'});
