import { expect, it, vi } from 'vitest';
import { singleFlight } from './single-flight';

it('drops a call made while one is running, and runs the next one', async () => {
  const once = singleFlight();
  let finish = () => {};
  const run = vi.fn(
    () => new Promise<string>((resolve) => (finish = () => resolve('done')))
  );

  const first = once(run);
  expect(await once(run)).toBeUndefined();
  expect(run).toHaveBeenCalledTimes(1);
  finish();
  expect(await first).toBe('done');

  const next = once(run);
  finish();
  expect(await next).toBe('done');
  expect(run).toHaveBeenCalledTimes(2);
});

it('is free again after a call that threw', async () => {
  const once = singleFlight();
  await expect(once(() => Promise.reject(new Error('no')))).rejects.toThrow();
  expect(await once(async () => 'ok')).toBe('ok');
});
