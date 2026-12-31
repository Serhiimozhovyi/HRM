import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { TranslocoService } from '@jsverse/transloco';
import { firstValueFrom } from 'rxjs';
import { PERM } from '../../../../testing/dev-admin';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { DEVELOPMENT_ROUTES } from '../development.routes';
import { AdminHub } from './admin-hub';

@Component({ template: 'сторінка' })
class Page {}

describe('Керування навчанням: вкладки', () => {
  async function mount(perms: string[], url: string) {
    const hub = DEVELOPMENT_ROUTES.find((r) => r.children?.some((c) => c.path === 'courses'))!;
    const children = hub.children!.map((c) => ({ ...c, loadComponent: undefined, component: Page }));
    TestBed.configureTestingModule({ providers: [
      provideRouter([{ path: 'development', children: [{ path: '', component: AdminHub, children }] }, { path: 'forbidden', component: Page }]), provideTestI18n(), provideFakeAuth(perms)] });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl(url);
    await h.fixture.whenStable();
    return { el: h.fixture.nativeElement as HTMLElement, h, url: () => TestBed.inject(Router).url };
  }
  const tabs = (el: HTMLElement) => [...el.querySelectorAll('[role="tab"]')].map((t) => t.textContent!.trim());

  it('видно лише вкладки з правом; вкладка змінює адресу', async () => {
    const { el, h, url } = await mount([PERM.read, PERM.assign], '/development/courses');
    expect(tabs(el)).toEqual(['Призначення', 'Пройдене', 'Каталог курсів', 'Програми']);
    expect(el.querySelector('[role="tab"][aria-selected="true"]')!.textContent).toContain('Каталог курсів');
    el.querySelector<HTMLElement>('[role="tab"]')!.click();
    await h.fixture.whenStable();
    expect(url()).toBe('/development/assignments');
    expect(el.querySelector('[role="tab"][aria-selected="true"]')!.textContent).toContain('Призначення');
  });

  it('кожна адреса вимагає права своєї сторінки', async () => {
    for (const [path, perm] of [['courses', PERM.read], ['programs', PERM.read], ['assignments', PERM.assign], ['completed', PERM.assign], ['rules', PERM.rule], ['lms', PERM.lms]]) {
      expect((await mount([perm], `/development/${path}`)).url()).toBe(`/development/${path}`);
      TestBed.resetTestingModule();
      expect((await mount(Object.values(PERM).filter((x) => x !== perm), `/development/${path}`)).url()).toBe('/forbidden');
      TestBed.resetTestingModule();
    }
  });
});
