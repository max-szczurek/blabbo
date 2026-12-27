(() => {
    const panel = document.querySelector('#knowledge[data-panel-url]');
    if (!panel) return;
    const create = panel.querySelector('#library-create');
    const add = panel.querySelector('#source-add');
    const draft = panel.querySelector('#knowledge-draft');
    const feedback = panel.querySelector('#knowledge-feedback');
    const picker = add.elements.libraryId;
    const kind = add.elements.kind;
    const choices = () => panel.querySelector('#knowledge-choices');
    const tracking = () => !!panel.querySelector('[data-processing]');
    let timer, busy = false, generation = 0;

    function say(message, error = false) {
        feedback.textContent = message;
        feedback.className = error ? 'error' : 'notice';
    }

    function showFields() {
        for (const group of add.querySelectorAll('[data-kind]')) {
            group.hidden = !group.dataset.kind.split(' ').includes(kind.value);
            for (const field of group.querySelectorAll('input, textarea, select')) field.disabled = group.hidden;
        }
    }
    kind.addEventListener('change', showFields);
    showFields();
    if (picker.options.length === 2) picker.selectedIndex = 1;

    function schedule() {
        clearTimeout(timer);
        if (!busy && !document.hidden && tracking()) timer = setTimeout(() => refresh(), 4500);
    }

    async function refresh(selectId) {
        const request = ++generation;
        try {
            const response = await fetch(panel.dataset.panelUrl, { cache: 'no-store', redirect: 'error' });
            if (!response.ok) throw new Error();
            const next = new DOMParser().parseFromString(await response.text(), 'text/html').querySelector('#knowledge-choices');
            if (!next) throw new Error();
            if (request !== generation) return;

            const current = choices();
            const wasProcessing = tracking();
            const focused = current.contains(document.activeElement) ? document.activeElement : null;
            // Include the version in the key. Never transfer approval to a replacement.
            const edits = new Map([...current.querySelectorAll('input')].map(i => [i.value, i.checked]));
            for (const input of next.querySelectorAll('input')) {
                if (edits.has(input.value)) input.checked = edits.get(input.value);
                if (input.name === 'libraryIds' && input.value === selectId) input.checked = true;
            }
            const target = selectId || picker.value;
            const options = [...next.querySelectorAll('[data-library]')].map(row =>
                new Option(row.dataset.name, row.dataset.library));
            picker.replaceChildren(new Option('Choose a library', ''), ...options);
            picker.value = target;
            if (!picker.value) picker.selectedIndex = 0;
            if (current.innerHTML !== next.innerHTML || selectId) {
                next.querySelector('.knowledge-progress').open = current.querySelector('.knowledge-progress').open;
                current.replaceWith(next);
                if (focused) [...next.querySelectorAll('input,button,a')].find(el =>
                    el.tagName === focused.tagName && el.value === focused.value &&
                    el.dataset.retry === focused.dataset.retry && el.href === focused.href)?.focus({ preventScroll: true });
            }
            if (!busy && wasProcessing && !tracking())
                say('Processing finished. Review source status and save your selections.');
        } catch {
            say('Could not refresh the library list. Check your connection and refresh before adding the same source again.', true);
        } finally { schedule(); }
    }

    async function send(body) {
        const res = await fetch(add.action, { method: 'POST', body, redirect: 'error' });
        const data = await res.json().catch(() => null);
        if (!res.ok || !data?.libraryId)
            throw new Error(data?.error || 'Could not save. Check the library and your sign-in before retrying.');
        return data.libraryId;
    }

    async function run(operation) {
        if (busy) return;
        busy = true;
        generation++;
        clearTimeout(timer);
        const controls = panel.querySelectorAll('button:not(:disabled)');
        controls.forEach(button => button.disabled = true);
        const area = panel.querySelector('#add-knowledge');
        area.inert = true;
        let selected;
        try { selected = await operation(); }
        catch (error) { say(error.message, true); }
        finally {
            await refresh(selected);
            busy = false;
            area.inert = false;
            controls.forEach(button => button.disabled = false);
            schedule();
        }
    }
    create?.addEventListener('submit', event => {
        event.preventDefault();
        run(async () => {
            say('Creating library…');
            const id = await send(new FormData(create));
            create.reset();
            say('Library created. Add sources below, then save the selection to this draft.');
            return id;
        });
    });
    add.addEventListener('submit', event => {
        event.preventDefault();
        run(async () => {
            const files = kind.value === 'upload' ? [...add.elements.file.files] : [null];
            const row = [...panel.querySelectorAll('[data-library]')].find(r => r.dataset.library === picker.value);
            if (!row || row.querySelectorAll('.source-choice').length + files.length > 5)
                throw new Error('Choose a library with enough space. Each library holds up to five sources.');
            if (files.some(f => f && (!f.size || f.size > 10 * 1024 * 1024)))
                throw new Error('Choose nonempty files up to 10 MB each.');
            const body = new FormData(add);
            let id;
            for (const [index, file] of files.entries()) {
                if (file) body.set('file', file);
                say(file ? 'Uploading ' + (index + 1) + ' of ' + files.length + '…' : 'Adding source…');
                try { id = await send(body); }
                catch (error) {
                    if (!index) throw error;
                    add.elements.file.value = '';
                    say(index + ' uploaded. Select the remaining files again, starting with ' + file.name + '. ' + error.message, true);
                    return id;
                }
            }
            add.reset();
            showFields();
            say('Added privately. Processing will update here. Select any visitor sources when ready.');
            return id;
        });
    });

    panel.addEventListener('click', event => {
        if (event.target.closest('[data-open-add]')) panel.querySelector('#add-knowledge').open = true;
        if (event.target.closest('[data-review-knowledge]')) document.querySelector('#publish-box').open = true;
        const retry = event.target.closest('[data-retry]');
        if (retry) run(async () => {
            const body = new FormData();
            body.set('__RequestVerificationToken', add.elements.__RequestVerificationToken.value);
            body.set('kind', 'retry');
            body.set('libraryId', retry.closest('[data-library]').dataset.library);
            body.set('sourceId', retry.dataset.retry);
            await send(body);
            say('Processing requested.');
        });
    });
    draft.addEventListener('change', event => {
        const field = event.target;
        const row = field.closest('[data-library]');
        if (!row) return;
        if (field.name === 'visitorSourceApprovals' && field.checked) row.querySelector('[name=libraryIds]').checked = true;
        if (field.name === 'libraryIds' && !field.checked)
            row.querySelectorAll('[name=visitorSourceApprovals]').forEach(box => box.checked = false);
    });
    if (location.hash === '#knowledge-visitor-status' || location.hash === '#knowledge-checklist-heading')
        panel.querySelector('.knowledge-progress').open = true;
    let saving = false;
    draft.addEventListener('submit', event => {
        if (busy) event.preventDefault();
        else saving = true;
    });
    window.addEventListener('beforeunload', event => {
        if (!saving && (busy || [...draft.querySelectorAll('input[type=checkbox]')].some(i => i.checked !== i.defaultChecked)))
            event.preventDefault();
    });
    document.addEventListener('visibilitychange', schedule);
    schedule();
})();
