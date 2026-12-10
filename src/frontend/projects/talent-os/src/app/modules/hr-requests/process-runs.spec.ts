import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ProcessesService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ProcessRuns } from './process-runs';

const run = (over: object = {}) => ({
  id: 'run1', processKey: 'hr-requests.salary_change', sourceModule: 'HrAdmin', engine: 'bpms', status: 'starting', attention: true, attempts: 5, createdAt: '2026-12-10T08:00:00Z',
  lastError: 'bpms_unavailable', link: '/hr-requests/r1', nextAttemptAt: null, subject: 'Зміна окладу HR-000001', title: 'Запит HR-000001', ...over,
});

describe('ProcessRuns', () => {
  it('показує запуски з увагою й переводить запуск на ручне погодження після підтвердження', async () => {
    const list = vi.fn(() => of([run(), run({ id: 'run2', engine: 'manual', status: 'running', attention: false }),
      run({ id: 'run3', status: 'running', cancelRequested: true, lastError: 'bpms_cancel_failed' })]));
    const fallback = vi.fn(() => of(run({ engine: 'manual', status: 'running', attention: false })));
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['processes.run.manage']), { provide: ProcessesService, useValue: { listProcessRuns: list, fallbackProcessRunToManual: fallback } }],
    });
    const fixture = TestBed.createComponent(ProcessRuns);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(list).toHaveBeenCalledWith({ attention: true }, expect.anything());
    expect(el.querySelectorAll('[data-test="run-row"]').length).toBe(3);
    expect(el.querySelector('[data-test="run-cancel-requested"]')).not.toBeNull();
    expect(el.querySelector('[data-test="run-attention"]')).not.toBeNull();
    expect(el.querySelector('[data-test="run-error"]')?.textContent).toContain('bpms_unavailable');
    expect(el.querySelectorAll('[data-test="run-fallback"]').length).toBe(1); // лише BPMS, який ще не прийняв запуск (starting)

    (el.querySelector('[data-test="run-fallback"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    (el.querySelector('[data-test="dialog-confirm"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(fallback).toHaveBeenCalledWith({ id: 'run1' });
    expect(list).toHaveBeenCalledTimes(2);
  });

  it('порожньо: повідомлення, що запусків з увагою немає; перемикач «лише увага» перезавантажує', async () => {
    const list = vi.fn(() => of([]));
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['processes.run.manage']), { provide: ProcessesService, useValue: { listProcessRuns: list } }],
    });
    const fixture = TestBed.createComponent(ProcessRuns);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelector('[data-test="processes-empty"]')).not.toBeNull();
    (el.querySelector('[data-test="filter-attention"]') as HTMLInputElement).click();
    expect(list).toHaveBeenLastCalledWith({ attention: undefined }, expect.anything());
  });
});
