import { TestBed } from '@angular/core/testing';
import { RecruitingService } from 'api';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { provideTestI18n } from '../../../testing/test-providers';
import { CnbAdvertQueue } from './cnb-advert-queue';

const rows = [
  { id: 'r1', positionName: 'Агроном', departmentName: 'Відділ продажів', date: '2026-12-10T09:00:00Z' },
  { id: 'r2', positionName: 'Механік', departmentName: 'Відділ продажів', date: '2026-12-11T09:00:00Z' },
];

async function mount(items: typeof rows, over: Record<string, unknown> = {}) {
  const api = { getAdvertSalaryQueue: vi.fn(() => of(items)), setRequisitionAdvertSalary: vi.fn(() => of({})), ...over };
  TestBed.configureTestingModule({ providers: [provideTestI18n(), { provide: RecruitingService, useValue: api }] });
  const fixture = TestBed.createComponent(CnbAdvertQueue);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  return { fixture, el: fixture.nativeElement as HTMLElement, api };
}

async function type(el: HTMLElement, sel: string, value: string) {
  const input = el.querySelector(sel) as HTMLInputElement;
  input.value = value;
  input.dispatchEvent(new Event('input'));
}

describe('Черга C&B «Заявки без вилки» (Q-282)', () => {
  it('показує лише посаду, підрозділ і дату, без посилання на картку', async () => {
    const { el } = await mount(rows);
    const items = el.querySelectorAll('[data-test="advert-queue-row"]');
    expect(items.length).toBe(2);
    expect(items[0].textContent).toContain('Агроном');
    expect(items[0].textContent).toContain('Відділ продажів');
    expect(items[0].textContent).toContain('10.12.2026');
    expect(el.querySelector('a')).toBeNull();
  });

  it('порожній стан', async () => {
    const { el } = await mount([]);
    expect(el.querySelector('[data-test="advert-queue-empty"]')).not.toBeNull();
  });

  it('зберігає вилку існуючим PUT і прибирає рядок', async () => {
    const { el, api, fixture } = await mount(rows);
    await type(el, '[data-test="queue-min"]', '20000');
    await type(el, '[data-test="queue-max"]', '25000');
    await type(el, '[data-test="queue-note"]', ' брутто ');
    fixture.detectChanges();
    (el.querySelector('[data-test="queue-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.setRequisitionAdvertSalary).toHaveBeenCalledWith({ id: 'r1', body: { min: 20000, max: 25000, note: 'брутто' } });
    expect(el.querySelectorAll('[data-test="advert-queue-row"]').length).toBe(1);
  });

  it('мінімум більший за максимум — помилка без запиту', async () => {
    const { el, api, fixture } = await mount(rows);
    await type(el, '[data-test="queue-min"]', '30000');
    await type(el, '[data-test="queue-max"]', '20000');
    fixture.detectChanges();
    (el.querySelector('[data-test="queue-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.setRequisitionAdvertSalary).not.toHaveBeenCalled();
    expect(el.querySelector('[data-test="queue-error"]')).not.toBeNull();
  });

  it('модуль рекрутингу вимкнено (404) — віджет прихований', async () => {
    const { el } = await mount([], { getAdvertSalaryQueue: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))) });
    expect(el.querySelector('[data-test="cnb-advert-queue"]')).toBeNull();
  });

  for (const [status, text] of [[409, 'відхилено'], [403, 'Немає права']] as const) {
    it(`PUT ${status} — пояснення в рядку`, async () => {
      const { el, fixture } = await mount(rows, { setRequisitionAdvertSalary: vi.fn(() => throwError(() => new HttpErrorResponse({ status }))) });
      await type(el, '[data-test="queue-min"]', '1000');
      fixture.detectChanges();
      (el.querySelector('[data-test="queue-save"]') as HTMLButtonElement).click();
      await fixture.whenStable();
      fixture.detectChanges();
      expect(el.querySelector('[data-test="queue-error"]')?.textContent).toContain(text);
      expect(el.querySelectorAll('[data-test="advert-queue-row"]').length).toBe(2);
    });
  }
});
