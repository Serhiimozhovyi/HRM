import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { provideFakeAuth, provideTestI18n } from '../../testing/test-providers';
import { DevelopmentNav } from '../modules/development/development-nav';
import { VeteransNav } from '../modules/veterans/veterans-nav';

@Component({ template: '' })
class Blank {}

describe('SectionNav', () => {
  const keys = async (cmp: typeof DevelopmentNav | typeof VeteransNav, perms: string[], current?: string, url?: string) => {
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideFakeAuth(perms), provideRouter([{ path: '**', component: Blank }])] });
    if (url) await TestBed.inject(Router).navigateByUrl(url);
    const f = TestBed.createComponent<DevelopmentNav | VeteransNav>(cmp);
    if (current) f.componentRef.setInput('current', current);
    await f.whenStable();
    return [...(f.nativeElement as HTMLElement).querySelectorAll('a')];
  };

  it('ветерани: лише сторінки за правами', async () => {
    const all = await keys(VeteransNav, ['veterans.case.read', 'veterans.case.write', 'veterans.post.review']);
    expect(all.map((a) => a.getAttribute('href'))).toEqual(['/veterans', '/veterans/cases', '/veterans/posts', '/veterans/monitoring']);
  });

  it('одна дозволена сторінка — вкладок немає', async () => {
    expect(await keys(VeteransNav, ['veterans.case.read'])).toHaveLength(0);
  });

  it('керування навчанням веде на першу дозволену свою вкладку й підсвічене на всіх його сторінках', async () => {
    const all = await keys(DevelopmentNav, ['development.lms.import', 'development.events.read'], 'admin');
    const admin = all.find((a) => a.getAttribute('data-test') === 'dev-nav-admin');
    expect(admin?.getAttribute('href')).toBe('/development/lms');
    expect(admin?.getAttribute('aria-current')).toBe('page');
  });

  it('хто лише переглядає каталог, бачить «Каталог» замість керування, і вкладка підсвічена', async () => {
    const all = await keys(DevelopmentNav, ['development.catalog.read', 'development.events.read'], 'admin', '/development/courses');
    expect(all.map((a) => a.getAttribute('data-test'))).toEqual(['dev-nav-catalog', 'dev-nav-events']);
    expect(all[0].getAttribute('aria-current')).toBe('page');
  });
});
