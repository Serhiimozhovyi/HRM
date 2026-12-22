import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, CanActivateFn, RouterStateSnapshot, Routes, UrlTree, provideRouter } from '@angular/router';
import { provideFakeAuth } from '../../../testing/test-providers';
import { routes } from '../../app.routes';
import { DEVELOPMENT_ROUTES } from './development.routes';

const state = { url: '/development' } as RouterStateSnapshot;
const route = {} as ActivatedRouteSnapshot;

function findDevelopment(list: Routes): Routes[number] | undefined {
  for (const r of list) {
    if (r.path === 'development') return r;
    const inner = r.children && findDevelopment(r.children);
    if (inner) return inner;
  }
  return undefined;
}

async function run(guards: unknown[] | undefined, permissions: string[]) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ providers: [provideRouter([]), provideFakeAuth(permissions)] });
  const results = [];
  for (const g of guards ?? []) results.push(await TestBed.runInInjectionContext(() => (g as CanActivateFn)(route, state)));
  return results.map((r) => (r instanceof UrlTree ? r.toString() : r));
}

const child = (path: string) => DEVELOPMENT_ROUTES.find((r) => r.path === path)!;

describe('Розвиток: читання заходів для hradmin (рішення 2026-12-14)', () => {
  const hrAdmin = ['development.events.read', 'development.events.report'];

  it('батьківський маршрут пускає з development.events.read', async () => {
    expect(await run(findDevelopment(routes)!.canActivate, hrAdmin)).toEqual([true]);
    expect(await run(findDevelopment(routes)!.canActivate, [])).toEqual(['/forbidden']);
  });

  it('черги без прав ролей навчання ведуть на «Заходи», з правом — відкриваються', async () => {
    expect(await run(child('').canActivate, hrAdmin)).toEqual(['/development/events']);
    expect(await run(child('').canActivate, ['development.request.handle'])).toEqual([true]);
    expect(await run(child('').canActivate, [])).toEqual(['/forbidden']);
  });

  it('«Заходи» й «Потреба» відкриті hradmin, довідник видів — ні', async () => {
    expect(await run(child('events').canActivate, hrAdmin)).toEqual([true]);
    expect(await run(child('needs').canActivate, hrAdmin)).toEqual([true]);
    expect(await run(child('training-types').canActivate, hrAdmin)).toEqual(['/forbidden']);
  });
});

describe('Розвиток: люди, резерв і плани', () => {
  it.each([
    ['team', 'development.team.read'], ['reserve', 'development.reserve.read'], ['reserve', 'development.reserve.manage'],
    ['reserve/key-positions/:id', 'development.reserve.read'], ['idps', 'development.idp.manage'], ['idps/:id', 'development.idp.manage'],
  ])('%s відкриває %s; без права — ні', async (path, permission) => {
    expect(await run(findDevelopment(routes)!.canActivate, [permission])).toEqual([true]);
    expect(await run(child(path).canActivate, [permission])).toEqual([true]);
    expect(await run(child(path).canActivate, ['development.learning.self', 'development.events.read'])).toEqual(['/forbidden']);
  });
});
