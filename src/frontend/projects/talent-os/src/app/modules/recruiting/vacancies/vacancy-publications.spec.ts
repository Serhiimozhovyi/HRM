import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { PublicationDto } from 'api';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { VacancyPublications } from './vacancy-publications';

const pub = (over: Partial<PublicationDto> = {}): PublicationDto => ({
  id: 'p1', site: 'Work.ua', siteCode: 'work-ua', status: 'published', url: 'https://work-ua.example.com/1', publishedOn: '2026-12-22', byId: null, byName: null,
  closedAt: null, createdAt: '2026-12-22T08:00:00Z', error: null, syncedAt: null, ...over,
});
const boards = [{ code: 'work-ua', name: 'Work.ua', connected: true }, { code: 'robota-ua', name: 'Robota.ua', connected: true }, { code: 'facebook', name: 'Facebook', connected: false }];

describe('vacancy publications', () => {
  let http: HttpTestingController;
  let changed: number;

  function open(items: PublicationDto[], on = true, perms = ['recruiting.publication.write']): ComponentFixture<VacancyPublications> {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideTestI18n(), provideFakeAuth(perms)] });
    http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(VacancyPublications);
    changed = 0;
    f.componentRef.setInput('vacancyId', 'v1');
    f.componentRef.setInput('publications', items);
    f.componentInstance.changed.subscribe(() => changed++);
    f.detectChanges();
    http.expectOne((r) => r.url.includes('/vacancies/v1/') && r.method === 'GET').flush({ text: 'Агроном у Полтаву' });
    for (const r of http.match((x) => x.url.endsWith('/job-boards'))) if (on) r.flush(boards); else r.flush(null, { status: 404, statusText: 'Not Found' });
    f.detectChanges();
    return f;
  }
  const q = <E extends HTMLElement>(f: ComponentFixture<unknown>, name: string) => (f.nativeElement as HTMLElement).querySelector<E>(`[data-test="${name}"]`);

  it('публікує на обрані сайти; зайнятий сайт обрати не можна, непідключений названо', () => {
    const f = open([pub()]);
    expect(q<HTMLInputElement>(f, 'site-work-ua')!.disabled).toBe(true);
    expect(q(f, 'pub-manual-sites')!.textContent).toContain('Facebook');
    expect(q<HTMLButtonElement>(f, 'publish')!.disabled).toBe(true);
    q<HTMLInputElement>(f, 'site-robota-ua')!.click();
    f.detectChanges();
    q<HTMLButtonElement>(f, 'publish')!.click();
    const post = http.expectOne((r) => r.method === 'POST' && r.url.endsWith('/publications/publish'));
    expect(post.request.body).toEqual({ sites: ['robota-ua'], text: 'Агроном у Полтаву' });
    post.flush([]);
    expect(changed).toBe(1);
  });

  it('невдала публікація й невдале зняття мають різний стан, а зняття питає підтвердження', () => {
    const f = open([pub({ id: 'a', status: 'failed', url: null, error: 'Сайт відхилив' }), pub({ id: 'b', status: 'failed' }), pub({ id: 'c' })]);
    expect(q(f, 'pub-a')!.textContent).toContain('Не опубліковано');
    expect(q(f, 'pub-a')!.textContent).toContain('Сайт відхилив');
    expect(q(f, 'pub-b')!.textContent).toContain('Не вдалося зняти');
    q(f, 'pub-a')!.querySelector<HTMLButtonElement>('[data-test="pub-retry"]')!.click();
    http.expectOne((r) => r.url.endsWith('/publications/a/retry')).flush(pub());
    f.detectChanges();
    q<HTMLButtonElement>(f, 'pub-close')!.click();
    f.detectChanges();
    http.expectNone((r) => r.url.endsWith('/close'));
    q<HTMLButtonElement>(f, 'pub-close-confirm')!.click();
    http.expectOne((r) => r.url.endsWith('/publications/c/close')).flush(pub());
  });

  it('автопублікацію вимкнено: лишається текст і ручне посилання', () => {
    const f = open([pub({ siteCode: null, status: 'manual' })], false);
    expect(q(f, 'pub-text')!.textContent).toBe('Агроном у Полтаву');
    expect(q(f, 'publish')).toBeNull();
    expect(q(f, 'pub-add')).not.toBeNull();
  });

  it('без права публікувати лише перегляд', () => {
    const f = open([pub({ status: 'failed' })], true, []);
    for (const x of ['publish', 'pub-retry', 'pub-add']) expect(q(f, x), x).toBeNull();
  });
});
