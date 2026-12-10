// The goal counter's critical path, end to end: the owner issues an
// enrolment token, two goal counters enrol with it and count a game on
// Table 2 through the device API, the phone's live view follows the score,
// and the finished game is claimed on "Who played?" and saved to the league.
// It saves a match and an enrolment token, so it runs last (z-) and leaves
// the earlier specs' seed untouched.
import { randomBytes } from 'node:crypto';
import {
  test,
  expect,
  type APIRequestContext,
  type Page,
} from '@playwright/test';

const API_URL = `http://localhost:${process.env.E2E_API_PORT ?? '8091'}`;
const TABLE_2 = 'f005ba11-0000-0000-0000-000000000002';
const TABLE_URL = `/test-org/test-league/tables/${TABLE_2}`;

// A counter at end A watches goal A, so its goals score for team B (Yellow).
const YELLOW_COUNTER = 'fb-0123456789ad';
const BLUE_COUNTER = 'fb-0123456789ae';

function goalCounter(
  request: APIRequestContext,
  deviceId: string,
  token: string
) {
  const headers = {
    'X-Device-Id': deviceId,
    Authorization: `Device ${randomBytes(32).toString('hex')}`,
    'X-Enrolment-Token': token,
  };
  const boot = randomBytes(4).toString('hex');
  let seq = 0;
  return {
    config: () =>
      request.get(`${API_URL}/api/v3/hardware/devices/${deviceId}/config`, {
        headers,
      }),
    goal: async () => {
      seq += 1;
      const response = await request.post(
        `${API_URL}/api/v3/hardware/goal-events`,
        {
          headers,
          data: {
            event_id: `${deviceId}-${boot}-${seq}`,
            device_id: deviceId,
            seq,
            occurred_at: new Date().toISOString(),
            uptime_ms: seq * 1000,
            table_id: TABLE_2,
            goal: deviceId === YELLOW_COUNTER ? 'A' : 'B',
            battery_mv: 3900,
            firmware_version: '0.1.0',
          },
        }
      );
      expect(response.status()).toBe(201);
    },
  };
}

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

test('a game counted by the goal counters is followed live and saved', async ({
  page,
  request,
}) => {
  // The owner issues the token the counters enrol with.
  await page.goto('/admin/test-org/hardware');
  const created = page
    .getByRole('status')
    .filter({ hasText: 'New enrolment token' });
  // The button is in the SSR markup before hydration wires it up, so a click
  // in that window is swallowed. It relabels once a token exists, so it can't
  // be clicked twice.
  const createToken = page.getByRole('button', { name: 'Create token' });
  await expect(async () => {
    if (await createToken.isVisible()) await createToken.click();
    await expect(created).toBeVisible({ timeout: 5000 });
  }).toPass({ timeout: 20_000 });
  const token = await created.locator('code').innerText();

  const yellow = goalCounter(request, YELLOW_COUNTER, token);
  const blue = goalCounter(request, BLUE_COUNTER, token);
  for (const counter of [yellow, blue]) {
    const config = await counter.config();
    expect(config.status()).toBe(200);
    expect(await config.json()).toMatchObject({
      role: 'goal',
      table_id: TABLE_2,
    });
  }

  // The first goal starts a new game; the phone follows it without a reload.
  await page.goto(TABLE_URL);
  const score = page.getByRole('region', { name: 'Live score' });
  await blue.goal();
  await expect(score).toContainText(/Blue\s*1\s*:\s*Yellow\s*0/);
  await yellow.goal();
  await yellow.goal();
  await expect(score).toContainText(/Blue\s*1\s*:\s*Yellow\s*2/);

  // New game acts on the score it was opened on: after a goal lands behind
  // the open dialog, "Throw it away" is refused and the game goes on.
  await page.getByRole('button', { name: 'New game' }).click();
  const sheet = page.getByRole('dialog');
  await expect(sheet.getByRole('button', { name: 'Save 1 : 2' })).toBeVisible();
  await yellow.goal();
  await expect(score).toContainText(/Blue\s*1\s*:\s*Yellow\s*3/);
  await sheet.getByRole('button', { name: 'Throw it away' }).click();
  await expect(
    page.getByText('The score changed, check it and try again.')
  ).toBeVisible();
  await expect(score).toContainText(/Blue\s*1\s*:\s*Yellow\s*3/);

  // Yellow reaches the league's winning score: the game finishes and waits
  // to be claimed.
  await blue.goal();
  await blue.goal();
  for (let i = 0; i < 7; i++) await yellow.goal();
  const finished = page.getByRole('link', { name: /Blue 3 – Yellow 10/ });
  await expect(finished).toBeVisible();

  await finished.click();
  await expect(page).toHaveURL(
    new RegExp(`/submit-table\\?table=${TABLE_2}&match=`)
  );
  await expect(
    page.getByRole('heading', { name: 'Who played?' })
  ).toBeVisible();
  // The submit page's pickers, with you already in Team 1.
  await expect(page.locator('#team1-step')).toContainText('Test User');
  await pickPlayer(page, 'Alice Anderson');
  await pickPlayer(page, 'Carol Carter');
  await pickPlayer(page, 'Dave Davies');
  // Which team you were: Yellow won 10, so "We won" puts you at Yellow.
  await page.getByRole('button', { name: /We won/ }).click();
  const preview = page.locator('#submit-step');
  await expect(preview.locator('p').first()).toHaveText('10');
  await expect(preview).toContainText('tuser');
  await page.getByRole('button', { name: 'Submit result' }).click();
  await expect(page).toHaveURL(/\/test-org\/test-league$/);

  // Saved: the table no longer offers the game for claiming.
  await page.goto(TABLE_URL);
  await expect(score).toBeVisible();
  await expect(finished).toHaveCount(0);
});

test('a table deleted under an open live page says so and stops reconnecting', async ({
  page,
  context,
}) => {
  // The admin makes a table; a player opens its live page.
  await page.goto('/admin/test-org/hardware');
  const name = page.locator('#name-new');
  await expect(async () => {
    if (!(await name.isVisible()))
      await page.getByRole('button', { name: 'New table' }).click();
    await expect(name).toBeVisible({ timeout: 1000 });
  }).toPass({ timeout: 15_000 });
  await name.fill('Throwaway');
  await page.locator('#league-new').selectOption({ label: 'Test League' });
  await page.getByRole('button', { name: 'Create table' }).click();
  const card = page
    .locator('[data-slot="card"]')
    .filter({ hasText: 'Throwaway' });
  await expect(card.getByRole('button', { name: 'Edit' })).toBeVisible();

  const phone = await context.newPage();
  await phone.goto('/test-org/test-league/tables');
  await phone.getByRole('link', { name: /Throwaway/ }).click();
  const score = phone.getByRole('region', { name: 'Live score' });
  await expect(score).toContainText('No game running');

  await card.getByRole('button', { name: 'Edit' }).click();
  await card.getByRole('button', { name: 'Delete' }).click();
  await expect(card).toHaveCount(0);

  await expect(score).toContainText('This table is no longer here.');
  await phone.getByRole('link', { name: 'All tables' }).click();
  await expect(phone.getByRole('heading', { name: 'Tables' })).toBeVisible();
  await expect(phone.getByRole('link', { name: /Throwaway/ })).toHaveCount(0);
});
