// Optional end-to-end check for tests/server_smoke.py --browser. Install Playwright and its Chromium browser.
const fs = require('node:fs');
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const info = JSON.parse(fs.readFileSync(0, 'utf8'));

async function openIdentify(page, item) {
    await page.goto('about:blank');
    await page.goto(info.url + '/web/#/details?id=' + item + '&serverId=' + info.server);
    await page.locator('.btnMoreCommands:visible').first().click();
    await page.getByText('Identify', {exact: true}).filter({visible: true}).first().click();
    await page.locator('.identifyDialog .txtLookupId').first().waitFor();
}

function request(page, path, body, contentType = 'application/json') {
    return page.evaluate(async ({path, body, contentType}) => {
        const api = window.ApiClient;
        const response = await fetch(api.getUrl(path), {
            method: body === undefined ? 'GET' : 'POST',
            headers: {'Content-Type': contentType,
                Authorization: 'MediaBrowser Client="Identify test", Device="Disposable browser", DeviceId="identify-web", Version="1", Token="' + api.accessToken() + '"'},
            body: contentType === 'application/json' ? JSON.stringify(body) : body
        });
        const text = await response.text();
        return {status: response.status, value: text && response.headers.get('Content-Type')?.includes('json') ? JSON.parse(text) : text || null};
    }, {path, body, contentType});
}

async function smartSearch(page, provider, source) {
    await page.getByRole('button', {name: 'Search ' + provider, exact: true}).click();
    const response = page.waitForResponse(r => r.url().includes('/Items/RemoteSearch/Movie') && r.request().method() === 'POST');
    await page.getByRole('button', {name: source, exact: true}).click();
    const result = await response;
    assert(result.ok());
    await page.getByRole('heading', {name: 'Review search results'}).waitFor();
    return result.json();
}

async function checkReviewChoices(page, item) {
    await openIdentify(page, item);
    let searches = 0;
    let applies = 0;
    const count = req => {
        if (req.url().includes('/Items/RemoteSearch/Movie')) searches++;
        if (req.url().includes('/Items/RemoteSearch/Apply/')) applies++;
    };
    page.on('request', count);
    const form = page.locator('.popupIdentifyForm');
    const name = form.locator('#txtLookupName');
    const year = form.locator('#txtLookupYear');
    const other = form.locator('#txtLookupImdb');
    const review = page.locator('.gmm-review');
    const proceed = review.getByRole('button', {name: 'Continue'});
    await name.fill('Catalog Lookalikes');
    await year.fill('2020');
    await other.fill('tt1234567');
    const first = await smartSearch(page, 'IAFD', 'Movie name');
    assert.equal(first.Input, 'Catalog Lookalikes');
    assert.equal(first.Candidates.length, 2);
    assert.equal(await review.getByRole('radio', {checked: true}).count(), 0);
    assert(await proceed.isDisabled());
    assert.deepEqual(await review.locator('.gmm-title strong').allTextContents(), ['Catalog Lookalikes', 'Catalog Lookalikes']);
    await review.getByText('2020 · West Studio').waitFor();
    await review.getByText('2020 · East Studio').waitFor();
    assert.equal(await review.locator('.gmm-art img').count(), 0);
    const selected = review.getByRole('radio').nth(1);
    await review.getByRole('radio').first().focus();
    await page.keyboard.press('ArrowDown');
    assert(await selected.isChecked());
    await proceed.click();
    const confirm = page.locator('.identifyOptionsForm');
    assert(await confirm.locator('#chkIdentifyReplaceImages').isChecked());
    await confirm.getByRole('button', {name: 'Back', exact: true}).click();
    assert(await selected.isChecked());
    await page.keyboard.press('Escape');
    assert.equal(await name.inputValue(), 'Catalog Lookalikes');
    assert.equal(await year.inputValue(), '2020');
    assert.equal(await other.inputValue(), 'tt1234567');
    assert(await form.getByRole('button', {name: 'Search IAFD'}).evaluate(el => el === document.activeElement));

    await name.fill('Unlisted Fixture');
    await smartSearch(page, 'IAFD', 'Movie name');
    await review.getByText('No matches from IAFD', {exact: true}).waitFor();
    assert.equal(await proceed.isVisible(), false);
    await review.getByRole('button', {name: 'Cancel'}).click();
    assert.equal(await name.inputValue(), 'Unlisted Fixture');
    const endpoint = '**/Items/RemoteSearch/Movie?gmmReview=1';
    await page.route(endpoint, route => route.fulfill({status: 503, body: 'Offline'}), {times: 1});
    await form.getByRole('button', {name: 'Search IAFD'}).click();
    await form.getByRole('button', {name: 'Movie name'}).click();
    await review.getByText('Search unavailable').waitFor();
    await review.getByRole('button', {name: 'Cancel'}).click();
    await name.fill('Catalog Lookalikes');
    await page.setViewportSize({width: 390, height: 760});
    const retry = await smartSearch(page, 'IAFD', 'Movie name');
    assert(await review.evaluate(el => el.scrollWidth <= el.clientWidth + 1), 'Review fits a narrow screen');
    await selected.check();
    await proceed.click();
    assert.equal(searches, 4, 'Each search made exactly one lookup including the failed one');
    assert.equal(applies, 0, 'Selecting, continuing and cancelling did not apply anything');
    await confirm.getByText('Replace existing images', {exact: true}).click();
    assert.equal(await confirm.locator('#chkIdentifyReplaceImages').isChecked(), false);
    const applied = page.waitForResponse(r => r.url().includes('/Items/RemoteSearch/Apply/'));
    await confirm.getByRole('button', {name: 'OK', exact: true}).click();
    const saved = await applied;
    assert(saved.ok());
    assert.deepEqual(saved.request().postDataJSON(), retry.Candidates[1].Result);
    assert.equal(new URL(saved.url()).searchParams.get('ReplaceAllImages'), 'false');
    assert.equal(applies, 1);
    assert.equal((await request(page, 'Items/' + item)).value.ProviderIds.IAFD, retry.Candidates[1].Result.ProviderIds.IAFD);
    page.off('request', count);
    await page.setViewportSize({width: 1280, height: 900});
    console.log('Checked duplicate titles, second-result Apply, Cancel, Back, zero matches, a failed search and narrow layout.');
}

async function checkLinkOnly(page, test, other) {
    const marker = 'GayMovieMetadata.IafdLink';
    const id = '90000000-0000-4000-8000-000000000099';
    const url = 'https://www.iafd.com/title.rme/id=' + id;
    const legacy = 'https://www.iafd.com/title.rme/title=fictional+fixture/year=1999';
    const itemUrl = 'Items/' + test.item;
    const apply = 'Items/RemoteSearch/Apply/';
    const search = (input, item = test.item) => request(page, 'Items/RemoteSearch/Movie', {
        ItemId: item, SearchInfo: {ProviderIds: {IAFD: input, [marker]: 'offer'}}
    });
    console.log('Checking pasted IAFD ID and metadata edit permissions');
    await openIdentify(page, test.item);
    const current = await request(page, itemUrl);
    assert.equal(current.status, 200, 'Read disposable movie before link-only test');
    const before = current.value;
    const foreign = {...before.ProviderIds, Imdb: 'tt999999999999'};
    assert.equal((await request(page, itemUrl, {...before, Overview: 'Edited by the library owner.', ProviderIds: foreign})).status, 204);
    const poster = fs.readFileSync(require.resolve('../assets/catalog.png')).toString('base64');
    assert.equal((await request(page, itemUrl + '/Images/Primary', poster, 'image/png')).status, 204);
    const baseline = (await request(page, itemUrl)).value;
    assert(baseline.ImageTags.Primary);
    for (const bad of ['wrong', '00000000-0000-0000-0000-000000000000', url + '#scene1',
        url.replace('title.rme', 'person.rme'), url.replace('iafd.com', 'example.com')]) {
        assert.deepEqual((await search(bad)).value, []);
    }
    const [eligible] = (await search(url)).value;
    assert.equal(eligible?.SearchProviderName, 'IAFD link only', 'Server offered an unmatched film');
    const disabled = (await request(page, 'Items?Recursive=true&IncludeItemTypes=Movie&SearchTerm=Catalog%20Disabled')).value.Items[0];
    assert.deepEqual((await search(url, disabled.Id)).value, []);
    for (const edit of [{LockData: true}, {ProviderIds: {...foreign, GEVI: 'episode/900001'}}]) {
        assert.equal((await request(page, itemUrl, {...baseline, ...edit})).status, 204);
        assert.deepEqual((await search(url)).value, []);
        assert.equal((await request(page, apply + test.item, eligible)).status, 409);
        assert.equal((await request(page, itemUrl, baseline)).status, 204);
    }
    const configUrl = 'Plugins/5187a69e-723a-4a8c-971d-fe16082506e1/Configuration';
    const config = (await request(page, configUrl)).value;
    assert.equal((await request(page, configUrl, {...config, EnableIafd: false})).status, 204);
    assert.deepEqual((await search(url)).value, []);
    assert.equal((await request(page, apply + test.item, eligible)).status, 409);
    assert.equal((await request(page, configUrl, config)).status, 204);
    await page.locator('#txtLookupIAFD').fill(url);
    const lookup = page.waitForResponse(r => r.url().includes('/Items/RemoteSearch/Movie') && r.request().method() === 'POST');
    await page.locator('.popupIdentifyForm button[type=submit]').click();
    const searched = await lookup;
    assert.equal(searched.request().postDataJSON().SearchInfo.ProviderIds[marker], 'offer', 'Web requested a link-only offer');
    const [offer] = await searched.json();
    assert.equal(offer?.SearchProviderName, 'IAFD link only', 'Identify offered the pasted film');
    await page.getByRole('button', {name: 'Review IAFD link'}).click();
    assert.equal(await page.locator('.identifyOptionsForm .checkboxContainer').isVisible(), false);
    assert((await page.locator('.selectedSearchResult').innerText()).includes(id));
    assert.deepEqual((await request(page, itemUrl)).value.ProviderIds, foreign);
    if (other) assert.equal((await request(page, apply + other.item, offer)).status, 403);
    const applied = page.waitForResponse(r => r.url().includes('/RemoteSearch/Apply/') && r.request().method() === 'POST');
    await page.getByRole('button', {name: 'Save link only'}).click();
    assert.equal((await applied).status(), 204);
    await page.locator('.identifyOptionsForm').waitFor({state: 'hidden'});
    const saved = (await request(page, itemUrl)).value;
    assert.deepEqual(saved.ProviderIds, {...foreign, IAFD: id});
    for (const key of ['Name', 'People', 'Overview', 'ProductionYear', 'Studios', 'ImageTags', 'BackdropImageTags']) {
        assert.deepEqual(saved[key], baseline[key], key);
    }
    for (const mode of ['Movie name', 'Filename']) {
        console.log('Checking unmatched IAFD film from ' + mode);
        await openIdentify(page, test.item);
        const field = page.locator('#txtLookupIAFD');
        await field.fill(legacy + '/fictional_fixture.htm');
        const review = await smartSearch(page, 'IAFD', mode);
        assert.equal(review.ById, true);
        assert.equal(review.Candidates[0].Result.SearchProviderName, 'IAFD link only');
        await page.locator('.gmm-review').getByRole('button', {name: 'Review IAFD link'}).click();
        assert((await page.locator('.selectedSearchResult').innerText()).includes(id));
        if (mode === 'Movie name') {
            await page.locator('.identifyDialog .btnCancel').click();
            await page.locator('.gmm-review').getByRole('button', {name: 'Cancel'}).click();
            assert.equal((await request(page, itemUrl)).value.ProviderIds.IAFD, id);
        } else {
            const confirmation = page.waitForResponse(r => r.url().includes('/RemoteSearch/Apply/') && r.request().method() === 'POST');
            await page.getByRole('button', {name: 'Save link only'}).click();
            assert.equal((await confirmation).status(), 204);
        }
    }
    assert.equal((await request(page, itemUrl)).value.ProviderIds.IAFD, legacy);
    assert.equal((await request(page, apply + test.item, offer)).status, 409);
    console.log('Checking an intervening IAFD edit during confirmation');
    await openIdentify(page, test.item);
    await page.locator('#txtLookupIAFD').fill(url);
    await page.locator('.popupIdentifyForm button[type=submit]').click();
    await page.getByRole('button', {name: 'Review IAFD link'}).click();
    const edited = {...baseline, ProviderIds: {...foreign, IAFD: '90000000-0000-4000-8000-000000000098'}};
    assert.equal((await request(page, itemUrl, edited)).status, 204);
    const conflict = page.waitForResponse(r => r.url().includes('/RemoteSearch/Apply/') && r.request().method() === 'POST');
    await page.getByRole('button', {name: 'Save link only'}).click();
    assert.equal((await conflict).status(), 409);
    await page.getByText('This IAFD confirmation is no longer current. Reopen Identify and try again.', {exact: true}).waitFor();
    assert.deepEqual((await request(page, itemUrl)).value.ProviderIds, edited.ProviderIds);
    assert.equal((await request(page, itemUrl, before)).status, 204);
    console.log('Checked explicit IAFD UUID and legacy links, preserving other metadata and rejecting a stale confirmation.');
}

async function run() {
    const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE });
    try {
        const page = await browser.newPage({ locale: 'en-US', viewport: {width: 1280, height: 900} });
        page.setDefaultTimeout(25000);
        await page.route(/^https?:/, route => new URL(route.request().url()).origin === new URL(info.url).origin
            ? route.continue() : route.abort());
        await page.goto(info.url + '/web/');
        const manual = page.locator('#loginPage .btnManual:visible');
        const username = page.locator('#txtManualName:visible');
        await manual.or(username).first().waitFor();
        if (!await username.isVisible()) {
            try { await manual.click({timeout: 2500}); } catch { await username.waitFor(); }
        }
        await username.fill('catalog-test');
        await page.locator('#txtManualPassword:visible').fill(info.password);
        await page.locator('#loginPage .manualLoginForm button[type=submit]').click();
        await page.waitForFunction(() => location.hash.toLowerCase().includes('/home'));
        const linkCase = info.cases.find(test => test.provider === 'IAFD');
        if (linkCase) await checkLinkOnly(page, linkCase, info.cases.find(test => test.item !== linkCase.item));
        if (info.duplicateItem) await checkReviewChoices(page, info.duplicateItem);
        for (const test of info.cases) {
            console.log('Checking ' + test.provider + ' by ' + test.mode);
            await openIdentify(page, test.item);
            const field = page.locator('#txtLookup' + test.provider);
            await field.waitFor();
            const search = field.locator('..').getByRole('button', {name: 'Search ' + test.provider, exact: true});
            assert.equal(await search.count(), 1);
            if (test.provider === 'GEVI') {
                await field.fill('1951');
                const paired = await smartSearch(page, 'GEVI', test.mode);
                const review = page.locator('.gmm-review');
                await review.getByText('Searched GEVI ID', {exact: true}).waitFor();
                assert.deepEqual(paired.Candidates.map(c => c.Result.ProviderIds.GEVI), ['1951', 'episode/1951']);
                assert.deepEqual(await review.locator('.gmm-kind').allTextContents(), ['Movie', 'Scene']);
                assert.equal(await review.locator('.gmm-title strong').first().innerText(), 'Up Front');
                assert(paired.Candidates[0].Result.ImageUrl.endsWith('/video1951.jpg'));
                assert(await review.getByRole('button', {name: 'Continue'}).isDisabled());
                await review.getByRole('radio').nth(1).check();
                await review.getByRole('button', {name: 'Continue'}).click();
                assert((await page.locator('.selectedSearchResult').innerText()).includes(test.title));
                await page.locator('.identifyOptionsForm').getByRole('button', {name: 'Back'}).click();
                await review.getByRole('button', {name: 'Cancel'}).click();
                assert.equal(await field.inputValue(), '1951');
                await field.fill('');
            }
            const data = await smartSearch(page, test.provider, test.mode);
            const hits = data.Candidates.map(c => c.Result);
            assert.deepEqual(hits.map(hit => hit.SearchProviderName), hits.map(() => test.provider));
            assert.equal(hits[0].ProviderIds[test.provider], test.expected);
            const review = page.locator('.gmm-review');
            assert.equal(await review.locator('.gmm-source bdi').innerText(), test.input);
            const row = review.locator('.gmm-row').first();
            assert((await row.innerText()).includes(test.title));
            assert.equal(await row.locator('.gmm-kind').innerText(), test.expected.startsWith('episode/') ? 'Scene' : 'Movie');
            assert.equal(await row.locator('.gmm-reference bdi').innerText(), test.expected);
            if (test.title === 'Night Shift') await row.getByText('Cast · Alex North, Sam West').waitFor();
            if (hits.length === 1) assert(await row.getByRole('radio').isChecked());
            else await row.getByRole('radio').check();
            await review.getByRole('button', {name: 'Continue'}).click();
            assert(await page.locator('.identifyOptionsForm .checkboxContainer').isVisible());
            assert.notEqual(await page.locator('.identifyOptionsForm .btnSubmit').innerText(), 'Save link only');
            const apply = page.waitForResponse(r => r.url().includes('/RemoteSearch/Apply/') && r.request().method() === 'POST');
            await page.locator('.identifyOptionsForm button[type=submit]').click();
            const applied = await apply;
            assert(applied.ok());
            assert.deepEqual(applied.request().postDataJSON(), hits[0]);
            await page.locator('.identifyOptionsForm').waitFor({state: 'hidden'});
        }
    } finally {
        await browser.close();
    }
}
run().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
