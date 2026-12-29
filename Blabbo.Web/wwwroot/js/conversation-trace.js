document.querySelectorAll('.copy-trace').forEach(button => {
    button.addEventListener('click', async () => {
        const report = button.parentElement.querySelector('textarea');
        const status = button.nextElementSibling;
        try {
            await navigator.clipboard.writeText(report.value);
            status.textContent = 'Report copied without conversation text.';
        } catch {
            report.hidden = false;
            report.select();
            status.textContent = 'Select and copy the report below.';
        }
    });
});
document.querySelector('.response-trace[open]')?.scrollIntoView({block: 'center'});
document.querySelectorAll('.preview-question').forEach(button => {
    button.addEventListener('click', () => {
        const test = document.querySelector('.knowledge-test');
        test.open = true;
        test.querySelector('select').value = 'false';
        test.querySelector('[name=capture]').checked = false;
        const input = test.querySelector('textarea');
        input.value = button.parentElement.querySelector('.turn-text').textContent;
        input.focus();
        test.scrollIntoView({block: 'center'});
    });
});
function openKnowledgeTest() {
    const test = document.querySelector('.knowledge-test');
    if (test && location.hash === '#knowledge-test') {
        test.open = true;
        test.scrollIntoView({block: 'start'});
    }
}
window.addEventListener('hashchange', openKnowledgeTest);
openKnowledgeTest();
