// Optional end-to-end check for tests/server_smoke.py --browser. Install Playwright and its Chromium browser.
const fs = require('node:fs');
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const info = JSON.parse(fs.readFileSync(0, 'utf8'));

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
        for (const test of info.cases) {
            console.log('Checking ' + test.provider + ' by ' + test.mode);
            await page.goto('about:blank');
            await page.goto(info.url + '/web/#/details?id=' + test.item + '&serverId=' + info.server);
            await page.locator('.btnMoreCommands:visible').first().click();
            await page.getByText('Identify', {exact: true}).filter({visible: true}).first().click();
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
            const apply = page.waitForResponse(r => r.url().includes('/RemoteSearch/Apply/') && r.request().method() === 'POST');
            await page.locator('.identifyOptionsForm button[type=submit]').click();
            assert((await apply).ok());
            await page.locator('.identifyOptionsForm').waitFor({state: 'hidden'});
        }
    } finally {
        await browser.close();
    }
}
run().catch(error => { console.error(error.message); process.exitCode = 1; });
