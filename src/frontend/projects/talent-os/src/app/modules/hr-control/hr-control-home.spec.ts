import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HrControlService } from 'api';
import { UiToastService } from 'ui';
import { of, throwError } from 'rxjs';
import { controlSummary, deadline, taskItem } from '../../../testing/control-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { HrControlHome } from './hr-control-home';

describe('HrControlHome', () => {
  function setup(perms: string[], over: Record<string, unknown> = {}) {
    const api = {
      getHrControlSummary: vi.fn(() => of(controlSummary())),
      listHrControlDeadlines: vi.fn(() => of({ items: [deadline(), deadline({ id: 'dl2', kind: 'probation_end', kindName: 'випробувальний термін', daysLeft: -2, status: 'expired', taskId: null, taskStatus: null, steps: [] })], nextCursor: null })),
      listHrControlTasks: vi.fn(() => of({ items: [taskItem({ id: 'd1', area: 'data', kind: 'data.missing-hire-date', kindName: 'Немає дати прийому' })], nextCursor: null })),
      runHrDataCheck: vi.fn(() => of({ at: '2026-12-10T10:00:00Z', changes: 4 })),
      ...over,
    };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms), { provide: HrControlService, useValue: api }],
    });
    const fixture = TestBed.createComponent(HrControlHome);
    return { fixture, api, el: fixture.nativeElement as HTMLElement };
  }
  const hr = ['hradmin.deadline.handle', 'hradmin.data-check.handle', 'hradmin.data-check.run'];

  it('шапка з часом нічної перевірки, плитки й таблиця строків із кроками 30·14·7 та задачею', async () => {
    const { fixture, el } = setup(hr);
    await fixture.whenStable();
    expect(el.querySelector('[data-test="last-check"]')?.textContent).toContain('нічна перевірка · 10.12.2026');
    expect(el.querySelector('[data-test="tile-deadlines"]')?.textContent).toContain('5');
    expect(el.querySelector('[data-test="tile-data"]')?.textContent).toContain('3');
    expect(el.querySelector('[data-test="tile-requests"]')?.textContent).toContain('2');
    const rows = el.querySelectorAll('tbody tr');
    expect(rows.length).toBe(2);
    expect(rows[0].textContent).toContain('Працівник Вигаданий');
    expect(rows[0].textContent).toContain('17.12.2026');
    const chips = Array.from(rows[0].querySelectorAll('[data-test="deadline-steps"] .chip')).map((c) => c.getAttribute('data-state'));
    expect(chips).toEqual(['sent', 'skipped', 'pending']);
    expect(rows[0].querySelector('[data-test="deadline-task"]')?.getAttribute('href')).toBe('/hr-control/tasks/t1');
    expect(rows[1].textContent).toContain('прострочено на 2 дн');
    expect(rows[1].textContent).toContain('Строк минув');
  });

  it('вкладка «Помилки даних»: групи за правилами; розгортання вантажить задачі правила', async () => {
    const { fixture, api, el } = setup(hr);
    await fixture.whenStable();
    (el.querySelector('[data-test="tab-data"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const groups = el.querySelectorAll('[data-test="data-groups"] section');
    expect(groups.length).toBe(2);
    expect(groups[0].querySelector('[data-test="group-name"]')?.textContent).toContain('Немає дати прийому');
    expect(groups[0].querySelector('[data-test="group-count"]')?.textContent).toContain('2');
    (groups[0].querySelector('[data-test="group-toggle"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.listHrControlTasks).toHaveBeenCalledWith(expect.objectContaining({ area: 'data', rule: 'missing-hire-date', status: 'open' }), expect.anything());
    expect(groups[0].textContent).toContain('Немає дати прийому');
  });

  it('«Перевірити зараз» запускає перевірку й оновлює плитки; без дозволу кнопки немає', async () => {
    const { fixture, api, el } = setup(hr);
    await fixture.whenStable();
    (el.querySelector('[data-test="run-check"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.runHrDataCheck).toHaveBeenCalledTimes(1);
    expect(api.getHrControlSummary).toHaveBeenCalledTimes(2);

    TestBed.resetTestingModule();
    const other = setup(['hradmin.deadline.handle']);
    await other.fixture.whenStable();
    expect(other.el.querySelector('[data-test="run-check"]')).toBeNull();
  });

  it('повторний запуск (429): кнопка знову активна, помилку показує error-interceptor, а не компонент', async () => {
    const run = vi.fn(() => throwError(() => new HttpErrorResponse({ status: 429 })));
    const { fixture, el } = setup(hr, { runHrDataCheck: run });
    const toast = TestBed.inject(UiToastService);
    const success = vi.spyOn(toast, 'success');
    await fixture.whenStable();
    const btn = el.querySelector('[data-test="run-check"]') as HTMLButtonElement;
    btn.click();
    await fixture.whenStable();
    expect(run).toHaveBeenCalledTimes(1);
    expect(success).not.toHaveBeenCalled();
    expect(btn.disabled).toBe(false);
  });

  it('кадровик без дозволу на строки бачить лише помилки даних і задачі', async () => {
    const { fixture, api, el } = setup(['hradmin.data-check.pay']);
    await fixture.whenStable();
    const tabs = Array.from(el.querySelectorAll('[role="tab"]')).map((t) => t.getAttribute('data-test'));
    expect(tabs).toEqual(['tab-data', 'tab-tasks']);
    expect(api.listHrControlDeadlines).not.toHaveBeenCalled();
  });

  it('функцію вимкнено (404): повідомлення «Розділ вимкнено»', async () => {
    const { fixture, el } = setup(hr, { getHrControlSummary: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))) });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="control-off"]')).not.toBeNull();
    expect(el.querySelector('[data-test="tiles"]')).toBeNull();
  });
});
