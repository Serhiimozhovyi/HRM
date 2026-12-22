import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { UiAppShell, UiNavGroup } from './app-shell';

const groups: UiNavGroup[] = [
  { key: 'work', label: 'Робота', items: [{ key: 'home', label: 'Головна', icon: 'home', link: '/' }] },
  { key: 'staff', label: 'Кадри', items: [{ key: 'onb', label: 'Адаптація', icon: 'users', link: '/onboarding', badge: 3 }] },
];

async function mount(inputs: Record<string, unknown> = {}) {
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const f = TestBed.createComponent(UiAppShell);
  f.componentRef.setInput('groups', groups);
  for (const [k, v] of Object.entries(inputs)) f.componentRef.setInput(k, v);
  await f.whenStable();
  return { f, el: f.nativeElement as HTMLElement };
}
const labels = (el: HTMLElement) => [...el.querySelectorAll('a.item .lb')].map((x) => x.textContent);

describe('UiAppShell', () => {
  it('згорнута група ховає пункти, обране лишається вгорі', async () => {
    const { el } = await mount({ closedGroups: new Set(['staff']), pinned: new Set(['onb']) });
    expect(labels(el)).toEqual(['Адаптація', 'Головна']);
    expect(el.querySelector('[data-group=staff]')?.getAttribute('aria-expanded')).toBe('false');
  });

  it('у згорнутому меню пункти мають доступну назву', async () => {
    const { el } = await mount({ collapsed: true });
    expect(el.querySelector('a.item')?.getAttribute('aria-label')).toBe('Головна');
  });

  it('зірка просить додати пункт в обране', async () => {
    const { f, el } = await mount();
    const pin = vi.fn();
    f.componentInstance.togglePin.subscribe(pin);
    el.querySelectorAll<HTMLButtonElement>('.pin')[1].click();
    expect(pin).toHaveBeenCalledWith('onb');
    expect(el.querySelector('[data-test=nav-badge]')?.textContent).toBe('3');
  });

  it('підсвічено один пункт — найближчий до адреси; сторінка без власного пункту належить розділу', async () => {
    const nested: UiNavGroup[] = [{ key: 'g', label: 'Г', items: [
      { label: 'Розвиток', icon: 'home', link: '/dev' }, { label: 'Оцінка', icon: 'home', link: '/dev/assess' }, { label: 'Головна', icon: 'home', link: '/' }] }];
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: '**', children: [] }])] });
    const f = TestBed.createComponent(UiAppShell);
    f.componentRef.setInput('groups', nested);
    const on = async (url: string) => {
      await TestBed.inject(Router).navigateByUrl(url);
      await f.whenStable();
      return [...(f.nativeElement as HTMLElement).querySelectorAll('a.item[aria-current=page] .lb')].map((x) => x.textContent);
    };
    expect(await on('/dev/events?view=week')).toEqual(['Розвиток']);
    expect(await on('/dev/assess/5')).toEqual(['Оцінка']);
    expect(await on('/')).toEqual(['Головна']);
    expect(await on('/development')).toEqual([]);
    f.componentRef.setInput('aliases', { '/me/plan': '/dev' });
    expect(await on('/me/plan/7')).toEqual(['Розвиток']);
  });
});
