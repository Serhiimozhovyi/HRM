import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HrControlService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { NoticeCard } from './notice-card';

describe('NoticeCard', () => {
  function setup(get: ReturnType<typeof vi.fn>) {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['hradmin.deadline.notice']), { provide: HrControlService, useValue: { getHrControlNotice: get } }],
    });
    const fixture = TestBed.createComponent(NoticeCard);
    fixture.componentRef.setInput('id', 'dl1');
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('військовий строк: лише ПІБ, посада, підрозділ, вид, дата й підказка', async () => {
    const get = vi.fn(() => of({
      area: 'military', daysLeft: 14, deadlineId: 'dl1', departmentName: 'Комерційний департамент', dueOn: '2026-12-24', hint: 'Зверніться до військово-облікового столу.',
      kind: 'reservation', kindName: 'строк бронювання', personName: 'Працівник Вигаданий', positionName: 'Агроном',
    }));
    const { fixture, el } = setup(get);
    await fixture.whenStable();
    expect(get).toHaveBeenCalledWith({ deadlineId: 'dl1' }, expect.anything());
    expect(el.querySelector('[data-test="notice-person"]')?.textContent).toContain('Працівник Вигаданий');
    expect(el.querySelector('[data-test="notice-position"]')?.textContent).toContain('Агроном');
    expect(el.querySelector('[data-test="notice-date"]')?.textContent).toContain('24.12.2026');
    expect(el.querySelector('[data-test="notice-hint"]')?.textContent).toContain('військово-облікового столу');
    const labels = Array.from(el.querySelectorAll('dt')).map((d) => d.textContent?.trim());
    expect(labels).toEqual(['Працівник', 'Посада', 'Підрозділ', 'Що закінчується', 'Дата', 'Залишилось', 'Що робити']);
    expect(el.textContent).not.toMatch(/ТЦК|мобіліз|статус/i);
  });

  it('повідомлення не вам (404): порожній стан', async () => {
    const { fixture, el } = setup(vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))));
    await fixture.whenStable();
    expect(el.querySelector('[data-test="notice-not-found"]')).not.toBeNull();
    expect(el.querySelector('[data-test="notice"]')).toBeNull();
  });
});
