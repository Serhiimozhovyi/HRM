import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { DevelopmentService, OrgService } from 'api';
import { of } from 'rxjs';
import { UiToastService } from 'ui';
import { courseFx, teamRowFx, teamSummaryFx } from '../../../testing/development-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { DevelopmentTeam } from './team-page';

describe('DevelopmentTeam', () => {
  const dep = (id: string, name: string, parentId: string | null = null) => ({ id, name, parentId, headName: null, path: name });
  function setup(perms: string[], over: Record<string, unknown> = {}) {
    const api = {
      getLearningTeamSummary: vi.fn(() => of(teamSummaryFx())),
      listLearningTeam: vi.fn(() => of({ items: [teamRowFx(), teamRowFx({ personId: 'p2', fullName: 'Інший Працівник', overdue: 0 })], nextCursor: null })),
      listLearningCourses: vi.fn(() => of({ items: [courseFx()], nextCursor: null })),
      recommendLearning: vi.fn(() => of({ assignmentIds: ['n1'], created: 2, skipped: 0 })),
      ...over,
    };
    const org = { listDepartments: vi.fn(() => of([dep('d1', 'Полтавський кластер'), dep('d2', 'Ферма-1', 'd1')])) };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms), { provide: DevelopmentService, useValue: api }, { provide: OrgService, useValue: org }],
    });
    const fixture = TestBed.createComponent(DevelopmentTeam);
    return { fixture, api, el: fixture.nativeElement as HTMLElement };
  }
  const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

  it('плитки, таблиця працівників із лічильниками й посиланням на картку навчання', async () => {
    const { fixture, el } = setup(['development.team.read']);
    await fixture.whenStable();
    expect(text(el.querySelector('[data-test="tile-employees"]'))).toContain('40');
    expect(text(el.querySelector('[data-test="tile-learning"]'))).toContain('45%');
    expect(text(el.querySelector('[data-test="tile-mandatory"]'))).toContain('72%');
    expect(text(el.querySelector('[data-test="tile-overdue"]'))).toContain('3');
    const rows = el.querySelectorAll('tbody tr');
    expect(rows.length).toBe(2);
    expect(rows[0].querySelector('[data-test="person-link"]')?.getAttribute('href')).toBe('/development/people/p1');
    expect(text(rows[0].querySelector('[data-test="cnt-overdue"]'))).toBe('1');
    expect(text(rows[0].querySelector('[data-test="cnt-completed"]'))).toBe('3');
    expect(el.querySelector('[data-test="recommend-open"]')).toBeNull();
    expect(el.querySelector('[data-test="row-select"]')).toBeNull();
  });

  it('фільтри підрозділу й статусу йдуть у запит; підрозділи — з /org/departments з відступами', async () => {
    const { fixture, api, el } = setup(['development.team.read']);
    await fixture.whenStable();
    const select = el.querySelector('[data-test="filter-department"]') as HTMLSelectElement;
    expect(Array.from(select.options).map((o) => o.textContent?.trim())).toEqual(['Усі підрозділи', 'Полтавський кластер', 'Ферма-1']);
    select.value = 'd2';
    select.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    const status = el.querySelector('[data-test="filter-status"]') as HTMLSelectElement;
    status.value = 'overdue';
    status.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(api.getLearningTeamSummary).toHaveBeenLastCalledWith({ departmentId: 'd2' }, expect.anything());
    expect(api.listLearningTeam).toHaveBeenLastCalledWith(expect.objectContaining({ departmentId: 'd2', status: 'overdue' }), expect.anything());
  });

  it('«Рекомендувати курс»: вибір працівників, курс у діалозі, виклик сервера з personIds', async () => {
    const { fixture, api, el } = setup(['development.team.read', 'development.assign.team']);
    const toast = TestBed.inject(UiToastService);
    const success = vi.spyOn(toast, 'success');
    await fixture.whenStable();
    const open = el.querySelector('[data-test="recommend-open"]') as HTMLButtonElement;
    expect(open.disabled).toBe(true);
    (el.querySelectorAll('[data-test="row-select"]')[0] as HTMLInputElement).click();
    await fixture.whenStable();
    expect(open.disabled).toBe(false);
    open.click();
    await fixture.whenStable();
    await new Promise((r) => setTimeout(r, 300));
    await fixture.whenStable();
    (el.querySelector('[data-test="recommend-confirm"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.recommendLearning).not.toHaveBeenCalled(); // курс не обрано
    const select = el.querySelector('[data-test="course-select"]') as HTMLSelectElement;
    select.value = 'c1';
    select.dispatchEvent(new Event('change'));
    (el.querySelector('[data-test="recommend-confirm"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.recommendLearning).toHaveBeenCalledWith({ body: { courseId: 'c1', personIds: ['p1'], dueOn: null } });
    expect(success).toHaveBeenCalledWith('Рекомендовано: 2, пропущено (вже є): 0.');
  });
});
