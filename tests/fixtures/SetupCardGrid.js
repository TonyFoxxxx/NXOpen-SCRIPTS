// Optional browser regression. The selected count alone cannot detect a CSS override.
const assert = require('node:assert/strict');
try {
  require.resolve('playwright');
} catch (error) {
  if (error.code === 'MODULE_NOT_FOUND') process.exit(77);
  throw error;
}
const { chromium } = require('playwright');

async function checkGrid() {
  const browser = await chromium.launch({ executablePath: process.argv[2], headless: true });
  try {
    const page = await browser.newPage({ viewport: { width: 1570, height: 1050 }, reducedMotion: 'reduce' });
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.route(/^https?:/, route => route.abort());
    page.setDefaultTimeout(6000);
    await page.goto(process.argv[3]);
    const open = page.locator('[data-editor-id="cell-add"]:visible').first();
    const picker = page.locator('.cell-grid-picker:visible');
    const at = (x, y) => picker.locator('[data-grid-col="' + x + '"][data-grid-row="' + y + '"]');
    async function checkSelection(cols, rows) {
      const cells = await picker.getByRole('gridcell').evaluateAll(items => items.map(node => ({
        x: Number(node.dataset.gridCol), y: Number(node.dataset.gridRow),
        selected: node.getAttribute('aria-selected') === 'true',
        color: getComputedStyle(node).backgroundColor
      })));
      assert.equal(cells.length, 36);
      const idle = new Set(cells.filter(c => !c.selected).map(c => c.color));
      for (const cell of cells) {
        assert.equal(cell.selected, cell.x <= cols && cell.y <= rows);
        if (cell.selected) assert(!idle.has(cell.color), 'Selected cells need a distinct fill');
      }
    }
    await open.click();
    await at(3, 2).hover();
    await checkSelection(3, 2);
    await at(3, 2).focus();
    await page.keyboard.press('ArrowLeft');
    await checkSelection(2, 2);
    await page.keyboard.press('Escape');
    assert.equal(await picker.count(), 0);
    assert.equal(await page.locator('figure.user-photo:visible').count(), 0);
    await open.click();
    await at(2, 2).click();
    assert.equal(await page.locator('figure.user-photo:visible').count(), 4);
    assert.deepEqual(errors, []);
  } finally {
    await browser.close();
  }
}

checkGrid().catch(error => { console.error(error.stack); process.exitCode = 1; });
