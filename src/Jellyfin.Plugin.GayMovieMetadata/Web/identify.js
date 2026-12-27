(() => {
    'use strict';

    const fields = '.identifyDialog .txtLookupId[data-providerkey="GEVI"], .identifyDialog .txtLookupId[data-providerkey="IAFD"]';

    function element(tag, className, text) {
        const el = document.createElement(tag);
        if (className) el.className = className;
        if (text) el.textContent = text;
        return el;
    }

    function button(text) {
        const el = document.createElement('button');
        el.type = 'button';
        el.className = 'raised emby-button';
        el.textContent = text;
        return el;
    }

    function loadStyles() {
        if (document.getElementById('gmm-review-css') || !window.ApiClient) return;
        const link = element('link');
        link.id = 'gmm-review-css';
        link.rel = 'stylesheet';
        link.href = window.ApiClient.getUrl('web/ConfigurationPage', {name: 'GayMovieMetadataIdentify.css'});
        document.head.append(link);
    }

    function resultRow(candidate, provider, index) {
        const hit = candidate.Result;
        const id = hit.ProviderIds[provider];
        const scene = provider === 'GEVI' && id?.startsWith('episode/');
        const row = element('label', 'gmm-row');
        const art = element('span', 'gmm-art');
        art.setAttribute('aria-hidden', 'true');
        art.append(element('span', 'material-icons', scene ? 'movie' : 'theaters'));
        if (hit.ImageUrl && /^https?:\/\//i.test(hit.ImageUrl)) {
            const img = element('img');
            img.alt = '';
            img.loading = 'lazy';
            img.referrerPolicy = 'no-referrer';
            img.addEventListener('error', () => img.remove(), {once: true});
            img.src = hit.ImageUrl;
            art.append(img);
        }

        const body = element('span', 'gmm-details');
        const title = element('span', 'gmm-title');
        title.append(element('strong', '', candidate.Title || hit.Name), element('span', 'gmm-kind', scene ? 'Scene' : 'Movie'));
        body.append(title);
        const metadata = [hit.ProductionYear, ...(candidate.Studios || [])].filter(Boolean);
        if (metadata.length) body.append(element('span', 'gmm-meta', metadata.join(' · ')));
        if (candidate.Cast?.length) body.append(element('span', 'gmm-meta', 'Cast · ' + candidate.Cast.join(', ')));
        const reference = element('span', 'gmm-reference', provider + ' ID ');
        reference.append(element('bdi', '', id));
        body.append(reference);
        const radio = element('input');
        radio.type = 'radio';
        radio.name = 'gmm-match';
        radio.value = String(index);
        row.append(art, body, radio);
        return row;
    }

    function showReview(form, toggle, provider, mode, data) {
        const dialog = form.closest('.identifyDialog');
        const results = dialog.querySelector('.identificationSearchResults');
        const list = results.querySelector('.identificationSearchResultList');
        const confirmation = dialog.querySelector('.identifyOptionsForm');
        const inner = form.parentElement;
        const section = element('section', 'gmm-review');
        const heading = element('h2', '', 'Review search results');
        heading.id = 'gmm-review-heading';
        section.setAttribute('aria-labelledby', heading.id);
        const source = element('div', 'gmm-source');
        const icon = element('span', 'material-icons', mode === 'Filename' && !data.ById ? 'insert_drive_file' : 'search');
        icon.setAttribute('aria-hidden', 'true');
        const sourceText = element('div');
        const sourceLabel = data.ById ? provider + ' ID' : mode === 'Filename' ? 'filename' : 'movie name';
        sourceText.append(element('span', 'gmm-source-label', 'Searched ' + sourceLabel));
        if (data.Input) sourceText.append(element('bdi', '', data.Input));
        source.append(icon, sourceText);

        const group = element('fieldset', 'gmm-matches');
        const offer = data.Candidates.findIndex(c => c.Result.SearchProviderName === 'IAFD link only');
        const rows = [];
        data.Candidates.forEach((candidate, index) => {
            if (index !== offer) rows.push(resultRow(candidate, provider, index));
        });
        const count = rows.length;
        const messages = {
            Disabled: provider + ' is disabled for this search. Check the plugin and library settings.',
            Unsupported: provider + ' does not supply metadata for this item.',
            Incomplete: provider + ' could not complete the search. You can go back and try again.',
            Failed: 'The search could not be completed. Go back and try again.'
        };
        const message = messages[data.Status];
        const legend = count ? count + (count === 1 ? ' match from ' : ' matches from ') + provider
            : message ? 'Search unavailable' : 'No matches from ' + provider;
        const countLabel = element('legend', '', legend);
        countLabel.tabIndex = -1;
        group.append(countLabel, ...rows);
        if (message || !count) {
            const note = element('p', 'gmm-note', message || (offer >= 0
                ? 'No IAFD metadata matched. You can review the film link you entered.'
                : 'Try the other search source, edit the movie name or enter a catalog ID.'));
            note.id = 'gmm-review-note';
            countLabel.setAttribute('aria-describedby', note.id);
            group.append(note);
        }
        const footer = element('div', 'formDialogFooter gmm-actions');
        const hint = element('span', 'gmm-hint');
        const cancel = button('Cancel');
        const proceed = button(offer >= 0 ? 'Review IAFD link' : 'Continue');
        proceed.classList.add('button-submit');
        proceed.hidden = !count && offer < 0;
        footer.append(hint, cancel, proceed);
        section.append(heading, source, group, footer);
        inner.append(section);
        results.classList.add('hide');
        const back = button('Back');
        back.classList.add('formDialogFooterItem');
        confirmation.querySelector('.formDialogFooter').prepend(back);
        const listeners = new AbortController();
        const options = {capture: true, signal: listeners.signal};
        const checked = () => group.querySelector('input:checked');
        if (count === 1) rows[0].querySelector('input').checked = true;
        function update() {
            proceed.disabled = !checked() && offer < 0;
            hint.textContent = !count ? '' : checked() ? 'Next, confirm your selection in Jellyfin.' : 'Choose a match to continue.';
        }
        function focusChoice() {
            (checked() || countLabel).focus();
        }
        function cleanUp() {
            listeners.abort();
            section.remove();
            back.remove();
        }
        function goBack() {
            if (section.hidden) {
                confirmation.classList.add('hide');
                inner.classList.remove('dialog-content-centered');
                section.hidden = false;
                focusChoice();
            } else {
                cleanUp();
                form.classList.remove('hide');
                inner.classList.add('dialog-content-centered');
                toggle.focus();
            }
        }
        cancel.addEventListener('click', goBack);
        back.addEventListener('click', goBack);
        dialog.querySelector('.btnCancel').addEventListener('click', event => {
            event.stopImmediatePropagation();
            goBack();
        }, options);
        function handleBack(event) {
            event.preventDefault();
            event.stopPropagation();
            goBack();
        }
        dialog.addEventListener('keydown', event => {
            if (['Escape', 'BrowserBack', 'GoBack', 'GamepadB'].includes(event.key)) handleBack(event);
        }, options);
        dialog.addEventListener('command', event => {
            if (event.detail?.command === 'back') handleBack(event);
        }, options);
        dialog.addEventListener('close', cleanUp, {once: true, signal: listeners.signal});
        group.addEventListener('change', update);
        proceed.addEventListener('click', () => {
            const index = checked()?.value ?? offer;
            const card = list.querySelector('[data-index="' + index + '"]');
            if (!card) return;
            section.hidden = true;
            card.click(); // The native handler holds the original result, including any IAFD confirmation.
        });
        update();
        dialog.querySelector('.formDialogContent').scrollTop = 0;
        focusChoice();
    }

    function search(form, toggle, provider, mode) {
        if (form.inert || !form.reportValidity()) return;
        const command = element('input', 'txtLookupId');
        command.type = 'hidden';
        command.dataset.providerkey = 'GayMovieMetadata.Search';
        command.value = provider + '/' + mode;
        form.append(command);
        const api = window.ApiClient;
        const ajax = api?.ajax;
        const ownAjax = api && Object.hasOwn(api, 'ajax');
        // The native submit supplies the real ItemId even from a library grid. Adapt only its
        // synchronous Movie search call, then immediately restore the client for all other callers.
        if (ajax) api.ajax = function (request, ...args) {
            const url = new URL(request.url, document.baseURI);
            if (request.type !== 'POST' || !url.pathname.endsWith('/Items/RemoteSearch/Movie')
                || JSON.parse(request.data).SearchInfo?.ProviderIds?.['GayMovieMetadata.Search'] !== command.value)
                return ajax.call(this, request, ...args);
            url.searchParams.set('gmmReview', '1');
            form.inert = true;
            const dialog = form.closest('.identifyDialog');
            const results = dialog.querySelector('.identificationSearchResults');
            const fallback = mode === 'Filename' ? form.querySelector('.txtPath')?.textContent.split(/[\\/]/).pop()
                : form.querySelector('#txtLookupName')?.value;
            const render = data => {
                form.inert = false;
                if (dialog.isConnected) {
                    const observer = new MutationObserver(() => {
                        if (results.classList.contains('hide')) return;
                        stop();
                        showReview(form, toggle, provider, mode, data);
                    });
                    function stop() {
                        observer.disconnect();
                        dialog.removeEventListener('close', stop);
                    }
                    observer.observe(results, {attributes: true, attributeFilter: ['class']});
                    dialog.addEventListener('close', stop, {once: true});
                }
                return data.Candidates.map(c => c.Result);
            };
            return ajax.call(this, {...request, url: url.href}, ...args).then(
                response => render(Array.isArray(response) ? {Input: fallback, Candidates: response.map(Result => ({Result}))} : response),
                () => render({Input: fallback, Status: 'Failed', Candidates: []})
            );
        };
        try {
            form.requestSubmit();
        } finally {
            if (ajax && ownAjax) api.ajax = ajax;
            else if (ajax) delete api.ajax;
            command.remove();
        }
    }

    function enableLinkOnly(input, form) {
        const dialog = form.closest('.identifyDialog');
        const results = dialog.querySelector('.identificationSearchResults');
        const list = results?.querySelector('.identificationSearchResultList');
        const confirmation = dialog.querySelector('.identifyOptionsForm');
        if (!list || !confirmation) return;

        form.addEventListener('submit', () => {
            const smartMode = form.querySelector('[data-providerkey="GayMovieMetadata.Search"]')?.value;
            if (!input.value.trim() || (smartMode && !smartMode.startsWith('IAFD/'))) return;
            const marker = document.createElement('input');
            marker.type = 'hidden';
            marker.className = 'txtLookupId';
            marker.dataset.providerkey = 'GayMovieMetadata.IafdLink';
            marker.value = 'offer';
            form.append(marker);
            // A user-initiated submit can run microtasks between event listeners.
            // Keep the marker through the native form handler, then discard it.
            setTimeout(() => marker.remove(), 0);
        }, true);

        const observer = new MutationObserver(() => {
            const card = list.querySelector('.card');
            if (card?.querySelector('.cardText-secondary')?.textContent !== 'IAFD link only') return;
            const note = document.createElement('p');
            note.setAttribute('role', 'status');
            note.textContent = 'No IAFD metadata matched. You can save the film link you entered.';
            list.prepend(note);
            // Keep Jellyfin's own click handler, item identity and confirmation path.
            card.className = 'raised emby-button';
            card.textContent = 'Review IAFD link';
            card.dataset.gmmLinkOnly = 'true';
        });
        observer.observe(list, {childList: true});
        dialog.addEventListener('close', () => observer.disconnect(), {once: true});
        const submitLabel = confirmation.querySelector('.btnSubmit span');
        const normalLabel = submitLabel?.textContent;
        let linkOnly = false;
        list.addEventListener('click', event => {
            const card = event.target.closest('[data-index]');
            if (!card) return;
            linkOnly = card.dataset.gmmLinkOnly === 'true';
            confirmation.querySelector('.checkboxContainer')?.classList.toggle('hide', linkOnly);
            if (submitLabel) submitLabel.textContent = linkOnly ? 'Save link only' : normalLabel;
            if (linkOnly) confirmation.querySelector('.selectedSearchResult')?.append(element('p', '', 'Only the IAFD link will be updated.'));
        });
        confirmation.addEventListener('submit', () => {
            const api = window.ApiClient;
            const events = window.Events;
            if (!linkOnly || !api || !events) return;
            // Native Apply closes Identify on either outcome. Surface a rejected confirmation.
            const failed = (_event, failure) => {
                if (!failure?.url?.includes('/Items/RemoteSearch/Apply/')) return;
                window.Dashboard?.alert(failure.status === 409
                    ? 'This IAFD confirmation is no longer current. Reopen Identify and try again.'
                    : 'Jellyfin could not save the IAFD link. Reopen Identify and try again.');
            };
            events.on(api, 'requestfail', failed);
            dialog.addEventListener('close', () => events.off(api, 'requestfail', failed), {once: true});
        }, true);
    }

    function enhance(input) {
        const field = input.closest('.inputContainer');
        const form = input.closest('.popupIdentifyForm');
        if (!field || !form || field.querySelector('.gmm-search')) return;
        loadStyles();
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
                search(form, toggle, provider, mode);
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
        if (provider === 'IAFD') enableLinkOnly(input, form);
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
