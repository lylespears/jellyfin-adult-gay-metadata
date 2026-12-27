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
        await field.locator('..').getByRole('button', {name: 'Search IAFD', exact: true}).click();
        await page.getByRole('button', {name: mode, exact: true}).click();
        await page.getByRole('button', {name: 'Review IAFD link'}).click();
        assert((await page.locator('.selectedSearchResult').innerText()).includes(id));
        if (mode === 'Movie name') {
            await page.locator('.identifyDialog .btnCancel').click();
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
        for (const test of info.cases) {
            console.log('Checking ' + test.provider + ' by ' + test.mode);
            await openIdentify(page, test.item);
            const field = page.locator('#txtLookup' + test.provider);
            await field.waitFor();
            const search = field.locator('..').getByRole('button', {name: 'Search ' + test.provider, exact: true});
            assert.equal(await search.count(), 1);
            await search.click();
            const results = page.waitForResponse(r => r.url().includes('/Items/RemoteSearch/Movie') && r.request().method() === 'POST');
            await page.getByRole('button', {name: test.mode, exact: true}).click();
            const response = await results;
            assert(response.ok());
            const hits = await response.json();
            assert.deepEqual(hits.map(hit => hit.SearchProviderName), hits.map(() => test.provider));
            assert.equal(hits[0].ProviderIds[test.provider], test.expected);
            const card = page.locator('.identificationSearchResultList .card').first();
            assert((await card.innerText()).includes(test.title));
            await card.click();
            assert(await page.locator('.identifyOptionsForm .checkboxContainer').isVisible());
            assert.notEqual(await page.locator('.identifyOptionsForm .btnSubmit').innerText(), 'Save link only');
            const apply = page.waitForResponse(r => r.url().includes('/RemoteSearch/Apply/') && r.request().method() === 'POST');
            await page.locator('.identifyOptionsForm button[type=submit]').click();
            assert((await apply).ok());
            await page.locator('.identifyOptionsForm').waitFor({state: 'hidden'});
        }
    } finally {
        await browser.close();
    }
}
run().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
