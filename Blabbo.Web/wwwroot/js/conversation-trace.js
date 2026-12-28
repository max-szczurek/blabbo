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
