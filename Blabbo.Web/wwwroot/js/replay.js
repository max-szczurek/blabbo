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
document.querySelector('#comparison')?.scrollIntoView({block: 'start'});
