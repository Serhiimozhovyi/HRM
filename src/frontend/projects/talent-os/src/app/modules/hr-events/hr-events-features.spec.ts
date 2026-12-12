import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { HrEventsService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth } from '../../../testing/test-providers';
import { HrEventsFeatures } from './hr-events-features';

describe('HrEventsFeatures', () => {
  const summary = vi.fn();
  function setup(perms: string[], result: unknown = of({})) {
    TestBed.resetTestingModule();
    summary.mockReset().mockReturnValue(result);
    TestBed.configureTestingModule({ providers: [provideFakeAuth(perms), { provide: HrEventsService, useValue: { getHrEventsSummary: summary } }] });
    return TestBed.inject(HrEventsFeatures);
  }

  it('404 на зведенні — модуль вимкнено; 200 — увімкнено; без права читання — запиту немає, але пункт і так прихований правом', async () => {
    const off = setup(['hradmin.hr-event.read'], throwError(() => new HttpErrorResponse({ status: 404 })));
    await off.load();
    expect(off.moduleOn()).toBe(false);

    const on = setup(['hradmin.hr-event.read']);
    await on.load();
    expect(on.moduleOn()).toBe(true);

    const none = setup([]);
    await none.load();
    expect(summary).not.toHaveBeenCalled();
    expect(none.moduleOn()).toBe(true);
  });

  it('збій 500 не вимикає розділ (бекенд лишається авторитетом)', async () => {
    const f = setup(['hradmin.hr-event.read'], throwError(() => new HttpErrorResponse({ status: 500 })));
    await f.load();
    expect(f.moduleOn()).toBe(true);
  });
});
