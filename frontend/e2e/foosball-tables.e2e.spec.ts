// Foosball tables against the seed's hardware block (scripts/seed-data.sql):
// Table 1 (Red/White, scoreboard offline 40 h) has a live 3:2 game, Table 2
// (Blue/Yellow, no scoreboard) a finished, claimable 10:7. Nothing here saves:
// the dialogs and forms are opened and cancelled, so the seed stays as it is.
import { test, expect, type Locator, type Page } from '@playwright/test';

const LEAGUE_URL = '/test-org/test-league';
const HARDWARE_URL = '/admin/test-org/hardware';
const TABLE_1 = 'f005ba11-0000-0000-0000-000000000001';
const TABLE_2 = 'f005ba11-0000-0000-0000-000000000002';

const deviceRow = (page: Page, deviceId: string) =>
  page.locator(`#device-${deviceId}`);
const summary = (row: Locator) => row.locator('summary');
const tableCard = (page: Page, teams: string) =>
  page.locator('[data-slot="card"]').filter({ hasText: `Teams: ${teams}` });

// These controls are in the SSR markup before hydration wires them up, so a
// click in that window is swallowed. Retry until `shown` appears; the guard
// never clicks a toggle that is already open back closed.
async function clickUntilShown(control: Locator, shown: Locator) {
  await expect(async () => {
    if (!(await shown.isVisible())) await control.click();
    await expect(shown).toBeVisible({ timeout: 1000 });
  }).toPass({ timeout: 15_000 });
}

test.describe('Live table on the phone', () => {
  test('shows the score in the scoreboard order, with New game and no Undo', async ({
    page,
  }) => {
    await page.goto(`${LEAGUE_URL}/tables/${TABLE_1}`);
    await expect(page.getByRole('heading', { name: 'Table 1' })).toBeVisible();

    // The scoreboard sits on end A, so Red (team A) is the left column.
    const score = page.getByRole('region', { name: 'Live score' });
    await expect(score).toContainText(/Red\s*3\s*:\s*White\s*2/);
    await expect(score).toContainText(/First to 10 · \d+ min/);
    await expect(page.getByText('The scoreboard is offline')).toBeVisible();
    await expect(page.getByRole('button', { name: /Undo goal/ })).toHaveCount(
      0
    );

    const sheet = page.getByRole('dialog');
    await clickUntilShown(
      page.getByRole('button', { name: 'New game' }),
      sheet.getByRole('button', { name: 'Save 3 : 2' })
    );
    await expect(
      sheet.getByRole('button', { name: 'Throw it away' })
    ).toBeVisible();
    await sheet.getByRole('button', { name: 'Cancel' }).click();
    await expect(sheet).toBeHidden();
  });

  test('says so when the session ends, instead of reconnecting forever', async ({
    page,
  }) => {
    await page.goto(`${LEAGUE_URL}/tables/${TABLE_1}`);
    const score = page.getByRole('region', { name: 'Live score' });
    await expect(score).toContainText(/Red\s*3\s*:\s*White\s*2/);

    // This browser only: the next poll is answered by the auth guard. One
    // such answer isn't believed, so the page asks again before it says so.
    await page.context().clearCookies();
    await expect(score).toContainText('You’re signed out.', {
      timeout: 15_000,
    });
    await expect(page.getByRole('button', { name: 'New game' })).toBeDisabled();

    // A page load goes to sign in, and comes back here afterwards.
    await page.getByRole('button', { name: 'Sign in again' }).click();
    await expect(page).toHaveURL(
      /\/login.*redirect_url=%2Ftest-org%2Ftest-league%2Ftables%2F/
    );
  });

  test("a finished table's link opens Who played?", async ({ page }) => {
    await page.goto('/t/table-2');
    await expect(page).toHaveURL(
      new RegExp(`/submit-table\\?table=${TABLE_2}`)
    );
    await expect(
      page.getByRole('heading', { name: 'Who played?' })
    ).toBeVisible();
    await expect(page.getByText('Table 2', { exact: true })).toBeVisible();
  });
});

test.describe('Hardware admin', () => {
  test('shows one status per device, the rest folded', async ({ page }) => {
    await page.goto(HARDWARE_URL);

    const ok = deviceRow(page, 'fb-0123456789ab');
    await expect(summary(ok)).toContainText('OK');
    await expect(summary(ok)).toContainText('Red goal');
    await expect(summary(ok)).toContainText('Seen');
    await expect(
      summary(page.locator('#device-fb-0123456789ac'))
    ).toContainText('Beam weak');
    await expect(summary(deviceRow(page, 'fb-0123456789af'))).toContainText(
      'Silent for over 36 h'
    );
    // Two problems: the first, and how many more.
    const two = summary(deviceRow(page, 'fb-0123456789ad'));
    await expect(two).toContainText('Battery low');
    await expect(two).toContainText('+1');
    await expect(summary(deviceRow(page, 'fb-0123456789ae'))).toContainText(
      'Beam blocked'
    );
    // The badges say it: no count on the table card.
    await expect(tableCard(page, 'Red · White')).not.toContainText(
      'need attention'
    );

    // Folded until opened.
    const details = ok.getByText('Guarded by Red · counts for White · end A');
    await expect(details).toBeHidden();
    await clickUntilShown(summary(ok), details);
    const both = deviceRow(page, 'fb-0123456789ad');
    await clickUntilShown(summary(both), both.getByText('Too much light:'));
    await expect(both.getByText('Battery low:')).toBeVisible();
  });

  test('the overview lists the devices that need attention', async ({
    page,
  }) => {
    await page.goto('/admin/test-org');
    const banner = page.getByTestId('device-attention-banner');
    await expect(banner).toContainText('4 devices need attention');

    await banner.getByRole('link', { name: /fb-0123456789ac/ }).click();
    await expect(page).toHaveURL(`${HARDWARE_URL}#device-fb-0123456789ac`);
    // Reached by its link: opened on its details.
    await expect(
      deviceRow(page, 'fb-0123456789ac').getByText('Beam weak:')
    ).toBeVisible();
  });

  test('an unclaimed counter says whose goal it counts', async ({ page }) => {
    await page.goto(HARDWARE_URL);
    const form = page.locator('form').filter({ hasText: 'fb-0123456789b0' });
    // The seed's org has two leagues, so each table names its league.
    await form
      .getByLabel('Table', { exact: true })
      .selectOption({ label: 'Table 1 (Test League)' });

    await clickUntilShown(
      form.getByRole('button', { name: 'White', exact: true }),
      form.getByText('A ball in this goal is a goal for Red.')
    );
    await form.getByRole('button', { name: 'Red', exact: true }).click();
    await expect(
      form.getByText('A ball in this goal is a goal for White.')
    ).toBeVisible();
    // Intentionally does not claim — non-mutating.
  });

  test('refuses two teams with the same name', async ({ page }) => {
    await page.goto(HARDWARE_URL);
    const card = tableCard(page, 'Red · White');
    const endB = card.locator(`#endB-${TABLE_1}`);
    await clickUntilShown(card.getByRole('button', { name: 'Edit' }), endB);
    await endB.fill('red');
    await card.getByRole('button', { name: 'Save table' }).click();
    await expect(
      card.getByText('The two teams need different names.')
    ).toBeVisible();
    await card.getByRole('button', { name: 'Cancel' }).click();
  });

  test('opens the beam settings and their Advanced fold', async ({ page }) => {
    await page.goto(HARDWARE_URL);
    const row = deviceRow(page, 'fb-0123456789ac');
    await clickUntilShown(
      summary(row),
      row.getByRole('button', { name: 'Beam settings' })
    );
    await clickUntilShown(
      row.getByRole('button', { name: 'Beam settings' }),
      row.getByText('Beam mode')
    );

    await row.getByText('Advanced', { exact: true }).click();
    await expect(
      row.getByLabel('Fitted R_PU (Ω)', { exact: true })
    ).toBeVisible();
    await row.getByRole('button', { name: 'Cancel' }).click();
  });
});
