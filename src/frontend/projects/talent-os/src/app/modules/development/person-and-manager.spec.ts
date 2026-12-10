import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { DevelopmentService, ManagerCabinetService } from 'api';
import { of, throwError } from 'rxjs';
import { assignmentFx, completionFx } from '../../../testing/development-fixtures';
import { inboxItem, scopeFx, summaryFx } from '../../../testing/manager-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { InboxItems } from '../manager/manager-tables';
import { ManagerHome } from '../manager/manager-home';
import { ManagerScope } from '../manager/manager-common';
import { DevelopmentFeatures } from './development-features';
import { PersonLearning } from './person-learning';

const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

describe('PersonLearning', () => {
  function setup(perms: string[], getLearningPerson: unknown) {
    const api = { getLearningPerson, cancelLearningRecommendation: vi.fn(() => of(undefined)) };
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms), { provide: DevelopmentService, useValue: api }] });
    const fixture = TestBed.createComponent(PersonLearning);
    fixture.componentRef.setInput('id', 'p1');
    return { fixture, api, el: fixture.nativeElement as HTMLElement };
  }
  const person = () => ({
    personId: 'p1', fullName: 'Працівник Вигаданий', positionName: 'Агроном', departmentName: 'Ферма-1',
    assignments: [assignmentFx(), assignmentFx({ id: 'a5', courseTitle: 'Порада від керівника', kind: 'recommended', assignmentSource: 'team', dueOn: null })],
    completions: [completionFx()],
  });

  it('призначення й проходження з джерелом та оцінкою; керівник скасовує лише власні рекомендації', async () => {
    const { fixture, api, el } = setup(['development.team.read', 'development.assign.team'], vi.fn(() => of(person())));
    await fixture.whenStable();
    expect(text(el.querySelector('ui-page-header'))).toContain('Працівник Вигаданий');
    const rows = el.querySelectorAll('[data-test="person-assignment"]');
    expect(rows.length).toBe(2);
    expect(text(rows[0])).toContain('Масово');
    expect(rows[0].querySelector('[data-test="cancel-recommendation"]')).toBeNull();
    expect(text(rows[1])).toContain('Рекомендація керівника');
    expect(text(el.querySelector('[data-test="completion-row"]'))).toContain('88');
    (rows[1].querySelector('[data-test="cancel-recommendation"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.cancelLearningRecommendation).toHaveBeenCalledWith({ assignmentId: 'a5' });
  });

  it('чужий підрозділ (404) — «не знайдено» без даних', async () => {
    const { fixture, el } = setup(['development.team.read'], vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))));
    await fixture.whenStable();
    expect(el.querySelector('[data-test="person-not-found"]')).not.toBeNull();
    expect(el.querySelector('[data-test="person-assignments"]')).toBeNull();
  });
});

describe('Плитка «Навчання команди» в кабінеті керівника', () => {
  async function mount(learning: unknown) {
    const api = {
      getManagerScope: () => of(scopeFx()),
      getManagerSummary: () => of(summaryFx({ learning } as never)),
      getManagerInbox: () => of({ items: [], modules: [], total: 0, overdueTotal: 0, truncated: false }),
      getManagerStaffing: () => of({ asOf: '2026-12-10', thresholdPercent: 85, departments: [] }),
      getManagerVacancies: () => of({ ageThresholds: [], items: [] }),
      getManagerNewcomers: () => of({ items: [] }),
      getManagerDeadlines: () => of({ items: [] }),
    };
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideRouter([]), provideFakeAuth(['manager.cabinet.read']), { provide: ManagerCabinetService, useValue: api }] });
    await TestBed.inject(ManagerScope).load();
    const fixture = TestBed.createComponent(ManagerHome);
    await fixture.whenStable();
    fixture.detectChanges();
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }

  it('є плитка з відсотком, лічильниками й посиланням', async () => {
    const el = await mount({ employees: 40, assigned: 12, inProgress: 8, completed: 20, overdue: 3, mandatoryCompletionPercent: 72 });
    const tile = el.querySelector('[data-test="tile-learning"]');
    expect(text(tile)).toContain('Навчання команди');
    expect(text(tile?.querySelector('[data-test="learning-value"]') ?? null)).toBe('72%');
    expect(text(tile?.querySelector('[data-test="learning-overdue"]') ?? null)).toContain('3');
    expect(tile?.querySelector('[data-test="learning-link"]')?.getAttribute('href')).toBe('/development/team');
  });

  it('без даних (тогл вимкнено чи немає дозволу) плитки немає', async () => {
    const el = await mount(null);
    expect(el.querySelector('[data-test="tile-learning"]')).toBeNull();
  });
});

describe('Вхідні: розвиток', () => {
  it('запит на навчання і увага до LMS: заголовок із сервера, назва модуля, посилання', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n()] });
    const fixture = TestBed.createComponent(InboxItems);
    fixture.componentRef.setInput('items', [
      inboxItem({ key: 'a', kind: 'development.request', module: 'Development', title: 'Запит на навчання HR-000123 · Ферма-1', link: '/development/requests/r1' }),
      inboxItem({ key: 'b', kind: 'development.lms-attention', module: 'Development', title: 'LMS: не вдалося записати 2 працівників', link: '/development/lms' }),
    ]);
    await fixture.whenStable();
    const rows = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('[data-test="inbox-item"]'));
    expect(text(rows[0])).toContain('Запит на навчання HR-000123 · Ферма-1');
    expect(text(rows[0])).toContain('Розвиток персоналу');
    expect(text(rows[1])).toContain('LMS: не вдалося записати 2 працівників');
    expect(rows.map((r) => r.querySelector('[data-test="inbox-open"]')?.getAttribute('href'))).toEqual(['/development/requests/r1', '/development/lms']);
  });
});

describe('DevelopmentFeatures', () => {
  function setup(perms: string[], api: Record<string, unknown>) {
    TestBed.configureTestingModule({ providers: [provideFakeAuth(perms), { provide: DevelopmentService, useValue: api }] });
    return TestBed.inject(DevelopmentFeatures);
  }
  const notFound = () => throwError(() => new HttpErrorResponse({ status: 404 }));

  it('працівник: пробує /me; 404 — модуль вимкнено', async () => {
    const f = setup(['development.learning.self'], { getMyLearning: vi.fn(notFound) });
    expect(f.moduleOn()).toBe(true);
    await f.load();
    expect(f.moduleOn()).toBe(false);
  });

  it('адміністратор: модуль увімкнено, а запити HR — вимкнено окремим тоглом', async () => {
    const f = setup(['development.team.read', 'development.request.handle'], { getLearningTeamSummary: vi.fn(() => of({})), listLearningRequests: vi.fn(notFound) });
    await f.load();
    expect(f.moduleOn()).toBe(true);
    expect(f.requestsOn()).toBe(false);
  });

  it('без дозволів розвитку проб не робить', async () => {
    const api = { getMyLearning: vi.fn() };
    const f = setup([], api);
    await f.load();
    expect(api.getMyLearning).not.toHaveBeenCalled();
    expect(f.moduleOn()).toBe(true);
  });
});
