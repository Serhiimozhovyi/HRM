import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { TranslocoService } from '@jsverse/transloco';
import { HrSnapshotRunDto, ReportsService } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideTestI18n } from '../../../testing/test-providers';
import { kyivToday } from '../manager/manager-common';
import { HrSnapshots } from './hr-snapshots';
import { addMonths } from './hr-metrics-common';

const now = kyivToday().slice(0, 7);
const past = addMonths(now, -3);
const run = (over: Partial<HrSnapshotRunDto>): HrSnapshotRunDto => ({ id: 'x', month: past, status: 'closed', trigger: 'nightly', approximate: [], lateMapped: 0, militaryCounted: true, startedAt: '2026-12-01T01:00:00Z', finishedAt: null, byUserId: null, reason: null, errorCode: null, ...over });
const problem = (status: number, code: string) => throwError(() => new HttpErrorResponse({ status, error: { code } }));

describe('HrSnapshots', () => {
  const api = { listHrMetricSnapshots: vi.fn(), rebuildHrMetricSnapshot: vi.fn() };
  async function mount(items: HrSnapshotRunDto[]) {
    api.listHrMetricSnapshots.mockReset().mockReturnValue(of({ items, nextCursor: null }));
    api.rebuildHrMetricSnapshot.mockReset().mockReturnValue(of({ runId: 'r', month: now }));
    TestBed.configureTestingModule({ providers: [provideTestI18n(), { provide: ReportsService, useValue: api }] });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    const f = TestBed.createComponent(HrSnapshots);
    await f.whenStable();
    const $ = (t: string) => (f.nativeElement as HTMLElement).querySelector<HTMLElement>(`[data-test="${t}"]`);
    return {
      $, click: async (t: string) => { $(t)!.click(); await f.whenStable(); },
      set: async (t: string, v: string, ev: string) => { const i = $(t) as HTMLSelectElement; i.value = v; i.dispatchEvent(new Event(ev)); await f.whenStable(); },
    };
  }

  it('відкритий місяць перебудовується одразу, закритий — лише з причиною й підтвердженням', async () => {
    const { click, set } = await mount([run({})]);
    await click('snapshot-rebuild');
    expect(api.rebuildHrMetricSnapshot.mock.calls[0][0]).toEqual({ month: now, 'Idempotency-Key': expect.any(String), body: { reason: null } });
    await set('snapshot-month', past, 'change');
    await click('snapshot-rebuild');
    expect(api.rebuildHrMetricSnapshot).toHaveBeenCalledTimes(1);
    await set('snapshot-reason', 'Тестова причина', 'input');
    await click('snapshot-rebuild');
    expect(api.rebuildHrMetricSnapshot).toHaveBeenCalledTimes(1);
    await click('snapshot-confirm');
    expect(api.rebuildHrMetricSnapshot.mock.calls[1][0]).toEqual(expect.objectContaining({ month: past, body: { reason: 'Тестова причина' } }));
  });

  it('сервер каже, що місяць закритий: далі без причини не надсилаємо', async () => {
    const { $, click } = await mount([]);
    api.rebuildHrMetricSnapshot.mockReturnValue(problem(400, 'hr_snapshot_reason_required'));
    await click('snapshot-rebuild');
    expect($('snapshot-error')!.textContent).toContain('уже закрито');
    await click('snapshot-rebuild');
    expect(api.rebuildHrMetricSnapshot).toHaveBeenCalledTimes(1);
  });

  it('триває інша побудова — пояснюємо', async () => {
    const { $, click } = await mount([]);
    expect($('snapshots-empty')).not.toBeNull();
    api.rebuildHrMetricSnapshot.mockReturnValue(problem(409, 'hr_snapshot_running'));
    await click('snapshot-rebuild');
    expect($('snapshot-error')!.textContent).toContain('триває інша побудова');
  });
});
