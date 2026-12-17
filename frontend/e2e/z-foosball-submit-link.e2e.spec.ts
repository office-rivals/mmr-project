// A result typed on Submit that matches a game the goal counters recorded:
// Submit offers to link it. The seed's Table 2 game (Blue 10–7 Yellow,
// finished, unclaimed) is that game. Declining submits as typed and leaves
// it unclaimed; linking claims it. Only the table-aware copy of Submit
// (submit-table) does this; the normal Submit never shows table games. It
// saves matches and uses up the seeded game, so it runs after the earlier
// specs (z-).
import { test, expect, type Page } from '@playwright/test';

const SUBMIT_URL = '/test-org/test-league/submit-table';
const NORMAL_SUBMIT_URL = '/test-org/test-league/submit';
const TABLE_2_GAME = /Table 2: Blue 10–7 Yellow, who played\?/;

async function pickPlayer(page: Page, displayName: string) {
  await page
    .locator('input[placeholder="Filter..."]')
    .first()
    .fill(displayName);
  await page
    .getByRole('option', { name: new RegExp(displayName) })
    .first()
    .click();
}

const ALICE_AND_BOB = [
  'Alice Anderson',
  'Bob Brown',
  'Carol Carter',
  'Dave Davies',
];

/** Ignores the banner: the first two players beat the other two 10–7. */
async function typeTenSeven(page: Page, players = ALICE_AND_BOB) {
  await page.goto(SUBMIT_URL);
  await expect(page.getByRole('link', { name: TABLE_2_GAME })).toBeVisible();
  for (const player of players) await pickPlayer(page, player);
  await page.getByRole('button', { name: /We won/ }).click();
  await page.getByRole('button', { name: '7', exact: true }).click();
  await page.getByRole('button', { name: 'Submit result' }).click();

  // By name: the page's "Uploading match result" overlay is a dialog too.
  const offer = page.getByRole('dialog', {
    name: 'Was this the game on Table 2?',
  });
  await expect(offer).toContainText('Blue 10–7 Yellow');
  // Focus moves into the offer, not back behind it.
  await expect(
    offer.getByRole('button', { name: 'Yes, link it' })
  ).toBeFocused();
  return offer;
}

const leaderboard = (page: Page) =>
  expect(
    page.getByRole('heading', { level: 1, name: 'Leaderboard' })
  ).toBeVisible();

test.describe.serial('Submit offers to link a table game', () => {
  test('only the table-aware Submit shows the waiting game', async ({
    page,
  }) => {
    await page.goto(SUBMIT_URL);
    await expect(page.getByRole('link', { name: TABLE_2_GAME })).toBeVisible();

    await page.goto(NORMAL_SUBMIT_URL);
    await expect(
      page.getByRole('heading', { name: 'Submit match' })
    ).toBeVisible();
    await expect(page.getByTestId('unclaimed-matches-banner')).toHaveCount(0);
  });

  test('the normal Submit saves a matching result without asking', async ({
    page,
  }) => {
    await page.goto(NORMAL_SUBMIT_URL);
    await pickPlayer(page, 'Alice Anderson');
    await pickPlayer(page, 'Bob Brown');
    await pickPlayer(page, 'Carol Carter');
    await pickPlayer(page, 'Dave Davies');
    // 7–10, the table game's score the other way round: not the very same
    // result as the next test's, which the API would refuse as a resubmit.
    await page.getByRole('button', { name: /They won/ }).click();
    await page.getByRole('button', { name: '7', exact: true }).click();
    await page.getByRole('button', { name: 'Submit result' }).click();
    await leaderboard(page);

    // Not linked: the table game still waits for its players.
    await page.goto(SUBMIT_URL);
    await expect(page.getByRole('link', { name: TABLE_2_GAME })).toBeVisible();
  });

  test('declining submits the result as typed', async ({ page }) => {
    const offer = await typeTenSeven(page);
    await offer.getByRole('button', { name: 'No, submit as typed' }).click();
    await leaderboard(page);

    // Not linked: the table game still waits for its players.
    await page.goto(SUBMIT_URL);
    await expect(page.getByRole('link', { name: TABLE_2_GAME })).toBeVisible();
  });

  test('closing the offer submits nothing', async ({ page }) => {
    const offer = await typeTenSeven(page);
    await page.keyboard.press('Escape');
    await expect(offer).toHaveCount(0);
    await expect(page).toHaveURL(new RegExp(SUBMIT_URL));
    await expect(
      page.getByRole('button', { name: 'Submit result' })
    ).toBeEnabled();
  });

  test('linking a result already typed in is refused, not rated twice', async ({
    page,
  }) => {
    // The same players and score as 'declining' submitted.
    const offer = await typeTenSeven(page);
    await offer.getByRole('button', { name: 'Yes, link it' }).click();
    await expect(page.getByText('This game is already recorded')).toBeVisible();
    // Not offered again as a game whose score changed.
    await expect(offer).toHaveCount(0);
    await expect(page).toHaveURL(new RegExp(SUBMIT_URL));
  });

  test('linking saves the table game with the typed players', async ({
    page,
  }) => {
    // Other teams than the ones already typed in above.
    const offer = await typeTenSeven(page, [
      'Alice Anderson',
      'Carol Carter',
      'Bob Brown',
      'Dave Davies',
    ]);
    await offer.getByRole('button', { name: 'Yes, link it' }).click();
    await leaderboard(page);

    // Claimed: the banner no longer offers it.
    await page.goto(SUBMIT_URL);
    await expect(
      page.getByRole('heading', { name: 'Submit match' })
    ).toBeVisible();
    await expect(page.getByRole('link', { name: TABLE_2_GAME })).toHaveCount(0);
  });
});
