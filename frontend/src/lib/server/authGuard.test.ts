import { expect, it } from 'vitest';
import { authGuardMiddleware } from './authGuard';

type Guard = (options: object) => Promise<unknown>;

/** Where the guard sends a request: a redirect's target, or 'next'. */
async function guard(
  url: string,
  userId: string | null,
  handlerType: 'router' | 'serverFn' = 'router'
) {
  const result = await (authGuardMiddleware.options.server as Guard)({
    pathname: new URL(url).pathname,
    request: new Request(url),
    handlerType,
    next: () => 'next',
    context: { auth: () => ({ userId }) },
  });
  return (result as { options?: { href?: string } }).options?.href ?? result;
}

it('sends a signed-out page request to sign in and back', async () => {
  expect(await guard('http://app/t/table1?x=1', null)).toBe(
    '/login?redirect_url=%2Ft%2Ftable1%3Fx%3D1'
  );
  expect(await guard('http://app/', null)).toBe('/login');
});

it('never returns to a server function after sign-in', async () => {
  expect(
    await guard('http://app/_serverFn/abc?createServerFn', null, 'serverFn')
  ).toBe('/login');
});

it('sends a signed-in user on the login page to a safe redirect_url only', async () => {
  const login = (target: string) =>
    `http://app/login?redirect_url=${encodeURIComponent(target)}`;
  expect(await guard(login('/t/table1'), 'u1')).toBe('/t/table1');
  expect(await guard(login('//x//evil.example'), 'u1')).toBe('/');
  expect(await guard('http://app/login', 'u1')).toBe('/');
  expect(await guard('http://app/settings', 'u1')).toBe('next');
});
