import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { ControlRowDto, OffboardingService, OnboardingService, OrgService } from 'api';
import { of } from 'rxjs';
import { exitReference } from '../../../../testing/offboarding-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { CaseControl } from './case-control';

const HR = ['onboarding.case.read', 'onboarding.case.manage', 'offboarding.case.read', 'offboarding.case.manage'];

function row(over: Partial<ControlRowDto> = {}): ControlRowDto {
  return {
    process: 'onboarding', caseId: 'c1', personName: 'Тестовий Новачок', positionName: 'Агроном', departmentId: 'd1', departmentName: 'Відділ', anchorDate: '2026-12-28',
    status: 'preboarding', overdue: 2, approvals: 1, documentsMissing: 0, settlement: false, archive: false,
    step: { taskId: 't1', title: 'Обліковий запис і пошта', category: 'account', status: 'open', dueDate: '2026-12-20', overdue: true, assigneeKind: 'role', assigneeRole: 'it_admin', assigneeName: null },
    ...over,
  };
}
const exitRow = row({
  process: 'offboarding', caseId: 'e1', personName: 'Тестова Звільнена', status: 'separated', overdue: 0, approvals: 0, documentsMissing: 1, archive: true, step: null,
});

describe('CaseControl', () => {
  const list = vi.fn();
  async function setup(perms = HR, query: Record<string, string> = {}) {
    list.mockReset().mockReturnValue(of({ counts: { all: 2, overdue: 1, approval: 1, documents: 1, settlement: 0, archive: 1 }, items: [row(), exitRow], nextCursor: null }));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        ...(Object.keys(query).length ? [{ provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(query) } } }] : []),
        { provide: OnboardingService, useValue: { listCaseControl: list, getOnboardingReference: () => of({ probationEnabled: true }) } },
        { provide: OffboardingService, useValue: { getExitReference: () => of(exitReference()) } },
        { provide: OrgService, useValue: { listDepartments: () => of([]) } },
      ],
    });
    const fixture = TestBed.createComponent(CaseControl);
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }
  const click = (el: HTMLElement, sel: string) => (el.querySelector(sel) as HTMLElement).click();

  it('рядок показує крок, відповідального, проблеми й дію, що веде у справу свого процесу', async () => {
    const { el } = await setup();
    const rows = el.querySelectorAll('tbody tr');
    expect(rows.length).toBe(2);
    expect(rows[0].textContent).toContain('Обліковий запис і пошта');
    expect(rows[0].querySelector('[data-test="row-responsible"]')?.textContent).toContain('ІТ');
    expect(rows[0].textContent).toContain('20.12.2026');
    expect(rows[0].textContent).toContain('прострочено: 2');
    expect(rows[0].textContent).toContain('погодження: 1');
    expect(rows[0].querySelector('[data-test="row-action"]')?.getAttribute('href')).toBe('/onboarding/c1');
    expect(rows[0].querySelector('[data-test="row-action"]')?.textContent).toContain('До плану');
    expect(rows[1].textContent).toContain('Усі пункти плану закрито');
    expect(rows[1].querySelector('[data-test="row-action"]')?.getAttribute('href')).toBe('/offboarding/e1');
    expect(rows[1].querySelector('[data-test="row-action"]')?.textContent).toContain('До документів');
    expect(el.querySelector('[data-test="issue-all"]')?.textContent).toContain('2');
  });

  it('лічильник фільтрує за проблемою, а назва дії відповідає вибраному', async () => {
    const { fixture, el } = await setup();
    click(el, '[data-test="issue-archive"]');
    await fixture.whenStable();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ issue: 'archive', cursor: undefined }));
    expect(el.querySelector('[data-test="issue-archive"]')?.getAttribute('aria-pressed')).toBe('true');
    expect(el.querySelectorAll('tbody tr')[1].querySelector('[data-test="row-action"]')?.textContent).toContain('До передачі');

    // Прийом не має особової справи звільнення: фільтр скидається разом із процесом.
    const process = el.querySelector('[data-test="filter-process"]') as HTMLSelectElement;
    process.value = 'onboarding';
    process.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ process: 'onboarding', issue: undefined }));
    expect(el.querySelector('[data-test="issue-archive"]')).toBeNull();
  });

  it('без права на звільнення немає ні вибору процесу, ні його проблем; стан береться з адреси', async () => {
    const { el } = await setup(['onboarding.case.read', 'onboarding.case.manage'], { issue: 'documents' });
    expect(list).toHaveBeenCalledWith(expect.objectContaining({ issue: 'documents' }));
    expect(el.querySelector('[data-test="filter-process"]')).toBeNull();
    expect(el.querySelector('[data-test="issue-settlement"]')).toBeNull();
    expect(el.querySelector('[data-test="issue-archive"]')).toBeNull();
  });
});
