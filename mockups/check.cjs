const path = require("node:path");
const os = require("node:os");
const { pathToFileURL } = require("node:url");

let playwright;
try {
  playwright = require("playwright");
} catch (error) {
  if (error.code !== "MODULE_NOT_FOUND") throw error;
  playwright = require(path.join(process.env.USERPROFILE,
    ".cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/playwright"));
}

const url = pathToFileURL(path.join(__dirname, "index.html")).href;

async function checkVariant(browser, index) {
  const page = await browser.newPage();
  page.setDefaultTimeout(3000);
  function fail(message) {
    console.error(`Variant ${index}: ${message}`);
    process.exitCode = 1;
  }
  page.on("pageerror", error => fail(error.stack));
  page.on("console", msg => {
    if (msg.type() === "error") fail(msg.text());
  });
  try {
    await page.goto(url);
    const variants = page.locator("section[data-variant]");
    const count = await variants.count();
    if (count !== 3) throw Error(`Expected 3 variants, found ${count}`);
    await variants.evaluateAll((sections, active) => {
      sections.forEach((section, i) => { section.hidden = i !== active; });
    }, index);
    const section = variants.nth(index);
    for (const width of [320, 736, 1024]) {
      await page.setViewportSize({ width, height: 900 });
      await section.waitFor({ state: "visible" });
      const overflow = await section.evaluate(async element => {
        await document.fonts.ready;
        await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
        const root = document.documentElement;
        return {
          document: root.scrollWidth - root.clientWidth,
          section: element.scrollWidth - element.clientWidth,
        };
      });
      console.log(`Variant ${index}, ${width}px`, overflow);
      if (overflow.document > 0 || overflow.section > 0) fail(`Horizontal overflow at ${width}px`);
    }
    await page.screenshot({
      path: path.join(os.tmpdir(), `blackjack${index}.png`),
      fullPage: true, animations: "disabled",
    });

    try {
      const bet = page.locator('input[data-bet="6"]:visible').first();
      const win = page.locator("[data-win]:visible").first();
      const before = await win.innerText();
      await bet.fill("75");
      await bet.blur();
      await page.waitForFunction(previous => {
        const win = [...document.querySelectorAll("[data-win]")].find(el => el.getClientRects().length);
        return win && win.innerText !== previous;
      }, before);
      const after = await win.innerText();
      if (after === before) fail("Win did not change");
      console.log(`Variant ${index} win: ${before} -> ${after}`);
    } catch (error) {
      fail(`Bet check failed. ${error.message}`);
    }

    const theme = page.locator("select[data-theme]:visible").first();
    if (await theme.inputValue() === "night") {
      const other = await theme.locator("option:not([value=night]):enabled").first().evaluate(el => el.value);
      await theme.selectOption(other);
      await page.locator('#bj-studio:not([data-palette="night"])').waitFor({ state: "attached" });
    }
    await theme.selectOption("night");
    await page.locator('#bj-studio[data-palette="night"]').waitFor({ state: "attached" });
    console.log(`Variant ${index} night theme passed`);
  } catch (error) {
    fail(error.stack);
  } finally {
    await page.close();
  }
}

async function main() {
  const browser = await playwright.chromium.launch({ channel: "msedge", headless: true });
  try {
    for (let i = 0; i < 3; i++) await checkVariant(browser, i);
  } finally {
    await browser.close();
  }
}

main().catch(error => {
  console.error(error);
  process.exitCode = 1;
});
