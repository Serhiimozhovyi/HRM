import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { ManagerCabinetService, RecruitingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../testing/test-providers';
import { CommandPalette } from './command-palette';
import { NavModel } from './nav-model';

const nav = {
  items: signal([{ key: 'vacancies', label: 'Вакансії', icon: 'briefcase', link: '/recruiting/vacancies' }, { key: 'home', label: 'Головна', icon: 'home', link: '/' }]),
  create: signal([{ key: 'candidate', label: 'Новий кандидат', icon: 'user-plus', link: '/recruiting/candidates/new' }]),
  sectionOf: () => null,
};

async function mount(perms: string[], recruiting: Record<string, unknown>, createOnly = false) {
  const navigateByUrl = vi.fn();
  TestBed.configureTestingModule({ providers: [
    provideTestI18n(), provideFakeAuth(perms), { provide: NavModel, useValue: nav },
    { provide: RecruitingService, useValue: recruiting }, { provide: ManagerCabinetService, useValue: {} },
    { provide: Router, useValue: { url: '/', navigateByUrl } },
  ] });
  const f = TestBed.createComponent(CommandPalette);
  f.componentRef.setInput('createOnly', createOnly);
  const closed = vi.fn();
  f.componentInstance.closed.subscribe(closed);
  await f.whenStable();
  const el = f.nativeElement as HTMLElement;
  const input = el.querySelector('input')!;
  const type = async (q: string) => { input.value = q; input.dispatchEvent(new Event('input')); await f.whenStable(); await new Promise((r) => setTimeout(r, 230)); await f.whenStable(); };
  const press = async (key: string, init: KeyboardEventInit = {}) => { input.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init })); await f.whenStable(); };
  const labels = () => [...el.querySelectorAll('[role=option] .lb')].map((x) => x.textContent?.trim());
  return { el, type, press, labels, closed, navigateByUrl };
}

const candidate = { id: 'c1', fullName: 'Коваль Ольга', city: 'Полтава', phones: [], email: null };

describe('CommandPalette', () => {
  beforeEach(() => sessionStorage.clear());

  it('без запиту показує дії й розділи; стрілка й Enter відкривають', async () => {
    const p = await mount([], {});
    expect(p.labels()).toEqual(['Новий кандидат', 'Вакансії', 'Головна']);
    await p.press('ArrowDown');
    await p.press('Enter');
    expect(p.navigateByUrl).toHaveBeenCalledWith('/recruiting/vacancies');
    expect(p.closed).toHaveBeenCalled();
  });

  it('шукає кандидатів на сервері; латинський набір читає як кирилицю', async () => {
    const listCandidates = vi.fn(() => of({ items: [candidate] }));
    const p = await mount(['recruiting.candidate.read'], { listCandidates });
    await p.type('rjdfkm');
    expect((listCandidates.mock.calls as unknown[][])[0][0]).toMatchObject({ search: 'коваль' });
    expect(p.labels()).toEqual(['Коваль Ольга']);
  });

  it('без дозволу на кандидатів запит не йде', async () => {
    const listCandidates = vi.fn();
    const p = await mount([], { listCandidates });
    await p.type('коваль');
    expect(listCandidates).not.toHaveBeenCalled();
    expect(p.el.querySelector('[data-test=palette-none]')?.textContent).toContain('коваль');
  });

  it('помилка однієї групи не ховає решту', async () => {
    const p = await mount(['recruiting.candidate.read'], { listCandidates: () => throwError(() => new Error('500')) });
    await p.type('вака');
    expect(p.el.textContent).toContain('Не вдалося знайти');
    expect(p.labels()).toEqual(['Вакансії']);
  });

  it('режим «Створити» містить лише дії, Esc закриває', async () => {
    const p = await mount([], {}, true);
    expect(p.labels()).toEqual(['Новий кандидат']);
    await p.press('Escape');
    expect(p.closed).toHaveBeenCalled();
  });
});
