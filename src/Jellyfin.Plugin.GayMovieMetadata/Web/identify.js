(() => {
    'use strict';

    const fields = '.identifyDialog .txtLookupId[data-providerkey="GEVI"], .identifyDialog .txtLookupId[data-providerkey="IAFD"]';

    function button(text) {
        const el = document.createElement('button');
        el.type = 'button';
        el.className = 'raised emby-button';
        el.textContent = text;
        return el;
    }

    function enhance(input) {
        const field = input.closest('.inputContainer');
        const form = input.closest('.popupIdentifyForm');
        if (!field || !form || field.querySelector('.gmm-search')) return;
        const provider = input.dataset.providerkey;
        const toggle = button('Search');
        toggle.classList.add('gmm-search');
        toggle.setAttribute('aria-label', 'Search ' + provider);
        const choices = document.createElement('div');
        choices.id = 'gmm-choices-' + provider;
        choices.setAttribute('role', 'group');
        choices.setAttribute('aria-label', provider + ' search source');
        toggle.setAttribute('aria-controls', choices.id);
        choices.hidden = true;
        toggle.setAttribute('aria-expanded', 'false');

        function expand(open) {
            choices.hidden = !open;
            toggle.setAttribute('aria-expanded', String(open));
        }
        toggle.addEventListener('click', () => {
            expand(choices.hidden);
            if (!choices.hidden) choices.firstElementChild.focus();
        });
        choices.addEventListener('keydown', event => {
            if (event.key === 'Escape') {
                event.preventDefault();
                event.stopPropagation();
                expand(false);
                toggle.focus();
            }
        });
        for (const [label, mode] of [['Movie name', 'Name'], ['Filename', 'Filename']]) {
            const action = button(label);
            action.disabled = mode === 'Filename' && !form.querySelector('.txtPath')?.textContent.trim();
            action.addEventListener('click', () => {
                expand(false);
                // The native form supplies the real item ID even when opened from a library grid.
                const command = document.createElement('input');
                command.type = 'hidden';
                command.className = 'txtLookupId';
                command.dataset.providerkey = 'GayMovieMetadata.Search';
                command.value = provider + '/' + mode;
                form.append(command);
                try {
                    const dialog = form.closest('.identifyDialog');
                    const results = dialog.querySelector('.identificationSearchResults');
                    if (results) {
                        const observer = new MutationObserver(() => {
                            if (results.classList.contains('hide')) return;
                            observer.disconnect();
                            const list = results.querySelector('.identificationSearchResultList');
                            if (list && !list.childElementCount) {
                                const note = document.createElement('p');
                                note.setAttribute('role', 'status');
                                note.textContent = 'No matches from ' + provider + '. Try the other search source or enter a catalog ID.';
                                list.append(note);
                            }
                        });
                        observer.observe(results, {attributes: true, attributeFilter: ['class']});
                        dialog.addEventListener('close', () => observer.disconnect(), {once: true});
                    }
                    form.requestSubmit();
                } finally {
                    command.remove();
                }
            });
            choices.append(action);
        }
        field.style.display = 'grid';
        field.style.gridTemplateColumns = 'minmax(0, 1fr) auto';
        field.style.columnGap = '.65em';
        input.style.gridArea = '2 / 1';
        input.style.minWidth = '0';
        toggle.style.gridArea = '2 / 2';
        toggle.style.margin = '0';
        choices.style.gridArea = '3 / 1 / auto / -1';
        field.append(toggle, choices);
    }

    function inspect(node) {
        if (node.nodeType !== Node.ELEMENT_NODE) return;
        if (node.matches(fields)) enhance(node);
        else node.querySelectorAll(fields).forEach(enhance);
    }
    document.querySelectorAll(fields).forEach(enhance);
    new MutationObserver(changes => {
        for (const change of changes) change.addedNodes.forEach(inspect);
    }).observe(document.body, {childList: true, subtree: true});
})();
